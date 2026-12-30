//! Successful libtest output stays in the evidence directory. Only bounded
//! measurements (never a whole stdout line) can leave it.
use super::*;
use serde_json::value::RawValue;
use std::collections::BTreeMap;

const LIMIT: usize = 12_000;
const INLINE: usize = 440;

#[derive(Default, Debug, Serialize, Deserialize)]
pub struct Capture {
    rows: Vec<String>,
    limited: bool,
    #[serde(skip)]
    used: usize,
}

fn identifier(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 96
        && s.as_bytes()[0].is_ascii_alphabetic()
        && s.bytes()
            .all(|b| b.is_ascii_alphanumeric() || b"_.:-".contains(&b))
        && !s
            .split(|c: char| !c.is_ascii_alphanumeric())
            .any(|s| s.len() >= 36)
        && !diagnostics::private(s)
}

fn field(name: &str, raw: &str, out: &mut Vec<String>) {
    if !identifier(name) || out.len() >= 96 {
        return;
    }
    let path = name.to_ascii_lowercase();
    let key = path.rsplit('.').next().unwrap_or(&path);
    if [
        "auth",
        "session",
        "key",
        "password",
        "token",
        "secret",
        "nonce",
        "private",
        "cookie",
        "email",
        "phone",
        "account",
        "user",
        "license",
        "pin",
        "passwd",
        "credential",
    ]
    .iter()
    .any(|word| path.split(['-', '_', '.', ':']).any(|s| s == *word))
    {
        return;
    }
    let value = raw
        .strip_prefix("Some(")
        .and_then(|s| s.strip_suffix(')'))
        .unwrap_or(raw);
    let number = value.len() <= 32 && value.parse::<f64>().is_ok_and(f64::is_finite);
    let category = matches!(
        key,
        "binding"
            | "coordinates"
            | "point_source"
            | "format"
            | "phase"
            | "backend"
            | "method"
            | "status"
            | "mode"
            | "unit"
            | "units"
            | "solver"
            | "kind"
            | "state"
    ) && identifier(value)
        && value.len() <= 56
        && !value.contains(':');
    let digest = matches!(
        key,
        "binding" | "point_sha256" | "archive_sha256" | "output_sha256" | "result_sha256"
    ) && value.len() == 64
        && value.bytes().all(|b| b.is_ascii_hexdigit());
    if number || category || digest || matches!(value, "true" | "false") {
        out.push(format!("{name}={value}"));
    }
}

// Retain the original spelling of residuals, including trailing digits and
// exponents. Converting JSON numbers to f64 and back can alter the last digit.
fn flatten(v: &RawValue, name: &str, depth: usize, out: &mut Vec<String>) {
    if depth > 5 || out.len() >= 96 {
        return;
    }
    let raw = v.get();
    match raw.as_bytes().first() {
        Some(b'{') => {
            let Ok(map) = serde_json::from_str::<BTreeMap<String, &RawValue>>(raw) else {
                return;
            };
            for (k, child) in map {
                if !identifier(&k) {
                    continue;
                }
                let key = if name.is_empty() {
                    k
                } else {
                    format!("{name}.{k}")
                };
                flatten(child, &key, depth + 1, out)
            }
        }
        Some(b'"') => {
            if let Ok(s) = serde_json::from_str::<&str>(raw) {
                field(name, s, out);
            }
        }
        Some(b'[') | None => {}
        _ => field(name, raw, out),
    }
}

/// A review may contain hundreds of kilobytes of pages and nested payloads.
/// Read only top-level scalar measurements. Do not forward the header, page
/// contents, snapshot data or command output, even on an explicit request.
pub(crate) fn review_fields(line: &str) -> Option<String> {
    if line.len() > 1_048_576 || line.chars().any(char::is_control) || diagnostics::private(line) {
        return None;
    }
    let first = line.find('{')?;
    let label = line[..first].trim_end().trim_end_matches('=');
    if label.len() > 120 || !label.split_ascii_whitespace().all(identifier) {
        return None;
    }
    let top = serde_json::from_str::<BTreeMap<&str, &RawValue>>(&line[first..]).ok()?;
    if top.len() > 256 {
        return None;
    }
    let mut values = Vec::new();
    for (name, raw) in top {
        if raw.get().len() <= 96 && !raw.get().starts_with(['{', '[']) {
            flatten(raw, name, 1, &mut values);
        }
    }
    (!values.is_empty()).then(|| values.join(" "))
}

fn measurements(line: &str) -> Option<String> {
    if line.len() > 32_768 {
        return review_fields(line);
    }
    if diagnostics::private(line) || line.chars().any(char::is_control) {
        return None;
    }
    let mut values = Vec::new();
    let mut words = line.split_ascii_whitespace();
    let first = words.next()?;
    let tag = identifier(first)
        && first.bytes().any(|b| b.is_ascii_uppercase())
        && !first.bytes().any(|b| b.is_ascii_lowercase());
    if let Some(start) = line.find('{') {
        let prefix = line[..start].trim_end().trim_end_matches('=');
        if !prefix.is_empty() && !identifier(prefix) {
            return None;
        }
        let obj: &RawValue = serde_json::from_str(&line[start..]).ok()?;
        flatten(obj, "", 0, &mut values);
    } else {
        for token in line.split_ascii_whitespace() {
            if let Some((k, v)) = token.split_once('=') {
                field(k, v.trim_end_matches([',', ';']), &mut values);
            }
        }
    }
    if values.is_empty() {
        return None;
    }
    if tag {
        values.insert(0, first.to_owned());
    }
    Some(values.join(" "))
}

impl Capture {
    pub fn is_empty(&self) -> bool {
        self.rows.is_empty() && !self.limited
    }

