//! Local-only STAFSim UI test lane. Never interprets user or chat text as a command.
use anyhow::{bail, ensure, Context, Result};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::{
    env, fs,
    fs::File,
    io::{BufRead, BufReader, Read, Seek, SeekFrom, Write},
    os::windows::{ffi::OsStrExt, process::CommandExt},
    path::{Path, PathBuf},
    process::{Child, Command, Stdio},
    thread::sleep,
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};
use windows_sys::Win32::{
    Storage::FileSystem::{
        MoveFileExW, MoveFileW, MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH,
    },
    System::Threading::{BELOW_NORMAL_PRIORITY_CLASS, CREATE_NO_WINDOW},
};
mod cases;
mod desktop;
mod relay;

fn now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs()
}
fn fresh(p: &Path, seconds: u64) -> bool {
    p.metadata()
        .and_then(|m| m.modified())
        .ok()
        .and_then(|t| t.elapsed().ok())
        .is_some_and(|d| d.as_secs() < seconds)
}
fn read(path: impl AsRef<Path>) -> Result<Value> {
    let raw = fs::read_to_string(path)?;
    Ok(serde_json::from_str(raw.trim_start_matches('\u{feff}'))?)
}
fn regular(p: &Path) -> Result<()> {
    use std::os::windows::fs::MetadataExt;
    let md = fs::symlink_metadata(p)?;
    ensure!(
        md.file_attributes() & 0x400 == 0 && (md.is_file() || md.is_dir()),
        "reparse point"
    );
    Ok(())
}
fn write(path: &Path, value: &impl Serialize, replace: bool) -> Result<()> {
    let bytes = serde_json::to_vec_pretty(value)?;
    if replace && fs::read(path).is_ok_and(|v| v == bytes) {
        return Ok(());
    }
    let p = path.with_extension(format!("ui-{}-{}.tmp", std::process::id(), now()));
    let mut tmp = File::create_new(&p)?;
    tmp.write_all(&bytes)?;
    tmp.sync_all()?;
    drop(tmp);
    let wide = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
    let (a, b) = (wide(&p), wide(path));
    let ok = unsafe {
        if replace {
            MoveFileExW(
                a.as_ptr(),
                b.as_ptr(),
                MOVEFILE_WRITE_THROUGH | MOVEFILE_REPLACE_EXISTING,
            )
        } else {
            MoveFileW(a.as_ptr(), b.as_ptr())
        }
    };
    if ok == 0 {
        let e = std::io::Error::last_os_error();
        let _ = fs::remove_file(&p);
        return Err(e.into());
    }
    Ok(())
}
fn oid(s: &str) -> bool {
    s.len() == 40
        && s.bytes()
            .all(|b| b.is_ascii_hexdigit() && !b.is_ascii_uppercase())
}
fn id(data: &str) -> String {
    format!("{:x}", Sha256::digest(data.as_bytes()))[..40].to_owned()
}
fn digest(p: &Path) -> Result<String> {
    regular(p)?;
    let mut f = File::open(p)?;
    let mut h = Sha256::new();
    std::io::copy(&mut f, &mut h)?;
    Ok(format!("{:x}", h.finalize()))
}
fn tree_hash(dir: &Path) -> Result<String> {
    fn walk(root: &Path, p: &Path, h: &mut Sha256) -> Result<()> {
        regular(p)?;
        if p.is_file() {
            let rel = p.strip_prefix(root)?.to_str().context("filename")?;
            h.update((rel.len() as u64).to_le_bytes());
            h.update(rel.as_bytes());
            h.update(digest(p)?);
            return Ok(());
        }
        let mut names = fs::read_dir(p)?
            .map(|e| e.map(|v| v.path()))
            .collect::<std::io::Result<Vec<_>>>()?;
        names.sort();
        for f in names {
            walk(root, &f, h)?;
        }
        Ok(())
    }
    let mut h = Sha256::new();
    walk(dir, dir, &mut h)?;
    Ok(format!("{:x}", h.finalize()))
}
#[derive(Clone)]
struct Env {
    root: PathBuf,
    chat: PathBuf,
    compute: PathBuf,
    rev: String,
}
impl Env {
    fn load(root: PathBuf) -> Result<Self> {
        ensure!(root.is_absolute(), "absolute UI workspace required");
        regular(&root)?;
        let chat = PathBuf::from(env::var_os("APPDATA").context("appdata")?).join("DotFloatChat");
        let cfg = PathBuf::from(env::var_os("LOCALAPPDATA").context("localappdata")?)
            .join("DotFloatChat/workspace.txt");
        let compute = PathBuf::from(
            fs::read_to_string(cfg)?
                .trim()
                .trim_start_matches('\u{feff}'),
        );
        let rev = fs::read_to_string(root.join("commit.txt"))?
            .trim()
            .to_string();
        ensure!(oid(&rev), "bad commit");
        for name in ["evidence", "sessions", "runtime"] {
            let p = root.join(name);
            fs::create_dir_all(&p)?;
            regular(&p)?;
        }
        Ok(Self {
            root,
            chat,
            compute,
            rev,
        })
    }
    fn controller(&self) -> PathBuf {
        self.root.join("bin/window.exe")
    }
    fn build_failure(&self) -> Result<Option<String>> {
        let file = self.runtime("build-failure.json");
        if self.runtime("pinned.json").exists() || !file.exists() {
            return Ok(None);
        }
        regular(&file)?;
        let data = read(&file)?;
        let log = self.root.join("logs/package.txt");
        let hash = digest(&log)?;
        ensure!(
            data["rev"] == self.rev && data["sha256"] == hash,
            "stale build evidence"
        );
        let text = fs::read_to_string(&log)?;
        ensure!(
            text.lines()
                .any(|s| s.starts_with("Error: failed:")
                    || s.starts_with("error: could not compile")),
            "missing build failure"
        );
        let codes = text
            .lines()
            .filter_map(|s| {
                s.strip_prefix("error[")
                    .and_then(|v| v.split_once(']'))
                    .map(|v| v.0)
            })
            .filter(|s| {
                s.len() == 5 && s.starts_with('E') && s[1..].bytes().all(|v| v.is_ascii_digit())
            })
            .take(5)
            .collect::<Vec<_>>()
            .join("/");
        let desc = if text.contains("stafsim-board") && text.contains("stage_board.exe") {
            "正式画板"
        } else {
            "正式工作台"
        };
        Ok(Some(format!(
            "{desc}编译失败 {codes}，未启动界面。请用可构建的已登记新版本复验"
        )))
    }
    fn snapshot(&self, requested: &str) -> Result<Self> {
        if requested == self.rev {
            return Ok(self.clone());
        }
        ensure!(oid(requested), "invalid revision");
        let versions = self.root.join("revisions");
        regular(&versions)?;
        let nested = versions.join(requested);
        regular(&nested)?;
        let env = Self::load(nested)?;
        ensure!(
            env.compute == self.compute
                && env.rev == requested
                && env.runtime("pinned.json").is_file(),
            "unverified additional revision"
        );
        Ok(env)
    }
    fn app(&self) -> PathBuf {
        self.root.join("dist/app")
    }
    fn fixture(&self, name: &str) -> PathBuf {
        self.root
            .join("src/cases")
            .join(name)
            .join(format!("{name}.staf"))
    }
    fn runtime(&self, name: &str) -> PathBuf {
        self.root.join("runtime").join(name)
    }
    fn lock(&self) -> Result<File> {
        let lock = File::options()
            .create(true)
            .truncate(false)
            .write(true)
            .open(self.runtime("ui.lock"))?;
        lock.try_lock()
            .context("another UI lane owns the workspace")?;
        Ok(lock)
    }
    fn project(&self) -> Result<(String, String)> {
        let policy = self.compute.join("project.conf");
        regular(&policy)?;
        let conf = fs::read_to_string(&policy)?;
        let get = |key: &str| -> Result<String> {
            let mut values = conf.lines().filter_map(|s| s.trim().strip_prefix(key));
            let v = values.next().context("missing local project policy")?;
            ensure!(
                values.next().is_none()
                    && v.split('/').all(|p| !p.is_empty()
                        && !p.starts_with('.')
                        && !p.contains("..")
                        && p.bytes()
                            .all(|b| b.is_ascii_alphanumeric() || b"._-".contains(&b))),
                "invalid local project policy"
            );
            Ok(v.to_owned())
        };
        let repo = get("repository=")?;
        ensure!(repo.split('/').count() == 2, "invalid repository");
        Ok((repo, get("branch=")?))
    }
    fn fingerprint(&self) -> Result<Value> {
        let (repository, branch) = self.project()?;
        let git = |args: &[&str]| -> Result<String> {
            let child = Command::new(r"C:\Program Files\Git\cmd\git.exe")
                .arg("--git-dir")
                .arg(self.compute.join("source.git"))
                .args(["-c", "core.hooksPath=NUL", "-c", "core.autocrlf=false"])
                .args(args)
                .creation_flags(CREATE_NO_WINDOW)
                .output()?;
            ensure!(child.status.success(), "trusted source check failed");
            Ok(String::from_utf8(child.stdout)?.trim().into())
        };
        // A reviewed, locally registered candidate is keyed by its precise Git
        // tree, never by the parent commit. An order cannot create a registration.
        let candidate = self.root.join("reviewed-candidate.json");
        let mut object_kind = "commit";
        let mut base = self.rev.clone();
        if candidate.is_file() {
            regular(&candidate)?;
            let metadata = read(&candidate)?;
            let job = metadata["job"].as_str().context("candidate job")?;
            ensure!(
                oid(job) && metadata["tree"] == self.rev,
                "candidate identity"
            );
            let dir = self.compute.join("evidence").join(job);
            regular(&dir)?;
            let file = dir.join("candidate.patch");
            regular(&file)?;
            let result = read(dir.join("result.json"))?;
            ensure!(
                result["outcome"] == "pass"
                    && result["fast"] != true
                    && result["id"] == job
                    && result["notice"]
                        .as_str()
                        .unwrap_or("")
                        .split_ascii_whitespace()
                        .any(|s| s == format!("tree={}", self.rev)),
                "missing formal candidate evidence"
            );
            ensure!(
                git(&[
                    "hash-object",
                    "--no-filters",
                    file.to_str().context("patch")?
                ])? == job,
                "candidate changed"
            );
            let bytes = fs::read_to_string(&file)?;
            let header = bytes
                .lines()
                .next()
                .context("candidate header")?
                .split_ascii_whitespace()
                .collect::<Vec<_>>();
            ensure!(
                header.len() == 6
                    && header[0] == "DOTPATCH1"
                    && header[1] == result["key"]
                    && oid(header[2]),
                "candidate header"
            );
            base = header[2].into();
            object_kind = "tree";
        }
        ensure!(
            git(&["cat-file", "-t", &self.rev])? == object_kind,
            "expected exact registered type"
        );
        ensure!(
            git(&["remote", "get-url", "origin"])?.trim_end_matches(".git")
                == format!("https://github.com/{repository}"),
            "configured repository mismatch"
        );
        git(&[
            "merge-base",
            "--is-ancestor",
            &base,
            &format!("refs/remotes/source/{branch}"),
        ])?;
        let tree = git(&["rev-parse", &format!("{}^{{tree}}", self.rev)])?;
        ensure!(
            tree == fs::read_to_string(self.root.join("tree.txt"))?.trim(),
            "source tree mismatch"
        );
        let mut fixtures = json!({});
        for model in cases::MODELS {
            let p = self.fixture(model);
            let rel = format!("cases/{model}/{model}.staf");
            ensure!(
                git(&["rev-parse", &format!("{}:{rel}", self.rev)])?
                    == git(&["hash-object", "--no-filters", p.to_str().context("model")?])?,
                "model mismatch"
            );
            fixtures[model] = json!(digest(&p)?);
        }
        let app = self.app();
        for p in [
            "STAFSim Workbench.exe",
            "runtime/STAFSim Workbench.exe",
            "runtime/resources/app.asar",
            "stafsim.exe",
        ] {
            ensure!(app.join(p).is_file(), "application incomplete");
        }
        Ok(
            json!({"rev":self.rev,"tree":tree,"kind":object_kind,"base":base,"controller":digest(&self.controller())?,"payload":tree_hash(&app)?,"models":fixtures}),
        )
    }
    fn pin(&self) -> Result<()> {
        let signal = self.runtime("ui-ready.json");
        if signal.exists() {
            write(&signal, &json!({"rev":self.rev,"pin":null}), true)?;
        }
        let fp = self.fingerprint()?;
        desktop::preflight(self)?;
        write(&self.runtime("pinned.json"), &fp, true)?;
        // Only a completed local pin may announce a version. No chat input can register one.
        let pin = digest(&self.runtime("pinned.json"))?;
        write(&signal, &json!({"rev":self.rev,"pin":pin}), true)?;
        println!("verified {} {}", self.rev, fp["payload"]);
        Ok(())
    }
}
fn main() -> Result<()> {
    let args: Vec<String> = env::args().collect();
    let cfg = Env::load(PathBuf::from(args.get(1).context("absolute UI root")?))?;
    let _lock = cfg.lock()?;
    cfg.project()?;
    match args.get(2).map(String::as_str) {
        Some("pin") => cfg.pin(),
        Some("collect") => relay::collect(&cfg),
        Some("serve") => relay::serve(&cfg),
        Some("gallery") => desktop::gallery(&cfg, &args[3..]),
        Some("local") => {
            let name = args.get(3).context("profile")?;
            ensure!(cases::known(name), "unknown local profile");
            let test = id(&format!("local/{}/{}/{}", cfg.rev, name, now()));
            let out = desktop::run(&cfg, &test, name)?;
            println!("{} {test} {}", out.0, out.1);
            ensure!(out.0 == "STEPS_OK", "check did not pass");
            Ok(())
        }
        _ => bail!("dot-ui <root> pin | collect | serve | gallery | local <profile>"),
    }
}
