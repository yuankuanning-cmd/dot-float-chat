use super::*;
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;
pub fn url() -> String {
    format!("https://github.com/{}.git", wire::profile().repository)
}
pub fn branch() -> String {
    format!("refs/heads/{}", wire::profile().branch)
}
fn tracking() -> String {
    format!("refs/remotes/source/{}", wire::profile().branch)
}
pub fn validate_repo(root: &Path) -> Result<()> {
    ensure!(
        !reparse(&root.join("source.git"))?
            && read_cmd(git(root).args(["remote", "get-url", "origin"]))?.trim_end_matches(".git")
                == url().trim_end_matches(".git"),
        "configured repository mismatch"
    );
    Ok(())
}
fn git(root: &Path) -> Command {
    let mut g = win::hidden(r"C:\Program Files\Git\cmd\git.exe");
    g.arg("--git-dir")
        .arg(root.join("source.git"))
        .args([
            "-c",
            "credential.interactive=never",
            "-c",
            "core.autocrlf=false",
            "-c",
            "core.hooksPath=NUL",
            "-c",
            "http.version=HTTP/1.1",
            "-c",
            "http.lowSpeedLimit=50",
            "-c",
            "http.lowSpeedTime=45",
        ])
        .env("GCM_INTERACTIVE", "never")
        .env("GIT_TERMINAL_PROMPT", "0");
    g
}
// Never forward command lines, paths, URLs or arbitrary Git stderr to chat.
fn reason(stderr: &[u8]) -> &'static str {
    let s = String::from_utf8_lossy(stderr).to_ascii_lowercase();
    let has = |patterns: &[&str]| patterns.iter().any(|p| s.contains(p));
    if has(&[
        "authentication failed",
        "could not read username",
        "terminal prompts disabled",
        "error: 401",
        "error: 403",
    ]) {
        "authentication-or-permission"
    } else if has(&["no space left", "disk full", "not enough space"]) {
        "disk-full"
    } else if has(&[
        "cannot lock ref",
        "index.lock",
        "unable to create lock",
        "another git process",
    ]) {
        "lock-contention"
    } else if has(&["couldn't find remote ref", "not our ref"]) {
        "remote-ref-missing"
    } else if has(&[
        "bad object",
        "not a valid object",
        "unknown revision",
        "could not get object info",
        "invalid object name",
        "not a valid commit",
        "unable to read tree",
    ]) {
        "missing-or-invalid-object"
    } else if has(&[
        "could not resolve host",
        "couldn't connect",
        "could not connect to server",
        "failed to connect",
        "timed out",
        "operation too slow",
        "connection reset",
        "connection was reset",
        "recv failure",
        "send failure",
        "empty reply from server",
        "network is unreachable",
        "error: 502",
        "error: 503",
        "error: 504",
        "unexpected disconnect",
        "early eof",
        "rpc failed",
        "remote end hung up",
        "ssl connect",
        "schannel:",
    ]) {
        "transport"
    } else if has(&["permission denied", "access is denied", "unable to unlink"]) {
        "file-access"
    } else if has(&["filename too long", "file name too long"]) {
        "path-too-long"
    } else if s.contains("repository not found") {
        "repository-or-permission"
    } else {
        "unclassified"
    }
}
fn read_cmd(c: &mut Command) -> Result<String> {
    let step = c
        .get_args()
        .filter_map(|a| a.to_str())
        .find(|a| {
            matches!(
                *a,
                "remote"
                    | "rev-parse"
                    | "fetch"
                    | "cat-file"
                    | "merge-base"
                    | "rev-list"
                    | "read-tree"
                    | "diff-index"
                    | "ls-files"
                    | "write-tree"
                    | "checkout-index"
            )
        })
        .unwrap_or("toolchain")
        .to_owned();
    let r = c
        .output()
        .with_context(|| format!("command error step={step} launch"))?;
    ensure!(
        r.status.success(),
        "command error step={step} exit={} cause={}",
        r.status.code().unwrap_or(-1),
        reason(&r.stderr)
    );
    Ok(String::from_utf8(r.stdout)?.trim().to_string())
}

