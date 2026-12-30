//! Offline integration test. Both executables, queue, leases and flags live in
//! a fresh test directory. No production workspace or credentials are read.
use anyhow::{ensure, Result};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::{
    fs,
    os::windows::process::CommandExt,
    path::{Path, PathBuf},
    process::{Child, Command},
    thread::sleep,
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};
fn hash(p: &Path) -> Result<String> {
    Ok(format!("{:x}", Sha256::digest(fs::read(p)?)))
}
fn read(p: &Path) -> Value {
    fs::read(p)
        .ok()
        .and_then(|d| serde_json::from_slice(&d).ok())
        .unwrap_or_default()
}
fn wait(mut f: impl FnMut() -> bool) -> bool {
    let t = Instant::now();
    while t.elapsed().as_secs() < 24 {
        if f() {
            return true;
        }
        sleep(Duration::from_millis(150));
    }
    false
}
struct Fixture {
    path: PathBuf,
    workers: Vec<Child>,
}
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = fs::write(self.path.join("round-complete"), "fixture");
        let _ = fs::write(self.path.join("runtime/STOP"), "fixture");
        for child in &mut self.workers {
            if !wait(|| child.try_wait().ok().flatten().is_some()) {
                let _ = child.kill();
            }
            let _ = child.wait();
        }
        if self.path.parent() == Some(std::env::temp_dir().as_path())
            && self
                .path
                .file_name()
                .is_some_and(|s| s.to_string_lossy().starts_with("DotIdleTest-"))
        {
            let _ = fs::remove_dir_all(&self.path);
        }
    }
}
#[test]
fn fixture_worker() -> Result<()> {
    let Some(root) = std::env::var_os("DOT_IDLE_TEST_DIR").map(PathBuf::from) else {
        return Ok(());
    };
    let exe = std::env::current_exe()?;
    ensure!(
        root.parent() == Some(std::env::temp_dir().as_path())
            && (exe == root.join("bin/DotLocalCompute.exe")
                || exe == root.join(format!("bin/DotLocalCompute-{}.exe", hash(&exe)?)))
    );
    let rt = root.join("runtime");
    while rt.join("waiting-test").is_file() {
        sleep(Duration::from_millis(100));
    }
    let lease = fs::File::create(rt.join("host.lock"))?;
    lease.try_lock()?;
    let start = Instant::now();
    let mut tick = 0;
    while start.elapsed().as_secs() < 45 && !rt.join("STOP").exists() {
        let active = !rt.join("finished-test").exists();
        let paused = rt.join("PAUSE").exists();
        ensure!(!(active && paused), "active job was paused");
        let s = json!({"pid":std::process::id(),"updated":tick,"queued":0,"waiting":0,
            "active":if active{json!([{"slot":1}])}else{json!([])},
            "delivered":0,"ack":0,"resource":if paused{"paused"}else{"ready"}});
        // Match the host's atomic status publication. A truncate-and-write
        // leaves a window where the staged reader sees a missing PID.
        let tmp = rt.join("worker-status.part");
        fs::write(&tmp, s.to_string())?;
        fs::rename(tmp, rt.join("status.json"))?;
        tick += 1;
        sleep(Duration::from_millis(300));
    }
    Ok(())
}
#[test]
fn active_worker_finishes_before_handoff() -> Result<()> {
    exercise_handoff(false)
}
#[test]
fn staged_worker_finishes_before_another_handoff() -> Result<()> {
    exercise_handoff(true)
}
fn exercise_handoff(chained: bool) -> Result<()> {
    let root = std::env::temp_dir().join(format!("DotIdleTest-{}-{chained}", std::process::id()));
    fs::create_dir(&root)?;
    let mut fx = Fixture {
        path: root.clone(),
        workers: vec![],
    };
    let rt = root.join("runtime");
    let bin = root.join("bin");
    let chat = root.join("DotFloatChat");
    for d in [&rt, &bin, &chat] {
        fs::create_dir(d)?
    }
    fs::write(
        root.join("project.conf"),
        include_str!("../profiles/example.conf"),
    )?;
    let repo = root.join("source.git");
    ensure!(Command::new("git")
        .args(["init", "--bare", "--quiet"])
        .arg(&repo)
        .creation_flags(0x08000000)
        .status()?
        .success());
    fs::write(repo.join("config"),"[core]\n bare = true\n[remote \"origin\"]\n url = https://github.com/example-org/forecast.git\n")?;
    let launcher = |path: &Path| {
        let mut cmd = Command::new(path);
        cmd.current_dir(&root)
            .env("APPDATA", &root)
            .creation_flags(0x08000000);
        cmd
    };
    let old = bin.join("DotLocalCompute.exe");
    let fixture = std::env::current_exe()?;
    let prev = hash(&fixture)?;
    let worker = if chained {
        fs::write(&old, b"registered recovery fixture")?;
        bin.join(format!("DotLocalCompute-{prev}.exe"))
    } else {
        old.clone()
    };
    fs::copy(&fixture, &worker)?;
    fs::copy(&old, bin.join("DotLocalWatch.exe"))?;
    let registered = hash(&old)?;
    let image = Path::new(env!("CARGO_BIN_EXE_dot-compute"));
    let id = hash(image)?;
    let staged = bin.join(format!("DotLocalCompute-{id}.exe"));
    fs::copy(image, &staged)?;
    let clock = SystemTime::now().duration_since(UNIX_EPOCH)?.as_secs();
    fs::write(
        rt.join("patrol.json"),
        json!({"checked":clock,"next":clock+3600}).to_string(),
    )?;
    fs::write(
        rt.join("watch.json"),
        json!({"image":registered,"upgrade_waiting":false}).to_string(),
    )?;
    fs::write(
        rt.join("desktop.json"),
        json!({"image":registered}).to_string(),
    )?;
    fs::write(
        rt.join("ledger.json"),
        r#"{"offset":0,"jobs":[],"reset":false,"ready":true}"#,
    )?;
    fs::write(chat.join("state.txt"), "ready=True")?;
    fs::write(chat.join("chat_mirror.jsonl"), "")?;
    fs::write(
        chat.join("queue.json"),
        r#"{"IsPaused":false,"MaxParallel":3,"MaxRustHeavy":1,"Items":[{}],"InFlight":[],"CompletedTaskKeys":[]}"#,
    )?;
    fs::File::create(rt.join("desktop.lock"))?;
    let watch = fs::File::create(rt.join("patrol.lock"))?;
    watch.try_lock()?;
    let status = rt.join("status.json");
    if chained {
        fs::write(rt.join("waiting-test"), "pending")?;
        fs::write(&status, r#"{"pid":0,"active":[{"slot":1}]}"#)?;
    }
    fx.workers.push(
        launcher(&worker)
            .env("DOT_IDLE_TEST_DIR", &root)
            .args(["--exact", "fixture_worker"])
            .spawn()?,
    );
    let mut next_host = launcher(&staged);
    next_host.args(["serve-when-idle", &prev]);
    if chained {
        next_host.args(["--after-stage", &fx.workers[0].id().to_string()]);
        fx.workers.push(next_host.spawn()?);
        sleep(Duration::from_millis(900));
        ensure!(
            !rt.join("stage.lock").exists()
                && !rt.join("PAUSE").exists()
                && !rt.join("STOP").exists()
                && fx.workers[1].try_wait()?.is_none()
        );
        fs::remove_file(rt.join("waiting-test"))?;
    } else {
        ensure!(wait(|| read(&status)["pid"] == fx.workers[0].id()));
        fx.workers.push(next_host.spawn()?);
    }
    ensure!(wait(|| read(&status)["pid"] == fx.workers[0].id()));
    ensure!(wait(|| rt.join("stage.lock").is_file()));
    sleep(Duration::from_millis(1100));
    ensure!(
        !rt.join("PAUSE").exists()
            && !rt.join("STOP").exists()
            && fx.workers[0].try_wait()?.is_none()
    );
    fs::write(rt.join("finished-test"), "idle")?;
    let next = fx.workers[1].id();
    ensure!(
        wait(|| read(&status)["pid"] == next),
        "no takeover: {:?}",
        fx.workers[1].try_wait()?
    );
    ensure!(fx.workers[0].wait()?.success());
    ensure!(
        rt.join("pre-handoff-ledger.json").is_file()
            && read(&status)["memory"]["tail_credit_mib"] == 0
    );
    ensure!(!rt.join("PAUSE").exists() && !rt.join("STOP").exists());
    drop(watch);
    // The detached watcher can outlive this command. Do not wait for EOF
    // on a pipe inherited by any of its children.
    let receipt = rt.join("test-attach.json");
    ensure!(launcher(image)
        .arg("attach")
        .arg(&root)
        .stdout(fs::File::create(&receipt)?)
        .stderr(std::process::Stdio::null())
        .status()?
        .success());
    let answer = read(&receipt);
    ensure!(
        answer["ok"] == true && answer["state"] == "starting",
        "{answer}"
    );
    ensure!(wait(|| read(&rt.join("watch.json"))["image"] == id));
    ensure!(read(&status)["pid"] == next && hash(&old)? == id);
    fs::write(root.join("round-complete"), "fixture")?;
    ensure!(wait(|| fs::OpenOptions::new()
        .write(true)
        .open(rt.join("patrol.lock"))
        .is_ok_and(|f| f.try_lock().is_ok())));
    Ok(())
}
