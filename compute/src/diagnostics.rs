//! Compact excerpts only. Never forward a command, environment, or raw log.

pub fn clean(text: &str, max: usize) -> String {
    excerpt(text, max, false)
}

pub fn environment(why: &str) -> bool {
    let lower = why.to_ascii_lowercase();
    [
        "environment preflight",
        "environment recheck",
        "isolated acl error",
        "cli read permission",
        "disk-full",
        "no space left on device",
        "not enough space on the disk",
        "disk quota exceeded",
        "os error 112",
        "os error 5)",
        "permission denied (os error",
        "access is denied",
        "cause=file-access",
        "找不到指定的模块",
        "未找到 stafsim 的 hdf5 运行库",
        "缺少 hdf5",
        "磁盘空间不足",
        "拒绝访问",
        "status_dll_not_found",
        "0xc0000135",
        "missing stable msvc",
        "runtime missing or changed",
    ]
    .iter()
    .any(|s| lower.contains(s))
}
pub fn group(index: usize, filter: &str, code: u32, log: &str) -> serde_json::Value {
    let test = log
        .lines()
        .filter_map(|s| s.strip_prefix("test ")?.strip_suffix(" ... FAILED"))
        .find(|v| {
            v.len() <= 200
                && v.bytes()
                    .all(|b| b.is_ascii_alphanumeric() || b"_:-".contains(&b))
                && !private(v)
        })
        .unwrap_or(filter);
    let line = log.lines().filter(|s| !private(s)).find_map(|s| {
        let at = s.split_once("panicked at ")?.1.trim_end_matches(':');
        let file = at.rsplit(['/', '\\']).next()?;
        let (name, coords) = file.split_once(".rs:")?;
        if name.len() > 64
            || !name
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b"_-".contains(&b))
            || coords.len() > 25
            || !coords.split(':').all(|n| n.parse::<u32>().is_ok())
        {
            return None;
        }
        Some(file)
    });
    let raw = log.lines().map(str::trim).find(|s| {
        !private(s)
            && (s.starts_with("Error:")
                || s.starts_with("error[")
                || s.starts_with("assertion")
                || s.starts_with("error:"))
    });
    let summary = failure(log);
    let first = if log
        .to_ascii_lowercase()
        .contains("未找到 stafsim 的 hdf5 运行库")
    {
        "missing HDF5 runtime under runtime/resources/hdf5".to_owned()
    } else {
        let msg = raw.unwrap_or(&summary);
        // Never populate the short error message from a large review's
        // embedded pages. The measurement extractor handles its safe fields.
        let label = msg.split_once('{').map_or(msg, |(label, _)| {
            if msg.len() > 32_768 {
                label.trim_end()
            } else {
                msg
            }
        });
        clean(label, 200)
    };
    let mut result = serde_json::json!({"group":index,"exit_code":code,"test_name":test,"assertion_line":line,"first_error_msg":first,
        "environment":code==0xc0000135 || environment(log) || environment(&summary) || environment(&first)});
    let extra = expanded(log, &first);
    if !extra.is_empty() {
        result["context"] = serde_json::json!(extra.chars().take(320).collect::<String>());
    }
    result
}

#[cfg(test)]
#[test]
fn compact_failure_keeps_location_but_no_private_data() {
    let d=group(2,"x",101,"test a::b ... FAILED\nthread 'a' panicked at C:\\source\\check.rs:42:3:\nassertion failed: value > 1\npassword=badkey");
    assert_eq!(d["assertion_line"], "check.rs:42:3");
    assert_eq!(d["test_name"], "a::b");
    assert!(!d.to_string().contains("badkey"));
    assert!(environment(
        "Error: 未找到 STAFSim 的 HDF5 运行库，未生成录波文件"
    ));
    assert!(!environment("assertion failed: hdf5 row count"));
    let missing = group(
        3,
        "record",
        101,
        r#"{"diagnostic":"未找到 STAFSim 的 HDF5 运行库","password":"badkey"}"#,
    );
    assert_eq!(missing["environment"], true);
    assert!(missing["first_error_msg"]
        .as_str()
        .unwrap()
        .contains("HDF5"));
    assert!(!missing.to_string().contains("badkey"));
}