    // Only the named stdout sections emitted by --show-output on a verified
    // passing group are eligible. Exclude the test list and summaries.
    pub fn add_group(&mut self, group: usize, log: &str) {
        let mut test = None;
        for line in log.lines() {
            if self.limited {
                break;
            }
            let line = line.trim();
            if let Some(name) = line
                .strip_prefix("---- ")
                .and_then(|s| s.strip_suffix(" stdout ----"))
            {
                test = Some(if identifier(name) { name } else { "test" });
                continue;
            }
            if line == "successes:" || line == "failures:" || line.starts_with("test result:") {
                test = None;
            }
            let Some(name) = test else { continue };
            let Some(fields) = measurements(line) else {
                continue;
            };
            let row = format!("g{group}/{name} {fields}");
            if self.used + row.len() + 2 > LIMIT {
                self.limited = true;
                break;
            }
            self.used += row.len() + 2;
            self.rows.push(row);
        }
    }

    pub fn body(&self) -> String {
        let mut text = self.rows.join(", ");
        if self.limited {
            text.push_str(" [摘要达到上限，其余输出已保存在本机]");
        }
        text
    }

    pub fn suffix(&self) -> String {
        let text = self.body();
        if text.is_empty() {
            return String::new();
        }
        if text.len() <= INLINE {
            return format!(" metrics=[{text}]");
        }
        format!(
            " metrics_detail={} rows={} LOCALDETAIL1待分段回传",
            optimize::hash(text.as_bytes()),
            self.rows.len()
        )
    }
}

/// Tie the persisted export to the digest in the host's original receipt.
pub fn from_report(report: &Value, notice: &str) -> Option<String> {
    let data: Capture = serde_json::from_value(report.get("metrics")?.clone()).ok()?;
    if data.is_empty() || !notice.ends_with(&data.suffix()) {
        return None;
    }
    Some(data.body())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn structured_and_scalar_output_only() {
        let mut data = Capture::default();
        data.add_group(3, r#"
test example ... ok
value=11
successes:
---- suite::example stdout ----
MEASURE {"row":23,"binding":"native_snapshot_same_point","physical":{"terminals":9,"residual_pu":1.4050377001896663e-13},"private_note":"hello","location":"C:\\users\\alex"}
CASE rows=8 first=Some(0) end=Some(200000) verified=true source=C:\work\x
note id=33 cookie=discard
LOCALRESULT1 T1 abc RESULT OK value=3
【指令】 PUSHED: 1234567 num=3
key=111 pin=3322 auth=789 password=123
{"user":{"id":1234},"precise":0.00340000,"account":{"mode":"hidden"}}
url=https://example.test/path?value=10
free prose only
successes:
    example
test result: ok. 1 passed; 0 failed; 0 ignored;
"#);
        let b = data.body();
        for want in [
            "g3/suite::example",
            "physical.residual_pu=1.4050377001896663e-13",
            "row=23",
            "precise=0.00340000",
            "physical.terminals=9",
            "binding=native_snapshot_same_point",
            "rows=8 first=0 end=200000 verified=true",
        ] {
            assert!(b.contains(want), "{b} expected {want}");
        }
        for hide in [
            "value=",
            "private",
            "hello",
            "alex",
            "C:",
            "pin=",
            "cookie",
            "LOCALRESULT1",
            "PUSHED",
            "password",
            "user.id",
            "hidden",
            "https",
            "free prose",
        ] {
            assert!(!b.contains(hide), "{b}");
        }
        let report = json!({"metrics":data});
        assert_eq!(from_report(&report, &data.suffix()).unwrap(), b);
        assert!(from_report(&report, "different").is_none());
    }
    #[test]
    fn large_review_keeps_scalars_without_relaying_payloads() {
        let id = "82".repeat(32);
        let payload = json!({
            "pages": ["unsafe text C:\\local".repeat(25_000)],
            "required":true, "binding":id, "point_source":"current_worker",
            "point_sha256":id, "loadflow_solves_in_process":1,
            "snapshot_acceptance":format!("{id}:{id}"), "raw":{"records":100},
        });
        let expected = format!("binding={id} loadflow_solves_in_process=1 point_sha256={id} point_source=current_worker required=true");
        let log = format!("Error: failed preflight {payload}");
        let ok = format!("MEASURE {payload}");
        assert_eq!(measurements(&ok).unwrap(), expected);
        assert_eq!(diagnostics::expanded(&log, ""), expected);
        let group = diagnostics::group(1, "check", 101, &log);
        assert_eq!(group["context"], expected);
        assert_eq!(group["first_error_msg"], "Error: failed preflight");
        assert!(review_fields(&format!("Error: private_key {payload}")).is_none());
        assert!(review_fields(&format!("Error: {payload} tail")).is_none());
    }
    #[test]
    fn only_known_output_hashes_can_leave_evidence() {
        let hash = "fb".repeat(32);
        let data = measurements(&format!(
            "CHECK point_sha256={hash} arbitrary={hash} user.point_sha256={hash} result_sha256=untrusted"
        ));
        assert_eq!(data.unwrap(), format!("CHECK point_sha256={hash}"));
    }
    #[test]
    fn noisy_test_has_bounded_transmission() {
        let mut data = Capture::default();
        data.add_group(
            1,
            &format!("---- test stdout ----\n{}", "value=2.154\n".repeat(1500)),
        );
        assert!(data.limited && data.body().len() < 12_150);
        assert!(data.suffix().contains("metrics_detail="));
        let mut report = json!({"metrics":data});
        report["metrics"]["rows"][0] = json!("new content");
        assert!(from_report(&report, &data.suffix()).is_none());
    }
}
