//! Local liveness and hourly audit. No model in the polling or dispatch path.
use super::*;
use std::{collections::BTreeSet, fs::OpenOptions, thread::sleep};

const DIAGNOSIS_INTERVAL_MINUTES: u64 = 60;

fn file(p: &Path) -> Value {
    fs::read_to_string(p)
        .ok()
        .and_then(|s| serde_json::from_str(s.trim_start_matches('\u{feff}')).ok())
        .unwrap_or_default()
}
fn fresh(p: &Path, seconds: u64) -> bool {
    p.metadata()
        .and_then(|m| m.modified())
        .ok()
        .and_then(|t| t.elapsed().ok())
        .is_some_and(|d| d.as_secs() <= seconds)
}
fn busy(rt: &Path) -> bool {
    let Ok(lock) = OpenOptions::new()
        .read(true)
        .write(true)
        .open(rt.join("host.lock"))
    else {
        return rt.join("host.lock").exists();
    };
    lock.try_lock().is_err()
}
fn empty(s: &Value) -> bool {
    s["active"].as_array().is_some_and(|a| a.is_empty())
        && s["queued"] == 0
        && s["waiting"] == 0
        && s["delivered"].is_number()
        && s["delivered"] == s["ack"]
}
fn ready(dir: &Path, rt: &Path, q: &Value, own_hold: bool) -> bool {
    let f = dir.join("state.txt");
    fresh(&f, 90)
        && fs::read_to_string(f).is_ok_and(|s| s.contains("ready=True"))
        && host::matches_policy(q)
        && q["IsPaused"] == false
        && !rt.join("STOP").exists()
        && (own_hold || !rt.join("PAUSE").exists())
        && (q["Items"].as_array().is_some_and(|a| !a.is_empty())
            || q["InFlight"].as_array().is_some_and(|a| !a.is_empty())
            || file(&rt.join("ledger.json"))["jobs"]
                .as_array()
                .is_some_and(|a| {
                    a.iter().any(|j| {
                        j["finished"] == 0
                            || (j["ack"] == 0
                                && j["notice"].as_str().is_some_and(|v| !v.is_empty()))
                    })
                }))
}
struct OwnedFlag(PathBuf, String);
impl OwnedFlag {
    fn set(p: PathBuf) -> Result<Self> {
        let id = format!("handover:{}:{}", std::process::id(), now());
        let mut f = OpenOptions::new().create_new(true).write(true).open(&p)?;
        f.write_all(id.as_bytes())?;
        Ok(Self(p, id))
    }
    fn mine(&self) -> bool {
        fs::read_to_string(&self.0).is_ok_and(|v| v == self.1)
    }
}
impl Drop for OwnedFlag {
    fn drop(&mut self) {
        if self.mine() {
            let _ = fs::remove_file(&self.0);
        }
    }
}
// Only the administrator-selected running image can be retired. No signal to
// active work. Pause intake, wait for a NEW paused snapshot and recheck it.
fn idle_for_upgrade(s: &Value, after_current: bool) -> bool {
    empty(s)
        || (after_current
            && s["active"].as_array().is_some_and(Vec::is_empty)
            && s["queued"].is_u64()
            && s["waiting"].is_u64()
            && s["ack"].is_u64()
            && s["delivered"].is_u64())
}
fn verify_host(root: &Path, s: &Value, old: &str) -> Result<(u32, PathBuf)> {
    let pid = u32::try_from(s["pid"].as_u64().context("pid")?)?;
    let exe = win::image(pid).context("host image")?;
    ensure!(
        exe.canonicalize()?.starts_with(root.canonicalize()?)
            && optimize::hash(&fs::read(&exe)?) == old,
        "previous image mismatch"
    );
    Ok((pid, exe))
}
fn handoff(
    root: &Path,
    dir: &Path,
    s: &Value,
    old: &str,
    after_current: bool,
    existing: Option<OwnedFlag>,
) -> Result<()> {
    let rt = root.join("runtime");
    let path = rt.join("status.json");
    ensure!(
        fresh(&path, 15) && idle_for_upgrade(s, after_current) && busy(&rt),
        "wait for idle"
    );
    let (pid, exe) = verify_host(root, s, old)?;
    let hold = match existing {
        Some(flag) => flag,
        None => OwnedFlag::set(rt.join("PAUSE"))?,
    };
    for _ in 0..9 {
        sleep(Duration::from_secs(1));
        let next = file(&path);
        ensure!(
            next["pid"] == pid && hold.mine() && idle_for_upgrade(&next, after_current),
            "intake changed"
        );
        if next["resource"] != "paused" || next["updated"] == s["updated"] {
            continue;
        }
        let q = transfer::queue(dir)?;
        ensure!(
            q["IsPaused"] == false
                && host::matches_policy(&q)
                && fresh(&dir.join("state.txt"), 30)
                && !dir.join("inbox.json").exists()
                && !dir.join("inbox.json.processing").exists()
                && !root.join("round-complete").exists()
                && win::image(pid).as_ref() == Some(&exe)
                && busy(&rt),
            "state changed"
        );
        if after_current {
            let ledger = file(&rt.join("ledger.json"));
            let jobs = ledger["jobs"].as_array().context("missing ledger")?;
            ensure!(
                jobs.iter().all(|j| j["finished"] != 0
                    || (j["outcome"] != "running" && j["outcome"] != "draining"))
                    && next["queued"] == jobs.iter().filter(|j| j["finished"] == 0).count()
                    && ledger["offset"].is_u64(),
                "pending work not checkpointed"
            );
            save(
                &rt.join("pre-handoff-ledger.json"),
                &serde_json::to_vec(&ledger)?,
            )?;
        }
        ensure!(hold.mine() && !rt.join("STOP").exists(), "operator change");
        let lease = OwnedFlag::set(rt.join("STOP"))?;
        for _ in 0..15 {
            sleep(Duration::from_secs(1));
            if !busy(&rt) && win::image(pid).is_none() {
                drop(lease);
                drop(hold);
                return Ok(());
            }
        }
        bail!("waiting for old host")
    }
    bail!("no paused snapshot")
}
// An older live GUI periodically requests its own embedded watcher. Keep
// that watcher and its recovery binary together until the next GUI launch.
// A staged host can take the exclusive lease at a naturally idle boundary.
pub fn serve_when_idle(root: &Path, old: &str, predecessor: Option<u32>) -> Result<()> {
    build::validate_repo(root)?;
    let bin = root.join("bin");
    let rt = root.join("runtime");
    let dir = host::dir()?;
    let image = env::current_exe()?;
    let hash = desktop::digest(&image)?;
    ensure!(
        image == bin.join(format!("DotLocalCompute-{hash}.exe"))
            && hash != old
            && !build::reparse(&rt)?
            && !build::reparse(&bin)?,
        "invalid staged host"
    );
    let recovery = bin.join("DotLocalCompute.exe");
    let watcher = bin.join("DotLocalWatch.exe");
    let registered = desktop::digest(&watcher)?;
    let baseline = optimize::hash(&fs::read(root.join("project.conf"))?);
    // An earlier update may still be waiting for a long build. Do not
    // acquire a lease, hold intake, or signal either process while it waits.
    if let Some(pid) = predecessor {
        let expected = bin.join(format!("DotLocalCompute-{old}.exe"));
        ensure!(
            win::image(pid).as_ref() == Some(&expected) && desktop::digest(&expected)? == old,
            "staged predecessor mismatch"
        );
        loop {
            if root.join("round-complete").exists()
                || win::image(pid).as_ref() != Some(&expected)
                || file(&rt.join("watch.json"))["upgrade_waiting"] == true
                || (rt.join("STOP").exists()
                    && !fs::read_to_string(rt.join("STOP"))
                        .is_ok_and(|v| v.starts_with(&format!("handover:{pid}:"))))
            {
                return Ok(());
            }
            if file(&rt.join("status.json"))["pid"] == pid
                && fresh(&rt.join("status.json"), 15)
                && busy(&rt)
            {
                break;
            }
            sleep(Duration::from_secs(2));
        }
    }
    let initial = file(&rt.join("status.json"));
    let (pid, original) = verify_host(root, &initial, old)?;
    ensure!(
        predecessor.is_none_or(|p| p == pid),
        "staged predecessor changed"
    );
    // A second upgrade may precede the next desktop launch. Authenticate
    // the running host separately from the registered recovery pair.
    ensure!(
        (original == recovery || original == bin.join(format!("DotLocalCompute-{old}.exe")))
            && desktop::digest(&recovery)? == registered
            && file(&rt.join("desktop.json"))["image"] == registered,
        "unexpected installation"
    );
    let lease = OpenOptions::new()
        .write(true)
        .create(true)
        .truncate(false)
        .open(rt.join("stage.lock"))?;
    lease.try_lock().context("upgrade already pending")?;
    let mut measurements = host::Recovery::start(&initial, &dir);
    loop {
        let s = file(&rt.join("status.json"));
        let w = file(&rt.join("watch.json"));
        if root.join("round-complete").exists()
            || rt.join("STOP").exists()
            || win::image(pid).as_deref() != Some(original.as_path())
            || w["image"].as_str().is_some_and(|v| v != registered)
            || w["upgrade_waiting"] == true
        {
            return Ok(());
        }
        // Older engines pause intake (including publication) on a reduced
        // queue limit. Keep their result path alive during a staged handoff,
        // without taking their worker lease or mutating their ledger.
        if s["pid"]==pid && s["resource"]=="paused" && s["hold_reason"]=="policy"
            && fresh(&rt.join("status.json"),15) && busy(&rt) {
            if let Ok(q)=transfer::queue(&dir) {
                if desktop::refresh(&q).is_ok() && ready(&dir,&rt,&q,false)
                    && !desktop::limits().hold && desktop::limits().parallel<wire::profile().parallel {
                    if let Err(e)=host::relay_during_upgrade(root,&dir,&q){
                        let _=save(&rt.join("stage-relay-error.txt"), e.to_string().as_bytes());
                    }
                }
            }
        }
        if s["pid"] == pid
            && fresh(&rt.join("status.json"), 15)
            && !rt.join("PAUSE").exists()
            && busy(&rt)
        {
            if let Err(e) = measurements.poll(root, &dir) {
                let _ = save(&rt.join("stage-relay-error.txt"), e.to_string().as_bytes());
            }
        }
        if s["pid"] == pid
            && idle_for_upgrade(&s, true)
            && fresh(&rt.join("status.json"), 15)
            && w["image"] == registered
            && fresh(&rt.join("watch.json"), 45)
            && busy(&rt)
            && !rt.join("PAUSE").exists()
        {
            let gate = OpenOptions::new()
                .write(true)
                .open(rt.join("desktop.lock"))?;
            if gate.try_lock().is_ok() {
                let q = transfer::queue(&dir)?;
                desktop::refresh(&q)?;
                if ready(&dir, &rt, &q, false)
                    && !desktop::limits().hold
                    && desktop::locked(&rt.join("patrol.lock"))?
                {
                    ensure!(
                        desktop::digest(&image)? == hash
                            && desktop::digest(&watcher)? == registered
                            && desktop::digest(&recovery)? == registered
                            && file(&rt.join("desktop.json"))["image"] == registered
                            && optimize::hash(&fs::read(root.join("project.conf"))?) == baseline,
                        "staged installation changed"
                    );
                    // Re-check a subsequent paused snapshot, ensure every
                    // active worker is gone and checkpoint pending receipts.
                    if handoff(root, &dir, &s, old, true, None).is_ok() {
                        drop(gate);
                        drop(lease);
                        measurements.seal();
                        return host::serve_upgraded(root, measurements);
                    }
                }
            }
        }
        sleep(Duration::from_secs(5));
    }
}

