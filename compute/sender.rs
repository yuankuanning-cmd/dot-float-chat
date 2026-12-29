//! Dot cloud sender. Compile with rustc --edition=2021 sender.rs -o /tmp/dot-submit.
//! Run from the isolated worktree root. No change to the working index or branch.
use std::{
    env, fs,
    io::Write,
    path::PathBuf,
    process::{Command, Stdio},
};
#[derive(Debug, Clone)]
pub struct Package {
    pub cargo: String,
    pub path: String,
    pub mode: String,
    pub cold: u64,
    pub title: String,
}
#[derive(Debug)]
pub struct Profile {
    pub repository: String,
    pub branch: String,
    pub parallel: u64,
    pub heavy: u64,
    pub finish: String,
    pub sender: String,
    pub patrol: u64,
    pub gap: u64,
    pub reserve: u64,
    pub cache: u64,
    pub age: u64,
    pub escalate: bool,
    pub packages: std::collections::BTreeMap<String, Package>,
    pub labels: std::collections::BTreeMap<String, String>,
}
fn part(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 120
        && s != "."
        && s != ".."
        && !s.starts_with('-')
        && !s.ends_with('.')
        && !s.contains("..")
        && s.bytes()
            .all(|c| c.is_ascii_alphanumeric() || b"._-".contains(&c))
}
impl Profile {
    pub fn parse(s: &str) -> Option<Self> {
        let mut packages = std::collections::BTreeMap::new();
        let mut labels = std::collections::BTreeMap::new();
        let mut m = std::collections::BTreeMap::new();
        for row in s
            .trim_start_matches('\u{feff}')
            .lines()
            .map(str::trim)
            .filter(|l| !l.starts_with('#') && !l.is_empty())
        {
            let (k, v) = row.split_once('=')?;
            match k {
                "package" => {
                    let f = v.split('|').collect::<Vec<_>>();
                    if f.len() != 6
                        || !simple(f[0])
                        || !part(f[1])
                        || !(f[2] == "." || f[2].split('/').all(part))
                        || !matches!(f[3], "lib" | "test" | "cli")
                    {
                        return None;
                    }
                    let cold = f[4].parse().ok()?;
                    if !(1024..=11264).contains(&cold)
                        || packages
                            .insert(
                                f[0].to_owned(),
                                Package {
                                    cargo: f[1].into(),
                                    path: f[2].into(),
                                    mode: f[3].into(),
                                    cold,
                                    title: f[5].into(),
                                },
                            )
                            .is_some()
                    {
                        return None;
                    }
                }
                "label" => {
                    let (k, v) = v.split_once('|')?;
                    labels.insert(k.into(), v.into());
                }
                _ => {
                    if m.insert(k, v).is_some() {
                        return None;
                    }
                }
            }
        }
        let mut get = |name| m.remove(name);
        let p = Self {
            repository: get("repository")?.into(),
            branch: get("branch")?.into(),
            parallel: get("parallel")?.parse().ok()?,
            heavy: get("heavy")?.parse().ok()?,
            finish: get("finish")?.into(),
            sender: get("sender_object").unwrap_or_default().into(),
            patrol: get("patrol_minutes")?.parse().ok()?,
            gap: get("heavy_gap_seconds")?.parse().ok()?,
            reserve: get("reserve_mib")?.parse().ok()?,
            cache: get("cache_mib")?.parse().ok()?,
            age: get("cache_age_minutes")?.parse().ok()?,
            escalate: get("escalate")?.parse().ok()?,
            packages,
            labels,
        };
        (m.is_empty()
            && !p.packages.is_empty()
            && p.repository.split('/').count() == 2
            && p.repository.split('/').all(part)
            && p.branch.split('/').all(part)
            && (1..=p.parallel).contains(&p.heavy)
            && (1..=1440).contains(&p.patrol)
            && (4096..=1_048_576).contains(&p.reserve)
            && p.cache <= 1_048_576
            && p.gap <= 3600
            && p.age <= 43200
            && (p.sender.is_empty() || oid(&p.sender))
            && (p.finish.is_empty() || key(&p.finish)))
        .then_some(p)
    }
    pub fn package(&self, t: &str) -> Option<&Package> {
        self.packages.get(t.split('/').next()?)
    }
    pub fn accepts(&self, t: &str) -> bool {
        let (name, kind) = t.split_once('/').unwrap_or((t, "lib"));
        self.packages
            .get(name)
            .is_some_and(|p| kind == "lib" || (p.mode != "lib" && simple(kind)))
    }
    pub fn permits(&self, s: &str) -> bool {
        self.packages.values().any(|pkg| {
            let rel = if pkg.path == "." {
                Some(s)
            } else {
                s.strip_prefix(&pkg.path).and_then(|x| x.strip_prefix('/'))
            };
            rel.is_some_and(|r| r.starts_with("src/") || r.starts_with("tests/"))
        })
    }
}
static PROFILE: std::sync::OnceLock<Profile> = std::sync::OnceLock::new();
pub fn load(text: &str) -> bool {
    Profile::parse(text).is_some_and(|v| PROFILE.set(v).is_ok())
}
pub fn profile() -> &'static Profile {
    #[cfg(test)]
    {
        PROFILE.get_or_init(|| Profile::parse(include_str!("profiles/tests.conf")).unwrap())
    }
    #[cfg(not(test))]
    {
        PROFILE.get().expect("load a trusted project policy first")
    }
}
pub fn key(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 40
        && s.bytes()
            .all(|b| b.is_ascii_uppercase() || b.is_ascii_digit() || b == b'_')
}
pub fn oid(s: &str) -> bool {
    s.len() == 40
        && s.bytes()
            .all(|b| b.is_ascii_hexdigit() && !b.is_ascii_uppercase())
}
fn simple(s: &str) -> bool {
    !s.is_empty() && s.len() <= 110 && s.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'_')
}
pub fn request(target: &str, filters: &str) -> bool {
    profile().accepts(target)
        && (filters == "ALL"
            || (filters.len() <= 600
                && filters.split(',').count() <= 12
                && filters.split(',').all(|s| s.split("::").all(simple))))
}
pub fn allowed(s: &str) -> bool {
    profile().permits(s)
        && s.ends_with(".rs")
        && s.len() <= 210
        && s.strip_suffix(".rs").unwrap().split('/').all(|p| {
            !p.is_empty()
                && p.bytes()
                    .all(|b| b.is_ascii_alphanumeric() || b == b'_' || b == b'-')
        })
        && !s.ends_with("/build.rs")
}
pub fn check_patch(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 4 * 1024 * 1024
        && s.starts_with("diff --git a/")
        && !s.contains('\0')
        && !s.lines().any(|l| {
            l.starts_with("GIT binary patch")
                || l.starts_with("Binary files ")
                || l.starts_with("rename ")
                || l.starts_with("copy ")
                || l.starts_with("old mode ")
                || l.starts_with("new mode ")
                || (l.starts_with("new file mode ") && l != "new file mode 100644")
                || (l.starts_with("deleted file mode ") && l != "deleted file mode 100644")
                || (l.starts_with("diff --git ")
                    && !l
                        .strip_prefix("diff --git a/")
                        .and_then(|v| v.split_once(" b/"))
                        .is_some_and(|(a, b)| a == b && allowed(a)))
                || (l.starts_with('+')
                    && [
                        "-----BEGIN PRIVATE KEY",
                        "-----BEGIN RSA",
                        "github_pat_",
                        "ghp_",
                        "gho_",
                        "AKIA",
                        "sk-proj-",
                    ]
                    .iter()
                    .any(|s| l.contains(s)))
        })
}
/// Parse only. Formatting differences in an existing project are not syntax errors.
/// stdin and skip_children prevent rustfmt from walking unrelated modules.
pub fn parses(tool: &std::path::Path, data: &[u8], edition: &str) -> bool {
    let mut cmd = Command::new(tool);
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        cmd.creation_flags(0x08000000);
    }
    let Ok(mut child) = cmd
        .args([
            "--edition",
            edition,
            "--emit",
            "stdout",
            "--config",
            "skip_children=true",
        ])
        .stdin(Stdio::piped())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
    else {
        return false;
    };
    let sent = child
        .stdin
        .take()
        .is_some_and(|mut w| w.write_all(data).is_ok());
    child.wait().is_ok_and(|s| s.success()) && sent
}
pub fn edition(root: &std::path::Path, path: &str) -> String {
    let file = root.join(path);
    for dir in file.ancestors().skip(1).take_while(|d| d.starts_with(root)) {
        if let Ok(text) = fs::read_to_string(dir.join("Cargo.toml")) {
            for ln in text.lines() {
                let Some((k, v)) = ln.split_once('=') else {
                    continue;
                };
                if k.trim() == "edition" {
                    let s = v
                        .split('#')
                        .next()
                        .unwrap_or("")
                        .trim()
                        .trim_matches(['"', '\'']);
                    if matches!(s, "2015" | "2018" | "2021" | "2024") {
                        return s.into();
                    }
                }
            }
        }
    }
    "2021".into()
}
fn syntax(path: &str, data: &[u8]) {
    let cwd = env::current_dir().expect("working directory");
    assert!(
        parses(std::path::Path::new("rustfmt"), data, &edition(&cwd, path)),
        "Rust parse preflight failed (or rustfmt unavailable): {path}. No job submitted."
    );
}
fn call(cmd: &mut Command, input: Option<&[u8]>) -> String {
    let mut child = cmd
        .stdin(if input.is_some() {
            Stdio::piped()
        } else {
            Stdio::null()
        })
        .stdout(Stdio::piped())
        .spawn()
        .expect("cannot launch git or gh");
    if let Some(data) = input {
        child.stdin.take().unwrap().write_all(data).unwrap();
    }
    let out = child.wait_with_output().unwrap();
    assert!(
        out.status.success(),
        "git/gh operation failed, job not queued"
    );
    String::from_utf8(out.stdout).expect("text files required")
}
// The connector can read files from a private revision even when the cloud
// workspace was restored without .git. Only the listed originals and their
// current counterparts enter this disposable, local Git object database.
fn pack_snapshot(a: &[String]) {
    assert!(
        (7..=11).contains(&a.len()) && key(&a[1]) && request(&a[2], &a[3])
            && (a.len()==7 || a[3].split(',').count()==a.len()-6),
        "usage: dot-submit --pack TASK TARGET FILTERS ATTEMPT ORIGINALS MANIFEST [MANIFEST ...]; one filter per manifest for a batch"
    );
    let attempt = a[4].parse::<u16>().expect("attempt number");
    let old = PathBuf::from(&a[5])
        .canonicalize()
        .expect("original directory");
    let current = env::current_dir().unwrap().canonicalize().unwrap();
    assert!(
        old.is_dir() && current != old,
        "separate source directories required"
    );
    let manifests = a[6..]
        .iter()
        .map(|p| fs::read_to_string(p).expect("manifest"))
        .collect::<Vec<_>>();
    let (base, rows) = combine(&manifests).expect(
        "batch needs a single base, independent source files and a nonempty manifest per filter",
    );
    assert!(oid(base), "expected full development commit");
    struct Scratch(PathBuf);
    impl Drop for Scratch {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }
    let unique = format!(
        "dot-pack-{}-{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos()
    );
    let temp = env::temp_dir().canonicalize().unwrap();
    let dir = temp.join(&unique);
    #[cfg(unix)]
    {
        use std::os::unix::fs::DirBuilderExt;
        fs::DirBuilder::new().mode(0o700).create(&dir).unwrap();
    }
    #[cfg(not(unix))]
    fs::create_dir(&dir).unwrap();
    let scratch = Scratch(dir);
    let git = |args: &[&str], input: Option<&[u8]>| {
        let mut cmd = Command::new("git");
        cmd.current_dir(&scratch.0);
        for k in [
            "GIT_DIR",
            "GIT_WORK_TREE",
            "GIT_INDEX_FILE",
            "GIT_OBJECT_DIRECTORY",
            "GIT_ALTERNATE_OBJECT_DIRECTORIES",
            "GIT_COMMON_DIR",
            "GIT_CONFIG_COUNT",
            "GIT_CONFIG_PARAMETERS",
        ] {
            cmd.env_remove(k);
        }
        cmd.env("GIT_CONFIG_NOSYSTEM", "1")
            .env("GIT_CONFIG_GLOBAL", scratch.0.join("no-config"))
            .args(["-c", "core.hooksPath=disabled", "-c", "core.autocrlf=false"])
            .args(args);
        call(&mut cmd, input)
    };
    git(
        &["init", "--quiet", "--object-format=sha1", "--template="],
        None,
    );
    let read = |root: &std::path::Path, path: &str| {
        let p = root.join(path);
        let actual = p.canonicalize().expect("missing source file");
        assert!(
            actual.starts_with(root) && actual == p && !p.is_symlink() && p.is_file(),
            "indirect source file"
        );
        assert!(
            p.metadata().unwrap().len() <= 32 * 1024 * 1024,
            "oversized source"
        );
        let data = fs::read_to_string(&p).expect("UTF-8 Rust source");
        assert!(!data.contains('\0'), "binary file");
        data
    };
    let store = |bytes: &[u8]| {
        let h = git(&["hash-object", "-w", "--stdin"], Some(bytes))
            .trim()
            .to_string();
        assert!(oid(&h));
        h
    };
    let stage = |path: &str, h: &str| {
        git(
            &["update-index", "--add", "--cacheinfo", "100644", h, path],
            None,
        );
    };
    let mut seen = std::collections::BTreeSet::new();
    let mut edits = Vec::new();
    for line in rows {
        let (expected, path) = line
            .split_once(' ')
            .expect("expected <original blob ID or +> <Rust path>");
        assert!(
            allowed(path) && seen.insert(path) && seen.len() <= 160,
            "invalid, duplicate or out-of-scope path"
        );
        let delete = expected.starts_with('-');
        if expected == "+" {
            assert!(!old.join(path).try_exists().unwrap(), "unexpected original");
        } else {
            let hash = expected.strip_prefix('-').unwrap_or(expected);
            assert!(oid(hash), "invalid original hash");
            let text = read(&old, path);
            assert_eq!(
                store(text.as_bytes()),
                hash,
                "original differs from remote blob"
            );
            stage(path, hash);
        }
        if delete {
            assert!(
                !current.join(path).try_exists().unwrap(),
                "deletion conflicts with current file"
            );
            edits.push((path, None));
        } else {
            let text = read(&current, path);
            syntax(path, text.as_bytes());
            edits.push((path, Some(store(text.as_bytes()))));
        }
    }
    let tree = git(&["write-tree"], None);
    for (path, hash) in edits {
        if let Some(h) = hash {
            stage(path, &h);
        } else {
            git(&["update-index", "--force-remove", "--", path], None);
        }
    }
    let patch = git(
        &[
            "diff",
            "--cached",
            "--no-ext-diff",
            "--no-textconv",
            "--no-renames",
            "--no-color",
            "--full-index",
            "--src-prefix=a/",
            "--dst-prefix=b/",
            tree.trim(),
            "--",
        ],
        None,
    );
    assert!(
        check_patch(&patch),
        "empty, sensitive, binary, invalid or oversized patch"
    );
    let data = format!(
        "DOTPATCH1 {} {base} {} {} {attempt}\n{patch}",
        a[1], a[2], a[3]
    );
    let hash = git(&["hash-object", "--stdin"], Some(data.as_bytes()));
    assert!(oid(hash.trim()));
    let dest = temp.join(format!("{unique}.dotpatch"));
    let mut opts = fs::OpenOptions::new();
    opts.write(true).create_new(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        opts.mode(0o600);
    }
    let mut file = opts.open(&dest).expect("new private file");
    if let Err(e) = file
        .write_all(data.as_bytes())
        .and_then(|_| file.sync_all())
    {
        drop(file);
        let _ = fs::remove_file(&dest);
        panic!("incomplete package: {e}");
    }
    // No DOTJOB1 before an authorized connector has returned the matching ID.
    println!(
        "PACKED {} {} {} {}",
        a[1],
        hash.trim(),
        data.len(),
        dest.display()
    );
}
struct Tmp(PathBuf);
impl Drop for Tmp {
    fn drop(&mut self) {
        let _ = fs::remove_file(self.0.join("index"));
        let _ = fs::remove_dir(&self.0);
    }
}
fn combine(manifests: &[String]) -> Option<(&str, Vec<&str>)> {
    let mut base = None;
    let mut paths = std::collections::BTreeSet::new();
    let mut out = vec![];
    for input in manifests {
        let mut lines = input.lines().map(str::trim).filter(|s| !s.is_empty());
        let head = lines.next()?;
        if !oid(head) || base.is_some_and(|b| b != head) {
            return None;
        }
        base = Some(head);
        let start = out.len();
        for line in lines {
            let (_, path) = line.split_once(' ')?;
            if !paths.insert(path.to_ascii_lowercase()) {
                return None;
            }
            out.push(line);
        }
        if out.len() == start {
            return None;
        }
    }
    Some((base?, out))
}
#[cfg(test)]
#[test]
fn only_batch_disjoint_paths_on_one_base() {
    let base = "a".repeat(40);
    let one = format!("{base}\n+ src/first.rs");
    let two = format!("{base}\n+ src/second.rs");
    assert_eq!(combine(&[one.clone(), two.clone()]).unwrap().1.len(), 2);
    assert!(combine(&[
        one.clone(),
        one.to_uppercase().replace(&"A".repeat(40), &base)
    ])
    .is_none());
    assert!(combine(&[one.clone(), two.replace(&base, &"b".repeat(40))]).is_none());
    assert!(combine(&[one, base]).is_none());
}
#[cfg(test)]
#[test]
fn syntax_does_not_require_reformatting() {
    assert!(parses(
        std::path::Path::new("rustfmt"),
        b"fn main(){let a= b'\\n';}",
        "2021"
    ));
    assert!(!parses(
        std::path::Path::new("rustfmt"),
        b"fn main(){let a= b'\n';}",
        "2021"
    ));
}
fn main() {
    let conf = env::current_exe().unwrap().with_extension("conf");
    assert!(
        load(&fs::read_to_string(conf).expect("trusted sender .conf beside executable")),
        "invalid project policy"
    );
    let repo_name = &profile().repository;
    let a = env::args().skip(1).collect::<Vec<_>>();
    if a.first().is_some_and(|s| s == "--pack") {
        pack_snapshot(&a);
        return;
    }
    assert!(
        (3..=4).contains(&a.len()) && key(&a[0]) && request(&a[1], &a[2]),
        "usage: dot-submit TASK target filter1,filter2 [attempt-number|dry]"
    );
    let dry = a.get(3).is_some_and(|x| x == "dry");
    let attempt = if dry {
        0
    } else {
        a.get(3)
            .map_or(0, |x| x.parse::<u16>().expect("attempt number"))
    };
    let root = call(
        Command::new("git").args(["rev-parse", "--show-prefix"]),
        None,
    );
    assert!(
        root.trim().is_empty()
            && profile()
                .package(&a[1])
                .is_some_and(|p| std::path::Path::new(&p.path).join("Cargo.toml").is_file()),
        "run in the configured Rust project root"
    );
    let base = call(Command::new("git").args(["rev-parse", "HEAD"]), None);
    let base = base.trim();
    assert!(oid(base));
    let temp = env::temp_dir().join(format!(
        "dot-index-{}-{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos()
    ));
    fs::create_dir(&temp).unwrap();
    let tmp = Tmp(temp);
    let git = |args: &[&str]| {
        call(
            Command::new("git")
                .env("GIT_INDEX_FILE", tmp.0.join("index"))
                .args(args),
            None,
        )
    };
    git(&["read-tree", base]);
    let untracked = git(&["ls-files", "--others", "--exclude-standard", "-z"]);
    for s in untracked.split_terminator('\0') {
        if s.ends_with(".md") {
            continue;
        }
        assert!(allowed(s), "non-source change cannot travel: {s}");
        git(&["add", "--intent-to-add", "--", s]);
    }
    let changes = git(&["diff", "--name-only", "--no-renames", "-z", base, "--"]);
    let mut paths = Vec::new();
    for s in changes.split_terminator('\0') {
        if s.ends_with(".md") {
            continue;
        }
        assert!(allowed(s), "non-source change cannot travel: {s}");
        eprintln!("candidate: {s}");
        paths.push(s);
    }
    if paths.is_empty() {
        let origin = call(
            Command::new("git").args(["remote", "get-url", "origin"]),
            None,
        );
        let url = origin.trim().trim_end_matches(".git");
        assert!(
            url == format!("https://github.com/{repo_name}")
                || url == format!("git@github.com:{repo_name}"),
            "wrong origin"
        );
        let reference = format!("refs/remotes/origin/{}", profile().branch);
        assert!(Command::new("git").args(["merge-base","--is-ancestor",base,&reference]).status().is_ok_and(|s|s.success()),
            "Commit not known on the configured development branch. Do not push just to request a test.");
        if dry {
            println!("DRY REVISION {} {base}", a[0]);
        } else {
            println!("DOTREV1 {} {base} {} {}", a[0], a[1], a[2]);
        }
        return;
    }
    assert!(paths.len() <= 160, "need at most 160 changed Rust files");
    for path in &paths {
        if std::path::Path::new(path)
            .try_exists()
            .expect("source state")
        {
            assert!(
                fs::symlink_metadata(path).unwrap().is_file(),
                "regular files only"
            );
            syntax(path, &fs::read(path).expect("source data"));
        }
    }
    let mut args = vec![
        "diff",
        "--no-ext-diff",
        "--no-textconv",
        "--no-color",
        "--no-renames",
        "--full-index",
        "--src-prefix=a/",
        "--dst-prefix=b/",
        base,
        "--",
    ];
    args.extend(paths);
    let patch = git(&args);
    assert_eq!(git(&args), patch, "patch changed during preflight");
    assert!(
        check_patch(&patch),
        "invalid path, secret marker, binary, mode or size"
    );
    let body = format!(
        "DOTPATCH1 {} {base} {} {} {attempt}\n{patch}",
        a[0], a[1], a[2]
    );
    let hash = call(
        Command::new("git").args(["hash-object", "--stdin"]),
        Some(body.as_bytes()),
    );
    let hash = hash.trim();
    assert!(oid(hash));
    if dry {
        println!("DRY {} {base} {hash}", a[0]);
        return;
    }
    let origin = call(
        Command::new("git").args(["remote", "get-url", "origin"]),
        None,
    );
    let url = origin.trim().trim_end_matches(".git");
    assert!(
        url == format!("https://github.com/{repo_name}")
            || url == format!("git@github.com:{repo_name}"),
        "wrong origin"
    );
    let repo = format!("repos/{repo_name}");
    let state = call(
        Command::new("gh").args([
            "api",
            "--hostname",
            "github.com",
            &repo,
            "--jq",
            "[.full_name,.private]|@tsv",
        ]),
        None,
    );
    assert_eq!(
        state.trim(),
        format!("{repo_name}\ttrue"),
        "private repository required"
    );
    let sha = call(
        Command::new("gh").args([
            "api",
            "--hostname",
            "github.com",
            "-X",
            "POST",
            &format!("{repo}/git/blobs"),
            "-F",
            "content=@-",
            "-f",
            "encoding=utf-8",
            "--jq",
            ".sha",
        ]),
        Some(body.as_bytes()),
    );
    assert_eq!(sha.trim(), hash, "payload altered");
    eprintln!(
        "base={base} target={} filters={} patch bytes={}",
        a[1],
        a[2],
        patch.len()
    );
    println!("DOTJOB1 {} {hash}", a[0]);
}
