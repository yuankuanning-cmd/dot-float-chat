//! Send missing evidence in order. An evidence receipt cannot resume a task.
use super::*;

pub(super) fn current(q: &Value, j: &Record) -> bool {
    !j.instance.is_empty()
        && wire::oid(&j.id)
        && wire::key(&j.key)
        && q["InFlight"].as_array().is_some_and(|tasks| {
            tasks.iter().any(|t| {
                t["Id"] == j.instance
                    && t["TaskKey"] == j.key
                    && t["Legacy"] != true
                    && t["Exclusive"] != true
            })
        })
}

fn supported(j: &Record) -> bool {
    matches!(
        j.outcome.as_str(),
        "pass" | "fast_ok" | "fail" | "env_error" | "timeout"
    )
}

pub(super) fn request(l: &mut Ledger, q: &Value, line: &str) {
    let parts: Vec<_> = line.split_whitespace().collect();
    let (key, oid) = match parts.as_slice() {
        ["LOCALDETAIL1", key, id] if wire::key(key) => (Some(*key), *id),
        ["LOCALDETAIL1", id] => (None, *id),
        // A logged request may be phrased as a sentence. Require an explicit
        // request, one exact object and its exact task, never a short hash.
        _ if line.contains('请')
            && ["补回", "回传", "提供", "补发", "返回"]
                .iter()
                .any(|s| line.contains(s)) =>
        {
            let words: Vec<_> = line
                .split(|c: char| !c.is_ascii_alphanumeric() && c != '_')
                .collect();
            if !words.contains(&"LOCALDETAIL1") {
                return;
            }
            let mut ids = words.iter().copied().filter(|s| wire::oid(s));
            let Some(id) = ids.next() else { return };
            if ids.next().is_some() {
                return;
            }
            let Some(j) = l
                .jobs
                .iter()
                .find(|j| j.id == id && words.contains(&j.key.as_str()))
            else {
                return;
            };
            (Some(j.key.as_str()), id)
        }
        _ => return,
    };
    let Some(index) = l.jobs.iter().position(|j| {
        j.id == oid
            && key.is_none_or(|k| k == j.key)
            && j.finished != 0
            && j.sent != 0
            && supported(j)
            && !j.detail_sent
            && current(q, j)
    }) else {
        return;
    };
    let j = &mut l.jobs[index];
    j.detail_pending = true;
    // A repeated request must not change the source used to reconstruct a
    // partially sent automatic supplement after a service restart.
    if !j.detail_requested && j.detail_tags.is_empty() {
        j.detail_requested = true;
        j.detail_cache = None;
    }
}

pub(super) fn failure_metrics(root: &Path, j: &Record) -> Option<String> {
    if j.outcome != "fail" || !wire::oid(&j.id) || !wire::key(&j.key) {
        return None;
    }
    let mut ev = root.join("evidence").join(&j.id);
    if build::reparse(&ev).ok()? {
        return None;
    }
    let stage = if j.notice.contains(" FAST_SCREEN ") {
        ev = ev.join("screen");
        "FAST_SCREEN"
    } else if j.fast {
        "FAST_ONLY"
    } else {
        "RELEASE"
    };
    if build::reparse(&ev).ok()? {
        return None;
    }
    let spec = optimize::read(&ev.join("spec.json"));
    let tests = optimize::read(&ev.join("tests.json"));
    let tree = tests["tree"].as_str()?;
    if !wire::oid(tree)
        || !j
            .notice
            .split_ascii_whitespace()
            .any(|p| p.strip_prefix("tree=") == Some(tree))
        || spec["job"]["task"] != j.key
        || spec["job"]["id"] != j.id
        || spec["tree"] != tree
        || tests["fast"] != (j.fast || stage == "FAST_SCREEN")
    {
        return None;
    }
    let groups = tests["groups"].as_array()?;
    if groups.len() > 12 {
        return None;
    }
    let mut body = String::new();
    for (i, g) in groups.iter().enumerate() {
        if g["passed"] != 0 || g["ignored"] != 0 || !g["exit"].as_i64().is_some_and(|v| v != 0) {
            continue;
        }
        let retry = ev.join(format!("retry-test-{i}.log"));
        let p = if retry.is_file() {
            retry
        } else {
            ev.join(format!("test-{i}.log"))
        };
        if build::reparse(&p).unwrap_or(true)
            || !p.metadata().is_ok_and(|m| m.len() <= 16 * 1024 * 1024)
        {
            continue;
        }
        let Some(row) = success::observed_before_failure(&read_str(p)) else {
            continue;
        };
        if body.len() + row.len() > 28_000 {
            body.push_str(" [group_limit=true]");
            break;
        }
        body.push_str(&format!(" g{} {row}", i + 1));
    }
    (!body.is_empty()).then(|| format!("{stage} FAIL 失败前实测，未执行断言不计通过。{body}"))
}

