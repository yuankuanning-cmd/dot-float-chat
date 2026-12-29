//! Scheduling and diagnostic policy. These settings are local to the trusted workspace.
use super::*;
pub(super) fn fingerprint() -> String {
    optimize::hash(NOTE.as_bytes())[..12].into()
}
pub(super) fn rules() -> String {
    format!("LOCALRULES1 {} {NOTE}", fingerprint())
}
pub(super) fn needs_screen(j: &Record) -> bool {
    !j.adopt && !j.fast && j.revision.is_empty()
}
pub(super) fn order(line: &str) -> (&str, Option<u8>) {
    let s = line.trim().trim_matches('\u{60}');
    if let Some(a) = s.strip_suffix(" P0") {
        (a, Some(0))
    } else if let Some(a) = s.strip_suffix(" P1") {
        (a, Some(1))
    } else {
        (line, None)
    }
}
pub(super) fn priorities(root: &Path) -> Vec<String> {
    read_str(root.join("priority-tasks.txt"))
        .split_ascii_whitespace()
        .filter(|v| wire::key(v))
        .map(str::to_owned)
        .collect()
}
pub(super) fn priority(j: &Record, urgent: &[String], at: u64) -> u8 {
    if at.saturating_sub(j.queued_at) >= 1800 {
        0
    } else {
        j.priority
            .unwrap_or_else(|| u8::from(!urgent.contains(&j.key)))
    }
}
pub(super) fn timeout_seconds(root: &Path) -> u64 {
    read_str(root.join("job-timeout-seconds.txt"))
        .trim()
        .parse::<u64>()
        .ok()
        .filter(|s| (60..=24 * 3600).contains(s))
        .unwrap_or(7200)
}

// A diagnostic is a complete JSON object or is omitted; never truncate the JSON.
pub(super) fn compact(ev: &Path, failures: &Value, reason: &str, req: &Req) -> String {
    let report = optimize::read(&ev.join("tests.json"));
    let mut summary = String::new();
    if let Some(groups) = report["groups"].as_array() {
        let verdicts = groups
            .iter()
            .enumerate()
            .map(|(i, g)| {
                format!(
                    "{}={}",
                    i + 1,
                    if g["exit"] == 0 && g["passed"].as_u64().unwrap_or(0) > 0 {
                        "PASS"
                    } else if failures.as_array().is_some_and(|rows| rows
                        .iter()
                        .any(|r| r["group"] == i + 1 && r["environment"] == true))
                    {
                        "ENV_ERROR"
                    } else {
                        "FAIL"
                    }
                )
            })
            .collect::<Vec<_>>();
        summary = format!("groups={} ", verdicts.join(","));
    }
    if let Some(items) = failures.as_array().filter(|v| !v.is_empty()) {
        let mut alerts = 0;
        for item in items {
            let mut row = item.clone();
            if let Some(m) = row.as_object_mut() {
                m.remove("environment");
            }
            if summary.chars().count() + row.to_string().chars().count() > 1380 && alerts > 0 {
                break;
            }
            let display = row.to_string();
            summary.push_str(&format!("diag={display} "));
            alerts += 1;
        }
        if alerts < items.len() {
            summary.push_str(&format!("more={}", items.len() - alerts))
        }
        return summary.trim().into();
    }
    let code = reason
        .split_once("exit=")
        .and_then(|(_, s)| s.split_ascii_whitespace().next()?.parse::<u32>().ok());
    let first = diagnostics::clean(reason, 340);
    let message = if first.is_empty() {
        "diagnostic withheld"
    } else {
        &first
    };
    let line = reason
        .split_once('@')
        .and_then(|(_, s)| s.split_ascii_whitespace().next())
        .filter(|v| {
            v.contains(".rs#")
                && v.len() <= 85
                && v.bytes()
                    .all(|c| c.is_ascii_alphanumeric() || b"._-#".contains(&c))
        });
    let data = json!({"exit_code":code,"test_name":req.target,"assertion_line":line,"first_error_msg":message});
    format!("diag={data}")
}

pub(super) fn inspect(root: &Path, l: &mut Ledger, running: &Running) -> Result<()> {
    let done = l
        .jobs
        .iter()
        .filter(|j| j.finished != 0 && j.started != 0)
        .count();
    if done < l.inspected.saturating_add(10) {
        return Ok(());
    }
    let mut stale = vec![];
    for n in slots(root)? {
        if running.contains_key(&n)
            || l.jobs
                .iter()
                .any(|j| j.slot == n && j.finished == 0 && (j.adopt || j.outcome == "draining"))
        {
            continue;
        }
        let slot = root.join(format!("slot-{n}"));
        if build::reparse(&slot)? {
            continue;
        }
        if ["src", "index", "temp", "scratch"]
            .iter()
            .any(|sub| slot.join(sub).exists())
        {
            stale.push(n);
        }
    }
    // Scrutinize only processes with images in our slot directories. Job handles
    // kill the owned process tree on close. Other processes are never terminated.
    let orphans = win::orphan_images(root, &running.keys().copied().collect::<Vec<_>>());
    let status = json!({"at":now(),"completed":done,"free_work_mib":win::work_free(),"free_system_mib":win::system_free(),
        "stale_slots":stale,"unowned_slot_processes":orphans.ok()});
    save(
        &root.join("runtime/health.json"),
        &serde_json::to_vec_pretty(&status)?,
    )?;
    l.inspected = done - done % 10;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn priority_and_fairness() {
        let mut j = record("CORE", "id", "slot");
        j.queued_at = 100;
        let urgent = vec!["CORE".into()];
        assert_eq!(priority(&j, &urgent, 101), 0);
        j.priority = Some(1);
        assert_eq!(priority(&j, &urgent, 101), 1);
        assert_eq!(priority(&j, &urgent, 1900), 0);
        assert_eq!(order("DOTJOB1 X oid P0"), ("DOTJOB1 X oid", Some(0)));
        assert_eq!(order("DOTJOB1 X oid P2").1, None);
        assert!(needs_screen(&j));
        j.revision = "DOTREV1".into();
        assert!(!needs_screen(&j));
        assert!(memory::Meter::timed(0)
            .time_left(Duration::from_secs(1))
            .is_err());
    }
}
