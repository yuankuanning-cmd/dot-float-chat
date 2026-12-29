//! Windows desktop integration. A single persisted queue transaction owns both
//! the dispatch limits and local preferences. The trusted project remains read-only.
use super::*;
use std::{
    fs::OpenOptions,
    sync::{OnceLock, RwLock},
};

#[derive(Clone, Copy, Debug, Deserialize, Serialize, PartialEq, Eq)]
pub struct Limits {
    pub parallel: u64,
    pub heavy: u64,
    pub reserve: u64,
    pub gap: u64,
    pub cache: u64,
    pub age: u64,
    pub patrol: u64,
    pub escalate: bool,
    pub hold: bool,
}
impl Limits {
    fn defaults() -> Self {
        let p = wire::profile();
        Self {
            parallel: p.parallel,
            heavy: p.heavy,
            reserve: p.reserve,
            gap: p.gap,
            cache: p.cache,
            age: p.age,
            patrol: p.patrol,
            escalate: p.escalate,
            hold: false,
        }
    }
    fn parse(q: &Value) -> Result<Self> {
        let entry = &q["ComputeSettings"];
        let p = wire::profile();
        if entry.is_null() {
            // A legacy inbox can lower the cloud window independently of local resources.
            // Never let that path raise either trusted limit or invent invalid settings.
            let mut v = Self::defaults();
            if let (Some(parallel), Some(heavy)) =
                (q["MaxParallel"].as_u64(), q["MaxRustHeavy"].as_u64())
            {
                if (1..=v.parallel).contains(&parallel)
                    && (1..=v.heavy.min(parallel)).contains(&heavy)
                {
                    v.parallel = parallel;
                    v.heavy = heavy;
                }
            }
            return Ok(v);
        }
        ensure!(
            entry["version"] == 1
                && entry["repository"] == p.repository
                && entry["branch"] == p.branch,
            "计算设置与项目不匹配"
        );
        let l: Self = serde_json::from_value(entry.clone())?;
        ensure!(
            (1..=8).contains(&l.parallel)
                && (1..=l.parallel).contains(&l.heavy)
                && q["MaxParallel"] == l.parallel
                && q["MaxRustHeavy"] == l.heavy
                && (4096..=1048576).contains(&l.reserve)
                && l.gap <= 3600
                && l.cache <= 1048576
                && l.age <= 43200
                && (1..=1440).contains(&l.patrol)
                && (!l.escalate || p.escalate),
            "调度参数超出项目许可范围"
        );
        Ok(l)
    }
}
fn live() -> &'static RwLock<Limits> {
    static VALUE: OnceLock<RwLock<Limits>> = OnceLock::new();
    VALUE.get_or_init(|| RwLock::new(Limits::defaults()))
}
pub fn limits() -> Limits {
    *live().read().unwrap_or_else(|e| e.into_inner())
}
pub fn refresh(q: &Value) -> Result<()> {
    let v = Limits::parse(q)?;
    *live().write().unwrap_or_else(|e| e.into_inner()) = v;
    Ok(())
}
fn read(path: &Path) -> Value {
    fs::read(path)
        .ok()
        .and_then(|b| serde_json::from_slice(&b).ok())
        .unwrap_or_default()
}
pub(super) fn locked(path: &Path) -> Result<bool> {
    if !path.try_exists()? {
        return Ok(false);
    }
    ensure!(!build::reparse(path)?, "无效的锁文件");
    let f = OpenOptions::new().read(true).write(true).open(path)?;
    Ok(f.try_lock().is_err())
}
pub(super) fn digest(path: &Path) -> Result<String> {
    ensure!(path.is_file() && !build::reparse(path)?, "无效的计算程序");
    Ok(optimize::hash(&fs::read(path)?))
}
fn install(path: &Path, bytes: &[u8], prev: &str) -> Result<()> {
    if path.try_exists()? {
        ensure!(digest(path)? == prev, "计算程序已变化");
    } else {
        ensure!(prev.is_empty(), "缺少旧版计算程序")
    }
    let stage = path.with_extension(format!("desktop-{}", std::process::id()));
    let mut f = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&stage)?;
    let outcome = (|| -> Result<()> {
        f.write_all(bytes)?;
        f.sync_all()?;
        drop(f);
        ensure!(digest(&stage)? == optimize::hash(bytes), "暂存校验失败");
        if prev.is_empty() {
            ensure!(!path.try_exists()?, "已有安装")
        } else {
            ensure!(digest(path)? == prev, "版本已变化")
        }
        win::replace(&stage, path)
    })();
    if outcome.is_err() {
        let _ = fs::remove_file(stage);
    }
    outcome
}