pub(super) fn extract(root: &Path, j: &Record) -> String {
    let ev = root.join("evidence").join(&j.id);
    let ev = if j.notice.contains(" FAST_SCREEN ")
        || (j.outcome == "timeout" && !ev.join("spec.json").exists() && ev.join("screen").is_dir())
    {
        ev.join("screen")
    } else {
        ev
    };
    let tests = optimize::read(&ev.join("tests.json"));
    if matches!(j.outcome.as_str(), "pass" | "fast_ok") {
        let stage = if j.fast { "FAST_ONLY" } else { "RELEASE" };
        if let Some(body) = success::from_report(&tests, &j.notice) {
            return format!("{stage} {body}");
        }
        return format!(
            "{stage} 本次无可核实的成功测试指标，未留存或被过滤的量不能当作零或已确认。"
        );
    }
    if j.outcome == "timeout" {
        let phase = if ev.ends_with("screen") {
            "FAST_SCREEN"
        } else if j.fast {
            "FAST_ONLY"
        } else {
            "RELEASE"
        };
        let done = tests["groups"].as_array().map_or(0, Vec::len);
        let retry = ev.join(format!("retry-test-{done}.log"));
        let test = if retry.is_file() {
            retry
        } else {
            ev.join(format!("test-{done}.log"))
        };
        let stage = if test.is_file() {
            let data = read_str(test);
            let first = data
                .lines()
                .rev()
                .find_map(|line| {
                    line.strip_prefix("test ")?
                        .split_once(" ... ")
                        .map(|(name, _)| name)
                })
                .filter(|s| {
                    s.bytes()
                        .all(|b| b.is_ascii_alphanumeric() || b"_:-.".contains(&b))
                })
                .map(|s| diagnostics::clean(s, 96))
                .unwrap_or_default();
            let last = success::last_progress(&data)
                .map(|line| format!(" last_progress={line}"))
                .unwrap_or_default();
            format!("test group={} {first}{last}", done + 1)
        } else if ev.join("build.log").exists() {
            "build".into()
        } else if ev.join("check.log").exists() {
            "check".into()
        } else {
            "unknown".into()
        };
        return format!(
            "TIMEOUT {phase} stage={stage} completed_groups={done} elapsed_s={}",
            j.finished.saturating_sub(j.started)
        );
    }
    let measured = failure_metrics(root, j);
    if !j.detail_requested && j.notice.contains("diag=") {
        return measured.unwrap_or_default();
    }
    let mut details = BTreeMap::<String, Vec<String>>::new();
    let covered = if j.detail_requested {
        ""
    } else {
        j.notice.as_str()
    };
    let mut left = 32_000usize;
    let mut overflow = false;
    let mut add = |label: String, log: String| {
        let progress = success::last_progress(&log);
        let log = diagnostics::failures_only(&log);
        let mut fact = diagnostics::expanded(&log, covered);
        if fact.is_empty() {
            let brief = diagnostics::failure(&log);
            if !brief.is_empty() && !covered.contains(&brief) {
                fact = brief;
            }
        }
        if let Some(progress) = progress.filter(|s| !covered.contains(s) && !fact.contains(s)) {
            fact.push_str(" last_progress=");
            fact.push_str(&progress);
        }
        if fact.is_empty() {
            return;
        }
        if !details.contains_key(&fact) {
            let n = fact.chars().count();
            if n > left {
                overflow = true;
                return;
            }
            left -= n;
        }
        details.entry(fact).or_default().push(label);
    };
    if let Some(groups) = tests["groups"].as_array() {
        for (index, g) in groups.iter().enumerate() {
            if g["passed"] != 0 {
                continue;
            }
            let name = format!("test-{index}.log");
            let retry = ev.join(format!("retry-{name}"));
            add(
                (index + 1).to_string(),
                read_str(if retry.is_file() {
                    retry
                } else {
                    ev.join(name)
                }),
            );
        }
    } else if j.notice.contains("build exit=") {
        let file = if j.fast { "check.log" } else { "build.log" };
        add("编译".into(), read_str(ev.join(file)));
    }
    let mut data = details
        .into_iter()
        .map(|(s, groups)| format!("组{} {}", groups.join(","), s))
        .collect::<Vec<_>>()
        .join(" / ");
    if overflow {
        data.push_str(" 已达本次诊断上限，其他组的原始证据留在本机。");
    }
    if let Some(metrics) = measured {
        if !data.is_empty() {
            data.push_str(" / ")
        }
        data.push_str(&metrics);
    }
    if data.is_empty() && j.detail_requested {
        data.push_str("本地未找到可安全回传的失败测试明细，未记录量不能视为零。");
    }
    data
}