fn cached_head(root: &Path, base: &str) -> Option<String> {
    let head = read_cmd(git(root).args(["rev-parse", "--verify", &tracking()])).ok()?;
    if !wire::oid(&head) || read_cmd(git(root).args(["cat-file", "-t", base])).ok()? != "commit" {
        return None;
    }
    (head == base
        || git(root)
            .args(["merge-base", "--is-ancestor", base, &head])
            .output()
            .ok()?
            .status
            .success())
    .then_some(head)
}

fn verified_base(root: &Path, base: &str, live: bool) -> Result<String> {
    // A slow fetch must not serialize patch builds whose bases are already
    // available. The ref resolves atomically to an immutable commit.
    if !live {
        if let Some(head) = cached_head(root, base) {
            return Ok(head);
        }
    }
    // Recheck after acquiring the lock: concurrent jobs for a new base need
    // one fetch. A revision-only request must always contact the remote.
    let _lock = FETCH.lock().map_err(|_| anyhow::anyhow!("fetch lock"))?;
    if !live {
        if let Some(head) = cached_head(root, base) {
            return Ok(head);
        }
    }
    // Fetch only the configured branch. Resolve the ref actually fetched,
    // never an earlier ls-remote answer or an untrusted detached object.
    let fetched = read_cmd(git(root).args([
        "fetch",
        "--no-tags",
        "--no-auto-maintenance",
        "--no-write-fetch-head",
        &url(),
        &format!("+{}:{}", branch(), tracking()),
    ]));
    if let Err(e) = fetched {
        if live && e.to_string().ends_with("cause=transport") {
            if let Some(head) = cached_head(root, base) {
                if transfer::confirms_tip(&head) {
                    return Ok(head);
                }
            }
        }
        return Err(e);
    }
    let head = read_cmd(git(root).args(["rev-parse", "--verify", &tracking()]))?;
    ensure!(
        wire::oid(&head) && read_cmd(git(root).args(["cat-file", "-t", &head]))? == "commit",
        "invalid fetched head"
    );
    ensure!(
        read_cmd(git(root).args(["cat-file", "-t", base]))? == "commit",
        "revision is not a commit"
    );
    let relation = git(root)
        .args(["merge-base", "--is-ancestor", base, &head])
        .output()?;
    if relation.status.code() == Some(1) {
        bail!("wrong branch base")
    }
    ensure!(
        relation.status.success(),
        "command error step=merge-base exit={} cause={}",
        relation.status.code().unwrap_or(-1),
        reason(&relation.stderr)
    );
    Ok(head)
}
static FETCH: std::sync::Mutex<()> = std::sync::Mutex::new(());
#[test]
fn safe_git_reason() {
    for (raw, expected) in [
        (
            "fatal: Authentication failed for https://secret@example.invalid",
            "authentication-or-permission",
        ),
        ("not a valid object name ...", "missing-or-invalid-object"),
        ("fatal: cannot lock ref", "lock-contention"),
        ("error: RPC failed", "transport"),
        (
            "fatal: operation too slow. Less than 50 bytes/sec transferred the last 45 seconds",
            "transport",
        ),
        ("fatal: Recv failure: Connection was reset", "transport"),
        (
            "fatal: Failed to connect to github.com:443 after 21087 ms",
            "transport",
        ),
        (
            "fatal: couldn't find remote ref refs/heads/example",
            "remote-ref-missing",
        ),
        ("other private detail", "unclassified"),
    ] {
        assert_eq!(reason(raw.as_bytes()), expected);
    }
}
pub fn restore(root: &Path, req: &Req, patch: &str, src: &Path, index: &Path) -> Result<String> {
    ensure!(
        wire::oid(&req.base) && wire::request(&req.target, &req.filters),
        "invalid job"
    );
    ensure!(!req.probe, "fixture jobs are not executable");
    {
        if patch.is_empty() {
            ensure!(
                wire::key(&req.task)
                    && !req.fast
                    && transfer::revision_id(&req.task, &req.base, &req.target, &req.filters)
                        == req.id,
                "missing patch or unbound revision"
            );
        } else {
            ensure!(wire::check_patch(patch), "blocked patch");
        }
        let head = verified_base(root, &req.base, patch.is_empty())?;
        let distance =
            read_cmd(git(root).args(["rev-list", "--count", &format!("{}..{head}", req.base)]))?
                .parse::<usize>()?;
        ensure!(distance <= 24, "stale base");
    }
    let invoke = |a: &[&str]| {
        let mut c = git(root);
        c.env("GIT_INDEX_FILE", index)
            .arg("--work-tree")
            .arg(src)
            .current_dir(src)
            .args(a);
        c
    };
    read_cmd(&mut invoke(&["read-tree", &req.base]))?;
    if !patch.is_empty() {
        let mut p = invoke(&["apply", "--cached", "-C1", "--whitespace=nowarn", "-"])
            .stdin(Stdio::piped())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()?;
        p.stdin.take().unwrap().write_all(patch.as_bytes())?;
        ensure!(p.wait()?.success(), "patch mismatch");
        let diff = read_cmd(&mut invoke(&[
            "diff-index",
            "--cached",
            "--no-renames",
            "--name-only",
            "-z",
            &req.base,
            "--",
        ]))?;
        let paths = diff.split_terminator('\0').collect::<Vec<_>>();
        ensure!(
            !paths.is_empty() && paths.len() <= 160 && paths.iter().all(|p| wire::allowed(p)),
            "unexpected path"
        );
        let num = read_cmd(&mut invoke(&[
            "diff-index",
            "--cached",
            "--numstat",
            "--no-renames",
            &req.base,
            "--",
        ]))?;
        ensure!(!num.lines().any(|l| l.starts_with("-\t")), "binary change");
    }
    let files = read_cmd(&mut invoke(&["ls-files", "--stage", "-z"]))?;
    ensure!(
        files
            .split_terminator('\0')
            .all(|l| l.starts_with("100644 ") || l.starts_with("100755 ")),
        "links not permitted"
    );
    let tree = read_cmd(&mut invoke(&["write-tree"]))?;
    ensure!(wire::oid(&tree), "tree digest");
    read_cmd(&mut invoke(&["checkout-index", "--all", "--force"]))?;
    if !patch.is_empty() {
        let fmt = rustbin("rustfmt.exe")?;
        ensure!(fmt.is_file(), "environment preflight: missing rustfmt");
        for line in patch
            .lines()
            .filter_map(|s| s.strip_prefix("diff --git a/"))
        {
            let (path, _) = line.split_once(" b/").context("patch path")?;
            ensure!(wire::allowed(path), "unapproved path");
            let file = src.join(path);
            if file.try_exists()? {
                ensure!(!reparse(&file)? && file.is_file(), "untrusted source");
                ensure!(
                    wire::parses(&fmt, &fs::read(&file)?, &wire::edition(src, path)),
                    "syntax check failed {}",
                    file.file_name().unwrap().to_string_lossy()
                );
            }
        }
    }
    // A fresh isolated snapshot is populated every time. Only exact, unchanged Git
    // entries recover their own previous timestamp, for Cargo's mtime check.
    let slot = src.parent().context("parent")?;
    let stamp = slot.join("source-stamps.json");
    let old: BTreeMap<String, (String, u64)> =
        serde_json::from_slice(&fs::read(&stamp).unwrap_or_default()).unwrap_or_default();
    let mut next = BTreeMap::new();
    for row in files.split_terminator('\0') {
        let (entry, name) = row.split_once('\t').context("index row")?;
        let file = src.join(name);
        if let Some((o, nanos)) = old.get(name) {
            if o == entry && name.ends_with(".rs") {
                let t = UNIX_EPOCH + Duration::from_nanos(*nanos);
                fs::File::options()
                    .write(true)
                    .open(&file)?
                    .set_modified(t)?;
            }
        }
        if name.ends_with(".rs") {
            let t = file
                .metadata()?
                .modified()?
                .duration_since(UNIX_EPOCH)?
                .as_nanos() as u64;
            next.insert(name.to_string(), (entry.to_string(), t));
        }
    }
    save(&stamp, &serde_json::to_vec(&next)?)?;
    Ok(tree)
}
fn rustbin(name: &str) -> Result<PathBuf> {
    let path = PathBuf::from(env::var_os("USERPROFILE").context("user")?)
        .join(".rustup/toolchains/stable-x86_64-pc-windows-msvc/bin")
        .join(name);
    ensure!(path.is_file(), "missing stable MSVC");
    Ok(path)
}
pub(crate) fn variables(tmp: &Path, build: bool) -> Result<BTreeMap<String, String>> {
    let mut m = BTreeMap::new();
    for k in [
        "SystemRoot",
        "WINDIR",
        "SystemDrive",
        "PROCESSOR_ARCHITECTURE",
        "NUMBER_OF_PROCESSORS",
        "ProgramFiles",
        "ProgramFiles(x86)",
        "ProgramW6432",
        "ProgramData",
        "CommonProgramFiles(x86)",
    ] {
        if let Ok(v) = env::var(k) {
            m.insert(k.to_ascii_uppercase(), v);
        }
    }
    m.insert("TMP".into(), tmp.display().to_string());
    m.insert("TEMP".into(), tmp.display().to_string());
    if build {
        for k in ["USERPROFILE", "LOCALAPPDATA", "APPDATA"] {
            if let Ok(v) = env::var(k) {
                m.insert(k.into(), v);
            }
        }
        let bin = rustbin("cargo.exe")?;
        m.insert(
            "PATH".into(),
            format!(
                r"{};C:\Windows\System32;C:\Windows;C:\Program Files\Git\cmd",
                bin.parent().unwrap().display()
            ),
        );
        m.insert("CARGO_NET_OFFLINE".into(), "true".into());
        m.insert("CARGO_TERM_COLOR".into(), "never".into());
    } else {
        m.insert("PATH".into(), r"C:\Windows\System32;C:\Windows".into());
        for key in ["LOCALAPPDATA", "USERPROFILE", "APPDATA"] {
            m.insert(key.into(), env::var(key)?);
        }
        let sys = m.remove("SYSTEMROOT").unwrap();
        m.insert("SystemRoot".into(), sys);
    }
    Ok(m)
}
fn stage(slot: &Path, desc: &str) -> Result<()> {
    save(&slot.join("phase.txt"), desc.as_bytes())
}
pub fn execute(
    root: &Path,
    n: usize,
    r: &Req,
    patch: &str,
    evidence: &Path,
    reuse_only: bool,
    meter: &memory::Meter,
) -> Result<Report> {
    let slot = root.join(format!("slot-{n}"));
    fs::create_dir_all(&slot)?;
    ensure!(!reparse(&slot)?, "unsafe slot");
    let src = slot.join("src");
    let index = slot.join("index");
    let tmp = slot.join("temp");
    let target = slot.join("target");
    let stop = root.join("runtime/STOP");
    let _guard = Clean(slot.clone());
    stage(&slot, "prepare")?;
    clean(&slot, false)?;
    fs::create_dir_all(&target)?;
    ensure!(!reparse(&target)?, "unsafe target");
    fs::create_dir_all(&src)?;
    fs::create_dir_all(&tmp)?;
    let mut companions = preflight::Companions::default();
    let mut boxed = win::Boxed::new(&format!("s{n}.{}", now()))?;
    boxed.grant(&src)?;
    let tree = restore(root, r, patch, &src, &index)?;
    let (pkg, kind) = r.target.split_once('/').unwrap_or((&r.target, "lib"));
    let package = wire::profile().package(pkg).context("unknown package")?;
    let project = src.join(&package.path);
    ensure!(project.join("Cargo.toml").is_file(), "unknown package");
    stage(&slot, "preflight")?;
    preflight::prepare(root, pkg, &src, evidence).context("environment preflight")?;
    let cargo = rustbin("cargo.exe")?;
    let mut args = vec![
        "test",
        "--message-format=json",
        "--release",
        "--locked",
        "--offline",
        "--no-run",
        "-j",
        "2",
        "-p",
    ]
    .into_iter()
    .map(String::from)
    .collect::<Vec<_>>();
    args.push(package.cargo.clone());
    if kind == "lib" {
        args.push("--lib".into());
    } else {
        args.extend(["--test".into(), kind.into()]);
    }
    args.push("--target-dir".into());
    args.push(target.display().to_string());
    let mut vars = variables(&tmp, true)?;
    if r.fast {
        args.retain(|s| s != "--release");
        vars.insert("CARGO_PROFILE_DEV_DEBUG".into(), "0".into());
        vars.insert("CARGO_PROFILE_DEV_INCREMENTAL".into(), "false".into());
    }
    let mut spec = json!({"job":r,"tree":tree,"command":args,"toolchain":read_cmd(win::hidden(rustbin("rustc.exe")?).arg("-vV"))?,"slot":n,"sandbox":"AppContainer zero capabilities + private desktop","started":now()});
    let build_id = optimize::identity(&spec, &vars, &cargo)?;
    spec["build_id"] = json!(build_id);
    let marker = optimize::profile_manifest(&slot, r.fast);
    let cache = optimize::read(&marker);
    let log = evidence.join("build.log");
    let prev: Value =
        serde_json::from_slice(&fs::read(evidence.join("spec.json")).unwrap_or_default())
            .unwrap_or_default();
    let same = ["tree", "command", "toolchain", "slot", "job", "build_id"]
        .iter()
        .all(|&k| spec[k] == prev[k]);
    let digest = fs::read_to_string(evidence.join("binary.sha256")).unwrap_or_default();
    let resume = same
        && digest.len() == 64
        && log.is_file()
        && fs::read_to_string(&log)?.contains("\"reason\":\"build-finished\",\"success\":true")
        && evidence.join("resume").is_file();
    let origin = cache["origin"]
        .as_str()
        .filter(|x| wire::oid(x) && cache["build_id"] == build_id);
    let mut cached = None;
    if let Some(id) = origin {
        stage(&slot, "verify")?;
        let prior = optimize::evidence(root, id, &cache);
        match optimize::verified(&prior, &target, &build_id, kind, pkg) {
            Ok(log) => {
                cached = Some(log);
                spec["reused_from"] = json!(id);
            }
            Err(_) => {
                // Do not let Cargo report a tampered executable as fresh.
                ensure!(
                    !reparse(&target)?
                        && target.canonicalize()?.parent() == Some(slot.canonicalize()?.as_path()),
                    "unowned target"
                );
                fs::remove_dir_all(&target)?;
                fs::create_dir(&target)?;
            }
        }
    }
    let reused = cached.is_some();
    if reuse_only && !reused {
        if marker.is_file() {
            fs::remove_file(&marker)?;
        }
        bail!("reschedule build");
    }
    let (code, build_s) = if let Some(verified) = cached {
        save(
            &evidence.join("spec.json"),
            &serde_json::to_vec_pretty(&spec)?,
        )?;
        save(&log, &verified)?;
        (0, 0)
    } else if resume
        && origin.is_none()
        && optimize::verified(evidence, &target, &build_id, kind, pkg).is_ok()
    {
        let elapsed = log
            .metadata()?
            .modified()?
            .duration_since(UNIX_EPOCH)?
            .as_secs()
            .saturating_sub(prev["started"].as_u64().unwrap_or(now()));
        (0, elapsed)
    } else {
        save(
            &evidence.join("spec.json"),
            &serde_json::to_vec_pretty(&spec)?,
        )?;
        if marker.is_file() {
            fs::remove_file(&marker)?;
        }
        let build_at = Instant::now();
        if r.fast {
            stage(&slot, "check")?;
            let mut check = args.clone();
            check[0] = "check".into();
            check.retain(|s| s != "--no-run");
            let file = evidence.join("check.log");
            let rc = meter.run(
                &cargo,
                &check,
                &src,
                &file,
                &vars,
                None,
                Duration::from_secs(1800),
                &stop,
            )?;
            if rc != 0 {
                let raw = fs::read_to_string(&file)?;
                let err = raw
                    .lines()
                    .filter_map(|s| serde_json::from_str::<Value>(s).ok())
                    .filter(|v| v["message"]["level"] == "error")
                    .filter_map(|v| {
                        v["message"]["rendered"]
                            .as_str()
                            .map(|s| diagnostics::clean(s, 300))
                    })
                    .take(3)
                    .collect::<Vec<_>>();
                bail!(
                    "build exit={rc} check {}",
                    if err.is_empty() {
                        diagnostics::failure(&raw)
                    } else {
                        err.join(" / ")
                    }
                )
            }
        }
        stage(&slot, if r.fast { "fast" } else { "compile" })?;
        let code = meter.run(
            &cargo,
            &args,
            &src,
            &log,
            &vars,
            None,
            Duration::from_secs(5400),
            &stop,
        )?;
        (code, build_at.elapsed().as_secs())
    };
    let rows = fs::read_to_string(log)?;
    let mut errors = Vec::new();
    let mut artifact = None;
    for line in rows.lines() {
        let Ok(v) = serde_json::from_str::<Value>(line) else {
            continue;
        };
        if v["reason"] == "compiler-message" && v["message"]["level"] == "error" {
            let msg = &v["message"];
            let code = msg["code"]["code"].as_str().unwrap_or("rustc");
            let span = &msg["spans"][0];
            let file = span["file_name"]
                .as_str()
                .and_then(|s| Path::new(s).file_name()?.to_str())
                .unwrap_or("build");
            errors.push(format!(
                "{}@{}#{} {}",
                safe(code),
                safe(file),
                span["line_start"].as_u64().unwrap_or(0),
                diagnostics::clean(msg["message"].as_str().unwrap_or(""), 200)
            ));
        }
        if v["reason"] == "compiler-artifact"
            && v["profile"]["test"] == true
            && v["target"]["kind"].as_array().is_some_and(|a| {
                a.iter()
                    .any(|i| i == if kind == "lib" { "lib" } else { "test" })
            })
            && (kind == "lib" || v["target"]["name"] == kind)
        {
            if let Some(x) = v["executable"].as_str() {
                ensure!(artifact.is_none(), "multiple targets");
                artifact = Some(PathBuf::from(x));
            }
        }
    }
    if code != 0 {
        bail!(
            "build exit={code} {} {}",
            if errors.is_empty() {
                diagnostics::failure(&rows)
            } else {
                errors.iter().take(4).cloned().collect::<Vec<_>>().join(",")
            },
            if rows.contains("--offline") {
                "offline-dependency"
            } else {
                ""
            }
        )
    }
    let exe = artifact.context("missing test binary")?.canonicalize()?;
    ensure!(
        exe.starts_with(target.canonicalize()?) && exe.extension().is_some_and(|x| x == "exe"),
        "bad executable"
    );
    if kind != "lib" {
        for item in rows
            .lines()
            .filter_map(|s| serde_json::from_str::<Value>(s).ok())
        {
            if item["reason"] != "compiler-artifact"
                || item["target"]["kind"] != json!(["bin"])
                || item["target"]["name"] != package.cargo
            {
                continue;
            }
            if let Some(exe) = item["executable"].as_str() {
                let app = PathBuf::from(exe).canonicalize()?;
                ensure!(
                    app.starts_with(target.canonicalize()?)
                        && app.is_file()
                        && app.extension().is_some_and(|x| x == "exe"),
                    "CLI outside slot"
                );
                boxed.cli(&app)?;
                companions
                    .stage(&app, &src, evidence, &mut boxed)
                    .context("environment preflight: child runtime")?;
                save(
                    &evidence.join("cli.sha256"),
                    format!("{:x}", Sha256::digest(fs::read(app)?)).as_bytes(),
                )?;
            }
        }
    }
    let run_exe = src.join("local-test.exe");
    preflight::verify(&src, evidence).context("environment recheck")?;
    fs::copy(&exe, &run_exe)?;
    let exe_sha = format!("{:x}", Sha256::digest(fs::read(&run_exe)?));
    if reused {
        let prior = optimize::evidence(root, origin.context("cache origin")?, &cache);
        ensure!(
            fs::read_to_string(prior.join("binary.sha256"))? == exe_sha,
            "cached test changed"
        );
        if prior.join("cli.sha256").exists() {
            ensure!(
                fs::read(prior.join("cli.sha256"))? == fs::read(evidence.join("cli.sha256"))?,
                "cached CLI changed"
            );
        }
    } else if resume && origin.is_none() {
        ensure!(digest == exe_sha, "cached executable changed")
    }
    save(&evidence.join("binary.sha256"), exe_sha.as_bytes())?;
    save(
        &marker,
        &serde_json::to_vec(
            &json!({"hint":optimize::hint(r,patch),"build_id":build_id,"origin":r.id,"target":r.target,"fast":r.fast,"screen":evidence.ends_with("screen")}),
        )?,
    )?;
    stage(&slot, "test")?;
    let sandbox_tmp = boxed.scratch()?;
    let mut report = Report {
        tree,
        reused,
        fast: r.fast,
        build_s,
        passed: 0,
        ignored: 0,
        tests_ms: 0,
        groups: vec![],
        metrics: success::Capture::default(),
    };
    let mut bad = BTreeMap::<String, Vec<String>>::new();
    let mut failures = Vec::new();
    for (i, f) in r.filters.split(',').enumerate() {
        let threads = if package.mode == "cli" && kind != "lib" {
            1
        } else {
            2
        };
        // Keep successful stdout grouped by test, including in parallel suites.
        // libtest still owns the final status line used by counts().
        let mut a = vec![
            format!("--test-threads={threads}"),
            "--color=never".into(),
            "--show-output".into(),
        ];
        if f != "ALL" {
            a.push(f.to_string());
        }
        let log = evidence.join(format!(
            "{}test-{i}.log",
            if resume { "retry-" } else { "" }
        ));
        let t = Instant::now();
        let code = meter.run(
            &run_exe,
            &a,
            &project,
            &log,
            &variables(&sandbox_tmp, false)?,
            Some(&boxed),
            Duration::from_secs(3600),
            &stop,
        )?;
        let data = fs::read_to_string(log)?;
        let elapsed = t.elapsed().as_millis() as u64;
        let (passed, ignored) = counts(&data, code).unwrap_or((0, 0));
        report
            .groups
            .push(json!({"args":a,"exit":code,"ms":elapsed,"passed":passed,"ignored":ignored}));
        report.passed += passed;
        report.ignored += ignored;
        report.tests_ms += elapsed;
        if passed > 0 {
            report.metrics.add_group(i + 1, &data);
        }
        if passed == 0 {
            let data = diagnostics::failures_only(&data);
            let examples = data
                .lines()
                .filter_map(|s| s.strip_prefix("test ")?.strip_suffix(" ... FAILED"))
                .take(2)
                .map(safe)
                .collect::<Vec<_>>()
                .join(",");
            let reason = diagnostics::failure(&data);
            failures.push(diagnostics::group(i + 1, f, code, &data));
            save(
                &evidence.join("groups.json"),
                &serde_json::to_vec_pretty(&failures)?,
            )?;
            let group = if examples.is_empty() || examples == f {
                format!("{}", i + 1)
            } else {
                format!("{} {examples}", i + 1)
            };
            bad.entry(format!("exit={code} {reason}"))
                .or_default()
                .push(group);
        }
        save(
            &evidence.join("tests.json"),
            &serde_json::to_vec_pretty(&report)?,
        )?;
    }
    ensure!(
        bad.is_empty(),
        "failed or zero matches {}",
        bad.into_iter()
            .map(|(reason, groups)| format!("组{} {reason}", groups.join(",")))
            .collect::<Vec<_>>()
            .join(" / ")
            .chars()
            .take(1000)
            .collect::<String>()
    );
    Ok(report)
}
pub(crate) fn counts(data: &str, exit: u32) -> Option<(u64, u64)> {
    if exit != 0 {
        return None;
    }
    let s = data
        .lines()
        .rev()
        .find(|s| !s.trim().is_empty())?
        .strip_prefix("test result: ok. ")?;
    let (p, rest) = s.split_once(" passed; 0 failed; ")?;
    let i = rest.split_once(" ignored;")?.0;
    Some((p.parse().ok()?, i.parse().ok()?))
}
#[derive(Serialize, Debug)]
pub struct Report {
    pub tree: String,
    pub reused: bool,
    pub fast: bool,
    pub build_s: u64,
    pub passed: u64,
    pub ignored: u64,
    pub tests_ms: u64,
    pub groups: Vec<Value>,
    #[serde(skip_serializing_if = "success::Capture::is_empty")]
    pub metrics: success::Capture,
}
fn safe(s: &str) -> String {
    s.chars()
        .filter(|c| c.is_ascii_alphanumeric() || "_:.-".contains(*c))
        .take(80)
        .collect()
}
pub fn reparse(p: &Path) -> Result<bool> {
    use std::os::windows::fs::MetadataExt;
    Ok(fs::symlink_metadata(p)?.file_attributes() & 0x400 != 0)
}
pub fn clean(slot: &Path, caches: bool) -> Result<()> {
    ensure!(
        slot.parent() == Some(home())
            && slot
                .file_name()
                .and_then(|s| s.to_str()?.strip_prefix("slot-")?.parse::<usize>().ok())
                .is_some_and(|n| n > 0)
            && !reparse(slot)?
            && !reparse(home())?,
        "slot path"
    );
    for name in ["src", "temp", "scratch", "target"] {
        if name == "target" && !caches {
            continue;
        }
        let p = slot.join(name);
        if p.try_exists()? {
            ensure!(
                p.is_dir()
                    && !reparse(&p)?
                    && p.canonicalize()?.parent() == Some(&slot.canonicalize()?),
                "unowned directory"
            );
            fs::remove_dir_all(&p)?;
        }
    }
    for name in ["index", "index.lock"] {
        let p = slot.join(name);
        if p.is_file() {
            ensure!(!reparse(&p)?, "index link");
            fs::remove_file(p)?;
        }
    }
    Ok(())
}
struct Clean(PathBuf);
impl Drop for Clean {
    fn drop(&mut self) {
        if let Err(e) = clean(&self.0, false) {
            let _ = stage(&self.0, &format!("cleanup pending {e}"));
        } else {
            let _ = stage(&self.0, "idle");
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn box_start() -> Result<()> {
        let b = win::Boxed::new(&format!("check.{}", now()))?;
        let p = home().join(format!("sandbox-{}-{}", now(), std::process::id()));
        fs::create_dir_all(&p)?;
        b.grant(&p)?;
        let exe = p.join("probe.exe");
        fs::write(home().join("probe-private.txt"), b"hidden")?;
        let compiled = win::hidden(rustbin("rustc.exe")?)
            .args(["--test", "-C", "debuginfo=0", "tests/probe.rs", "-o"])
            .arg(&exe)
            .output()?;
        ensure!(compiled.status.success(), "probe build");
        let tmp = b.scratch()?;
        let log = p.join("test.log");
        let rc = memory::Meter::default().run(
            &exe,
            &["--exact".into(), "isolated_compute".into()],
            &p,
            &log,
            &variables(&tmp, false)?,
            Some(&b),
            Duration::from_secs(10),
            &p.join("STOP"),
        );
        fs::remove_file(exe)?;
        assert_eq!(rc?, 0);
        assert_eq!(counts(&fs::read_to_string(&log)?, 0), Some((1, 0)));
        fs::remove_file(log)?;
        fs::remove_file(p.join("test.peak-mib"))?;
        fs::remove_file(home().join("probe-private.txt"))?;
        let pdb = p.join("probe.pdb");
        if pdb.is_file() {
            fs::remove_file(pdb)?;
        }
        fs::remove_dir(p)?;
        Ok(())
    }
    #[test]
    fn empty_failed_and_real() {
        let good="test result: ok. 10 passed; 0 failed; 2 ignored; 0 measured; 0 filtered out; finished in 0.00s\n\n";
        assert_eq!(counts(good, 0), Some((10, 2)));
        assert_eq!(counts(good, 1), None);
        assert!(counts("test result: FAILED.", 0).is_none());
        assert_eq!(
            counts(&good.replace("10 passed", "0 passed"), 0),
            Some((0, 2))
        );
    }
}