fn remote() -> Option<String> {
    let mut cmd = win::hidden(r"C:\Program Files\Git\cmd\git.exe");
    cmd.args([
        "-c",
        "credential.interactive=never",
        "-c",
        "http.lowSpeedLimit=50",
        "-c",
        "http.lowSpeedTime=15",
        "ls-remote",
        "--exit-code",
        &build::url(),
        &build::branch(),
    ])
    .env("GIT_TERMINAL_PROMPT", "0")
    .env("GCM_INTERACTIVE", "never")
    .stdout(Stdio::piped())
    .stderr(Stdio::null());
    let mut child = cmd.spawn().ok()?;
    for _ in 0..100 {
        if child.try_wait().ok().flatten().is_some() {
            let out = child.wait_with_output().ok()?;
            let s = String::from_utf8(out.stdout).ok()?;
            let (sha, name) = s.trim().split_once('\t')?;
            return (out.status.success() && wire::oid(sha) && name == build::branch())
                .then(|| sha.into());
        }
        sleep(Duration::from_millis(400))
    }
    let _ = child.kill();
    let _ = child.wait();
    None
}
fn issues(s: &Value, o: &Value, ledger: &Value, tm: u64) -> Vec<&'static str> {
    let mut out = Vec::new();
    if tm.saturating_sub(s["updated"].as_u64().unwrap_or(0)) > 180 {
        out.push("计算状态停止更新")
    }
    if o["NeedsAttention"] == true {
        out.push("云端需要处理")
    }
    if s["free_d_mib"].as_u64().is_some_and(|n| n < 61440)
        || s["free_c_mib"].as_u64().is_some_and(|n| n < 18432)
    {
        out.push("磁盘不足")
    }
    if let Some(jobs) = ledger["jobs"].as_array() {
        let stale = |j: &Value| {
            j["finished"]
                .as_u64()
                .is_some_and(|v| v > 0 && tm.saturating_sub(v) > 3600)
                && j["notice"].as_str().is_some_and(|s| !s.is_empty())
        };
        if jobs.iter().any(|j| stale(j) && j["sent"] == 0) {
            out.push("验证结果待发送超过一小时")
        }
        if jobs.iter().any(|j| {
            stale(j)
                && j["sent"]
                    .as_u64()
                    .is_some_and(|v| v > 0 && tm.saturating_sub(v) > 3600)
                && j["ack"] == 0
        }) {
            out.push("已发验证结果缺少确认")
        }
        if jobs.iter().any(|j| {
            j["finished"] == 0
                && j["queued_at"]
                    .as_u64()
                    .is_some_and(|v| v > 0 && tm.saturating_sub(v) > 3 * 3600)
        }) {
            out.push("本地长任务需复核")
        }
    } else {
        out.push("账本不可读")
    }
    out
}
fn categories(value: &Value) -> BTreeSet<&str> {
    value
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(Value::as_str)
        .collect()
}

