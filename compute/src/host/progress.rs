//! Observational only. A partial push cannot take the completion, waiting,
//! acknowledgement or local execution paths, even during a history import.
use super::*;

#[derive(Default, Clone, Debug, Serialize, Deserialize)]
pub(super) struct Push {
    pub task: String,
    pub instance: String,
    pub commit: String,
    pub files: Option<u32>,
    pub reported: u64,
}

fn valid_hash(s: &str) -> bool {
    (7..=40).contains(&s.len())
        && s.bytes().all(|b| b.is_ascii_hexdigit())
        && !s.bytes().all(|b| b == b'0')
        && s != "1234567"
        && !s.eq_ignore_ascii_case("abcdef0")
}

// The desktop writes local wall time and .NET UTC ticks. Convert the timestamp
// at the event's date, not with today's UTC offset.
pub(super) fn epoch(row: &Value) -> Option<u64> {
    use windows_sys::Win32::{
        Foundation::{FILETIME, SYSTEMTIME},
        System::Time::{SystemTimeToFileTime, TzSpecificLocalTimeToSystemTime},
    };
    let stamp = row["time"].as_str()?;
    if stamp.len() != 19 {
        return None;
    }
    let mut t = stamp.split(['-', ' ', ':']).map(|s| s.parse::<u16>().ok());
    let local = SYSTEMTIME {
        wYear: t.next()??,
        wMonth: t.next()??,
        wDay: t.next()??,
        wHour: t.next()??,
        wMinute: t.next()??,
        wSecond: t.next()??,
        wDayOfWeek: 0,
        wMilliseconds: 0,
    };
    let mut utc = local;
    let mut ft = FILETIME {
        dwLowDateTime: 0,
        dwHighDateTime: 0,
    };
    unsafe {
        if TzSpecificLocalTimeToSystemTime(std::ptr::null(), &local, &mut utc) == 0
            || SystemTimeToFileTime(&utc, &mut ft) == 0
        {
            return None;
        }
    }
    let ticks = (u64::from(ft.dwHighDateTime) << 32) | u64::from(ft.dwLowDateTime);
    (ticks / 10_000_000).checked_sub(11_644_473_600)
}

fn fields<'a>(text: &'a str, tasks: &[Value]) -> Option<(&'a str, &'a str, Option<u32>)> {
    let t = text.trim_start_matches([' ', '-', '*', '•', '✅']);
    if let Some(s) = t.strip_prefix("PARTIAL_PUSH") {
        let mut f = s
            .trim()
            .strip_prefix([':', '：'])?
            .split(['|', '｜'])
            .map(str::trim);
        let hash = f.next()?;
        let n = f
            .next()?
            .trim_end_matches("文件")
            .trim_end_matches('个')
            .trim()
            .parse::<u32>()
            .ok()?;
        let key = f.next()?.trim_end_matches(['。', '.']);
        return (f.next().is_none() && n > 0 && valid_hash(hash)).then_some((key, hash, Some(n)));
    }
    if !["子项", "子任务", "子闭环", "部分推送", "阶段性推送", "分项"]
        .iter()
        .any(|m| t.contains(m))
        || ![
            "已推",
            "已经推",
            "并推送",
            "推送成功",
            "完成推送",
            "已成功推送",
            "已向远端推送",
        ]
        .iter()
        .any(|m| t.contains(m))
        || [
            "待推",
            "未推",
            "未完成推送",
            "计划",
            "假设",
            "例如",
            "示例",
            "演示",
            "将推",
            "拟推",
            "未能",
            "失败",
            "未实际",
            "准备推",
            "不推",
            "请",
            "不要",
            "如何",
            "?",
            "？",
            "未验收并推送",
            "未提交并推送",
            "还没",
            "没有推",
            "没推",
            "尚未推",
        ]
        .iter()
        .any(|m| t.contains(m))
    {
        return None;
    }
    let mut key = None;
    let mut hash = None;
    for word in t.split(|c: char| !c.is_ascii_alphanumeric() && !matches!(c, '_' | '-' | '.')) {
        let token = word.trim_matches('.');
        if tasks.iter().any(|r| r["TaskKey"] == token) {
            if key.replace(token).is_some_and(|k| k != token) {
                return None;
            }
        } else if valid_hash(token) && hash.replace(token).is_some_and(|v| v != token) {
            return None;
        }
    }
    let files = t.split_once("文件").and_then(|(p, _)| {
        let s = p.trim_end().trim_end_matches('个').trim_end();
        s.rsplit(|c: char| !c.is_ascii_digit())
            .next()?
            .parse::<u32>()
            .ok()
            .filter(|n| *n > 0)
    });
    Some((key?, hash?, files))
}

