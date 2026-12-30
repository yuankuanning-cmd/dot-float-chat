//! A staged process may inspect finished jobs, never a slot, a live log, or the
//! old host's writable state. Use the ordinary scoped/checksummed detail channel.
use super::*;
use std::collections::HashSet;

#[derive(Default)]
pub(crate) struct Recovery {
    window: Option<std::ops::RangeInclusive<u64>>,
    prior_v2: Option<u64>,
    checked: HashSet<String>,
    pages: Ledger,
}

impl Recovery {
    pub(crate) fn start(status: &Value, dir: &Path) -> Self {
        let mut this = Self::default();
        if status["success_protocol"] == 1
            && (status["measurement_version"].is_null() || status["measurement_version"] == 2)
        {
            let started = now();
            // v2 already handled pass and timeout pages. Only repair a recent
            // failed diagnostic for a still-current instance, never past runs.
            let from = if status["measurement_version"] == 2 {
                this.prior_v2 = Some(started);
                started.saturating_sub(15 * 60)
            } else {
                started
            };
            this.window = Some(from..=u64::MAX);
            this.pages.offset = dir
                .join("chat_mirror.jsonl")
                .metadata()
                .map(|m| m.len())
                .unwrap_or(0);
        }
        this
    }

    pub(crate) fn seal(&mut self) {
        if let Some(w) = self.window.take() {
            self.window = Some(*w.start()..=now());
        }
    }

    pub(super) fn observe(&mut self, q: &Value, row: &Value) {
        if row["role"] == "user" {
            if let Some(msg) = row["text"].as_str() {
                for job in &mut self.pages.jobs {
                    details::confirm(job, q, msg)
                }
            }
        }
    }

    pub(super) fn pending(&self, q: &Value) -> usize {
        self.pages
            .jobs
            .iter()
            .filter(|j| j.detail_pending && details::current(q, j))
            .count()
    }

    pub(super) fn append(&mut self, root: &Path, q: &Value, ledger: &Ledger, text: &mut String) {
        let Some(window) = &self.window else { return };
        let mut seen = HashSet::new();
        for j in ledger.jobs.iter().rev() {
            // A newer job still compiling in this instance has no receipt
            // of its own and does not supersede the latest finished one.
            let current_attempt = j.finished != 0 && j.sent != 0 && seen.insert(&j.instance);
            if self.prior_v2.is_some_and(|started| {
                j.outcome != "fail"
                    || (j.finished < started
                        && (!current_attempt || !j.detail_sent || !j.notice.contains("diag=")))
            }) {
                continue;
            }
            if !window.contains(&j.finished)
                || j.sent == 0
                || j.ack == 0
                || j.detail_pending
                || !details::current(q, j)
                || !self.checked.insert(j.id.clone())
            {
                continue;
            }
            if let Some(body) = additional(root, j) {
                self.pages.jobs.push(details::supplement(j, &body));
            }
        }
        self.pages
            .jobs
            .retain(|j| !j.detail_sent && details::current(q, j));
        details::append(root, &mut self.pages, q, text);
    }

    pub(crate) fn poll(&mut self, root: &Path, dir: &Path) -> Result<()> {
        if self.window.is_none() {
            return Ok(());
        }
        let q = transfer::queue(dir)?;
        if q["IsPaused"] == true || q["ComputeSettings"]["hold"] == true {
            return Ok(());
        }
        let (rows, offset) = transfer::mirror(dir, self.pages.offset)?;
        for row in rows {
            self.observe(&q, &row);
        }
        self.pages.offset = offset;
        let old: Ledger = serde_json::from_slice(&fs::read(root.join("runtime/ledger.json"))?)?;
        let mut text = q["ParallelReminder"].as_str().unwrap_or("").to_owned();
        // Let the old worker finish publishing its primary and supplemental
        // receipts first. Only post a temporary suffix, never replace a task.
        if !text.contains(LOCAL)
            || text.contains("LOCALDETAIL1 ")
            || text.contains("LOCALRESULT1 ")
            || text.contains("LOCAL-SETUP-")
        {
            return Ok(());
        }
        let before = text.len();
        self.append(root, &q, &old, &mut text);
        if text.len() != before {
            transfer::post(dir, &q, &text)?
        }
        Ok(())
    }
}