// A running watcher may voluntarily relinquish its own lock during an update.
// No process is killed. The calculation host and the ledger stay untouched.
pub fn retire_requested(rt: &Path, hash: &str) -> bool {
    let v = read(&rt.join("desktop-switch.json"));
    v["pid"] == std::process::id()
        && v["from"] == hash
        && v["until"]
            .as_u64()
            .is_some_and(|t| t >= now() && t <= now() + 60)
}
fn activate(root: &Path, old: Option<&str>) -> Result<&'static str> {
    let rt = root.join("runtime");
    let bin = root.join("bin");
    for p in [&rt, &bin] {
        fs::create_dir_all(p)?;
        ensure!(p.is_dir() && !build::reparse(p)?, "工作目录不能是链接");
    }
    let lock = OpenOptions::new()
        .write(true)
        .create(true)
        .truncate(false)
        .open(rt.join("desktop.lock"))?;
    ensure!(lock.try_lock().is_ok(), "正在连接后台");
    let exe = env::current_exe()?;
    let bytes = fs::read(&exe)?;
    let hash = optimize::hash(&bytes);
    let watch = bin.join("DotLocalWatch.exe");
    let service = bin.join("DotLocalCompute.exe");
    let receipt = rt.join("desktop.json");
    let info = read(&receipt);
    let trusted = |s: &str| {
        old.is_some_and(|o| o.eq_ignore_ascii_case(s))
            || s == hash
            || info["image"] == s
            || info["previous"] == s
    };
    let previous = if watch.try_exists()? {
        digest(&watch)?
    } else {
        String::new()
    };
    let active = if service.try_exists()? {
        digest(&service)?
    } else {
        String::new()
    };
    for h in [&previous, &active] {
        ensure!(h.is_empty() || trusted(h), "未登记的后台版本，已保留原文件")
    }
    let w = read(&rt.join("watch.json"));
    let lease = rt.join("patrol.lock");
    let blocked = rt.join("STOP").exists()
        || rt.join("PAUSE").exists()
        || root.join("round-complete").exists();
    if locked(&lease)? {
        if w["image"] == hash && previous == hash {
            return Ok(if w["upgrade_waiting"] == true {
                "upgrading"
            } else {
                "attached"
            });
        }
        ensure!(
            !blocked
                && w["upgrade_waiting"] == false
                && w["draining_active"] == false
                && w["image"] == previous,
            "等待后台安全交接"
        );
        let pid = w["pid"]
            .as_u64()
            .and_then(|p| u32::try_from(p).ok())
            .context("巡检进程未就绪")?;
        ensure!(
            win::image(pid).as_deref() == Some(watch.as_path()),
            "巡检程序路径不匹配"
        );
        let request = rt.join("desktop-switch.json");
        save(
            &request,
            &serde_json::to_vec(&json!({"pid":pid,"from":previous,"until":now()+25}))?,
        )?;
        for _ in 0..80 {
            if !locked(&lease)? && win::image(pid).is_none() {
                break;
            }
            std::thread::sleep(Duration::from_millis(250))
        }
        let _ = fs::remove_file(request);
        ensure!(
            !locked(&lease)? && win::image(pid).is_none(),
            "等待旧版巡检完成"
        );
    }
    if blocked
        || rt.join("PAUSE").exists()
        || rt.join("STOP").exists()
        || root.join("round-complete").exists()
    {
        return Ok("held");
    }
    if previous != hash {
        install(&watch, &bytes, &previous)?;
    }
    if active.is_empty() {
        ensure!(!locked(&rt.join("host.lock"))?, "有未登记的主机");
        install(&service, &bytes, "")?;
    }
    // A live, side-by-side scheduler can already be the exact embedded
    // engine. Promote its bytes to the dormant recovery path on next launch.
    // The old desktop and its original watchdog were left intact until now.
    let mut needs_upgrade = !active.is_empty() && active != hash;
    if needs_upgrade && locked(&rt.join("host.lock"))? {
        let state = read(&rt.join("status.json"));
        let staged = bin.join(format!("DotLocalCompute-{hash}.exe"));
        let live = state["pid"]
            .as_u64()
            .and_then(|v| u32::try_from(v).ok())
            .and_then(win::image);
        if live.as_deref() == Some(staged.as_path()) && digest(&staged)? == hash {
            install(&service, &bytes, &active)?;
            needs_upgrade = false;
        }
    }
    save(
        &receipt,
        &serde_json::to_vec(&json!({"image":hash,"previous":active,"installed":now()}))?,
    )?;
    ensure!(digest(&watch)? == hash, "后台映像校验失败");
    let mut launch = win::hidden(&watch);
    launch
        .current_dir(root)
        .arg("watch")
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    if needs_upgrade {
        launch.arg(active).arg("--after-current");
    }
    launch.spawn()?;
    Ok(if needs_upgrade {
        "upgrading"
    } else {
        "starting"
    })
}
pub fn run(args: &[String]) -> Result<Value> {
    let root = PathBuf::from(args.get(2).context("请选择工作目录")?);
    ensure!(
        root.is_absolute() && root.is_dir() && !build::reparse(&root)?,
        "无效的工作目录"
    );
    let conf = root.join("project.conf");
    ensure!(
        conf.is_file() && !build::reparse(&conf)? && wire::load(&fs::read_to_string(&conf)?),
        "请选含有效 project.conf 的计算目录"
    );
    build::validate_repo(&root).context("项目仓库与配置不符")?;
    let p = wire::profile();
    let state = match args[1].as_str() {
        "validate-workspace" => "verified",
        "attach" => activate(&root, args.get(3).map(String::as_str))?,
        _ => bail!("unknown desktop operation"),
    };
    Ok(
        json!({"ok":true,"state":state,"repository":p.repository,"branch":p.branch,"defaults":Limits::defaults(),"image":digest(&env::current_exe()?)?}),
    )
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn live_settings_are_scoped_and_consistent() {
        let lower = json!({"MaxParallel":4,"MaxRustHeavy":1,"ComputeSettings":null});
        assert_eq!(Limits::parse(&lower).unwrap().parallel, 4);
        let over = json!({"MaxParallel":8,"MaxRustHeavy":1});
        assert_eq!(
            Limits::parse(&over).unwrap().parallel,
            Limits::defaults().parallel
        );
        let mut q = json!({"MaxParallel":3,"MaxRustHeavy":1,"ComputeSettings":Limits::defaults()});
        let p = wire::profile();
        let v = &mut q["ComputeSettings"];
        v["version"] = json!(1);
        v["repository"] = json!(p.repository);
        v["branch"] = json!(p.branch);
        v["parallel"] = json!(3);
        v["heavy"] = json!(1);
        v["hold"] = json!(true);
        v["reserve"] = json!(5120);
        v["escalate"] = json!(false);
        assert!(Limits::parse(&q).unwrap().hold);
        assert_eq!(Limits::parse(&q).unwrap().reserve, 5120);
        for (key, bad) in [
            ("parallel", json!(8)),
            ("reserve", json!(4095)),
            ("branch", json!("elsewhere")),
            ("patrol", json!(0)),
            ("heavy", json!(2)),
        ] {
            let mut altered = q.clone();
            altered["ComputeSettings"][key] = bad;
            assert!(Limits::parse(&altered).is_err());
        }
        assert_eq!(Limits::parse(&Value::Null).unwrap(), Limits::defaults());
    }
    #[test]
    fn active_host_excluded_from_replacement() -> Result<()> {
        let p = home().join("install-fixture");
        fs::create_dir_all(&p)?;
        let path = p.join("worker.exe");
        install(&path, b"old", "")?;
        assert!(install(&path, b"new", "other").is_err());
        assert_eq!(fs::read(&path)?, b"old");
        install(&path, b"new", &optimize::hash(b"old"))?;
        assert_eq!(fs::read(&path)?, b"new");
        fs::remove_file(path)?;
        fs::remove_dir(p)?;
        Ok(())
    }
}