// The model sees only fixed issue categories. Remember those categories for
// this round, even if the set changes, an issue flickers, or watch restarts.
// Persist the plan before launching the CLI so a crash cannot resend it.
fn plan_advice(
    current: &[&str],
    old: &Value,
    tm: u64,
    enabled: bool,
    next: &mut Value,
) -> Option<String> {
    let previous = categories(&old["issues"]);
    let active: BTreeSet<_> = current.iter().copied().collect();
    let mut sent = categories(&old["reported_issues"]);
    let mut last_batch = categories(&old["last_batch"]);
    // Older state recorded a single boolean for the whole batch.
    if old["reported_issues"].is_null() && old["reported"] == true {
        sent.extend(previous.iter().copied());
        last_batch = previous.clone();
    }
    let mut last = old["last_call"].as_u64().unwrap_or(0);
    let mut reason = None;
    if enabled && (last == 0 || tm.saturating_sub(last) >= DIAGNOSIS_INTERVAL_MINUTES * 60) {
        let due: Vec<_> = active
            .intersection(&previous)
            .copied()
            .filter(|key| !sent.contains(key))
            .collect();
        if !due.is_empty() {
            reason = Some(due.join("、"));
            last = tm;
            sent.extend(due.iter().copied());
            last_batch = due.into_iter().collect();
        }
    }
    next["issues"] = json!(current);
    next["last_call"] = json!(last);
    next["reported_issues"] = json!(sent);
    next["last_batch"] = json!(last_batch);
    // Panel compatibility: hide advice for an unrelated previous batch.
    next["reported"] = json!(!last_batch.is_empty() && last_batch.is_subset(&active));
    reason
}
fn advice(rt: &Path, reason: &str) -> Result<()> {
    // Only fixed incident categories enter the prompt. No chat, test data or code.
    let exe = PathBuf::from(env::var_os("USERPROFILE").context("user")?)
        .join(r".codex\packages\app-server-daemon\current\bin\codex.exe");
    ensure!(exe.is_file(), "CLI unavailable");
    let out = rt.join("advice.txt");
    let prompt=format!("本地 Rust 任务队列连续两次巡检异常（{reason}）。不要调用工具、读取文件或执行操作。请用一句不超过60字的中文说明管理员该先查什么。保留现场，不重复派单，不停正在执行的任务。");
    let mut child = win::hidden(exe)
        .current_dir(rt)
        .args([
            "exec",
            "--ignore-user-config",
            "--ephemeral",
            "--skip-git-repo-check",
            "--sandbox",
            "read-only",
            "-c",
            "model_reasoning_effort=\"low\"",
            "--output-last-message",
        ])
        .arg(&out)
        .arg(prompt)
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()?;
    for _ in 0..120 {
        if let Some(status) = child.try_wait()? {
            ensure!(status.success() && out.is_file(), "no advice");
            return Ok(());
        }
        sleep(Duration::from_secs(1))
    }
    let _ = child.kill();
    let _ = child.wait();
    bail!("advice timeout")
}
fn audit(root: &Path, dir: &Path, remote_id: Option<String>, own_hold: bool) -> Result<()> {
    let rt = root.join("runtime");
    let s = file(&rt.join("status.json"));
    let q = transfer::queue(dir)?;
    if q["IsPaused"] != false
        || (!own_hold && rt.join("PAUSE").exists())
        || rt.join("STOP").exists()
        || root.join("round-complete").exists()
    {
        return Ok(());
    }
    let cfg = wire::profile();
    let o = file(&dir.join("outbox.json"));
    let history = rt.join("patrol.json");
    let old = if history.try_exists()? {
        let content = fs::read_to_string(&history)?;
        let state: Value = serde_json::from_str(content.trim_start_matches('\u{feff}'))?;
        ensure!(
            state["issues"].is_array() && state["last_call"].is_u64(),
            "invalid patrol history"
        );
        state
    } else {
        Value::Null
    };
    let tm = now();
    let mut flags = issues(&s, &o, &file(&rt.join("ledger.json")), tm);
    if !host::matches_policy(&q) {
        flags.push("队列并发策略与项目不一致")
    }
    if !fresh(&dir.join("state.txt"), 120) {
        flags.push("聊天端离线")
    }
    if !fresh(&rt.join("cleanup.json"), 600) {
        flags.push("清理未更新")
    }
    if dir.join("inbox.json.error").exists() {
        flags.push("队列接口异常")
    }
    if remote_id.is_none() {
        flags.push("远端分支未核实")
    }
    let count = q["InFlight"]
        .as_array()
        .unwrap()
        .iter()
        .filter(|j| j["WaitingReason"] == "EXTERNAL")
        .count();
    let previous = old["head"].as_str().or_else(|| old["previous"].as_str());
    let settings = desktop::limits();
    let mut latest = json!({"checked":tm,"next":tm+settings.patrol*60,"branch":cfg.branch,"head":remote_id,
        "previous":previous,"changed":remote_id.as_deref().zip(previous).is_some_and(|(a,b)|a!=b),
        "cloud_running":q["InFlight"].as_array().unwrap().len()-count,"external":count,"queue":q["Items"].as_array().unwrap().len(),
        "local":s["active"].as_array().map(Vec::len),"delivered":s["delivered"],"ack":s["ack"]});
    let planned = plan_advice(&flags, &old, tm, settings.escalate, &mut latest);
    save(&history, &serde_json::to_vec_pretty(&latest)?)?;
    if let Some(reason) = planned {
        std::thread::spawn(move || {
            if advice(&rt, &reason).is_err() {
                let _ = save(&rt.join("advice-error.txt"), now().to_string().as_bytes());
            }
        });
    }
    Ok(())
}
// Keep the public service path stable when a new watcher arrives during a
// build. Only a named, verified previous build is eligible for replacement.
fn install_idle(image: &Path, service: &Path, old: Option<&str>, hash: &str) -> Result<()> {
    if image == service {
        return Ok(());
    }
    let previous = optimize::hash(&fs::read(service)?);
    if previous == hash {
        return Ok(());
    }
    ensure!(
        old == Some(previous.as_str()) && !build::reparse(service)?,
        "different service image"
    );
    let bytes = fs::read(image)?;
    ensure!(optimize::hash(&bytes) == hash, "watch image changed");
    let stage = service.with_extension(format!("install-{}", std::process::id()));
    let mut tmp = OpenOptions::new()
        .create_new(true)
        .write(true)
        .open(&stage)?;
    tmp.write_all(&bytes)?;
    tmp.sync_all()?;
    drop(tmp);
    let replace = (|| -> Result<()> {
        ensure!(
            optimize::hash(&fs::read(&stage)?) == hash
                && optimize::hash(&fs::read(service)?) == previous,
            "installation changed"
        );
        win::replace(&stage, service)
    })();
    if replace.is_err() {
        let _ = fs::remove_file(stage);
    }
    replace
}
pub fn watch(root: &Path, old: Option<&str>, after_current: bool) -> Result<()> {
    build::validate_repo(root)?;
    let rt = root.join("runtime");
    fs::create_dir_all(&rt)?;
    ensure!(!build::reparse(&rt)?, "invalid runtime");
    let lease = OpenOptions::new()
        .create(true)
        .truncate(false)
        .write(true)
        .open(rt.join("patrol.lock"))?;
    if lease.try_lock().is_err() {
        return Ok(());
    }
    let dir = host::dir()?;
    let image = env::current_exe()?;
    let service = if image.file_name().is_some_and(|f| f == "DotLocalWatch.exe") {
        image.with_file_name("DotLocalCompute.exe")
    } else {
        image.clone()
    };
    let hash = optimize::hash(&fs::read(&image)?);
    let baseline = optimize::hash(&fs::read(root.join("project.conf"))?);
    let mut next = file(&rt.join("patrol.json"))["next"].as_u64().unwrap_or(0);
    let mut start = 0;
    let mut upgrade = old.map(str::to_ascii_lowercase);
    let mut audit_job = None;
    let mut drain: Option<OwnedFlag> = None;
    let mut last_interval = 0;
    loop {
        if drain.is_none() && audit_job.is_none() && desktop::retire_requested(&rt, &hash) {
            break;
        }
        if root.join("round-complete").exists() {
            break;
        }
        let mut step = || -> Result<()> {
            let q = transfer::queue(&dir)?;
            desktop::refresh(&q)?;
            let interval = desktop::limits().patrol;
            if last_interval != interval {
                if let Some(checked) = file(&rt.join("patrol.json"))["checked"].as_u64() {
                    next = checked.saturating_add(interval * 60);
                }
                last_interval = interval;
            }
            let s = file(&rt.join("status.json"));
            let active = busy(&rt);
            let allowed = ready(&dir, &rt, &q, drain.as_ref().is_some_and(OwnedFlag::mine));
            if !allowed || !active {
                drain = None;
            }
            if allowed && active {
                if let Some(id) = &upgrade {
                    if idle_for_upgrade(&s, after_current) || (after_current && drain.is_none()) {
                        ensure!(
                            optimize::hash(&fs::read(&image)?) == hash
                                && optimize::hash(&fs::read(root.join("project.conf"))?)
                                    == baseline,
                            "installation changed"
                        );
                        if idle_for_upgrade(&s, after_current) {
                            handoff(root, &dir, &s, id, after_current, drain.take())?;
                        } else if s["active"].as_array().is_some_and(|a| !a.is_empty())
                            && fresh(&rt.join("status.json"), 15)
                        {
                            verify_host(root, &s, id)?;
                            drain = Some(OwnedFlag::set(rt.join("PAUSE"))?);
                        }
                    } else if drain.is_some() && s["resource"] == "paused" {
                        ensure!(fresh(&rt.join("status.json"), 15), "waiting for service");
                        host::relay_during_upgrade(root, &dir, &q)?;
                    }
                }
            }
            if !busy(&rt)
                && allowed
                && now() >= start
                && ready(&dir, &rt, &transfer::queue(&dir)?, false)
                && !root.join("round-complete").exists()
            {
                ensure!(
                    optimize::hash(&fs::read(&image)?) == hash
                        && optimize::hash(&fs::read(root.join("project.conf"))?) == baseline,
                    "changed installation"
                );
                install_idle(&image, &service, upgrade.as_deref(), &hash)?;
                ensure!(
                    optimize::hash(&fs::read(&service)?) == hash,
                    "service check"
                );
                win::hidden(&service)
                    .arg("serve")
                    .current_dir(root)
                    .stdout(Stdio::null())
                    .stderr(Stdio::null())
                    .spawn()?;
                upgrade = None;
                start = now() + 3600;
            }
            let own_hold = drain.as_ref().is_some_and(OwnedFlag::mine);
            if q["IsPaused"] == false
                && !rt.join("STOP").exists()
                && (own_hold || !rt.join("PAUSE").exists())
            {
                if now() >= next && audit_job.is_none() {
                    audit_job = Some(std::thread::spawn(remote))
                }
                if audit_job.as_ref().is_some_and(|t| t.is_finished()) {
                    let id = audit_job.take().unwrap().join().unwrap_or_default();
                    audit(root, &dir, id, own_hold)?;
                    next = now() + interval * 60;
                }
            }
            Ok(())
        };
        let error = step()
            .err()
            .map(|e| diagnostics::clean(&e.to_string(), 120));
        if error.is_some() {
            drain = None;
        }
        let _ = save(
            &rt.join("watch.json"),
            &serde_json::to_vec(
                &json!({"pid":std::process::id(),"checked":now(),"image":hash,"host_locked":busy(&rt),"upgrade_waiting":upgrade.is_some(),"next":next,"error":error,
                    "draining_active":drain.is_some(),"patrol_minutes":desktop::limits().patrol,"diagnosis_minutes":DIAGNOSIS_INTERVAL_MINUTES,"diagnosis_enabled":desktop::limits().escalate}),
            )?,
        );
        sleep(Duration::from_secs(if drain.is_some() { 3 } else { 10 }));
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn upgrade_waits_for_all_active_jobs_but_can_keep_the_queue() {
        let mut state =
            json!({"active":[{"slot":8}],"queued":5,"waiting":1,"delivered":11,"ack":10});
        assert!(!idle_for_upgrade(&state, true));
        state["active"] = json!([]);
        assert!(!idle_for_upgrade(&state, false));
        assert!(idle_for_upgrade(&state, true));
        state["active"] = Value::Null;
        assert!(!idle_for_upgrade(&state, true));
    }
    #[test]
    fn only_roll_forward_known_idle_image() -> Result<()> {
        let root = env::temp_dir().join(format!("DotUpdateTest-{}", std::process::id()));
        fs::create_dir(&root)?;
        let image = root.join("new.bin");
        let service = root.join("service.bin");
        fs::write(&image, "updated")?;
        fs::write(&service, "old")?;
        let want = optimize::hash(b"updated");
        assert!(install_idle(&image, &service, Some("unknown"), &want).is_err());
        assert_eq!(fs::read_to_string(&service)?, "old");
        install_idle(&image, &service, Some(&optimize::hash(b"old")), &want)?;
        assert_eq!(fs::read_to_string(&service)?, "updated");
        install_idle(&image, &service, None, &want)?;
        fs::remove_file(service)?;
        fs::remove_file(image)?;
        fs::remove_dir(root)?;
        Ok(())
    }
    #[test]
    fn preserves_operator_flags_and_checks_real_process() -> Result<()> {
        assert_eq!(
            win::image(std::process::id()).unwrap().canonicalize()?,
            env::current_exe()?.canonicalize()?
        );
        let p = env::temp_dir().join(format!("dot-watch-test-{}", std::process::id()));
        fs::create_dir(&p)?;
        let path = p.join("PAUSE");
        fs::write(&path, "operator")?;
        assert!(OwnedFlag::set(path.clone()).is_err());
        assert_eq!(fs::read_to_string(&path)?, "operator");
        fs::remove_file(&path)?;
        let lease = OwnedFlag::set(path.clone())?;
        fs::write(&path, "operator")?;
        drop(lease);
        assert_eq!(fs::read_to_string(&path)?, "operator");
        fs::remove_file(&path)?;
        let lock = fs::File::create(p.join("host.lock"))?;
        lock.try_lock()?;
        assert!(busy(&p));
        drop(lock);
        assert!(!busy(&p));
        fs::remove_file(p.join("host.lock"))?;
        fs::remove_dir(p)?;
        Ok(())
    }
    #[test]
    fn health_no_spam() {
        let t = 567899;
        let ok = json!({"updated":t,"queued":0,"waiting":0,"delivered":1,"ack":1,"active":[]});
        let mut jobs = json!({"jobs":[{"finished":1,"sent":20,"ack":0,"notice":"x"}]});
        let f = issues(&ok, &Value::Null, &jobs, t);
        assert!(empty(&ok) && !empty(&json!({"active":[{}]})));
        assert_eq!(f.len(), 1);
        let mut next = json!({});
        assert_eq!(plan_advice(&f, &Value::Null, t, true, &mut next), None);
        assert_eq!(
            plan_advice(&f, &json!({"issues":f}), t, true, &mut next).as_deref(),
            Some(f[0])
        );
        assert_eq!(
            plan_advice(&f, &json!({"issues":f,"reported":true}), t, true, &mut next),
            None
        );
        assert_eq!(
            plan_advice(
                &f,
                &json!({"issues":f,"last_call":t-60}),
                t,
                true,
                &mut next
            ),
            None
        );
        jobs["jobs"][0]["ack"] = json!(31);
        assert!(issues(&ok, &Value::Null, &jobs, t).is_empty());
    }
    #[test]
    fn cooldown_keeps_pending_issues_until_the_hour() {
        let mut old = json!({"issues":["old","new"],"last_call":10000,"reported_issues":["old"],"last_batch":["old"]});
        let mut next = json!({});
        assert_eq!(
            plan_advice(&["new", "old"], &old, 13599, true, &mut next),
            None
        );
        assert_eq!(next["last_call"], 10000);
        old = next.clone();
        assert_eq!(
            plan_advice(&["old", "new"], &old, 13600, true, &mut next).as_deref(),
            Some("new")
        );
        assert_eq!(next["last_call"], 13600);
        assert_eq!(next["last_batch"], json!(["new"]));
    }
    #[test]
    fn overlapping_issues_across_restarts_no_duplicate_calls() {
        let mut old = Value::Null;
        for (i, (flags, expected)) in [
            (vec!["A"], None),
            (vec!["A", "B"], Some("A")),
            (vec!["C", "B", "A", "C"], Some("B")),
            (vec!["C", "A"], Some("C")),
            (vec![], None),
            (vec!["A", "B", "D", "E"], None),
            (vec!["A", "E", "D", "D"], Some("D、E")),
            (vec!["A", "D", "B", "E", "C"], None),
        ]
        .into_iter()
        .enumerate()
        {
            let mut next = json!({});
            assert_eq!(
                plan_advice(&flags, &old, 20000 + i as u64 * 3600, true, &mut next).as_deref(),
                expected
            );
            old = serde_json::from_slice(&serde_json::to_vec(&next).unwrap()).unwrap();
        }
    }
    #[test]
    fn disabled_and_legacy_migration_never_spend_tokens() {
        let old = json!({"issues":["A","B"],"reported":true,"last_call":100});
        let mut next = json!({});
        assert_eq!(plan_advice(&["A", "C"], &old, 10000, true, &mut next), None);
        assert_eq!(next["reported_issues"], json!(["A", "B"]));
        let old = next.clone();
        assert_eq!(
            plan_advice(&["A", "C"], &old, 14000, false, &mut next),
            None
        );
        assert_eq!(next["last_call"], 100);
        assert_eq!(next["reported_issues"], json!(["A", "B"]));
    }
}