fn additional(root: &Path, j: &Record) -> Option<String> {
    if j.outcome == "fail" {
        return details::failure_metrics(root, j);
    }
    if j.outcome == "timeout" && !j.detail_sent {
        return Some(details::extract(root, j));
    }
    if !matches!(j.outcome.as_str(), "pass" | "fast_ok") {
        return None;
    }
    let ev = root.join("evidence").join(&j.id);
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
            .any(|s| s.strip_prefix("tree=") == Some(tree))
        || spec["job"]["id"] != j.id
        || spec["job"]["task"] != j.key
        || spec["tree"] != tree
        || tests["fast"] != j.fast
        || tests["ignored"] != 0
    {
        return None;
    }
    let mut data = success::Capture::default();
    let mut total = 0;
    let groups = tests["groups"].as_array()?;
    if groups.len() > 12 {
        return None;
    }
    for (i, g) in groups.iter().enumerate() {
        if g["exit"] != 0 {
            return None;
        }
        let name = format!("test-{i}.log");
        let retry = ev.join(format!("retry-{name}"));
        let path = if retry.is_file() {
            retry
        } else {
            ev.join(name)
        };
        if build::reparse(&path).ok()? || path.metadata().ok()?.len() > 16 * 1024 * 1024 {
            return None;
        }
        let log = fs::read_to_string(path).ok()?;
        let (passed, ignored) = build::counts(&log, 0)?;
        if passed == 0 || g["passed"] != passed || g["ignored"] != ignored || ignored != 0 {
            return None;
        }
        total += passed;
        data.add_group(i + 1, &log);
    }
    if tests["passed"] != total {
        return None;
    }
    let stage = if j.fast { "FAST_ONLY" } else { "RELEASE" };
    Some(format!("{stage} 升级补充实测 {}", data.additional(&tests)?))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn standby_supplements_only_live_verified_receipts_without_touching_original() {
        let dir = env::temp_dir().join(format!("dc-recheck-{}-{}", std::process::id(), now()));
        let id = "4".repeat(40);
        let tree = "a".repeat(40);
        let job_dir = dir.join("evidence").join(&id);
        fs::create_dir_all(&job_dir).unwrap();
        let spec = json!({"tree":tree,"job":{"id":id,"task":"T1"}});
        let report = json!({"tree":tree,"fast":false,"passed":1,"ignored":0,
            "groups":[{"exit":0,"passed":1,"ignored":0}],"metrics":{"rows":["g1/sample value=7"],"limited":false}});
        fs::write(job_dir.join("tests.json"), report.to_string()).unwrap();
        fs::write(job_dir.join("spec.json"), spec.to_string()).unwrap();
        fs::write(job_dir.join("test-0.log"),
            "STAGE phase=load status=ok elapsed_ms=4\n---- sample stdout ----\nvalue=7\nsuccesses:\ntest result: ok. 1 passed; 0 failed; 0 ignored;\n").unwrap();
        let q = json!({"InFlight":[{"TaskKey":"T1","Id":"live"}]});
        let mut j = record("T1", &id, "live");
        j.sent = 13;
        j.finished = 12;
        j.outcome = "pass".into();
        j.notice = format!("RELEASE PASS tree={tree}");
        j.detail_page = 1;
        j.detail_sent = true;
        let mut l = Ledger::default();
        l.jobs.push(j);
        let mut r = Recovery {
            window: Some(12..=13),
            ..Default::default()
        };
        let mut text = String::new();
        r.append(&dir, &q, &l, &mut text);
        assert!(text.is_empty());
        l.jobs[0].ack = 14;
        r.append(
            &dir,
            &json!({"InFlight":[{"TaskKey":"T1","Id":"other"}]}),
            &l,
            &mut text,
        );
        assert!(text.is_empty());
        r.append(&dir, &q, &l, &mut text);
        assert!(
            text.contains("part=1/") && !text.contains("part=1/1 ") && !text.contains("value=7")
        );
        assert!(text.contains("elapsed_ms=4"));
        assert!(!text.contains("LOCALRESULT1"));
        assert_eq!(r.pending(&q), 1);
        r.observe(&q, &json!({"role":"user","text":text}));
        text.clear();
        r.append(&dir, &q, &l, &mut text);
        assert!(text.is_empty() && r.pending(&q) == 0);
        assert_eq!((l.jobs[0].ack, l.jobs[0].detail_page), (14, 1));
        fs::write(job_dir.join("test-0.log"), "STAGE phase=bad\n").unwrap();
        assert!(additional(&dir, &l.jobs[0]).is_none());
        fs::remove_dir_all(dir).unwrap();
    }
}
