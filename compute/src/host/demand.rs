//! A request for ready work is neither a queue item nor a result. The
//! desktop carries it over the normal quiet-turn path, with a separate ID.
use super::*;

const STABLE: u64 = 60;
const COOLDOWN: u64 = 600;
pub const TAG: &str = "【本地接单】";

#[derive(Default, Serialize, Deserialize)]
#[serde(default)]
pub(super) struct Demand {
    since: u64,
    group: String,
    pub pending: String,
    pub sent: u64,
    pub blocked: String,
    served: bool,
    recovered_at: u64,
}

impl Demand {
    pub fn accepted(&mut self, tm: u64) {
        self.work_received();
        self.blocked.clear();
        self.recovered_at = tm;
        self.served = false;
    }
    pub fn work_received(&mut self) {
        self.since = 0;
        self.pending.clear();
        self.served = !self.blocked.is_empty();
    }
    pub fn observe(&mut self, row: &Value, tm: u64) {
        let text = row["text"].as_str().unwrap_or("");
        if row["role"] == "user" {
            if !self.pending.is_empty()
                && text
                    .lines()
                    .any(|s| s.starts_with(&format!("{TAG}{} ", self.pending)))
            {
                self.sent = tm;
                self.served = true;
                self.pending.clear();
            }
            return;
        }
        if row["role"] != "assistant" || tm < self.recovered_at {
            return;
        }
        let mut reason = "";
        for line in text.lines().map(str::trim) {
            match line {
                "DOTBLOCK1 AUTH" => reason = "云端 GitHub 未登录",
                "DOTBLOCK1 WORKTREE" => reason = "云端工作树不可用",
                "DOTBLOCK1 SENDER" => reason = "云端发件器不可用",
                "DOTOK1" => {
                    self.accepted(tm);
                    return;
                }
                _ if line.contains("dot-submit")
                    && (line.contains("未生成")
                        || line.contains("无法发单")
                        || line.contains("发单失败")) =>
                {
                    if line.contains("gh 未登录") || line.contains("gh未登录") {
                        reason = "云端 GitHub 未登录";
                    } else if line.contains("not a git repository") {
                        reason = "云端工作树不可用";
                    }
                }
                _ => {}
            }
        }
        if !reason.is_empty() && self.blocked != reason {
            self.blocked = reason.into();
            self.pending.clear();
            self.since = 0;
            self.served = false;
        }
    }
    pub fn update(&mut self, tm: u64, capacity: bool, tasks: &[(String, String)]) {
        let group = tasks
            .iter()
            .map(|(_, id)| id.as_str())
            .collect::<Vec<_>>()
            .join("/");
        if group != self.group {
            self.group = group;
            self.since = 0;
            self.pending.clear();
            if self.blocked.is_empty() {
                self.served = false;
            }
        }
        if !capacity || tasks.is_empty() {
            self.since = 0;
            self.pending.clear();
            return;
        }
        if self.since == 0 {
            self.since = tm;
        }
        if self.served
            || !self.pending.is_empty()
            || tm.saturating_sub(self.since) < STABLE
            || (self.sent != 0 && tm.saturating_sub(self.sent) < COOLDOWN)
        {
            return;
        }
        self.pending = transfer::object_id(
            format!("request/{}/{}/{}", self.group, self.since, self.blocked).as_bytes(),
        );
    }
    pub fn message(&self, tasks: &[(String, String)]) -> String {
        if self.pending.is_empty() || tasks.is_empty() {
            return String::new();
        }
        let keys = tasks
            .iter()
            .take(16)
            .map(|(k, _)| k.as_str())
            .collect::<Vec<_>>()
            .join("、");
        let body = if self.blocked.is_empty() {
            format!("Windows 可接单。请现在检查 {keys}，已就绪且适合本地的独立验证立即用 /tmp/dot-submit 逐行发真实 DOTJOB1，不重复已发对象，不中断现有工作。无可发项时随进度说明原因。")
        } else {
            format!("补丁发单受阻，{}。已推送且需要 Windows 复验的原提交可立即单行发 DOTREV1 任务号 40位提交号 目标 过滤词，无需云端 gh。不要提前提交。请同时核对原工作区及已有登录状态，不重置、不覆盖、不输出凭据。恢复后回 DOTOK1 并发就绪补丁。",self.blocked)
        };
        format!("{TAG}{} {body}", self.pending)
    }
    pub fn state(&self) -> &'static str {
        if !self.blocked.is_empty() {
            "blocked"
        } else if !self.pending.is_empty() {
            "pending"
        } else if self.served && self.since > 0 {
            "sent"
        } else if self.since > 0 {
            "available"
        } else {
            "idle"
        }
    }
}