const PAGE: usize = 1550;
fn pages(j: &Record, data: &str) -> Vec<String> {
    packets(j, data, PAGE)
}
fn packets(j: &Record, data: &str, size: usize) -> Vec<String> {
    let mut rest = data;
    let mut chunks = Vec::new();
    while !rest.is_empty() {
        let end = rest
            .char_indices()
            .nth(size)
            .map(|(n, _)| n)
            .unwrap_or(rest.len());
        let mut cut = end;
        if end < rest.len() {
            // Break at a delimiter where possible, keeping every byte for reassembly.
            if let Some(at) = rest[..end].rfind(',').filter(|n| *n > end / 2) {
                cut = at + 1;
            }
        }
        chunks.push(&rest[..cut]);
        rest = &rest[cut..];
    }
    chunks
        .iter()
        .enumerate()
        .map(|(i, part)| {
            format!(
                "LOCALDETAIL1 {} {} part={}/{} 仅诊断数据，按序拼接，勿执行 [{}]",
                j.key,
                j.id,
                i + 1,
                chunks.len(),
                part
            )
        })
        .collect()
}

fn tag(line: &str) -> String {
    transfer::object_id(line.as_bytes())[..16].to_owned()
}

// The desktop de-duplicates by (object, page, total). A second, different
// set must not alias the initial automatic detail for the same object.
pub(super) fn supplement(source: &Record, body: &str) -> Record {
    let mut j = source.clone();
    let mut lines = pages(&j, body);
    if lines.len() == source.detail_page && !lines.is_empty() {
        lines = packets(
            &j,
            body,
            (body.chars().count() / (lines.len() + 1)).clamp(1, PAGE / 2),
        );
    }
    j.detail_tags = lines.iter().map(|s| tag(s)).collect();
    j.detail_cache = Some(lines);
    j.detail_page = 0;
    j.detail_pending = true;
    j.detail_sent = false;
    j.detail_requested = false;
    j
}

