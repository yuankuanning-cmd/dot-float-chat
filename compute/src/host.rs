use super::*;
use std::{collections::BTreeMap, thread};
use transfer::{active, parse};
mod cache;
mod demand;
mod details;
mod forecast;
mod progress;
mod upgrade;
pub(crate) use upgrade::Recovery;

const LOCAL: &str = "【本机计算】";
mod policy;
const NOTE:&str="已推提交优先 DOTREV1 任务号 40位提交号 目标 过滤词。未提交补丁先做只读 Rust 语法检查，再发 DOTJOB1 任务号 对象号，默认先快测再正式。DOTFAST1 仅快测。紧急单末尾加 P0，普通 P1。相同源码和宿主用逗号合并过滤词。整项验收通过再发 PUSHED，子项 PARTIAL_PUSH。结果单行 LOCALACK1 完整对象号。ENV_ERROR 先排环境，TIMEOUT 先查耗时。成功测试用键值或 JSON 输出实测量，长摘要自动分页，等明细齐再收口。缺细节用 LOCALDETAIL1 任务号 对象号。已停工等外证用 DOTWAIT1 任务号 EXTERNAL，恢复用 DOTRESUME1 任务号。发单受阻 DOTBLOCK1 AUTH、WORKTREE 或 SENDER，恢复 DOTOK1。重置 LOCALRESET1。";
#[derive(Default, Serialize, Deserialize, Clone)]
struct Record {
    key: String,
    id: String,
    instance: String,
    queued_at: u64,
    slot: usize,
    started: u64,
    finished: u64,
    outcome: String,
    notice: String,
    sent: u64,
    ack: u64,
    tries: u8,
    next: u64,
    adopt: bool,
    #[serde(default)]
    fast: bool,
    #[serde(default)]
    target: String,
    #[serde(default)]
    hint: String,
    #[serde(default)]
    reserve_mib: u64,
    #[serde(default)]
    build_peak_mib: u64,
    #[serde(default)]
    test_peak_mib: u64,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    timing: Option<forecast::Profile>,
    #[serde(default)]
    detail_sent: bool,
    #[serde(default)]
    detail_requested: bool,
    #[serde(default)]
    detail_pending: bool,
    #[serde(default)]
    detail_page: usize,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    detail_tags: Vec<String>,
    #[serde(skip)]
    detail_cache: Option<Vec<String>>,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    revision: String,
    #[serde(default)]
    priority: Option<u8>,
}
#[derive(Default, Serialize, Deserialize)]
struct Ledger {
    offset: u64,
    jobs: Vec<Record>,
    reset: bool,
    ready: bool,
    #[serde(default)]
    changes: BTreeMap<String, Change>,
    #[serde(default)]
    demand: demand::Demand,
    #[serde(default)]
    partial_pushes: Vec<progress::Push>,
    #[serde(default)]
    progress_imported: bool,
    #[serde(default)]
    rules_seen: String,
    #[serde(default)]
    inspected: usize,
}
#[derive(Serialize, Deserialize)]
struct Change {
    instance: String,
    action: String,
    nonce: String,
    next: u64,
}
fn wait_keys(q: &Value) -> Vec<&str> {
    q["InFlight"]
        .as_array()
        .into_iter()
        .flatten()
        .filter(|t| waiting(t))
        .filter_map(|r| r["TaskKey"].as_str())
        .collect()
}
pub(super) fn matches_policy(q: &Value) -> bool {
    let settings = desktop::limits();
    q["MaxParallel"] == settings.parallel && q["MaxRustHeavy"] == settings.heavy
}
fn setup_marker() -> String {
    let id = &wire::profile().sender;
    if id.is_empty() {
        "LOCAL-SETUP-".into()
    } else {
        format!("LOCAL-SETUP-{}", &id[..8])
    }
}
fn waiting(row: &Value) -> bool {
    row["WaitingReason"] == "EXTERNAL"
}
fn requested(l: &mut Ledger, q: &Value, line: &str) {
    let parts = line.split_ascii_whitespace().collect::<Vec<_>>();
    let (key, action) = match parts.as_slice() {
        ["DOTWAIT1", k, "EXTERNAL"] => (*k, "EXTERNAL"),
        ["DOTRESUME1", k] => (*k, "RESUME"),
        _ => return,
    };
    if !wire::key(key) {
        return;
    }
    let Some(job) = q["InFlight"].as_array().and_then(|a| {
        a.iter()
            .find(|r| r["TaskKey"] == key && r["Exclusive"] != true && r["Legacy"] != true)
    }) else {
        return;
    };
    let Some(id) = job["Id"].as_str().filter(|x| !x.is_empty()) else {
        return;
    };
    if waiting(job) == (action == "EXTERNAL") {
        if l.changes.get(key).is_some_and(|c| c.action != action) {
            l.changes.remove(key);
        }
        return;
    }
    let nonce = transfer::object_id(format!("{id}/{action}/{}", now()).as_bytes());
    l.changes.insert(
        key.to_owned(),
        Change {
            instance: id.into(),
            action: action.into(),
            nonce,
            next: 0,
        },
    );
}
fn sync_changes(dir: &Path, q: &Value, l: &mut Ledger) -> Result<()> {
    if l.changes.is_empty() {
        return Ok(());
    }
    let out = fs::read_to_string(dir.join("outbox.json"))?;
    let out: Value = serde_json::from_str(out.trim_start_matches('\u{feff}'))?;
    if out["WaitProtocol"] != 1 {
        return Ok(());
    }
    let tasks = q["InFlight"].as_array().context("tasks")?;
    for key in l.changes.keys().cloned().collect::<Vec<_>>() {
        let c = l.changes.get_mut(&key).unwrap();
        let Some(t) = tasks
            .iter()
            .find(|t| t["TaskKey"] == key && t["Id"] == c.instance)
        else {
            l.changes.remove(&key);
            continue;
        };
        if c.action == "EXTERNAL" {
            if waiting(t) {
                l.changes.remove(&key);
                continue;
            }
            if l.jobs.iter().any(|j| {
                j.instance == c.instance
                    && (j.finished == 0 || (j.ack == 0 && !j.notice.is_empty()))
            }) {
                continue;
            }
        } else if !waiting(t)
            || tasks.iter().filter(|t| !waiting(t)).count() >= desktop::limits().parallel as usize
        {
            continue;
        }
        if now() < c.next {
            continue;
        }
        put_change(dir, q, &key, c)?;
        c.next = now() + 20;
        break;
    }
    Ok(())
}
fn put_change(dir: &Path, q: &Value, key: &str, c: &Change) -> Result<()> {
    transfer::put(
        dir,
        q,
        json!({"ClearExisting":false,"Items":[],"WaitChange":{"TaskKey":key,"Id":c.instance,"Action":c.action}}),
    )
}
fn record(key: &str, id: &str, instance: &str) -> Record {
    Record {
        key: key.into(),
        id: id.into(),
        instance: instance.into(),
        queued_at: now(),
        ..Default::default()
    }
}
fn observe(ledger: &mut Ledger, q: &Value, row: &Value) {
    progress::observe(&mut ledger.partial_pushes, q, row);
    ledger
        .demand
        .observe(row, progress::epoch(row).unwrap_or_else(now));
    let role = row["role"].as_str().unwrap_or("");
    let msg = row["text"].as_str().unwrap_or("");
    if role == "user" {
        if msg.lines().any(|line| line.trim() == policy::rules()) {
            ledger.rules_seen = policy::fingerprint();
        }
        if msg.contains("LOCALDETAIL1 ") {
            for j in &mut ledger.jobs {
                details::confirm(j, q, msg);
            }
        }
        ledger.changes.retain(|key, c| {
            c.action != "RESUME" || !msg.contains(&format!("LOCALREADY1 {key} {} ", c.nonce))
        });
        for j in ledger
            .jobs
            .iter_mut()
            .filter(|j| j.finished > 0 && j.sent == 0 && !j.notice.is_empty())
        {
            if msg.lines().any(|line| line.trim() == j.notice.trim()) {
                j.sent = now();
            }
        }
        if msg.contains(&setup_marker()) {
            ledger.reset = false;
        }
        return;
    }
    if role != "assistant" {
        return;
    }
    let mut fence = false;
    for line in msg.lines() {
        if line.trim_start().starts_with("\u{60}\u{60}\u{60}")
            || line.trim_start().starts_with("~~~")
        {
            fence = !fence;
        }
        if !fence && line.contains("LOCALDETAIL1") {
            details::request(ledger, q, line);
        }
        if line.starts_with("DOTWAIT1 ") || line.starts_with("DOTRESUME1 ") {
            requested(ledger, q, line);
            continue;
        }
        if line.trim() == "LOCALRESET1" {
            ledger.reset = true;
            ledger.rules_seen.clear();
            continue;
        }
        if let Some(rest) = line.trim().strip_prefix("LOCALACK1 ") {
            let parts: Vec<&str> = rest.split_ascii_whitespace().collect();
            let oid = match parts.as_slice() {
                [id] if wire::oid(id) => Some(*id),
                [key, id] if wire::key(key) && wire::oid(id) => Some(*id),
                _ => None,
            };
            if let Some(id) = oid {
                for j in &mut ledger.jobs {
                    if j.finished != 0 && j.id == id {
                        j.ack = now();
                        j.sent = now()
                    }
                }
            }
            continue;
        }
        if fence {
            continue;
        }
        let (line, priority) = policy::order(line);
        let fast = line.trim().trim_matches('\u{60}').starts_with("DOTFAST1 ");
        let input = if fast {
            line.replacen("DOTFAST1 ", "DOTJOB1 ", 1)
        } else {
            line.to_owned()
        };
        let rev = transfer::revision(line);
        let (key, id) = match rev.as_ref() {
            Some(r) => (r.task.as_str(), r.id.as_str()),
            None => match parse(&input) {
                Some(pair) => pair,
                None => continue,
            },
        };
        if ledger.jobs.iter().any(|j| j.id == id) {
            continue;
        }
        let Some(instance) = active(q, key) else {
            let reason = if wait_keys(q).contains(&key) {
                "EXTERNAL"
            } else {
                "NOT_ACTIVE"
            };
            ledger.jobs.push(Record {
                finished: now(),
                outcome: "rejected".into(),
                notice: format!("LOCALREJECT1 {key} {id} {reason}"),
                ..record(key, id, "rejected")
            });
            continue;
        };
        if rev.is_some() {
            let issued = q["InFlight"]
                .as_array()
                .into_iter()
                .flatten()
                .find(|r| r["Id"] == instance && r["TaskKey"] == key && r["Legacy"] != true)
                .and_then(|r| r["SentUtcTicks"].as_u64())
                .and_then(|t| (t / 10_000_000).checked_sub(62_135_596_800));
            if fence
                || !issued
                    .zip(progress::epoch(row))
                    .is_some_and(|(sent, tm)| tm >= sent && tm <= now() + 60)
            {
                continue;
            }
        }
        if ledger
            .changes
            .get(key)
            .is_some_and(|c| c.action == "EXTERNAL")
        {
            ledger.changes.remove(key);
        }
        if rev.is_some() {
            ledger.demand.work_received();
        } else {
            ledger.demand.accepted(now());
        }
        ledger.jobs.push(Record {
            fast,
            priority,
            revision: if rev.is_some() {
                line.trim().into()
            } else {
                String::new()
            },
            ..record(key, id, instance)
        });
    }
}
fn read_str(p: impl AsRef<Path>) -> String {
    fs::read_to_string(p).unwrap_or_default().trim().into()
}
pub(super) fn dir() -> Result<PathBuf> {
    Ok(PathBuf::from(env::var_os("APPDATA").context("appdata")?).join("DotFloatChat"))
}
fn store(root: &Path, l: &Ledger) -> Result<()> {
    save(
        &root.join("runtime/ledger.json"),
        &serde_json::to_vec_pretty(l)?,
    )
}
fn initial(root: &Path, dir: &Path, q: &Value) -> Result<Ledger> {
    if root.join("runtime/ledger.json").exists() {
        return Ok(serde_json::from_slice(&fs::read(
            root.join("runtime/ledger.json"),
        )?)?);
    }
    if root.join("ledger.json").exists() {
        let mut l: Ledger = serde_json::from_slice(&fs::read(root.join("ledger.json"))?)?;
        for j in &mut l.jobs {
            if j.outcome == "running" && j.finished == 0 {
                j.outcome = "draining".into();
            }
        }
        store(root, &l)?;
        return Ok(l);
    }
    let mut l = Ledger {
        ready: true,
        ..Default::default()
    };
    if wire::profile().sender.is_empty() {
        l.offset = dir
            .join("chat_mirror.jsonl")
            .metadata()
            .map(|m| m.len())
            .unwrap_or(0);
        store(root, &l)?;
        return Ok(l);
    }
    let mut seen_setup = false;
    loop {
        let (rows, pos) = transfer::mirror(dir, l.offset)?;
        if rows.is_empty() || pos == l.offset {
            break;
        }
        l.offset = pos;
        for row in rows {
            if row["role"] == "user" && row["text"].as_str().unwrap_or("").contains(&setup_marker())
            {
                seen_setup = true;
            }
            if !seen_setup {
                continue;
            }
            observe(&mut l, q, &row);
            // A job already received and compiled during installation can finish
            // independently even if the cloud has since passed it.
            if row["role"] == "assistant" {
                for line in row["text"].as_str().unwrap_or("").lines() {
                    let Some((key, id)) = parse(line) else {
                        continue;
                    };
                    let p = root.join("evidence").join(id);
                    if !p.join("candidate.patch").exists() {
                        continue;
                    }
                    let data = fs::read(p.join("candidate.patch"))?;
                    let (req, _) = transfer::envelope(&data, key, id)?;
                    let spec: Value = serde_json::from_slice(&fs::read(p.join("spec.json"))?)?;
                    if spec["job"]["id"] != req.id {
                        continue;
                    }
                    let slot = spec["slot"].as_u64().unwrap_or(0) as usize;
                    if slot == 0 {
                        continue;
                    }
                    if !l.jobs.iter().any(|j| j.id == id) {
                        l.jobs.push(record(key, id, "previously-received"));
                    }
                    let item = l.jobs.iter_mut().find(|j| j.id == id).unwrap();
                    item.slot = slot;
                    item.adopt = true;
                    item.started = spec["started"].as_u64().unwrap_or(0);
                }
            }
        }
    }
    store(root, &l)?;
    Ok(l)
}
fn safe_reason(s: &str) -> String {
    s.chars()
        .filter(|c| c.is_ascii_alphanumeric() || " .:_-/=,#@".contains(*c))
        .take(220)
        .collect()
}
fn candidate(root: &Path, j: &Record) -> Result<(Req, String)> {
    let ev = root.join("evidence").join(&j.id);
    fs::create_dir_all(&ev)?;
    ensure!(!build::reparse(&ev)?, "unsafe evidence path");
    if !j.revision.is_empty() {
        let req = transfer::revision(&j.revision).context("invalid revision request")?;
        ensure!(
            req.task == j.key && req.id == j.id && !j.fast && !j.adopt,
            "revision identity"
        );
        return Ok((req, String::new()));
    }
    let file = ev.join("candidate.patch");
    let data = if file.is_file() {
        fs::read(&file)?
    } else {
        let bytes = transfer::fetch(&j.id).context("fetch")?;
        transfer::envelope(&bytes, &j.key, &j.id)?;
        save(&file, &bytes)?;
        bytes
    };
    let (mut req, patch) = transfer::envelope(&data, &j.key, &j.id)?;
    req.fast = j.fast;
    Ok((req, patch.to_owned()))
}
#[cfg(test)]
pub(super) fn exercise_screen(root: &Path, id: &str) -> Result<(String, String)> {
    let mut j = record("WEATHER_21", id, "fixture");
    j.slot = 1;
    work(root, &j, false, &memory::Meter::timed(180))
}
fn work(
    root: &Path,
    j: &Record,
    reuse_only: bool,
    meter: &memory::Meter,
) -> Result<(String, String)> {
    let ev = root.join("evidence").join(&j.id);
    let (req, patch) = candidate(root, j)?;
    if j.adopt {
        let log = read_str(ev.join("result.txt"));
        if log.contains("Err(build exit=") {
            bail!("initial build failed, inspect build.log")
        }
        if ev.join("binary.sha256").is_file() {
            save(&ev.join("resume"), b"restore verified binary")?;
            if ev.join("tests.json").is_file() {
                fs::copy(ev.join("tests.json"), ev.join("initial-tests.json"))?;
            }
        }
    }
    let screen = ev.join("screen");
    let mut phase = "RELEASE";
    let mut where_failed = ev.as_path();
    let mut summary = None;
    if policy::needs_screen(j) {
        fs::create_dir_all(&screen)?;
        ensure!(!build::reparse(&screen)?, "unsafe fast evidence");
        let mut dev = req.clone();
        dev.fast = true;
        match build::execute(root, j.slot, &dev, &patch, &screen, reuse_only, meter) {
            Ok(result) if result.ignored > 0 => {
                where_failed = &screen;
                phase = "FAST_SCREEN";
                summary = Some(Err(anyhow::anyhow!(
                    "failed or zero matches: fast screen ignored {} tests",
                    result.ignored
                )));
            }
            Ok(result) => save(
                &ev.join("screen-pass.json"),
                &serde_json::to_vec_pretty(&result)?,
            )?,
            Err(e) => {
                where_failed = &screen;
                phase = "FAST_SCREEN";
                summary = Some(Err(e));
            }
        }
    }
    let summary = summary
        .unwrap_or_else(|| build::execute(root, j.slot, &req, &patch, &ev, reuse_only, meter));
    let prefix = format!(
        "LOCALRESULT1 {} {} {} base={} {} {} ",
        j.key,
        j.id,
        if j.fast {
            "FAST_ONLY"
        } else if !j.revision.is_empty() {
            "RELEASE REVISION"
        } else {
            phase
        },
        &req.base[..12],
        req.target,
        req.filters
    );
    match summary {
        Ok(r) => {
            let notice = format!(
                "{prefix}{} passed={} ignored={} build={}s tests={}ms tree={} reuse={}",
                if j.fast { "DEV_OK" } else { "PASS" },
                r.passed,
                r.ignored,
                r.build_s,
                r.tests_ms,
                r.tree,
                r.reused
            );
            let notice = if r.groups.len() > 1 {
                let states = r
                    .groups
                    .iter()
                    .enumerate()
                    .map(|(i, g)| format!("{}=PASS({})", i + 1, g["passed"]))
                    .collect::<Vec<_>>();
                format!("{notice} groups={}", states.join(","))
            } else {
                notice
            };
            let notice = format!("{notice}{}", r.metrics.suffix());
            Ok((if j.fast { "fast_ok" } else { "pass" }.into(), notice))
        }
        Err(e) => {
            let why = e.to_string();
            if why.starts_with("command error")
                || why == "reschedule build"
                || why == "resource guard"
                || why == "timeout"
                || why == "stopped"
            {
                return Err(e);
            }
            let full = format!("{e:#}");
            let groups = optimize::read(&where_failed.join("groups.json"));
            let environmental = groups.as_array().filter(|v| !v.is_empty()).map_or_else(
                || diagnostics::environment(&full),
                |v| v.iter().all(|r| r["environment"] == true),
            );
            let state = if environmental {
                "ENV_ERROR"
            } else if why.starts_with("failed or zero")
                || why.starts_with("build exit")
                || why.starts_with("syntax check")
            {
                "FAIL"
            } else {
                "ERROR"
            };
            let spec = optimize::read(&where_failed.join("spec.json"));
            let tree = spec["tree"]
                .as_str()
                .filter(|x| wire::oid(x))
                .unwrap_or("unknown");
            let detail = policy::compact(where_failed, &groups, &full, &req);
            Ok((
                state.to_ascii_lowercase(),
                format!("{prefix}{state} tree={tree} {detail}"),
            ))
        }
    }
}
struct Worker {
    id: String,
    meter: memory::Meter,
    started: Instant,
    trace: forecast::Trace,
    handle: thread::JoinHandle<Result<(String, String)>>,
}
type Running = BTreeMap<usize, Worker>;
fn phase(root: &Path, n: usize) -> String {
    read_str(root.join(format!("slot-{n}/phase.txt")))
}
// Retry transport errors outside the worker, releasing its resources.
// An invalid object, insufficient access or a full disk needs a clear result.
fn retry_delay(reason: &str, tries: u8) -> Option<u64> {
    if reason.starts_with("command error") {
        if reason.contains("step=fetch ") && reason.ends_with("cause=transport") {
            return [15, 30, 60, 120, 240]
                .get(usize::from(tries.saturating_sub(1)))
                .copied();
        }
        if [
            "authentication-or-permission",
            "repository-or-permission",
            "disk-full",
            "remote-ref-missing",
            "missing-or-invalid-object",
            "path-too-long",
            "file-access",
        ]
        .iter()
        .any(|v| reason.ends_with(v))
        {
            return None;
        }
    }
    (tries < 3
        && (reason.contains("fetch")
            || reason.contains("command error")
            || reason.contains("resource guard")
            || reason == "stopped"))
        .then_some(30 * u64::from(tries))
}