pub(super) fn candidates(q: &Value, l: &Ledger) -> Vec<(String, String)> {
    let mut tasks = q["InFlight"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(|t| {
            let key = t["TaskKey"].as_str()?;
            let id = t["Id"].as_str()?;
            if !wire::key(key)
                || id.is_empty()
                || t["Legacy"] == true
                || active(q, key) != Some(id)
                || l.changes.contains_key(key)
                || l.jobs.iter().any(|j| j.instance == id && j.finished == 0)
            {
                return None;
            }
            Some((key.to_owned(), id.to_owned()))
        })
        .collect::<Vec<_>>();
    tasks.sort();
    tasks
}

pub(super) fn update(l: &mut Ledger, q: &Value, can_start: bool, room: u64, dir: &Path) {
    let tasks = candidates(q, l);
    let minimum = wire::profile().packages.values().map(|p| p.cold).min();
    let capacity = can_start
        && minimum.is_some_and(|m| room >= m)
        && !l.reset
        && !l
            .jobs
            .iter()
            .any(|j| j.finished == 0 && j.outcome != "running")
        && fs::read_to_string(dir.join("state.txt"))
            .is_ok_and(|s| s.contains("ready=True") && !s.contains("blocked=True"));
    l.demand.update(now(), capacity, &tasks);
}

#[cfg(test)]
mod tests {
    use super::*;
    fn q() -> Value {
        json!({"InFlight":[{"TaskKey":"BUSY","Id":"x"},{"TaskKey":"NEXT","Id":"y"},
            {"TaskKey":"WAIT","Id":"z","WaitingReason":"EXTERNAL"},{"TaskKey":"LEGACY","Id":"w","Legacy":true}]})
    }
    #[test]
    fn stable_capacity_and_quiet_retries() {
        let mut l = Ledger::default();
        l.jobs.push(Record {
            instance: "x".into(),
            outcome: "running".into(),
            ..Default::default()
        });
        let tasks = candidates(&q(), &l);
        assert_eq!(tasks, vec![("NEXT".into(), "y".into())]);
        let d = &mut l.demand;
        d.update(100, true, &tasks);
        d.update(158, true, &tasks);
        assert_eq!(d.state(), "available");
        d.update(159, false, &tasks);
        d.update(200, true, &tasks);
        d.update(260, true, &tasks);
        let msg = d.message(&tasks);
        assert_eq!(d.state(), "pending");
        assert!(msg.contains("NEXT") && !msg.contains("BUSY") && !msg.contains("WAIT"));
        assert!(!msg.contains("LOCALRESULT1") && !msg.contains("LOCALREADY1"));
        d.observe(&json!({"role":"assistant","text":msg}), 261);
        d.update(262, true, &tasks);
        assert_eq!(d.message(&tasks), msg);
        d.observe(
            &json!({"role":"user","text":format!("notice\n{msg}\nend")}),
            264,
        );
        let mut d: Demand = serde_json::from_slice(&serde_json::to_vec(&d).unwrap()).unwrap();
        d.update(2600, true, &tasks);
        assert_eq!(d.state(), "sent");
        d.update(2601, false, &tasks);
        d.update(2900, true, &tasks);
        d.update(3300, true, &tasks);
        assert!(d.message(&tasks).is_empty());
    }
    #[test]
    fn pending_cancelled_by_work_and_cooldown_survives_change() {
        let mut l = Ledger::default();
        let tasks = candidates(&q(), &l);
        l.demand.update(100, true, &tasks);
        l.demand.update(160, true, &tasks);
        assert!(!l.demand.pending.is_empty());
        super::super::observe(
            &mut l,
            &q(),
            &json!({"role":"assistant","text":format!("DOTFAST1 NEXT {}", "c".repeat(40))}),
        );
        assert!(l.demand.pending.is_empty() && l.jobs.len() == 1);
        let left = candidates(&q(), &l);
        assert_eq!(left.len(), 1);
        let d = &mut l.demand;
        d.sent = 189;
        d.update(205, true, &left);
        d.update(788, true, &left);
        assert!(d.pending.is_empty());
        d.update(789, true, &left);
        assert!(!d.pending.is_empty());
        d.update(801, true, &[]);
        assert!(d.pending.is_empty());
    }
    #[test]
    fn blocker_quiet_until_recovery() {
        let tasks = candidates(&q(), &Ledger::default());
        let mut d = Demand::default();
        let blocker = json!({"role":"assistant","text":"工作树缺失，gh 未登录，/tmp/dot-submit 预检返回 not a git repository，未生成任何 DOTJOB1。"});
        d.observe(&blocker, 200);
        d.update(220, true, &tasks);
        d.update(280, true, &tasks);
        let msg = d.message(&tasks);
        assert!(msg.contains("未登录") && !msg.contains("Windows 可接单"));
        d.observe(&json!({"role":"user","text":msg}), 285);
        d.observe(&blocker, 300);
        d.update(1300, true, &tasks);
        assert!(d.pending.is_empty() && d.state() == "blocked");
        d.observe(&json!({"role":"assistant","text":"DOTOK1"}), 1301);
        d.observe(&blocker, 299);
        assert!(d.blocked.is_empty());
    }
}