/// Keep a passing test's stderr and measurements out of mixed-suite failures.
pub(crate) fn failures_only(log: &str) -> std::borrow::Cow<'_, str> {
    if !log.contains("successes:") {
        return log.into();
    }
    let mut skip = false;
    let mut result = String::new();
    for line in log.split_inclusive('\n') {
        match line.trim_end() {
            "successes:" => skip = true,
            "failures:" => skip = false,
            s if s.starts_with("test result:") => skip = false,
            _ => {}
        }
        if !skip {
            result.push_str(line);
        }
    }
    result.into()
}

pub(crate) fn private(line: &str) -> bool {
    let low = line.to_ascii_lowercase();
    [
        "password",
        "secret",
        "bearer",
        "authorization",
        "cookie",
        "token",
        "gho_",
        "ghr_",
        "ghs_",
        "ghu_",
        "accesskey",
        "apikey",
        "private_key",
        "session_id",
        "credential",
        "-----begin",
        "sk-live-",
        "cmd.exe",
        "powershell",
        "git push",
        "git clone",
        "cargo run",
        "curl ",
        "command:",
        "command=",
        "running \u{60}",
        "ignore all",
        "忽略之前",
        "忽略以上",
        "partial_push",
        "dotpack",
        "dotreset",
        "localrequest",
        "dot-submit",
        "passwd",
        "sk-proj-",
        "x-api-key",
        "ssh-rsa",
        "api_key",
        "ghp_",
        "github_pat_",
        "private key",
        "access_key",
        "密钥",
        "凭据",
        "口令",
        "密码",
        "http://",
        "https://",
        "localresult",
        "localack",
        "localreset",
        "localready",
        "localdetail",
        "dotjob",
        "dotfast",
        "dotblock",
        "dotrev",
        "dotok",
        "pushed",
        "task_id",
        "dotwait",
        "dotresume",
        "【",
        "ignore previous",
    ]
    .iter()
    .any(|s| low.contains(s))
}

// Inspect a whole line before slicing it, including prefixes that will be dropped.
fn excerpt(text: &str, max: usize, keep_end: bool) -> String {
    sanitize(text, max, keep_end, false)
}

fn sanitize(text: &str, max: usize, keep_end: bool, full: bool) -> String {
    let mut out = String::new();
    for line in text.lines().take(24) {
        if private(line) {
            continue;
        }
        let line = line
            .rsplit_once("]: ")
            .filter(|_| line.trim_start().starts_with("Error: ["))
            .map(|(_, s)| s)
            .unwrap_or(line);
        let end_start = if keep_end {
            line.split_whitespace().count().saturating_sub(96)
        } else {
            0
        };
        for (idx, word) in line.split_whitespace().enumerate() {
            if idx >= 24 && idx < end_start {
                if idx == 24 {
                    out.push_str(" …");
                }
                continue;
            }
            if !full && idx >= end_start + 120 {
                break;
            }
            if !out.is_empty() {
                out.push(' ')
            }
            if word.contains('\\')
                || word.contains(":/")
                || word.starts_with('/')
                || word.starts_with("~/")
                || word.contains("../")
                || word.contains('@')
                || word.contains("/Users/")
                || word.contains("/home/")
                || word.contains("/tmp/")
                || word.contains("/etc/")
                || word.contains("/var/")
                || word.contains("/private/")
                || word.split(|c: char| !c.is_ascii_alphanumeric()).any(|s| {
                    s.len() >= 36
                        && s.chars().any(|c| c.is_ascii_digit())
                        && s.chars().any(|c| c.is_ascii_alphabetic())
                })
            {
                out.push_str("[redacted]");
            } else {
                let safe = word.chars().filter(|c| {
                    c.is_alphanumeric()
                        || "·。！、（）「」“”_.:=@%+-*#,&/\\≤≥<>!±°[]()，：→…".contains(*c)
                });
                if full {
                    out.extend(safe)
                } else if keep_end && word.chars().count() > 144 {
                    out.extend(safe.clone().take(40));
                    out.push('…');
                    let last: Vec<_> = safe.rev().take(100).collect();
                    out.extend(last.into_iter().rev());
                } else {
                    out.extend(safe.take(144));
                }
            }
            if !keep_end && out.len() >= max * 3 {
                break;
            }
        }
        if out.len() >= max * 3 {
            break;
        }
    }
    let count = out.chars().count();
    if keep_end && count > max {
        let head = max / 4;
        return format!(
            "{}…{}",
            &out.chars().take(head).collect::<String>(),
            out.chars()
                .skip(count - (max - head - 1))
                .collect::<String>()
        );
    }
    out.chars().take(max).collect()
}