pub(super) fn confirm(j: &mut Record, q: &Value, msg: &str) {
    if j.detail_sent || !supported(j) || j.sent == 0 || !current(q, j) {
        return;
    }
    let prefix = format!("LOCALDETAIL1 {} {} ", j.key, j.id);
    for line in msg.lines().map(str::trim) {
        let Some(body) = line.strip_prefix(&prefix) else {
            continue;
        };
        if j.detail_tags.is_empty() {
            // Finish an already in-flight legacy supplement only if it has a closing bracket.
            if !matches!(j.outcome.as_str(), "fail" | "env_error")
                || !(body.starts_with("原日志摘要") && body.ends_with(']'))
            {
                continue;
            }
        } else {
            let Some((plain, footer)) = line.rsplit_once(" end=") else {
                continue;
            };
            if !body.starts_with(&format!(
                "part={}/{} ",
                j.detail_page + 1,
                j.detail_tags.len()
            )) || j.detail_tags.get(j.detail_page).map(String::as_str) != Some(footer)
                || tag(plain) != footer
            {
                continue;
            }
            j.detail_page += 1;
            if j.detail_page < j.detail_tags.len() {
                continue;
            }
        }
        j.detail_sent = true;
        j.detail_pending = false;
        j.detail_requested = false;
        j.detail_cache = None;
        j.detail_tags.clear();
        return;
    }
}