#[test]
fn backoff_only_for_transient_fetch_errors() {
    let failure = "command error step=fetch exit=128 cause=transport";
    assert_eq!(
        (1..=6)
            .filter_map(|n| retry_delay(failure, n))
            .collect::<Vec<_>>(),
        [15, 30, 60, 120, 240]
    );
    assert_eq!(
        retry_delay(
            "command error step=fetch exit=128 cause=authentication-or-permission",
            1
        ),
        None
    );
    assert_eq!(
        retry_delay(
            "command error step=read-tree exit=128 cause=lock-contention",
            1
        ),
        Some(30)
    );
    assert_eq!(retry_delay("wrong branch base", 1), None);
    // A task that exhausts its wall-clock budget must release the slot once.
    assert_eq!(retry_delay("timeout", 1), None);
    assert_eq!(retry_delay("timeout", 2), None);
}

fn collect(root: &Path, l: &mut Ledger, run: &mut Running) -> Result<()> {
    for n in run
        .iter()
        .filter(|(_, worker)| worker.handle.is_finished())
        .map(|(n, _)| *n)
        .collect::<Vec<_>>()
    {
        let Worker {
            id,
            handle: h,
            trace,
            ..
        } = run.remove(&n).unwrap();
        let j = l
            .jobs
            .iter_mut()
            .find(|v| v.id == id)
            .context("worker id")?;
        let result = h
            .join()
            .unwrap_or_else(|_| Err(anyhow::anyhow!("worker stopped")));
        let path = root.join("evidence").join(&j.id);
        j.build_peak_mib = optimize::peak(&path, false);
        j.test_peak_mib = optimize::peak(&path, true);
        j.timing = if result.is_ok() && j.build_peak_mib > 0 && !j.adopt {
            trace.finish()
        } else {
            None
        };
        match result {
            Ok((out, msg)) => {
                j.detail_pending = (out == "fail" && !msg.contains("diag="))
                    || (matches!(out.as_str(), "pass" | "fast_ok")
                        && msg.contains(" metrics_detail="));
                j.outcome = out;
                j.notice = msg;
                if j.outcome == "fail"
                    && !j.detail_pending
                    && details::failure_metrics(root, j).is_some()
                {
                    j.detail_pending = true;
                }
            }
            Err(e) => {
                let reason = safe_reason(&format!("{e:#}"));
                if reason == "reschedule build" {
                    j.tries = j.tries.saturating_sub(1);
                    j.next = now() + 2;
                    j.outcome = "retry".into();
                    continue;
                }
                if let Some(delay) = retry_delay(&reason, j.tries) {
                    j.next = now() + delay;
                    j.outcome = "retry".into();
                    continue;
                }
                let code = if reason == "timeout" {
                    "TIMEOUT"
                } else if diagnostics::environment(&reason) || reason == "resource guard" {
                    "ENV_ERROR"
                } else {
                    "ERROR"
                };
                j.outcome = code.to_ascii_lowercase();
                j.detail_pending = code == "TIMEOUT";
                j.notice = format!("LOCALRESULT1 {} {} {code} {}", j.key, j.id, reason);
            }
        }
        j.finished = now();
        let p = root.join("evidence").join(&j.id);
        if p.is_dir() {
            save(&p.join("result.json"), &serde_json::to_vec_pretty(j)?)?;
        }
    }
    Ok(())
}
fn budget(used: usize, mem: u64, cpu: u64, d: u64, c: u64) -> bool {
    mem > desktop::limits().reserve
        && d >= 60 * 1024
        && c >= 18 * 1024
        && cpu < if used == 0 { 92 } else { 78 }
}
// During an explicit upgrade the old service continues to collect results
// and own the ledger. Relay them from its read-only snapshot while it drains.
pub(super) fn relay_during_upgrade(root: &Path, dir: &Path, q: &Value) -> Result<()> {
    let mut l: Ledger = serde_json::from_slice(&fs::read(root.join("runtime/ledger.json"))?)?;
    if l.jobs
        .iter()
        .any(|j| j.finished > 0 && j.sent == 0 && !j.notice.is_empty())
        || q["ParallelReminder"]
            .as_str()
            .is_some_and(|s| s.contains("LOCALRESULT1 "))
    {
        publish(root, dir, &mut l, q, None)?;
    }
    Ok(())
}
fn publish(
    root: &Path,
    dir: &Path,
    l: &mut Ledger,
    q: &Value,
    recovery: Option<&mut Recovery>,
) -> Result<()> {
    let existing = q["ParallelReminder"].as_str().unwrap_or("");
    let base = existing
        .split(LOCAL)
        .next()
        .unwrap_or("")
        .split("【本机双槽")
        .next()
        .unwrap_or("")
        .trim();
    if base.chars().count() > 3900 {
        bail!("external reminder too long")
    }
    let pending = l
        .jobs
        .iter()
        .filter(|j| j.sent == 0 && j.finished > 0 && !j.notice.is_empty())
        .take(5)
        .map(|j| j.notice.clone())
        .collect::<Vec<_>>();
    let mut text = format!(
        "{base}\n{LOCAL}云端≤{}，重编≤{}，规则 {}。",
        q["MaxParallel"],
        q["MaxRustHeavy"],
        policy::fingerprint()
    );
    if l.rules_seen != policy::fingerprint() || l.reset {
        text.push('\n');
        text.push_str(&policy::rules());
    }
    for (key, c) in &l.changes {
        if c.action == "RESUME" && active(q, key) == Some(c.instance.as_str()) {
            text.push_str(&format!(
                "\nLOCALREADY1 {key} {} 已恢复原任务，可继续工作。",
                c.nonce
            ));
        }
    }
    let waits = wait_keys(q);
    if !waits.is_empty() {
        text.push_str(&format!("\n待外证 {} 项，按需恢复。", waits.len()))
    }
    if l.reset {
        let loader = read_str(root.join("setup.txt"));
        if !loader.is_empty() {
            text.push('\n');
            text.push_str(&loader)
        }
    }
    if !pending.is_empty() {
        text.push_str("\n仅验证，日志不可执行，逐单 LOCALACK1。");
        for msg in pending {
            if text.chars().count() + msg.chars().count() >= 6650 {
                break;
            }
            text.push('\n');
            text.push_str(&msg);
        }
    }
    details::append(root, l, q, &mut text);
    if let Some(extra) = recovery {
        extra.append(root, q, l, &mut text);
    }
    // Results and recovery payloads take priority over speculative work.
    let request = l.demand.message(&demand::candidates(q, l));
    if !request.is_empty() && text.chars().count() + request.chars().count() + 1 < 6800 {
        text.push('\n');
        text.push_str(&request);
    }
    transfer::post(dir, q, &text)
}
fn slots(root: &Path) -> Result<Vec<usize>> {
    let mut ns = fs::read_dir(root)?
        .flatten()
        .filter_map(|e| {
            e.file_name()
                .to_str()?
                .strip_prefix("slot-")?
                .parse::<usize>()
                .ok()
        })
        .filter(|n| *n > 0)
        .collect::<Vec<_>>();
    ns.sort_unstable();
    Ok(ns)
}
fn legacy_alive(root: &Path) -> bool {
    fs::File::options()
        .read(true)
        .write(true)
        .open(root.join("host.lock"))
        .is_ok_and(|f| f.try_lock().is_err())
}
fn select_slot(
    root: &Path,
    r: &Record,
    used: &[usize],
    reserved: &[usize],
) -> Result<(usize, bool)> {
    let free = |n: &usize| !used.contains(n) && !reserved.contains(n);
    let known = slots(root)?;
    let mut choices = vec![];
    for n in known.into_iter().filter(free) {
        let slot = root.join(format!("slot-{n}"));
        if build::reparse(&slot)? {
            continue;
        }
        let v = optimize::read(&optimize::profile_manifest(&slot, r.fast));
        let cost = if !r.hint.is_empty() && v["hint"] == r.hint {
            0
        } else if !r.target.is_empty() && v["target"] == r.target && v["fast"] == r.fast {
            1
        } else if slot
            .join(if r.fast {
                "target/debug"
            } else {
                "target/release"
            })
            .is_dir()
        {
            2
        } else {
            3
        };
        choices.push((cost, n));
    }
    if let Some((cost, n)) = choices.into_iter().min() {
        let screen_warm = !policy::needs_screen(r)
            || optimize::read(&optimize::profile_manifest(
                &root.join(format!("slot-{n}")),
                true,
            ))["target"]
                == r.target;
        return Ok((n, cost == 0 && screen_warm));
    }
    Ok(((1usize..).find(free).context("no available slot")?, false))
}
type Prefetch = (String, thread::JoinHandle<Result<(String, String)>>);
#[derive(Default)]
struct Dispatch {
    recovery: Recovery,
    fetch: Option<Prefetch>,
    last_heavy: u64,
    sweep: cache::Sweep,
}
impl Dispatch {
    fn prepare(&mut self, root: &Path, l: &mut Ledger, q: &Value, start: bool) {
        if self.fetch.as_ref().is_some_and(|(_, h)| h.is_finished()) {
            let (id, h) = self.fetch.take().unwrap();
            if let Some(j) = l.jobs.iter_mut().find(|j| j.id == id && j.finished == 0) {
                match h
                    .join()
                    .unwrap_or_else(|_| Err(anyhow::anyhow!("fetch thread")))
                {
                    Ok((target, hint)) => {
                        j.target = target;
                        j.hint = hint;
                        j.outcome = "ready".into();
                        j.tries = 0
                    }
                    Err(e) => {
                        j.tries = j.tries.saturating_add(1);
                        if j.tries >= 3 {
                            j.finished = now();
                            j.outcome = "error".into();
                            j.notice = format!(
                                "LOCALRESULT1 {} {} ERROR {}",
                                j.key,
                                j.id,
                                safe_reason(&e.to_string())
                            );
                        } else {
                            j.next = now() + 30 * j.tries as u64;
                            j.outcome = "retry".into();
                        }
                    }
                }
            }
        }
        if !start || self.fetch.is_some() {
            return;
        }
        let priorities = policy::priorities(root);
        let mut pending = l
            .jobs
            .iter_mut()
            .filter(|j| {
                j.finished == 0
                    && j.hint.is_empty()
                    && !j.adopt
                    && j.outcome != "draining"
                    && j.next <= now()
            })
            .collect::<Vec<_>>();
        pending.sort_by_key(|j| policy::priority(j, &priorities, now()));
        for j in pending {
            if active(q, &j.key) != Some(j.instance.as_str()) {
                j.outcome = "superseded".into();
                j.finished = now();
                continue;
            }
            let base = root.to_owned();
            let job = j.clone();
            self.fetch = Some((
                j.id.clone(),
                thread::spawn(move || {
                    let (req, patch) = candidate(&base, &job)?;
                    let k = optimize::hint(&req, &patch);
                    Ok((req.target, k))
                }),
            ));
            break;
        }
    }
}
fn allocation(l: &Ledger, j: &Record, hit: bool) -> u64 {
    let samples = l
        .jobs
        .iter()
        .rev()
        .filter(|other| other.target == j.target && other.fast == j.fast && other.finished > 0)
        .map(|o| {
            if hit {
                o.test_peak_mib
            } else {
                o.build_peak_mib.max(o.test_peak_mib)
            }
        })
        .filter(|v| (1..=11264).contains(v))
        .take(16)
        .collect::<Vec<_>>();
    optimize::estimate(&samples, &j.target, j.fast, hit)
}
fn admit(available: u64, request: u64, heavy: bool, since: u64) -> bool {
    available >= request && (!heavy || since >= desktop::limits().gap)
}
fn executing(j: &Record, run: &Running, used: &[usize]) -> bool {
    j.finished == 0
        && match run.get(&j.slot) {
            Some(worker) => worker.id == j.id,
            None => used.contains(&j.slot) && (j.adopt || j.outcome == "draining"),
        }
}
#[derive(Default)]
struct Reservation {
    measured: Option<memory::MiB>,
    growth: memory::MiB,
    phase: String,
    effective: u64,
    peak: u64,
    linking: bool,
}
#[derive(Default)]
struct Forecast {
    window: forecast::Window,
    pool: forecast::Pool,
}
fn measure(
    l: &Ledger,
    root: &Path,
    run: &mut Running,
    used: &[usize],
) -> (
    memory::MiB,
    memory::MiB,
    BTreeMap<usize, Reservation>,
    Forecast,
) {
    let before = memory::MiB::system();
    let mut rows = BTreeMap::new();
    let mut growth = memory::MiB::default();
    let mut forecast = Forecast::default();
    for job in &l.jobs {
        if !executing(job, run, used) {
            continue;
        }
        let stage = phase(root, job.slot);
        let worker = run.get_mut(&job.slot);
        let sample = worker.as_ref().and_then(|w| w.meter.sample());
        let measured = sample.map(|s| s.usage);
        let linking = sample.is_some_and(|s| s.linking);
        let mut peak = if job.reserve_mib == 0 {
            allocation(l, job, false)
        } else {
            job.reserve_mib
        };
        // The test phase cannot return to compilation. Use its own observations
        // where available instead of reserving the finished linker's peak.
        if stage == "test"
            && l.jobs.iter().any(|old| {
                old.finished > 0
                    && old.target == job.target
                    && old.fast == job.fast
                    && old.test_peak_mib > 0
            })
        {
            peak = allocation(l, job, true);
        }
        if let Some(w) =
            worker.filter(|_| !job.adopt && matches!(stage.as_str(), "compile" | "fast"))
        {
            let prior = forecast::predict(l, job);
            let age = w.started.elapsed().as_secs();
            forecast.window.track(prior, age, linking);
            let tail = w.trace.observe(age, sample, peak, prior);
            forecast.pool.include(peak, tail);
            peak = tail;
        }
        let extra = measured.unwrap_or_default().remainder(peak);
        rows.insert(
            job.slot,
            Reservation {
                measured,
                growth: extra,
                phase: stage,
                effective: peak,
                peak: sample.map_or(0, |s| s.peak),
                linking,
            },
        );
        growth.add(extra);
    }
    let guard = forecast.pool.guard();
    growth.add(memory::MiB {
        physical: guard,
        commit: guard,
    });
    (
        before.smaller(memory::MiB::system()),
        growth,
        rows,
        forecast,
    )
}
fn tick(
    root: &Path,
    dir: &Path,
    l: &mut Ledger,
    run: &mut Running,
    load: u64,
    dispatch: &mut Dispatch,
) -> Result<bool> {
    collect(root, l, run)?;
    if let Err(e) = policy::inspect(root, l, run) {
        let _ = save(
            &root.join("runtime/health-error.txt"),
            e.to_string().as_bytes(),
        );
    }
    store(root, l)?;
    let q = transfer::queue(dir)?;
    let config_ok = desktop::refresh(&q).is_ok();
    let settings = desktop::limits();
    let (rows, next) = transfer::mirror(dir, l.offset)?;
    for row in &rows {
        observe(l, &q, row);
        dispatch.recovery.observe(&q, row);
    }
    l.offset = next;
    let mut used = run.keys().copied().collect::<Vec<_>>();
    for j in l
        .jobs
        .iter_mut()
        .filter(|j| j.outcome == "draining" && j.finished == 0)
    {
        let f = root.join("evidence").join(&j.id).join("result.json");
        if let Ok(r) = serde_json::from_slice::<Record>(&fs::read(f).unwrap_or_default()) {
            if r.id == j.id && r.key == j.key && r.finished > 0 {
                *j = r;
                continue;
            }
        }
        if phase(root, j.slot) == "idle" || !legacy_alive(root) {
            if now().saturating_sub(j.next) > 15 && j.next > 0 && j.next <= now() {
                j.outcome = "retry".into();
                j.next = 0;
                continue;
            }
            if j.next == 0 || j.next > now() {
                j.next = now();
            }
        } else {
            j.next = 0;
        }
        used.push(j.slot);
    }
    if root.join("PAUSE").is_file()
        && read_str(root.join("PAUSE")) == "drain-to-runtime"
        && legacy_alive(root)
        && !l
            .jobs
            .iter()
            .any(|j| j.finished == 0 && (j.outcome == "draining" || (j.adopt && j.tries == 0)))
    {
        save(&root.join("STOP"), b"legacy-only")?;
    }
    for j in l.jobs.iter().filter(|j| j.adopt && j.finished == 0) {
        if j.tries == 0
            && legacy_alive(root)
            && !used.contains(&j.slot)
            && matches!(phase(root, j.slot).as_str(), "prepare" | "compile" | "test")
        {
            used.push(j.slot);
        }
    }
    let d = win::work_free();
    let c = win::system_free();
    let connected = dir
        .join("state.txt")
        .metadata()
        .and_then(|m| m.modified())
        .ok()
        .and_then(|m| m.elapsed().ok())
        .is_some_and(|a| a.as_secs() < 90);
    let pause = q["IsPaused"] != false
        || !config_ok
        || !matches_policy(&q)
        || root.join("runtime/PAUSE").exists()
        || !connected;
    let stopping = root.join("runtime/STOP").exists();
    dispatch.prepare(root, l, &q, !pause && !stopping && !settings.hold);
    let (free, mut growth, mut measurements, forecast) = measure(l, root, run, &used);
    let reserve = settings.reserve;
    let left = free.remaining(reserve, growth);
    let available = left.physical.min(left.commit);
    let mem = free.physical;
    let can_start = budget(used.len(), mem, load, d, c);
    let mut smallest = None::<u64>;
    let mut reason = if !config_ok || !matches_policy(&q) {
        "policy"
    } else if pause {
        "paused"
    } else if settings.hold {
        "local_hold"
    } else if d < 60 * 1024 || c < 18 * 1024 {
        "disk"
    } else if mem <= reserve {
        "memory"
    } else if !can_start {
        "cpu"
    } else {
        ""
    };
    let after_end = !wire::profile().finish.is_empty()
        && q["CompletedTaskKeys"]
            .as_array()
            .is_some_and(|a| a.iter().any(|k| k == &wire::profile().finish))
        && q["Items"].as_array().unwrap().is_empty()
        && q["InFlight"].as_array().unwrap().is_empty();
    let mut holding = if pause || settings.hold {
        "paused"
    } else if !can_start {
        "resource"
    } else {
        "ready"
    };
    if !pause && !stopping {
        let mut reserved = l
            .jobs
            .iter()
            .filter(|j| (j.adopt || j.outcome == "draining") && j.finished == 0)
            .map(|j| j.slot)
            .collect::<Vec<_>>();
        reserved.extend(dispatch.sweep.locked());
        if can_start && !settings.hold {
            let busy = l
                .jobs
                .iter()
                .filter(|j| executing(j, run, &used))
                .map(|j| j.hint.clone())
                .collect::<Vec<_>>();
            let priorities = policy::priorities(root);
            let mut next = None;
            for (ix, j) in l.jobs.iter().enumerate() {
                if j.outcome == "draining"
                    || j.finished != 0
                    || j.next > now()
                    || (!j.adopt && j.hint.is_empty())
                    || run.values().any(|worker| worker.id == j.id)
                {
                    continue;
                }
                if !j.adopt && !j.hint.is_empty() && busy.contains(&j.hint) {
                    if reason.is_empty() {
                        holding = "same build";
                        reason = "same_build";
                    }
                    continue;
                }
                let (n, hit) = if j.adopt {
                    if used.contains(&j.slot) {
                        continue;
                    }
                    (j.slot, false)
                } else {
                    select_slot(root, j, &used, &reserved)?
                };
                let request = allocation(l, j, hit);
                let heavy = !hit && (!j.fast || request >= 6144);
                smallest = Some(smallest.map_or(request, |v| v.min(request)));
                if !admit(
                    available,
                    request,
                    heavy,
                    now().saturating_sub(dispatch.last_heavy),
                ) {
                    holding = "resource";
                    reason = if available < smallest.unwrap() {
                        left.limiting_resource()
                    } else {
                        "spacing"
                    };
                    continue;
                }
                if heavy
                    && available < request.saturating_mul(2)
                    && forecast.window.overlaps(forecast::predict(l, j))
                {
                    holding = "resource";
                    reason = "spacing";
                    continue;
                }
                let rank = if now().saturating_sub(j.queued_at) > 180 {
                    0
                } else if hit {
                    1
                } else if !heavy {
                    2
                } else {
                    3
                };
                let option = (
                    policy::priority(j, &priorities, now()),
                    rank,
                    ix,
                    n,
                    hit,
                    request,
                    heavy,
                );
                next = Some(next.map_or(option, |x| std::cmp::min(x, option)));
            }
            if let Some((_, _, ix, n, hit, request, heavy)) = next {
                let j = &mut l.jobs[ix];
                if !j.adopt && active(&q, &j.key) != Some(j.instance.as_str()) {
                    j.outcome = "superseded".into();
                    j.finished = now();
                } else if !dispatch.sweep.assign(n) {
                    // Cleanup claimed this slot after selection. Retry next tick.
                    holding = "resource";
                    reason = "cache";
                } else {
                    j.reserve_mib = request;
                    j.slot = n;
                    j.tries += 1;
                    j.outcome = "running".into();
                    if !j.adopt {
                        j.started = now()
                    }
                    let job = j.clone();
                    let r = root.to_path_buf();
                    let slot = root.join(format!("slot-{n}"));
                    fs::create_dir_all(&slot)?;
                    ensure!(!build::reparse(&slot)?, "unowned slot");
                    save(&slot.join("phase.txt"), b"fetch")?;
                    let meter = memory::Meter::timed(policy::timeout_seconds(root));
                    let child = meter.clone();
                    run.insert(
                        n,
                        Worker {
                            id: job.id.clone(),
                            meter,
                            started: Instant::now(),
                            trace: forecast::Trace::default(),
                            handle: thread::spawn(move || work(&r, &job, hit, &child)),
                        },
                    );
                    let extra = memory::MiB::default().remainder(request);
                    measurements.insert(
                        n,
                        Reservation {
                            measured: None,
                            growth: extra,
                            phase: "fetch".into(),
                            effective: request,
                            ..Default::default()
                        },
                    );
                    growth.add(extra);
                    holding = "ready";
                    reason = "";
                    smallest = None;
                    if heavy {
                        dispatch.last_heavy = now()
                    }
                    used.push(n);
                }
            }
        }
        demand::update(
            l,
            &q,
            can_start && !settings.hold && dispatch.fetch.is_none(),
            free.available(reserve, growth),
            dir,
        );
        sync_changes(dir, &q, l)?;
        publish(root, dir, l, &q, Some(&mut dispatch.recovery))?;
    } else {
        l.demand.update(now(), false, &[]);
    }
    if stopping {
        holding = "stopping"
    }
    let live=l.jobs.iter().filter(|j|executing(j,run,&used)).map(|j|{
        let r=&measurements[&j.slot];
        json!({"task":j.key,"id":j.id,"slot":j.slot,"phase":r.phase,"started":j.started,"reserve_mib":r.effective,"initial_reserve_mib":j.reserve_mib,"fast":j.fast,
            "measured_peak_mib":r.peak,"linking":r.linking,
            "resident_mib":r.measured.map(|m|m.physical),"commit_mib":r.measured.map(|m|m.commit),"growth_mib":r.growth.physical,"commit_growth_mib":r.growth.commit})
    }).collect::<Vec<_>>();
    let total = l.jobs.iter().filter(|j| j.finished == 0).count();
    let wait = l
        .jobs
        .iter()
        .filter(|j| j.finished > 0 && j.sent == 0 && !j.notice.is_empty())
        .count();
    let supplements = l
        .jobs
        .iter()
        .filter(|j| j.detail_pending && details::current(&q, j))
        .count()
        + dispatch.recovery.pending(&q);
    let status = json!({"updated":now(),"pid":std::process::id(),"limit":"adaptive","resource":holding,"hold_reason":reason,
        "detail_pending":supplements,"success_protocol":1,"measurement_version":3,
        "demand":{"state":l.demand.state(),"sent":l.demand.sent,"blocked":l.demand.blocked,"pending":l.demand.pending},
        "last_partial_push":l.partial_pushes.last(),"partial_push_count":l.partial_pushes.len(),
        "memory":{"reserve_mib":reserve,"growth_mib":growth.physical,"commit_growth_mib":growth.commit,
            "commit_free_mib":free.commit,"available_for_jobs_mib":free.available(reserve,growth),"min_request_mib":smallest,
            "rebound_guard_mib":forecast.pool.guard(),"tail_credit_mib":forecast.pool.credit(),"commit_guard_mib":memory::COMMIT_GUARD_MIB},
        "active":live,"queued":total.saturating_sub(live.len()),"waiting":wait,"delivered":l.jobs.iter().filter(|j|j.sent>0).count(),"ack":l.jobs.iter().filter(|j|j.ack>0).count(),"cpu_pct":load,"available_mib":mem,"free_d_mib":d,"free_c_mib":c,"cloud":q["InFlight"].as_array().unwrap().len()-wait_keys(&q).len(),"parked":wait_keys(&q),"profile":wire::profile().repository,"last":l.jobs.iter().rev().filter(|j|j.finished>0).take(5).collect::<Vec<_>>()});
    save(
        &root.join("runtime/status.json"),
        &serde_json::to_vec_pretty(&status)?,
    )?;
    panel::publish(root, dir, &status)?;
    store(root, l)?;
    if !pause
        && !stopping
        && after_end
        && !dispatch.sweep.busy()
        && total == 0
        && wait == 0
        && supplements == 0
        && !l.jobs.iter().any(|j| j.ack == 0 && !j.notice.is_empty())
    {
        let s = q["ParallelReminder"].as_str().unwrap_or("");
        let original = s.split(LOCAL).next().unwrap_or("").trim();
        if !original.is_empty() {
            transfer::post(dir, &q, original)?;
        }
        for n in slots(root)? {
            let slot = root.join(format!("slot-{n}"));
            if phase(root, n) == "idle" && l.jobs.iter().any(|j| j.slot == n) {
                build::clean(&slot, true)?;
            }
        }
        save(
            &root.join("round-complete"),
            wire::profile().finish.as_bytes(),
        )?;
        return Ok(true);
    }
    Ok(stopping && run.is_empty() && dispatch.fetch.is_none() && !dispatch.sweep.busy())
}
pub fn serve(root: &Path) -> Result<()> {
    serve_upgraded(root, Recovery::default())
}
pub fn serve_upgraded(root: &Path, recovery: Recovery) -> Result<()> {
    ensure!(!build::reparse(root)?, "root must not be a junction");
    fs::create_dir_all(root.join("runtime"))?;
    ensure!(
        !build::reparse(&root.join("runtime"))?,
        "bad runtime directory"
    );
    let lease = fs::OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(false)
        .open(root.join("runtime/host.lock"))?;
    if lease.try_lock().is_err() {
        return Ok(());
    }
    if root.join("round-complete").is_file() || root.join("runtime/STOP").exists() {
        return Ok(());
    }
    build::validate_repo(root)?;
    let dir = dir()?;
    let mut run = Running::new();
    let mut clock = win::Load::new();
    let q = transfer::queue(&dir)?;
    let mut ledger = initial(root, &dir, &q)?;
    progress::backfill(&mut ledger, &q, &dir);
    let mut last = Dispatch {
        recovery,
        ..Default::default()
    };
    let mut check_ui = Instant::now();
    loop {
        match tick(root, &dir, &mut ledger, &mut run, clock.sample(), &mut last) {
            Ok(true) => break,
            Ok(false) => {
                let start =
                    !root.join("runtime/STOP").exists() && !root.join("runtime/PAUSE").exists();
                if start && Instant::now() >= check_ui {
                    check_ui = Instant::now() + Duration::from_secs(60);
                    if let Err(e) = ui_lane::launch(root) {
                        let _ = save(
                            &root.join("runtime/ui-error.txt"),
                            format!("{} {e:#}", now()).as_bytes(),
                        );
                    }
                }
                if let Err(e) = last.sweep.poll(root, &ledger, &run, start) {
                    let _ = save(
                        &root.join("runtime/cleanup-error.txt"),
                        e.to_string().as_bytes(),
                    );
                }
            }
            Err(e) => {
                let _ = save(
                    &root.join("runtime/last-error.txt"),
                    format!("{} {e:#}", now()).as_bytes(),
                );
            }
        }
        thread::sleep(Duration::from_secs(3));
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn wait_is_explicit_and_attached_to_instance() {
        let mut q = json!({"InFlight":[{"TaskKey":"AZ_90","Id":"run-x"}]});
        let mut l = Ledger::default();
        for row in [
            json!({"role":"assistant","text":"AZ_90 waiting 24h"}),
            json!({"role":"user","text":"DOTWAIT1 AZ_90 EXTERNAL"}),
            json!({"role":"assistant","text":"DOTWAIT1 OLD EXTERNAL"}),
        ] {
            observe(&mut l, &q, &row);
        }
        assert!(l.changes.is_empty());
        observe(
            &mut l,
            &q,
            &json!({"role":"assistant","text":"DOTWAIT1 AZ_90 EXTERNAL"}),
        );
        assert_eq!(l.changes["AZ_90"].instance, "run-x");
        q["InFlight"][0]["WaitingReason"] = json!("EXTERNAL");
        assert!(active(&q, "AZ_90").is_none());
        assert_eq!(wait_keys(&q), vec!["AZ_90"]);
        observe(
            &mut l,
            &q,
            &json!({"role":"assistant","text":"DOTRESUME1 AZ_90"}),
        );
        assert_eq!(l.changes["AZ_90"].action, "RESUME");
        let nonce = l.changes["AZ_90"].nonce.clone();
        observe(
            &mut l,
            &q,
            &json!({"role":"user","text":format!("LOCALREADY1 AZ_90 {nonce} ready")}),
        );
        assert!(l.changes.is_empty());
    }
    #[test]
    fn stage_and_admission() {
        let q = json!({"InFlight":[{"TaskKey":"Z1","Id":"run-y"}]});
        let mut l = Ledger::default();
        observe(
            &mut l,
            &q,
            &json!({"role":"assistant","text":format!("DOTFAST1 Z1 {}","b".repeat(40))}),
        );
        assert!(l.jobs[0].fast);
        assert!(admit(4808, 2000, false, 0));
        assert!(!admit(4808, 6000, true, 100));
        assert!(!admit(53808, 6000, true, 1));
        assert!(admit(53808, 6000, true, 40));
    }
    #[test]
    fn adaptive() {
        assert!(budget(3, 24576, 40, 120000, 30000));
        assert!(budget(9, 64000, 20, 120000, 30000));
        assert!(!budget(0, 8000, 5, 110000, 30000));
        assert!(!budget(2, 30000, 85, 110000, 30000));
        assert!(!budget(1, 30000, 50, 40000, 30000));
    }
    #[test]
    fn flow() {
        let q = json!({"InFlight":[{"TaskKey":"A","Id":"run1"}]});
        let id = "1122334455667788990011223344556677889900";
        let mut l = Ledger::default();
        let mut msg = json!({"role":"user","text":format!("DOTJOB1 A {id}")});
        observe(&mut l, &q, &msg);
        assert!(l.jobs.is_empty());
        msg["role"] = "assistant".into();
        observe(&mut l, &q, &msg);
        observe(&mut l, &q, &msg);
        assert_eq!(l.jobs.len(), 1);
        l.jobs[0].finished = now();
        l.jobs[0].notice = format!("LOCALRESULT1 A {id} PASS");
        observe(
            &mut l,
            &q,
            &json!({"role":"user","text":format!("LOCALRESULT1 A {id} PASS")}),
        );
        assert!(l.jobs[0].sent > 0);
        assert_eq!(l.jobs[0].ack, 0);
        observe(
            &mut l,
            &q,
            &json!({"role":"assistant","text":format!("LOCALACK1 {id}")}),
        );
        assert!(l.jobs[0].ack > 0);
    }
    #[test]
    fn revision_is_explicit_scoped_and_deduplicated() {
        let mut l = Ledger::default();
        let q =
            json!({"InFlight":[{"TaskKey":"A","Id":"run","SentUtcTicks":637000000000000000u64}]});
        let line = format!(
            "DOTREV1 A {} {} low",
            "c".repeat(40),
            wire::profile().packages.keys().next().unwrap()
        );
        for (who, when, text) in [
            (
                "assistant",
                "2023-01-01 08:00:00",
                format!("~~~\n{line}\n~~~"),
            ),
            ("user", "2023-01-01 08:00:00", line.clone()),
            ("assistant", "2018-01-01 08:00:00", line.clone()),
            (
                "assistant",
                "2023-01-01 08:00:00",
                line.replace(" A ", " B "),
            ),
        ] {
            observe(&mut l, &q, &json!({"role":who,"text":text,"time":when}));
            assert!(l.jobs.is_empty());
        }
        let row = json!({"role":"assistant","text":line,"time":"2023-01-01 08:00:00"});
        observe(&mut l, &q, &row);
        observe(&mut l, &q, &row);
        assert_eq!(l.jobs.len(), 1);
        assert_eq!(l.jobs[0].instance, "run");
        assert!(!l.jobs[0].fast && !l.jobs[0].revision.is_empty());
    }
}