// Read only complete lines previously consumed by the scheduler. Never call
// host::observe here: historical jobs, ACKs and wait requests must stay inert.
pub(super) fn backfill(l: &mut Ledger, q: &Value, dir: &Path) {
    if l.progress_imported {
        return;
    }
    if l.offset == 0 {
        l.progress_imported = true;
        return;
    }
    use std::io::{Read, Seek, SeekFrom};
    let Ok(mut file) = fs::File::open(dir.join("chat_mirror.jsonl")) else {
        return;
    };
    let end = l.offset.min(file.metadata().map(|m| m.len()).unwrap_or(0));
    let start = end.saturating_sub(4 * 1024 * 1024);
    let mut data = Vec::new();
    if file.seek(SeekFrom::Start(start)).is_err()
        || file.take(end - start).read_to_end(&mut data).is_err()
    {
        return;
    }
    let last_job = l.jobs.iter().map(|j| j.queued_at).max().unwrap_or(0);
    for raw in data
        .split_inclusive(|c| *c == b'\n')
        .skip(usize::from(start > 0))
    {
        if !raw.ends_with(b"\n") {
            continue;
        }
        let Ok(row) =
            serde_json::from_slice::<Value>(raw.strip_prefix(b"\xef\xbb\xbf").unwrap_or(raw))
        else {
            continue;
        };
        observe(&mut l.partial_pushes, q, &row);
        if let Some(tm) =
            epoch(&row).filter(|&tm| tm > last_job && tm <= now() && now() - tm < 1800)
        {
            l.demand.observe(&row, tm);
        }
    }
    l.progress_imported = true;
}

