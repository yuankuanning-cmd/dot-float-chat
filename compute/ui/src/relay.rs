//! A separate single-user lane. Read the real chat only, never rewrite queue state.
use super::*;
mod registration;
fn epoch(row: &Value) -> Option<u64> {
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
#[derive(Default, Serialize, Deserialize, Debug)]
struct Lane {
    offset: u64,
    jobs: Vec<Job>,
    #[serde(default)]
    registrations: Vec<registration::Ready>,
    #[serde(default)]
    status: String,
}
#[derive(Serialize, Deserialize, Debug, Clone)]
struct Job {
    key: String,
    instance: String,
    id: String,
    rev: String,
    name: String,
    attempt: u32,
    queued: u64,
    started: u64,
    finished: u64,
    outcome: String,
    message: String,
    sent: u64,
    ack: u64,
}
fn task<'a>(q: &'a Value, key: &str) -> Option<&'a Value> {
    let mut tasks = q["InFlight"].as_array()?.iter().filter(|t| {
        t["TaskKey"] == key
            && t["Legacy"] != true
            && t["Exclusive"] != true
            && t["Id"]
                .as_str()
                .is_some_and(|id| id.len() == 32 && id.bytes().all(|b| b.is_ascii_hexdigit()))
    });
    let t = tasks.next()?;
    tasks.next().is_none().then_some(t)
}
fn current(q: &Value, j: &Job) -> bool {
    task(q, &j.key).is_some_and(|t| t["Id"] == j.instance)
}
fn row(l: &mut Lane, q: &Value, r: &Value) {
    let Some(body) = r["text"].as_str() else {
        return;
    };
    let Some(tm) = epoch(r) else { return };
    if r["role"] == "user" {
        if tm <= now() + 60 {
            for ready in &mut l.registrations {
                ready.observe(body, tm);
            }
        }
        for j in l
            .jobs
            .iter_mut()
            .filter(|j| j.sent == 0 && !j.message.is_empty())
        {
            if tm >= j.finished.saturating_sub(1) && body.lines().any(|x| x.trim() == j.message) {
                j.sent = tm;
            }
        }
        return;
    }
    if r["role"] != "assistant" || tm > now() + 60 {
        return;
    }
    let mut fenced = false;
    for raw in body.lines() {
        let s = raw.trim();
        if s.starts_with("\u{60}\u{60}\u{60}") || s.starts_with("~~~") {
            fenced = !fenced;
            continue;
        }
        if fenced {
            continue;
        }
        if let Some(k) = s.strip_prefix("LOCALACK1 ") {
            if let Some(a) = l
                .registrations
                .iter_mut()
                .find(|a| a.id == k && a.sent != 0 && tm >= a.sent && a.ack == 0)
            {
                a.ack = tm;
            }
            if let Some(j) = l
                .jobs
                .iter_mut()
                .find(|j| j.id == k && j.sent != 0 && tm >= j.sent && j.ack == 0)
            {
                j.ack = tm;
            }
            continue;
        }
        if !s.starts_with("DOTUI1 ") || s.len() > 160 {
            continue;
        }
        let f = s.split_ascii_whitespace().collect::<Vec<_>>();
        let ["DOTUI1", key, rev, name, attempt, rest @ ..] = f.as_slice() else {
            continue;
        };
        let Ok(n) = attempt.parse::<u32>() else {
            continue;
        };
        let safe = |s: &str| {
            !s.is_empty()
                && s.len() <= 40
                && s.bytes()
                    .all(|b| b.is_ascii_uppercase() || b.is_ascii_digit() || b == b'_')
        };
        if !safe(key)
            || !safe(name)
            || !oid(rev)
            || !(1..=999).contains(&n)
            || n.to_string() != *attempt
        {
            continue;
        }
        let route_name;
        let name = if *name == "PATH" {
            route_name = format!("PATH.{}", rest.join("."));
            if rest.iter().any(|s| s.contains('.')) || !cases::known(&route_name) {
                continue;
            }
            route_name.as_str()
        } else if rest.is_empty() {
            *name
        } else {
            continue;
        };
        let Some(t) = task(q, key) else { continue };
        let Some(start) = t["SentUtcTicks"]
            .as_u64()
            .and_then(|v| (v / 10000000).checked_sub(62135596800))
        else {
            continue;
        };
        if tm < start {
            continue;
        }
        let instance = t["Id"].as_str().unwrap();
        let code = id(&format!("DOTUI1 {instance} {key} {rev} {name} {n}"));
        if l.jobs.iter().any(|j| j.id == code)
            || l.jobs
                .iter()
                .filter(|j| j.instance == instance && j.finished == 0)
                .count()
                >= 4
        {
            continue;
        }
        l.jobs.push(Job {
            key: key.to_string(),
            instance: instance.into(),
            id: code,
            rev: rev.to_string(),
            name: name.to_string(),
            attempt: n,
            queued: tm,
            started: 0,
            finished: 0,
            outcome: "queued".into(),
            message: String::new(),
            sent: 0,
            ack: 0,
        });
    }
}
fn sync(cfg: &Env, l: &mut Lane, q: &Value) -> Result<()> {
    let mut f = File::open(cfg.chat.join("chat_mirror.jsonl"))?;
    let size = f.metadata()?.len();
    ensure!(size >= l.offset, "chat mirror rotated; check cursor");
    f.seek(SeekFrom::Start(l.offset))?;
    let mut buf = BufReader::new(f);
    let mut bytes = vec![];
    for _ in 0..256 {
        bytes.clear();
        buf.read_until(b'\n', &mut bytes)?;
        if bytes.last() != Some(&b'\n') {
            break;
        }
        if let Ok(v) = serde_json::from_slice::<Value>(&bytes) {
            row(l, q, &v);
        }
        l.offset += bytes.len() as u64;
    }
    Ok(())
}
fn finish(j: &mut Job, outcome: &str, notes: &str) {
    j.outcome = outcome.into();
    j.finished = now();
    j.message = format!(
        "LOCALRESULT1 {} {} UI {} rev={} case={} try={} {}。仅限本次界面步骤，不是整项验收。",
        j.key,
        j.id,
        outcome,
        &j.rev[..12],
        j.name,
        j.attempt,
        notes
    );
}
fn notice(q: &Value, l: &Lane) -> Option<String> {
    let old = q["ParallelReminder"].as_str()?;
    // Keep every byte owned by the compute engine, the user, and other producers.
    let mut body = old.to_string();
    let owned = l
        .jobs
        .iter()
        .map(|j| j.message.as_str())
        .chain(l.registrations.iter().map(|r| r.message.as_str()))
        .filter(|m| !m.is_empty())
        .collect::<std::collections::HashSet<_>>();
    body = body
        .split_inclusive('\n')
        .filter(|s| !owned.contains(s.trim_end()))
        .collect();
    let mut first = vec![];
    let results = l
        .jobs
        .iter()
        .filter(|j| j.sent == 0 && !j.message.is_empty() && current(q, j))
        .map(|j| j.message.as_str());
    let ready = l
        .registrations
        .iter()
        .filter(|a| a.pending())
        .map(|a| a.message.as_str());
    for message in results.chain(ready) {
        let prefix = body.split("【本机计算】").next()?.chars().count()
            + first
                .iter()
                .map(|s: &&str| s.chars().count() + 1)
                .sum::<usize>();
        if prefix + message.chars().count() > 3850
            || body.chars().count() + prefix + message.chars().count() > 6650
        {
            break;
        }
        first.push(message);
        if first.len() == 3 {
            break;
        }
    }
    if !first.is_empty() && body.is_empty() {
        body = first.join("\n");
    } else if !first.is_empty() {
        body = format!("{}\n{}", first.join("\n"), body);
    }
    (body != old && body.chars().count() < 6650).then_some(body)
}
fn publish(cfg: &Env, q: &Value, l: &Lane) -> Result<()> {
    let Some(body) = notice(q, l) else {
        return Ok(());
    };
    let inbox = cfg.chat.join("inbox.json");
    if ["inbox.json", "inbox.json.processing", "inbox.json.error"]
        .iter()
        .any(|s| cfg.chat.join(s).exists())
    {
        return Ok(());
    }
    let latest = read(cfg.chat.join("queue.json"))?;
    if latest["ParallelReminder"] != q["ParallelReminder"]
        || latest["InFlight"] != q["InFlight"]
        || latest["IsPaused"] != false
    {
        return Ok(());
    }
    write(
        &inbox,
        &json!({"ClearExisting":false,"Items":[],"ParallelReminder":body}),
        false,
    )
}
fn available(cfg: &Env, q: &Value) -> Result<&'static str> {
    if q["IsPaused"] != false || q["ComputeSettings"]["hold"] == true {
        return Ok("paused");
    }
    if !fresh(&cfg.chat.join("state.txt"), 90) {
        return Ok("chat offline");
    }
    let rt = cfg.compute.join("runtime");
    if ["PAUSE", "STOP"].iter().any(|s| rt.join(s).exists()) {
        return Ok("compute paused");
    }
    let sp = rt.join("status.json");
    if !fresh(&sp, 45) {
        return Ok("waiting for compute status");
    }
    let s = read(sp)?;
    if s["available_mib"].as_u64().unwrap_or(0) < 12288
        || s["free_d_mib"].as_u64().unwrap_or(0) < 32768
        || s["free_c_mib"].as_u64().unwrap_or(0) < 8192
        || s["cpu_pct"].as_u64().unwrap_or(100) > 82
    {
        return Ok("waiting for resources");
    }
    Ok("ready")
}
fn tick(cfg: &Env, l: &mut Lane) -> Result<()> {
    let q = read(cfg.chat.join("queue.json"))?;
    sync(cfg, l, &q)?;
    let path = cfg.runtime("lane.json");
    let status = available(cfg, &q)?;
    l.status = status.into();
    for j in l.jobs.iter_mut().filter(|j| j.finished == 0) {
        if !current(&q, j) {
            j.outcome = "superseded".into();
            j.finished = now();
            continue;
        }
        if j.started != 0 {
            finish(j, "INTERRUPTED", "上次界面进程中断，换尝试号复验");
            continue;
        }
        let Ok(version) = cfg.snapshot(&j.rev) else {
            finish(
                j,
                "REVISION_MISMATCH",
                "该版本尚未登记，请在本机同版核验后再发",
            );
            continue;
        };
        if !cases::known(&j.name) {
            finish(j, "UNKNOWN_PROFILE", "仅接受本机登记的检查名");
            continue;
        }
        if let Some(detail) = version.build_failure()? {
            let proof = version.root.join("evidence").join(&j.id);
            fs::create_dir_all(&proof)?;
            regular(&proof)?;
            write(
                &proof.join("result.json"),
                &json!({"rev":j.rev,"id":j.id,"profile":j.name,"outcome":"BUILD_FAILED","details":detail,"launched":false,"build":read(version.runtime("build-failure.json"))?}),
                true,
            )?;
            finish(j, "BUILD_FAILED", &detail);
        } else if !version.runtime("pinned.json").is_file() {
            l.status = "waiting for verified application".into();
        }
    }
    registration::discover(cfg, l);
    write(&path, l, true)?;
    if matches!(status, "paused" | "chat offline" | "compute paused") {
        return Ok(());
    }
    publish(cfg, &q, l)?;
    if status != "ready" {
        return Ok(());
    }
    if let Some(i) = l.jobs.iter().position(|j| {
        j.finished == 0
            && cfg
                .snapshot(&j.rev)
                .is_ok_and(|v| v.runtime("pinned.json").is_file())
    }) {
        l.jobs[i].started = now();
        l.jobs[i].outcome = "running".into();
        l.status = "running".into();
        write(&path, l, true)?;
        let j = &mut l.jobs[i];
        let result = cfg.snapshot(&j.rev).and_then(|version| {
            let _lock = if version.rev == cfg.rev {
                None
            } else {
                Some(version.lock()?)
            };
            desktop::run(&version, &j.id, &j.name)
        });
        match result {
            Ok((out, msg)) => finish(j, &out, &msg),
            Err(error) => {
                let _ = fs::write(cfg.runtime("last-run-error.txt"), format!("{error:#}"));
                finish(
                    j,
                    "ENV_ERROR",
                    "隔离或环境校验失败，未通过，不回退到用户桌面",
                );
            }
        }
        l.status = "ready".into();
        write(&path, l, true)?;
    }
    Ok(())
}
fn load_lane(cfg: &Env) -> Result<Lane> {
    let path = cfg.runtime("lane.json");
    let lane: Lane = if path.exists() {
        serde_json::from_reader(File::open(&path)?)?
    } else {
        Lane {
            offset: fs::read_to_string(cfg.root.join("since.txt"))?
                .trim()
                .parse()?,
            ..Default::default()
        }
    };
    Ok(lane)
}
pub fn collect(cfg: &Env) -> Result<()> {
    let mut lane = load_lane(cfg)?;
    let q = read(cfg.chat.join("queue.json"))?;
    sync(cfg, &mut lane, &q)?;
    lane.status = "staging".into();
    write(&cfg.runtime("lane.json"), &lane, true)?;
    for j in lane.jobs.iter().filter(|j| j.finished == 0) {
        println!(
            "{} {} {} {} {}",
            j.key,
            &j.rev[..12],
            j.name,
            j.attempt,
            j.id
        )
    }
    Ok(())
}
pub fn serve(cfg: &Env) -> Result<()> {
    let mut lane = load_lane(cfg)?;
    let start = Instant::now();
    loop {
        if cfg.runtime("stop").exists() || cfg.compute.join("round-complete").exists() {
            break;
        }
        if !fresh(&cfg.chat.join("state.txt"), 600) && start.elapsed() > Duration::from_secs(600) {
            break;
        }
        if let Err(e) = tick(cfg, &mut lane) {
            let _ = fs::write(cfg.runtime("last-error.txt"), format!("{e:#}"));
        }
        sleep(Duration::from_secs(4));
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    pub(super) fn fixture() -> (Value, Value) {
        let r = json!({"role":"assistant","time":"2020-05-01 12:34:56","text":format!("DOTUI1 TEST {} FIND 1","a".repeat(40))});
        let q = json!({"ParallelReminder":"other reminder\n【本机计算】base","InFlight":[{"TaskKey":"TEST","Id":"d".repeat(32),"WaitingReason":"EXTERNAL","SentUtcTicks":(epoch(&r).unwrap()+62135596800)*10000000}]});
        (q, r)
    }
    #[test]
    fn strict_scope_and_dedupe() {
        let (mut q, mut r) = fixture();
        let mut l = Lane::default();
        let text = r["text"].as_str().unwrap().to_owned();
        for s in [
            format!("~~~\n{text}\n~~~"),
            text.replace("TEST ", "TEST2 "),
            format!("{text} anything"),
            text.replace("FIND", "../../OPEN"),
            text.replace("FIND 1", "FIND 0"),
            text.replace(&"a".repeat(40), "a7f2"),
            format!("quote {text}"),
        ] {
            r["text"] = s.into();
            row(&mut l, &q, &r);
        }
        r["text"] = text.into();
        r["role"] = "user".into();
        row(&mut l, &q, &r);
        r["role"] = "assistant".into();
        r["time"] = "2020-05-01 12:34:53".into();
        row(&mut l, &q, &r);
        assert!(l.jobs.is_empty());
        r["time"] = "2020-05-01 12:34:56".into();
        row(&mut l, &q, &r);
        row(&mut l, &q, &r);
        assert_eq!(l.jobs.len(), 1);
        assert!(current(&q, &l.jobs[0]));
        q["InFlight"][0]["Id"] = "c".repeat(32).into();
        assert!(!current(&q, &l.jobs[0]));
    }
    #[test]
    fn routes_have_an_identity_and_do_not_forward_after_task_replacement() {
        let (mut q, mut r) = fixture();
        let mut l = Lane::default();
        let line = r["text"]
            .as_str()
            .unwrap()
            .replace("FIND 1", "PATH 1 NEW ADD UNDO N=0 REDO N=1");
        for invalid in [
            line.replace("ADD", "SAVE"),
            line.replace("NEW ADD", "NEW.ADD"),
            line.replace("N=1", "SETTINGS"),
            line.replace("N=0", "N=-1"),
        ] {
            r["text"] = invalid.into();
            row(&mut l, &q, &r);
        }
        assert!(l.jobs.is_empty());
        for request in [&line, &line, &line.replace("N=1", "HAS_UNDO")] {
            r["text"] = request.clone().into();
            row(&mut l, &q, &r);
        }
        assert_eq!(l.jobs.len(), 2);
        assert_ne!(l.jobs[0].id, l.jobs[1].id);
        assert_eq!(l.jobs[0].name, "PATH.NEW.ADD.UNDO.N=0.REDO.N=1");
        finish(&mut l.jobs[0], "STEPS_OK", "验证");
        assert!(notice(&q, &l).is_some());
        q["InFlight"][0]["Id"] = "c".repeat(32).into();
        assert!(notice(&q, &l).is_none());
    }
    #[test]
    fn only_one_job_per_instance_is_accepted_for_identical_input() {
        let (mut q, r) = fixture();
        let mut l = Lane::default();
        let copy = q["InFlight"][0].clone();
        q["InFlight"].as_array_mut().unwrap().push(copy);
        row(&mut l, &q, &r);
        assert!(
            l.jobs.is_empty(),
            "ambiguous task identity must stop dispatch"
        );
    }
    #[test]
    fn delivery_requires_real_untruncated_record() {
        let (mut q, mut r) = fixture();
        let mut l = Lane::default();
        row(&mut l, &q, &r);
        finish(&mut l.jobs[0], "STEPS_OK", "验证真实点击");
        l.jobs[0].finished = epoch(&r).unwrap();
        let outgoing = notice(&q, &l).unwrap();
        let original = q["ParallelReminder"].clone();
        q["ParallelReminder"] = outgoing.clone().into();
        assert!(notice(&q, &l).is_none());
        r["role"] = "user".into();
        r["text"] = outgoing.split("验证").next().unwrap().into();
        row(&mut l, &q, &r);
        assert_eq!(l.jobs[0].sent, 0);
        r["text"] = outgoing.into();
        row(&mut l, &q, &r);
        assert_eq!(notice(&q, &l).unwrap(), original);
        assert_eq!(l.jobs[0].ack, 0);
        r["role"] = "assistant".into();
        r["text"] = format!("LOCALACK1 {}", l.jobs[0].id).into();
        row(&mut l, &q, &r);
        assert!(l.jobs[0].ack > 0);
    }
    #[test]
    fn queued_result_is_not_cut_for_message_budget() {
        let (mut q, r) = fixture();
        let mut l = Lane::default();
        row(&mut l, &q, &r);
        finish(&mut l.jobs[0], "ENV_ERROR", "测试");
        q["ParallelReminder"] = "文".repeat(3840).into();
        assert!(notice(&q, &l).is_none());
        assert_eq!(l.jobs[0].sent, 0);
    }
    #[test]
    fn may_not_overwrite_existing_inbox() {
        let dir = env::temp_dir().join(format!("ui-receipt-{}", std::process::id()));
        fs::create_dir(&dir).unwrap();
        let f = dir.join("inbox.json");
        write(&f, &json!({"pending":true}), false).unwrap();
        assert!(write(&f, &json!({"pending":false}), false).is_err());
        assert_eq!(read(&f).unwrap()["pending"], true);
        fs::remove_file(f).unwrap();
        fs::remove_dir(dir).unwrap();
    }
}