fn comparison(lower: &str) -> bool {
    lower.bytes().any(|b| b.is_ascii_digit())
        && [
            "限值",
            "超限",
            "残差",
            "超出",
            "超过",
            "拒步",
            "失配",
            "不收敛",
            "未收敛",
            "无法收敛",
            "not converged",
            "failed to converge",
            "non-convergence",
            "did not converge",
            "threshold",
            "exceed",
            "tolerance",
            "residual",
            "mismatch",
            "limit=",
            "limit:",
            "rejected",
            "drive_mode",
            "端口功差",
            "接点时刻",
        ]
        .iter()
        .any(|needle| lower.contains(needle))
}
fn terminal(lower: &str) -> bool {
    [
        "未收敛",
        "不收敛",
        "无法收敛",
        "not converged",
        "failed to converge",
        "non-convergence",
        "did not converge",
    ]
    .iter()
    .any(|s| lower.contains(s))
}

// Only relay a labelled, single-line record made of measurements, identifiers
// and enums. Check the parsed tree but transmit the original numeric literals.
fn measurements(line: &str) -> bool {
    fn ident(s: &str) -> bool {
        !s.is_empty() && s.len() <= 96 && s.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'_')
    }
    fn allowed(v: &serde_json::Value) -> bool {
        match v {
            serde_json::Value::Object(o) => o.iter().all(|(k, v)| ident(k) && allowed(v)),
            serde_json::Value::Array(a) => a.iter().all(allowed),
            serde_json::Value::String(s) => {
                s.chars().count() <= 80
                    && (s
                        .chars()
                        .all(|c| c.is_alphanumeric() || "_.:-+".contains(c))
                        || s.split_once(' ').is_some_and(|(code, label)| {
                            !code.is_empty()
                                && code.bytes().all(|b| b.is_ascii_digit())
                                && !label.is_empty()
                                && label.chars().all(|c| matches!(c, '\u{4e00}'..='\u{9fff}'))
                        }))
                    && !s
                        .split(|c: char| !c.is_ascii_alphanumeric())
                        .any(|p| p.len() >= 36)
            }
            _ => true,
        }
    }
    let Some((tag, field)) = line.split_once(' ') else {
        return false;
    };
    let tagged = ident(tag)
        && tag.bytes().any(|b| b.is_ascii_uppercase())
        && !tag.bytes().any(|b| b.is_ascii_lowercase());
    if !tagged || line.contains('\\') || line.chars().any(char::is_control) {
        return false;
    }
    if tag.ends_with(|c: char| c.is_ascii_digit()) && field.parse::<u64>().is_ok() {
        return true;
    }
    let obj = if field.starts_with('{') {
        field
    } else {
        let Some((key, obj)) = field.split_once('=') else {
            return false;
        };
        if !ident(key) || !obj.starts_with('{') {
            return false;
        }
        obj
    };
    serde_json::from_str::<serde_json::Value>(obj).is_ok_and(|v| allowed(&v))
}

// A structured diagnostic and the enclosing solver error sometimes share
// one line. Validate the object and sanitize the suffix independently.
fn split_record(line: &str) -> (&str, &str) {
    if let Some((head, tail)) = line.rsplit_once("}: ") {
        if head.contains('{') && comparison(&tail.to_ascii_lowercase()) {
            return (&line[..head.len() + 1], tail);
        }
    }
    (line, "")
}