pub(super) fn observe(out: &mut Vec<Push>, q: &Value, row: &Value) {
    if row["role"] != "assistant" {
        return;
    }
    let Some(tasks) = q["InFlight"].as_array() else {
        return;
    };
    let Some(reported) = epoch(row) else { return };
    if reported > now() + 60 {
        return;
    }
    let mut fence = false;
    for raw in row["text"].as_str().unwrap_or("").lines() {
        if raw.trim_start().starts_with("\u{60}\u{60}\u{60}") || raw.trim_start().starts_with("~~~")
        {
            fence = !fence;
            continue;
        }
        if fence || raw.trim_start().starts_with('>') {
            continue;
        }
        let clean = raw.replace(['\u{60}', '\u{200b}', '*'], "");
        for line in clean.split(['。', '；', ';']) {
            let Some((key, hash, files)) = fields(line, tasks) else {
                continue;
            };
            let mut matching = tasks.iter().filter(|t| t["TaskKey"] == key);
            let Some(task) = matching.next() else {
                continue;
            };
            if matching.next().is_some() || task["Legacy"] == true || key.is_empty() {
                continue;
            }
            let Some(id) = task["Id"].as_str().filter(|s| !s.is_empty()) else {
                continue;
            };
            let Some(sent) = task["SentUtcTicks"]
                .as_u64()
                .and_then(|n| (n / 10_000_000).checked_sub(62_135_596_800))
            else {
                continue;
            };
            if reported < sent {
                continue;
            }
            let commit = hash.to_ascii_lowercase();
            if let Some(p) = out.iter_mut().find(|p| {
                p.instance == id
                    && p.task == key
                    && (p.commit.starts_with(&commit) || commit.starts_with(&p.commit))
            }) {
                if commit.len() > p.commit.len() {
                    p.commit = commit;
                }
                if p.files.is_none() {
                    p.files = files;
                }
                continue;
            }
            out.push(Push {
                task: key.into(),
                instance: id.into(),
                commit,
                files,
                reported,
            });
            out.sort_by_key(|p| p.reported);
            if out.len() > 128 {
                out.remove(0);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn tasks() -> Value {
        json!({"InFlight":[
            {"TaskKey":"PX_1","Id":"first","SentUtcTicks":637000000000000000u64},
            {"TaskKey":"PX_2","Id":"second","SentUtcTicks":637000000000000000u64}]})
    }
    fn row(s: &str) -> Value {
        json!({"role":"assistant","time":"2023-02-08 05:41:28","text":s})
    }
    #[test]
    fn partial_history_is_separate_from_jobs_or_receipts() {
        let q = tasks();
        let mut l = Ledger::default();
        for text in [
            "PX_1 的采样子项已经真实验收并推送，提交 907cab3（13个文件）。另有待办。",
            "PARTIAL_PUSH: 907cab3 | 13 | PX_1",
            "**PARTIAL_PUSH：907CAB3f45 ｜ 13 个文件 ｜ PX_1**\nPARTIAL_PUSH: e021e10 | 12 | PX_2",
        ] {
            super::super::observe(&mut l, &q, &row(text));
            if text.contains("采样") {
                assert_eq!(l.partial_pushes[0].files, Some(13));
            }
        }
        assert_eq!(l.partial_pushes.len(), 2);
        assert_eq!(l.partial_pushes[0].commit, "907cab3f45");
        assert_eq!(l.partial_pushes[1].instance, "second");
        assert!(l.jobs.is_empty() && l.changes.is_empty() && !l.reset);
        let panel = panel::render(
            home(),
            &json!({"last_partial_push":l.partial_pushes.last()}),
        );
        assert!(panel["Details"].to_string().contains("e021e10"));
    }
    #[test]
    fn reject_ambiguous_old_example_and_wrong_speaker() {
        let mut out = vec![];
        let q = tasks();
        for s in [
            "PX_1 子项计划验收并推送 907cab3",
            "PX_1 子项没有推送 907cab3",
            "PX_10 子项已推送 907cab3",
            "PX_1、PX_2 子项已推送 907cab3",
            "PX_1 子项已推送 907cab3 或 124ec9a",
            "PUSHED: e021e10 | 12 | PX_2",
            "PARTIAL_PUSH: 1234567 | 13 | PX_1",
            "PARTIAL_PUSH: 907cab3 | 13 | PX_3",
            "PARTIAL_PUSH: 907cab3 | 13 | PX_1 更多",
            "~~~\nPARTIAL_PUSH: 907cab3 | 13 | PX_1\n~~~",
            "> PARTIAL_PUSH: 907cab3 | 13 | PX_1",
        ] {
            observe(&mut out, &q, &row(s));
            assert!(out.is_empty(), "{s}");
        }
        let mut sample = row("PARTIAL_PUSH: 907cab3 | 13 | PX_1");
        sample["role"] = "user".into();
        observe(&mut out, &q, &sample);
        sample["role"] = "assistant".into();
        sample["time"] = "2017-12-01 12:02:01".into();
        observe(&mut out, &q, &sample);
        assert!(out.is_empty());
    }
    #[test]
    fn migration_never_replays_local_or_wait_commands() -> Result<()> {
        let dir = env::temp_dir().join(format!("PushTest-{}", std::process::id()));
        fs::create_dir(&dir)?;
        let text=format!("{}\n",row("PARTIAL_PUSH: 907cab3 | 13 | PX_1\nDOTJOB1 PX_1 2222222222222222222222222222222222222222\nDOTWAIT1 PX_2 EXTERNAL\nLOCALRESET1"));
        let mut l: Ledger = serde_json::from_value(
            json!({"offset":text.len(),"jobs":[],"ready":true,"reset":false}),
        )?;
        fs::write(
            dir.join("chat_mirror.jsonl"),
            format!("{text}{}\n", row("PARTIAL_PUSH: e021e10 | 12 | PX_2")),
        )?;
        backfill(&mut l, &tasks(), &dir);
        backfill(&mut l, &tasks(), &dir);
        fs::remove_file(dir.join("chat_mirror.jsonl"))?;
        fs::remove_dir(&dir)?;
        assert_eq!(l.partial_pushes.len(), 1);
        assert!(
            l.jobs.is_empty() && l.changes.is_empty() && !l.reset && l.offset == text.len() as u64
        );
        Ok(())
    }
}