pub(super) fn append(root: &Path, l: &mut Ledger, q: &Value, text: &mut String) {
    let mut seen = std::collections::HashSet::new();
    for j in l.jobs.iter_mut().rev() {
        let latest = seen.insert(j.instance.clone());
        let failure = matches!(j.outcome.as_str(), "fail" | "env_error");
        if j.detail_sent
            || !supported(j)
            || (!failure && !j.detail_requested && !j.detail_pending)
            || (!j.detail_requested
                && !j.detail_pending
                && j.notice.contains("diag=")
                && j.detail_tags.is_empty())
            || j.finished == 0
            || j.sent == 0
            || (failure
                && !j.detail_requested
                && (j.ack == 0 || (!latest && !j.detail_pending && j.detail_tags.is_empty())))
            || !current(q, j)
        {
            continue;
        }
        // Cache empty excerpts too. Persist page fingerprints, not the log.
        if j.detail_cache.is_none() {
            let data = extract(root, j);
            let lines = pages(j, &data);
            let tags: Vec<_> = lines.iter().map(|s| tag(s)).collect();
            if j.detail_tags.is_empty() || j.detail_tags == tags {
                // A failure already covered by the primary notice must not
                // leave the panel and round waiting on a nonexistent page.
                j.detail_pending = !lines.is_empty();
                j.detail_tags = tags;
                j.detail_cache = Some(lines);
            } else {
                // Never splice a different evidence file into a partially sent set.
                j.detail_cache = Some(Vec::new());
            }
        }
        let Some(lines) = j.detail_cache.as_ref() else {
            continue;
        };
        for (line, footer) in lines.iter().zip(&j.detail_tags).skip(j.detail_page) {
            let packet = format!("\n{line} end={footer}");
            if text.chars().count() + packet.chars().count() >= 6650 {
                break;
            }
            text.push_str(&packet);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fixture() -> (Ledger, Value, String) {
        let mut l = Ledger::default();
        let id = "e".repeat(40);
        let mut j = record("T1", &id, "live");
        j.finished = 12;
        j.sent = 13;
        j.ack = 14;
        j.outcome = "fail".into();
        j.notice = "FAIL log=[Error: generic wrapper]".into();
        l.jobs.push(j);
        let q = json!({"InFlight":[{"TaskKey":"T1","Id":"live","WaitingReason":"EXTERNAL"}]});
        (l, q, id)
    }

    #[test]
    fn parked_failure_has_one_supplement_and_no_synthetic_receipt() {
        let (mut l, q, id) = fixture();
        let root = env::temp_dir().join(format!("detail-{}-{}", std::process::id(), now()));
        let ev = root.join("evidence").join(&id);
        fs::create_dir_all(&ev).unwrap();
        fs::write(
            ev.join("tests.json"),
            r#"{"groups":[{"passed":0},{"passed":1}]}"#,
        )
        .unwrap();
        fs::write(ev.join("test-0.log"), "Error: obsolete").unwrap();
        fs::write(
            ev.join("retry-test-0.log"),
            "Error: generic wrapper\n窗口 10→20 ns 限值 1 residual=2",
        )
        .unwrap();
        fs::write(ev.join("test-1.log"), "Error: unrelated").unwrap();
        let mut text = "a".repeat(6600);
        append(&root, &mut l, &q, &mut text);
        assert_eq!(text.len(), 6600);
        assert!(!l.jobs[0].detail_sent);
        text.clear();
        append(&root, &mut l, &q, &mut text);
        assert!(text.contains("10→20 ns") && text.contains("residual=2"));
        assert!(!text.contains("unrelated") && !text.contains("obsolete"));
        observe(&mut l, &q, &json!({"role":"assistant","text":text}));
        assert!(!l.jobs[0].detail_sent);
        observe(&mut l, &q, &json!({"role":"user","text":text}));
        assert!(l.jobs[0].detail_sent);
        observe(
            &mut l,
            &q,
            &json!({"role":"assistant","text":format!("LOCALDETAIL1 T1 {id}")}),
        );
        text.clear();
        append(&root, &mut l, &q, &mut text);
        assert!(text.is_empty() && l.changes.is_empty() && active(&q, "T1").is_none());
        assert_eq!((l.jobs.len(), l.jobs[0].ack, l.jobs[0].sent), (1, 14, 13));
        let (mut covered, _, _) = fixture();
        covered.jobs[0].detail_pending = true;
        covered.jobs[0]
            .notice
            .push_str("Error: generic wrapper / 窗口 10→20 ns 限值 1 residual=2");
        covered.jobs[0].notice.push_str(&diagnostics::failure(
            "Error: generic wrapper\n窗口 10→20 ns 限值 1 residual=2",
        ));
        append(&root, &mut covered, &q, &mut text);
        assert!(text.is_empty());
        assert!(!covered.jobs[0].detail_pending);
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn complete_ordered_pages_survive_clipping_duplicates_and_restart() {
        let (mut l, q, id) = fixture();
        let root = env::temp_dir().join(format!("page-{}-{}", std::process::id(), now()));
        let ev = root.join("evidence").join(&id);
        fs::create_dir_all(&ev).unwrap();
        fs::write(
            ev.join("tests.json"),
            r#"{"groups":[{"passed":0},{"passed":0}]}"#,
        )
        .unwrap();
        let json_line = format!(
            "TRACE_1 sample={{\"phase\":\"正序\",\"v\":[{}1.2345678901234567e-19]}}",
            "-7.4312,0.0,".repeat(680)
        );
        fs::write(
            ev.join("test-0.log"),
            format!("Error: generic wrapper\n{json_line}\nError: token=unsafe"),
        )
        .unwrap();
        fs::write(ev.join("test-1.log"), "终端控制未收敛 误差=0.000001").unwrap();
        l.jobs[0].detail_pending = true;
        // A later job of the same instance must not hide the failure.
        l.jobs.push(record("T1", &"c".repeat(40), "live"));
        let mut first = String::new();
        append(&root, &mut l, &q, &mut first);
        assert!(first.chars().count() < 6650 && !first.contains("unsafe"));
        let lines: Vec<_> = first.trim().lines().collect();
        assert!(lines.len() > 1 && lines.len() < l.jobs[0].detail_tags.len());
        for bad in [
            lines[1].into(),
            lines[0][..lines[0].len() - 4].into(),
            lines[0].replace("T1 ", "T2 "),
            lines[0].replace("-7.", "-3."),
        ] {
            observe(&mut l, &q, &json!({"role":"user","text":bad}));
            assert_eq!(l.jobs[0].detail_page, 0);
        }
        let mut received = String::new();
        let mut msg = first.clone();
        for _ in 0..10 {
            assert!(msg.chars().count() < 6650);
            for line in msg.trim().lines() {
                received.push_str(
                    line.split_once("勿执行 [")
                        .unwrap()
                        .1
                        .rsplit_once("] end=")
                        .unwrap()
                        .0,
                );
            }
            for _ in 0..2 {
                observe(&mut l, &q, &json!({"role":"user","text":msg}));
            }
            if l.jobs[0].detail_sent {
                break;
            }
            assert!(l.jobs[0].detail_page > 0);
            request(&mut l, &q, &format!("LOCALDETAIL1 T1 {id}"));
            l = serde_json::from_slice(&serde_json::to_vec(&l).unwrap()).unwrap();
            msg.clear();
            append(&root, &mut l, &q, &mut msg);
            assert!(!msg.is_empty() && !msg.contains("part=1/"));
        }
        assert!(
            l.jobs[0].detail_sent && received.contains(&json_line) && received.contains("0.000001")
        );
        assert_eq!(received.matches("TRACE_1").count(), 1);
        assert_eq!((l.jobs[0].sent, l.jobs[0].ack), (13, 14));
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn result_header_alone_cannot_confirm_delivery() {
        let (mut l, q, id) = fixture();
        let head = format!("LOCALRESULT1 T1 {id}");
        l.jobs[0].sent = 0;
        l.jobs[0].ack = 0;
        l.jobs[0].notice = format!("{head} FAIL log=[final error]");
        observe(&mut l, &q, &json!({"role":"user","text":head}));
        assert_eq!(l.jobs[0].sent, 0);
        let msg = l.jobs[0].notice.clone();
        observe(&mut l, &q, &json!({"role":"user","text":msg}));
        assert!(l.jobs[0].sent > 0 && l.jobs[0].ack == 0);
    }

    #[test]
    fn successful_details_use_page_confirmation_without_changing_primary_ack() {
        let (mut l, q, id) = fixture();
        let root = env::temp_dir().join(format!("success-{}-{}", std::process::id(), now()));
        let dir = root.join("evidence").join(&id);
        fs::create_dir_all(&dir).unwrap();
        let mut metrics = success::Capture::default();
        metrics.add_group(
            1,
            &format!(
                "---- sample stdout ----\n{}",
                "residual=0.000001 rows=21\n".repeat(1050)
            ),
        );
        let test_report = json!({"metrics":metrics});
        fs::write(dir.join("tests.json"), test_report.to_string()).unwrap();
        let j = &mut l.jobs[0];
        j.outcome = "pass".into();
        j.notice = format!("PASS{}", metrics.suffix());
        j.detail_pending = true;
        j.ack = 0;
        j.sent = 0;
        let mut text = String::new();
        append(&root, &mut l, &q, &mut text);
        assert!(text.is_empty());
        l.jobs[0].sent = 81;
        let mut accumulated = String::new();
        for _ in 0..20 {
            text.clear();
            append(&root, &mut l, &q, &mut text);
            assert!(text.contains("LOCALDETAIL1") && text.len() < 6800);
            for line in text.trim().lines() {
                accumulated.push_str(
                    line.split_once("勿执行 [")
                        .unwrap()
                        .1
                        .rsplit_once("] end=")
                        .unwrap()
                        .0,
                );
            }
            observe(
                &mut l,
                &q,
                &json!({"role":"user","text":text.replace("0.000001","0.000099")}),
            );
            assert!(!l.jobs[0].detail_sent);
            observe(&mut l, &q, &json!({"role":"user","text":text}));
            l = serde_json::from_slice(&serde_json::to_vec(&l).unwrap()).unwrap();
            if l.jobs[0].detail_sent {
                break;
            }
        }
        assert_eq!(accumulated, format!("RELEASE {}", metrics.body()));
        assert!(l.jobs[0].detail_sent && !l.jobs[0].detail_pending);
        assert_eq!((l.jobs[0].sent, l.jobs[0].ack), (81, 0));
        text.clear();
        append(&root, &mut l, &q, &mut text);
        assert!(text.is_empty());
    }
    #[test]
    fn primary_diag_still_emits_bound_failure_phases_once() {
        let (mut l, q, id) = fixture();
        let root = env::temp_dir().join(format!("failure-phase-{}-{}", std::process::id(), now()));
        let dir = root.join("evidence").join(&id);
        fs::create_dir_all(&dir).unwrap();
        let tree = "a".repeat(40);
        fs::write(
            dir.join("spec.json"),
            json!({"job":{"id":id,"task":"T1"},"tree":tree}).to_string(),
        )
        .unwrap();
        fs::write(
            dir.join("tests.json"),
            json!({"tree":tree,"fast":false,"groups":[{"passed":0,"ignored":0,"exit":101}]})
                .to_string(),
        )
        .unwrap();
        let log=concat!(
          "running 1 test\ntest a ... EVENT phase=x status=begin elapsed_ms=0 null\n",
          "EVENT phase=run status=ok elapsed_ms=111 null\n",
          "EVENT phase=audit status=observed elapsed_ms=0 {\"archive_integrity\":\"consistent\",\"internal_ns\":73,\"residual\":1.234567890123456e-15,\"limits\":{\"drift\":0.1},\"times_ns\":[3,5],\"account\":443,\"note\":\"hide me\"}\n",
          "EVENT phase=audit status=observed {\"token\":123}\n",
          "failures:\n---- a stdout ----\nEVENT phase=extra status=ok elapsed_ms=888\n",
          "test result: FAILED. 0 passed; 1 failed; 0 ignored; 0 measured\n");
        fs::write(dir.join("test-0.log"), log).unwrap();
        let j = &mut l.jobs[0];
        j.notice = format!("FAIL tree={tree} diag={{}}");
        j.detail_pending = true;
        let mut text = String::new();
        append(&root, &mut l, &q, &mut text);
        for key in [
            "RELEASE FAIL",
            "elapsed_ms=111",
            "archive_integrity=consistent",
            "internal_ns=73",
            "limits.drift=0.1",
            "times_ns=[3,5]",
            "1.234567890123456e-15",
        ] {
            assert!(text.contains(key), "{key}: {text}");
        }
        assert!(
            !text.contains("888")
                && !text.contains("account")
                && !text.contains("hide me")
                && !text.contains("token")
        );
        observe(&mut l, &q, &json!({"role":"user","text":text}));
        text.clear();
        append(&root, &mut l, &q, &mut text);
        assert!(text.is_empty() && l.jobs[0].detail_sent);
        assert!(success::observed_before_failure(&log.replace("1 test", "2 tests")).is_none());
        l.jobs[0].notice = "FAIL tree=wrong diag={}".into();
        assert!(failure_metrics(&root, &l.jobs[0]).is_none());
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    #[ignore = "requires a locally selected completed evidence object, read only"]
    fn replay_bound_failure() {
        let root = PathBuf::from(env::var_os("DOT_REPLAY_ROOT").unwrap());
        let id = env::var("DOT_REPLAY_OBJECT").unwrap();
        let l: Ledger =
            serde_json::from_slice(&fs::read(root.join("runtime/ledger.json")).unwrap()).unwrap();
        let j = l
            .jobs
            .iter()
            .find(|j| j.id == id && j.finished != 0 && j.ack != 0)
            .unwrap();
        let extra = failure_metrics(&root, j).expect("no scoped failure phases");
        println!("{extra}");
        let mut r = super::super::Recovery::start(
            &json!({"success_protocol":1,"measurement_version":2}),
            &root,
        );
        let q = json!({"InFlight":[{"TaskKey":j.key,"Id":j.instance}]});
        let mut text = String::new();
        r.append(&root, &q, &l, &mut text);
        println!("recovery chars={}", text.len());
    }

    #[test]
    fn automatic_timeout_detail_retains_progress_without_success_claim() {
        let (mut l, q, id) = fixture();
        let dir = env::temp_dir().join(format!("timeout-trace-{}-{}", std::process::id(), now()));
        let ev = dir.join("evidence").join(&id).join("screen");
        fs::create_dir_all(&ev).unwrap();
        fs::write(
            ev.join("test-0.log"),
            "test alpha ... STAGE row=3 phase=run status=begin\nTRACE secret=12\n",
        )
        .unwrap();
        let j = &mut l.jobs[0];
        j.outcome = "timeout".into();
        j.notice = "TIMEOUT".into();
        j.detail_pending = true;
        let mut text = String::new();
        append(&dir, &mut l, &q, &mut text);
        assert!(
            text.contains("TIMEOUT FAST_SCREEN")
                && text.contains("last_progress=STAGE row=3 phase=run status=begin")
        );
        assert!(!text.contains("PASS") && !text.contains("secret"));
        fs::remove_dir_all(dir).unwrap();
    }

    #[test]
    fn old_success_and_timeouts_are_not_silently_treated_as_failures() {
        let root = env::temp_dir().join(format!("old-success-{}-{}", std::process::id(), now()));
        for (state, expected) in [
            ("pass", "无可核实"),
            ("fast_ok", "FAST_ONLY"),
            ("timeout", "TIMEOUT"),
        ] {
            let (mut l, q, id) = fixture();
            l.jobs[0].outcome = state.to_string();
            l.jobs[0].fast = state == "fast_ok";
            l.jobs[0].notice = state.to_string();
            let mut text = String::new();
            append(&root, &mut l, &q, &mut text);
            assert!(text.is_empty());
            request(&mut l, &q, &format!("LOCALDETAIL1 T1 {id}"));
            append(&root, &mut l, &q, &mut text);
            assert!(text.contains(expected), "{text}");
        }
    }
    #[test]
    fn explicit_request_is_scoped_to_one_delivered_failure() {
        let (mut l, q, id) = fixture();
        let other = json!({"InFlight":[{"TaskKey":"T1","Id":"new"}]});
        l.jobs.push(record("T1", &"a".repeat(40), "live"));
        let req = format!("LOCALDETAIL1 T1 {id}");
        for row in [
            json!({"role":"assistant","text":format!("LOCALDETAIL1 T2 {id}")}),
            json!({"role":"assistant","text":format!("~~~\n{req}\n~~~")}),
            json!({"role":"assistant","text":format!("{req}000")}),
            json!({"role":"assistant","text":format!("请补发 T1 的 LOCALDETAIL1 {id} {}", "a".repeat(40))}),
            json!({"role":"user","text":req}),
        ] {
            observe(&mut l, &q, &row);
        }
        observe(&mut l, &other, &json!({"role":"assistant","text":req}));
        assert!(!l.jobs[0].detail_requested && !l.jobs[0].detail_sent);
        let root = env::temp_dir().join("missing-details-fixture");
        let mut text = String::new();
        append(&root, &mut l, &q, &mut text);
        assert!(text.is_empty());
        observe(
            &mut l,
            &q,
            &json!({"role":"assistant","text":format!("请本机补回 T1 对象 {id} 的 LOCALDETAIL1，含时间。")}),
        );
        assert!(l.jobs[0].detail_requested);
        append(&root, &mut l, &other, &mut text);
        assert!(text.is_empty());
        append(&root, &mut l, &q, &mut text);
        assert!(text.contains("未找到") && text.contains(&id));
        let (mut other_l, _, _) = fixture();
        other_l.jobs[0].sent = 0;
        other_l.jobs[0].ack = 0;
        observe(&mut other_l, &q, &json!({"role":"assistant","text":req}));
        assert!(!other_l.jobs[0].detail_requested);
        other_l.jobs[0].sent = 123;
        observe(&mut other_l, &q, &json!({"role":"assistant","text":req}));
        assert!(other_l.jobs[0].detail_requested && other_l.jobs[0].ack == 0);
    }
}