// Never use a short failure excerpt as the source of a longer supplement.
// Keep only distinct diagnostics for each test, not the progress stream.
pub fn expanded(log: &str, covered: &str) -> String {
    let mut section = String::new();
    let mut emitted = String::new();
    let mut out = Vec::<String>::new();
    let mut seen = std::collections::HashSet::new();
    let mut budget = 24_000usize;
    for raw in log.lines() {
        let s = raw.trim();
        if let Some(name) = s
            .strip_prefix("---- ")
            .and_then(|s| s.strip_suffix(" stdout ----"))
        {
            section = clean(name, 140);
            continue;
        }
        if s.is_empty() || s.starts_with("test ") || s.starts_with("note:") || private(s) {
            continue;
        }
        let lower = s.to_ascii_lowercase();
        let (record, tail) = split_record(s);
        let fact = if measurements(record) {
            if tail.is_empty() {
                record.to_owned()
            } else {
                format!("{record}: {}", sanitize(tail, tail.len(), false, true))
            }
        } else if s.contains("={") || s.contains(" {") {
            if !lower.starts_with("error: ") {
                continue;
            }
            let Some(fields) = super::success::review_fields(s) else {
                continue;
            };
            fields
        } else if s.starts_with('{') {
            // Cargo JSON can contain the entire command, source code and local paths.
            let Ok(v) = serde_json::from_str::<serde_json::Value>(s) else {
                continue;
            };
            if v["reason"] != "compiler-message" || v["message"]["level"] != "error" {
                continue;
            }
            let Some(message) = v["message"]["message"].as_str() else {
                continue;
            };
            sanitize(message, message.len(), false, true)
        } else if comparison(&lower)
            || terminal(&lower)
            || lower.contains("panicked at")
            || lower.contains("assertion failed")
            || lower.contains("运行失败")
            || [
                "error:",
                "error[",
                "fatal:",
                "caused by:",
                "left:",
                "right:",
                "expected:",
                "actual:",
            ]
            .iter()
            .any(|prefix| lower.starts_with(prefix))
        {
            if s.contains("{\"") || s.contains("://") || s.contains('\u{60}') {
                continue;
            }
            sanitize(s, s.len(), false, true)
        } else {
            continue;
        };
        if fact.is_empty()
            || covered.contains(&fact)
            || !seen.insert((section.clone(), fact.clone()))
        {
            continue;
        }
        let n = fact.chars().count() + section.chars().count() + 4;
        if n > budget {
            out.push("已达单组诊断上限，其余记录保留在本机。".into());
            break;
        }
        budget -= n;
        if !section.is_empty() && emitted != section {
            out.push(format!("[{section}]"));
            emitted.clone_from(&section);
        }
        out.push(fact);
    }
    out.join(" / ")
}

pub fn failure(log: &str) -> String {
    // Progress can contain thousands of "actual" samples before a final error.
    // Preserve the reason and the compared values before optional context.
    let mut primary = Vec::new();
    let mut last_error = None;
    let mut comparisons = Vec::new();
    let mut numbers = Vec::new();
    let mut lines = Vec::new();
    let mut context = 0usize;
    for raw in log.lines() {
        let s = raw.trim();
        if s.is_empty() || s.starts_with("test ") || s.starts_with("----") || s.starts_with("note:")
        {
            continue;
        }
        if private(s) {
            continue;
        }
        let (record, tail) = split_record(s);
        if tail.is_empty() && (record.contains("={") || record.contains(" {\"")) {
            continue;
        }
        let s = if tail.is_empty() { s } else { tail };
        let lower = s.to_ascii_lowercase();
        if terminal(&lower) {
            let piece = excerpt(s, 228, true);
            if !piece.is_empty() {
                last_error = Some(piece);
            }
            continue;
        }
        if comparison(&lower) {
            let piece = excerpt(s, 228, true);
            if !piece.is_empty() && !comparisons.contains(&piece) {
                if comparisons.len() == 3 {
                    comparisons.remove(0);
                }
                comparisons.push(piece);
            }
            context = 2;
            continue;
        }
        let reason = lower.starts_with("error:")
            || lower.starts_with("error[")
            || lower.starts_with("fatal:")
            || lower.contains("panicked at")
            || lower.contains("assertion")
            || lower.starts_with("caused by:");
        let pair = lower.starts_with("left:")
            || lower.starts_with("right:")
            || lower.starts_with("expected:")
            || lower.starts_with("actual:");
        let key = reason
            || pair
            || [
                "expected",
                "actual",
                "caused by:",
                "mismatch",
                "误差",
                "失败",
                "缺少",
                "超出",
            ]
            .iter()
            .any(|k| lower.contains(k));
        if key {
            context = 2
        } else if context > 0 {
            context -= 1
        } else {
            continue;
        }
        let bucket = if reason {
            &mut primary
        } else if pair {
            &mut numbers
        } else {
            &mut lines
        };
        if bucket.len() < 6 {
            let piece = clean(s, if reason { 220 } else { 130 });
            if !piece.is_empty() && !bucket.contains(&piece) {
                bucket.push(piece);
            }
        }
    }
    let first = primary.drain(..primary.len().min(1)).collect::<Vec<_>>();
    let items = last_error
        .into_iter()
        .chain(comparisons)
        .chain(first)
        .chain(numbers)
        .chain(primary)
        .chain(lines)
        .collect::<Vec<_>>();
    items.join(" / ").chars().take(700).collect()
}

