//! Successful libtest output stays in the evidence directory. Only bounded
//! measurements (never a whole stdout line) can leave it.
use super::*;
use serde_json::value::RawValue;
use std::collections::BTreeMap;

// Bound a complete, paginated export separately from the short primary receipt.
const LIMIT: usize = 48_000;
const INLINE: usize = 440;
const MAX_FIELDS: usize = 256;
const MAX_VECTOR: usize = 32;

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

fn allowed(name: &str) -> bool {
    identifier(name)
        && ![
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
        .any(|word| {
            name.split(['-', '_', '.', ':'])
                .any(|s| s.eq_ignore_ascii_case(word))
        })
}

fn number(s: &str) -> bool {
    s.len() <= 32 && s.parse::<f64>().is_ok_and(f64::is_finite)
}

#[derive(Default)]
struct Fields {
    values: Vec<String>,
    limited: bool,
}

fn field(name: &str, raw: &str, out: &mut Fields) {
    if !allowed(name) {
        return;
    }
    let path = name.to_ascii_lowercase();
    let key = path.rsplit('.').next().unwrap_or(&path);
    let value = raw
        .strip_prefix("Some(")
        .and_then(|s| s.strip_suffix(')'))
        .unwrap_or(raw);
    let value = value
        .strip_prefix('"')
        .and_then(|v| v.strip_suffix('"'))
        .unwrap_or(value);
    let category = matches!(
        key,
        "binding"
            | "coordinates"
            | "point_source"
            | "format"
            | "phase"
            | "stage"
            | "profile"
            | "scope"
            | "diagnostic"
            | "archive_integrity"
            | "station"
            | "metric"
            | "metric_name"
            | "target"
            | "backend"
            | "method"
            | "status"
            | "mode"
            | "unit"
            | "units"
            | "solver"
            | "kind"
            | "state"
    ) && allowed(value)
        && value.len() <= 56
        && !value.contains(':');
    let digest = matches!(
        key,
        "binding"
            | "point_sha256"
            | "archive_sha256"
            | "output_sha256"
            | "result_sha256"
            | "result_sha"
            | "kernel_sha"
            | "kernel_sha256"
            | "real_trajectory_sha"
            | "real_trajectory_sha256"
            | "trajectory_sha"
            | "trajectory_sha256"
            | "actual_accepted_trajectory_sha256"
    ) && value.len() == 64
        && value.bytes().all(|b| b.is_ascii_hexdigit());
    if number(value) || category || digest || matches!(value, "true" | "false") {
        if out.values.len() < MAX_FIELDS {
            out.values.push(format!("{name}={value}"));
        } else {
            out.limited = true;
        }
    }
}

// Vectors must consist entirely of finite numbers. For record arrays apply the
// same per-field policy recursively, preserving the index and every parent key.
fn array(raw: &str, name: &str, depth: usize, out: &mut Fields) {
    if !allowed(name) {
        return;
    }
    let Ok(items) = serde_json::from_str::<Vec<&RawValue>>(raw) else {
        return;
    };
    if items.is_empty() {
        return;
    }
    if items.len() > MAX_VECTOR || out.values.len() >= MAX_FIELDS {
        out.limited = true;
        return;
    }
    if items.iter().all(|item| number(item.get())) {
        let v = items.iter().map(|v| v.get()).collect::<Vec<_>>().join(",");
        out.values.push(format!("{name}=[{v}]"));
    } else if items.iter().all(|item| item.get().starts_with('{')) {
        for (i, item) in items.iter().enumerate() {
            flatten(item, &format!("{name}.{i}"), depth + 1, out);
        }
    }
}

// Retain the original spelling of residuals, including trailing digits and
// exponents. Converting JSON numbers to f64 and back can alter the last digit.
fn flatten(v: &RawValue, name: &str, depth: usize, out: &mut Fields) {
    if depth > 8 || out.values.len() >= MAX_FIELDS {
        out.limited = true;
        return;
    }
    let raw = v.get();
    match raw.as_bytes().first() {
        Some(b'{') => {
            let Ok(map) = serde_json::from_str::<BTreeMap<String, &RawValue>>(raw) else {
                return;
            };
            for (k, child) in map {
                if !allowed(&k) {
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
        Some(b'[') => array(raw, name, depth, out),
        None => {}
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
    let mut values = Fields::default();
    for (name, raw) in top {
        if raw.get().len() <= 96 && !raw.get().starts_with(['{', '[']) {
            flatten(raw, name, 1, &mut values);
        }
    }
    (!values.values.is_empty()).then(|| values.values.join(" "))
}

fn tag(s: &str) -> bool {
    allowed(s)
        && s.len() <= 48
        && s.bytes()
            .all(|b| b.is_ascii_uppercase() || b.is_ascii_digit() || b == b'_')
}

// An optional station/metric pair is a label, never a path. Restrict the
// station to a short equipment code and the suffix to a metric identifier.
fn label(s: &str) -> bool {
    let Some((station, metric)) = s.split_once('/') else {
        return false;
    };
    station.len() <= 12
        && tag(station)
        && station.bytes().any(|v| v.is_ascii_digit())
        && metric.len() <= 32
        && allowed(metric)
        && metric
            .bytes()
            .all(|v| v.is_ascii_alphanumeric() || v == b'_')
        && (metric == "metrics" || metric.ends_with("_metrics"))
}

fn pairs(mut rest: &str, out: &mut Fields) {
    while !rest.is_empty() {
        let (word, tail) = rest.split_once(char::is_whitespace).unwrap_or((rest, ""));
        let Some((name, raw)) = word.split_once('=') else {
            rest = tail.trim_start();
            continue;
        };
        let key = &rest[name.len() + 1..];
        if key.starts_with('[') {
            // Parse a whole vector, including spaces. Never interpret its
            // contents as independent measurements.
            let Some(end) = key.find(']') else { break };
            array(&key[..=end], name, 0, out);
            rest = key[end + 1..].trim_start_matches([',', ';', ' ', '\t']);
        } else {
            field(name, raw.trim_end_matches([',', ';']), out);
            rest = tail.trim_start();
        }
    }
}

fn parse(line: &str, direct: bool) -> Option<String> {
    let line = if direct {
        line.strip_prefix("test ")
            .and_then(|s| s.split_once(" ... "))
            .map_or(line, |(_, v)| v)
    } else {
        line
    };
    let mut words = line.split_ascii_whitespace();
    let first = words.next()?;
    let tagged = tag(first);
    // Uncaptured output from stdout/stderr is shared by all concurrently
    // running tests. Only accept structured instrumentation, never prose.
    if direct && !tagged && !line.starts_with('{') {
        return None;
    }
    if line.len() > 32_768 {
        return review_fields(line);
    }
    if diagnostics::private(line) || line.chars().any(char::is_control) {
        return None;
    }
    let mut values = Fields::default();
    let station = words.next().filter(|s| tagged && label(s));
    if let Some(start) = line.find('{') {
        let prefix = line[..start].trim_end().trim_end_matches('=');
        // Writers also emit TAG phase=X status=Y elapsed_ms=N {measurements}.
        // Parse each half under the same field policy. Never copy prefix text.
        if tagged
            && prefix
                .split_ascii_whitespace()
                .skip(1)
                .any(|word| word.starts_with("phase=") || word.starts_with("stage="))
        {
            let keys = prefix.split_ascii_whitespace().skip(1);
            if !keys.clone().all(|w| {
                w.split_once('=').is_some_and(|(k, v)| {
                    matches!(
                        k,
                        "phase" | "stage" | "status" | "elapsed_ms" | "elapsed_s" | "row" | "group"
                    ) && (number(v) || allowed(v))
                })
            }) {
                return None;
            }
            pairs(prefix, &mut values);
        } else if !prefix.is_empty()
            && !identifier(prefix)
            && !station.is_some_and(|s| prefix == format!("{first} {s}"))
        {
            return None;
        }
        let obj: &RawValue = serde_json::from_str(&line[start..]).ok()?;
        flatten(obj, "", 0, &mut values);
        if direct
            && !tagged
            && !values.values.iter().any(|v| {
                v.starts_with("stage=") || v.starts_with("phase=") || v.starts_with("diagnostic=")
            })
        {
            return None;
        }
    } else {
        if direct
            && !line[first.len()..]
                .trim_start()
                .split_ascii_whitespace()
                .nth(usize::from(station.is_some()))
                .is_some_and(|s| s.contains('='))
        {
            return None;
        }
        pairs(line, &mut values);
    }
    if values.limited {
        values.values.push("field_limit=true".into());
    }
    if values.values.is_empty() {
        return None;
    }
    if let Some(s) = station {
        values.values.insert(0, s.into());
    }
    if tagged {
        values.values.insert(0, first.to_owned());
    }
    Some(values.values.join(" "))
}

#[cfg(test)]
fn measurements(line: &str) -> Option<String> {
    parse(line, false)
}

/// Last explicit progress record from an interrupted test. This is evidence
/// about where it stopped, never a success or a completed measurement.
pub(crate) fn last_progress(data: &str) -> Option<String> {
    data.lines().rev().find_map(|line| {
        let row = parse(line.trim(), true)?;
        (row.len() <= 1400
            && row
                .split_ascii_whitespace()
                .any(|v| v.starts_with("stage=") || v.starts_with("phase=")))
        .then_some(row)
    })
}

/// Only instrumentation for a single failed test, before libtest starts
/// printing captured stdout. A successful phase never changes the verdict.
pub(crate) fn observed_before_failure(log: &str) -> Option<String> {
    if log.lines().find(|l| l.starts_with("running ")) != Some("running 1 test")
        || !log
            .lines()
            .any(|l| l.starts_with("test result: FAILED. 0 passed; 1 failed; 0 ignored;"))
        || log
            .lines()
            .filter(|l| l.starts_with("test result:"))
            .count()
            != 1
    {
        return None;
    }
    let mut data = String::new();
    let mut seen = std::collections::HashSet::new();
    for line in log
        .lines()
        .take_while(|l| !matches!(l.trim(), "successes:" | "failures:") && !l.starts_with("---- "))
    {
        let Some(row) = parse(line.trim(), true) else {
            continue;
        };
        let has = |key: &str| row.split_ascii_whitespace().any(|f| f.starts_with(key));
        if !(has("phase=") || has("stage="))
            || !has("status=")
            || !(has("status=observed")
                || has("status=ok")
                || has("status=failed")
                || has("status=error"))
            || !seen.insert(row.clone())
        {
            continue;
        }
        if data.len() + row.len() > 12000 {
            data.push_str(" [phase_limit=true]");
            break;
        }
        if !data.is_empty() {
            data.push_str(", ")
        }
        data.push_str(&row);
    }
    (!data.is_empty()).then_some(data)
}

impl Capture {
    pub fn is_empty(&self) -> bool {
        self.rows.is_empty() && !self.limited
    }

    // Caller verifies the group before capture. Never guess a test name for
    // direct writes, even when libtest happens to prefix one of its lines.
    pub fn add_group(&mut self, group: usize, log: &str) {
        let mut test = None;
        let mut live = true;
        let mut direct_rows = std::collections::HashSet::new();
        for line in log.lines() {
            if self.limited {
                break;
            }
            let line = line.trim();
            if let Some(name) = line.strip_prefix("---- ").and_then(|s| {
                s.strip_suffix(" stdout ----")
                    .or_else(|| s.strip_suffix(" stderr ----"))
            }) {
                live = false;
                test = Some(if identifier(name) { name } else { "test" });
                continue;
            }
            if line == "successes:" || line == "failures:" || line.starts_with("test result:") {
                live = false;
                test = None;
            }
            if !live && test.is_none() {
                continue;
            }
            let Some(fields) = parse(line, live) else {
                continue;
            };
            if live {
                direct_rows.insert(fields.clone());
            } else if direct_rows.remove(&fields) {
                continue;
            }
            let name = test.unwrap_or("direct");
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

    pub(crate) fn additional(mut self, report: &Value) -> Option<String> {
        // Never resend the untrusted contents of an older serialized report.
        // Diff against it using only rows reconstructed by the current parser.
        if let Some(old) = report["metrics"]["rows"].as_array() {
            let known = old
                .iter()
                .filter_map(Value::as_str)
                .collect::<std::collections::HashSet<_>>();
            self.rows.retain(|row| !known.contains(row.as_str()));
        }
        (!self.rows.is_empty()).then(|| self.body())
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
    fn direct_instrumentation_is_group_scoped_and_redacted() {
        let mut data = Capture::default();
        let log = r#"running 2 tests
test cold ... TRACE_PHASE row=25 phase=run status=begin elapsed_ms=0
TRACE_TRACE C:\Users\example\notes.jsonl
other text value=999
secret=331
TRACE_PHASE phase=bad command=hello
OBS {"stage":"advance","internal_ns":98,"status":"completed","data":{"traces":[{"clone_ns":51,"drop_ns":12},{"clone_ns":24,"drop_ns":8}],"amps":[1.0200,0,-2.1e-30],"tokenless":0},"elapsed_ns":104}
OBS {"stage":"advance","internal_ns":98,"status":"completed","data":{"traces":[{"clone_ns":51,"drop_ns":12},{"clone_ns":24,"drop_ns":8}],"amps":[1.0200,0,-2.1e-30]},"elapsed_ns":104}
{"stage":"steady","status":"completed","duration_ns":301}
test other ... ok
successes:
---- cold stdout ----
TRACE_PHASE row=25 phase=run status=begin elapsed_ms=0
---- other stderr ----
MEASURE residual=1.75e-018
successes:
test result: ok. 2 passed; 0 failed; 0 ignored;
"#;
        data.add_group(2, log);
        let text = data.body();
        for expected in [
            "g2/direct TRACE_PHASE row=25",
            "data.traces.0.clone_ns=51",
            "data.traces.1.drop_ns=8",
            "data.amps=[1.0200,0,-2.1e-30]",
            "stage=advance",
            "stage=steady",
            "g2/other MEASURE residual=1.75e-018",
        ] {
            assert!(text.contains(expected), "{expected} missing: {text}");
        }
        assert_eq!(text.matches("phase=run").count(), 1);
        for bad in [
            "secret",
            "tokenless",
            "999",
            "bad",
            "Users",
            "notes.jsonl",
            "command",
        ] {
            assert!(!text.contains(bad), "{text}")
        }
    }

    #[test]
    fn typed_endpoints_labels_and_receipt_digests() {
        let sha = "c4".repeat(32);
        let line = format!(
            r#"OBS M0/average_metrics endpoint_ac_v=[1.20, -2, 3.66e+01] endpoint_ac_i=[3.0,1,-4] kernel_sha="{sha}" result_sha="{sha}" real_trajectory_sha="{sha}" raw_sha="{sha}" private.kernel_sha={sha} tokenless_note=false"#
        );
        let line = line.split(" tokenless_note").next().unwrap();
        let row = measurements(line).unwrap();
        assert_eq!(row,format!("OBS M0/average_metrics endpoint_ac_v=[1.20,-2,3.66e+01] endpoint_ac_i=[3.0,1,-4] kernel_sha={sha} result_sha={sha} real_trajectory_sha={sha}"));
        assert_eq!(
            measurements("OBS M1/native_metrics v=[-1,0,1]").unwrap(),
            "OBS M1/native_metrics v=[-1,0,1]"
        );
        assert_eq!(measurements(r#"OBS {"samples":["C:\\me",1],"private":{"coords":[7,9]},"signal":[true,2],"v":[3,4]}"#).unwrap(),"OBS v=[3,4]");
        assert_eq!(
            measurements("OBS C:/tmp profile=C:/tmp secret_path=123"),
            None
        );
        assert_eq!(measurements("OBS field=[3,NaN] nonce=[2,3]"), None);
        assert_eq!(
            measurements("OBS row=9 account.id=[0,1] session.foo=2").unwrap(),
            "OBS row=9"
        );
    }

    #[test]
    fn progress_is_only_a_sanitized_stage() {
        let log="test one ... STAGE phase=run status=begin\nTRACE path=C:\\tmp\nLOCALACK1 xx stage=bad\nOBS phase=bad password=test\n";
        assert_eq!(
            last_progress(log).as_deref(),
            Some("STAGE phase=run status=begin")
        );
        assert_eq!(last_progress("plain phase=dont\nvalue=1"), None);
    }

    // Read-only operator regression. No raw logs or project paths are emitted.
    #[test]
    #[ignore = "set DOT_TEST_EVIDENCE to a verified local evidence directory"]
    fn replay_verified_groups() {
        let root = std::path::PathBuf::from(std::env::var_os("DOT_TEST_EVIDENCE").unwrap());
        let tests = optimize::read(&root.join("tests.json"));
        let mut data = Capture::default();
        for (i, g) in tests["groups"].as_array().unwrap().iter().enumerate() {
            let name = format!("test-{i}.log");
            let retry = root.join(format!("retry-{name}"));
            let log = fs::read_to_string(if retry.is_file() {
                retry
            } else {
                root.join(name)
            })
            .unwrap();
            let (passed, ignored) =
                build::counts(&log, g["exit"].as_u64().unwrap() as u32).unwrap();
            assert!(passed > 0 && g["passed"] == passed && g["ignored"] == ignored);
            data.add_group(i + 1, &log);
        }
        let body = data.body();
        assert!(!data.limited);
        assert_eq!(
            from_report(&json!({"metrics":data}), &data.suffix()).unwrap(),
            body
        );
        for item in std::env::var("DOT_TEST_FIELDS").unwrap().split('|') {
            assert!(body.contains(item), "missing expected measurement: {item}");
        }
        for s in [
            "C:\\",
            "AppData",
            "LOCALACK1",
            "DOTREV1",
            "authorization=",
            ".jsonl",
            "session_id",
            "field_limit=true",
        ] {
            assert!(!body.contains(s), "unexpected export field: {s}")
        }
        println!(
            "groups={} rows={} bytes={} fields checked",
            tests["groups"].as_array().unwrap().len(),
            data.rows.len(),
            body.len()
        );
    }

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
            &format!("---- test stdout ----\n{}", "value=2.154\n".repeat(5000)),
        );
        assert!(data.limited && data.body().len() < LIMIT + 150);
        assert!(data.suffix().contains("metrics_detail="));
        let mut report = json!({"metrics":data});
        report["metrics"]["rows"][0] = json!("new content");
        assert!(from_report(&report, &data.suffix()).is_none());
    }
}