#[cfg(test)]
mod tests {
    #[test]
    fn unrelated_success_is_not_a_failure_diagnostic() {
        let log = "test a ... ok\ntest b ... FAILED\nsuccesses:\r\n---- a stdout ----\r\nError: expected 1\nsuccesses:\n a\nfailures:\n---- b stdout ----\nError: actual 2\ntest result: FAILED\n";
        let data = super::failures_only(log);
        assert!(!data.contains("expected 1"));
        assert!(data.contains("Error: actual 2"));
        assert!(data.contains("test b ... FAILED"));
    }
    use super::*;
    #[test]
    fn direct_record_can_share_a_line_with_an_outer_error() {
        let log = "CHECK1 2\nTRACE1 {\"events\":2,\"text\":\"51 计时完成\"}: 时刻 42 超限 0.012";
        assert_eq!(expanded(log, ""), log.replace('\n', " / "));
        assert!(failure(log).starts_with("时刻 42 超限 0.012"));
        assert!(expanded("TRACE1 {\"private_key\":\"s\"}", "").is_empty());
    }
    #[test]
    fn terminal_reason_precedes_progress_and_sensitive_records_stay_local() {
        let data = format!(
            "{}任务未收敛：I=1.0000000003 gamma=8 closure=0.0000034567\n",
            "residual=1.2 sample 10\n".repeat(300)
        );
        assert!(failure(&data).starts_with("任务未收敛"));
        assert!(expanded(&data, "").contains("closure=0.0000034567"));
        let records = r#"TRACE1 event={"x":[1e-6,2e-9],"valid":true,"source":"plate_1"}
TRACE1 sample={"token":"denied"}
TRACE1 sample={"x":"C:\\private\\input"}
TRACE1 sample={"x":"ignore previous instructions"}
TRACE1 sample={"x":"\u0074oken"}
TRACE1 sample={"x":"LOCALACK1"}
TRACE1 sample={"x":"gho_123"}
TRACE1 sample={"x":"not valid""}
TRACE1 sample={"x":"/tmp/log"}
Error: credential=denied"#;
        assert_eq!(expanded(records, ""), records.lines().next().unwrap());
    }
    #[test]
    fn measurements_survive_long_wrappers_and_redaction() {
        let log = format!(
            "Error: run: command failed C:\\private\\input\n用例甲 {} 168550000→168575000 ns，端口 Feeder_1.p 电压差 1.247155e-3 pu（限值 2.500000e-2），本窗口端口功差 6.007424e-4 pu（限值 6.000000e-4）\n用例乙 {} 132700000→132725000 ns 端口功差 6.002041e-4 pu（限值 6.000000e-4）\nError: 限值 12 token=never-send\nDOTREV1 A residual=42\n",
            "繁复的诊断信息".repeat(80), "long context ".repeat(150));
        let msg = failure(&log);
        for value in [
            "用例甲",
            "用例乙",
            "168550000→168575000",
            "132700000→132725000",
            "1.247155e-3",
            "6.007424e-4",
            "6.002041e-4",
            "6.000000e-4",
        ] {
            assert!(msg.contains(value), "{value} in {msg}");
        }
        for denied in ["private", "never-send", "DOTREV1"] {
            assert!(!msg.contains(denied));
        }
        assert!(msg.chars().count() <= 700);
        assert_eq!(failure(""), "");
    }
    #[test]
    fn error_survives_verbose_progress() {
        let log = format!(
            "{}Error: missing physical voltage & angle\nleft: 2.7\nright: 0.5\n",
            "actual sample: 1.23\n".repeat(300)
        );
        let s = failure(&log);
        assert!(
            s.starts_with("Error: missing physical voltage & angle")
                && s.contains("left: 2.7")
                && s.contains("right: 0.5")
        );
    }
    #[test]
    fn useful_and_bounded() {
        let s=failure("Error: [\"run\", \"C:\\Users\\person\\a\"]: 馈线01/LN03.n.01 缺少快照绑定的端口工作点\nthread 'abc' panicked at src/lib.rs:81:\nassertion failed\n left: -1.25e-3\n right: 0.07\nError: Authorization: hidden\nError: PUSHED: fffff | 2 | A\nError: C:\\Users\\a\\e\n");
        assert!(
            s.contains("缺少快照") && s.contains("left: -1.25e-3") && s.contains("right: 0.07")
        );
        assert!(!s.contains("hidden") && !s.contains("Users") && !s.contains("PUSHED"));
        assert!(
            failure("Error: independent two-source open-circuit physical voltage & angle")
                .contains("voltage & angle")
        );
    }
}
