//! Exercise production restore, Cargo, executable validation and AppContainer with
//! an unrelated offline Rust workspace. No real chat, credentials or network.
use super::*;

fn git(p: &Path, args: &[&str]) -> Result<String> {
    let res = win::hidden("git")
        .current_dir(p)
        .args([
            "-c",
            "core.autocrlf=false",
            "-c",
            "core.hooksPath=NUL",
            "-c",
            "commit.gpgsign=false",
            "-c",
            "user.name=local-test",
            "-c",
            "user.email=test@example.invalid",
        ])
        .args(args)
        .output()?;
    ensure!(
        res.status.success(),
        "fixture git {}",
        String::from_utf8_lossy(&res.stderr)
    );
    Ok(String::from_utf8(res.stdout)?)
}
#[test]
fn other_project() -> Result<()> {
    if env::var_os("DOT_FIXTURE_CHILD").is_none() {
        let res = win::hidden(env::current_exe()?)
            .args(["--exact", "scenario::other_project", "--nocapture"])
            .env("DOT_FIXTURE_CHILD", "1")
            .output()?;
        ensure!(
            res.status.success(),
            "{} {}",
            String::from_utf8_lossy(&res.stdout),
            String::from_utf8_lossy(&res.stderr)
        );
        return Ok(());
    }
    assert!(wire::load(include_str!("../profiles/example.conf")));
    let root = home();
    fs::create_dir(root)?;
    ensure!(
        root.parent() == Some(env::temp_dir().as_path()) && !build::reparse(root)?,
        "fixture dir"
    );
    let p = root.join("fixture");
    fs::create_dir_all(p.join("engine/src"))?;
    fs::create_dir_all(p.join("engine/tests"))?;
    fs::create_dir(root.join("runtime"))?;
    fs::write(
        p.join("Cargo.toml"),
        "[workspace]\nmembers=['engine']\nresolver='2'\n",
    )?;
    fs::write(
        p.join("engine/Cargo.toml"),
        "[package]\nname='weather-engine'\nversion='0.1.0'\nedition='2021'\n",
    )?;
    let file = p.join("engine/src/lib.rs");
    fs::write(&file, "pub fn temp()->i32{31}\n")?;
    fs::write(p.join("engine/src/main.rs"), "fn main(){}\n")?;
    fs::write(
        p.join("engine/tests/station.rs"),
        r#"
#[test] fn low(){
    println!("OBS temperature={} residual=1.25e-12",weather_engine::temp());
    println!("secret=hidden temperature=999");
    assert!(weather_engine::temp()>25)
}
#[test] fn high(){assert_eq!(weather_engine::temp(),32)}
#[test] fn breaking(){assert_eq!(weather_engine::temp(),33)}
"#,
    )?;
    ensure!(
        win::hidden("cargo")
            .args(["generate-lockfile", "--offline"])
            .current_dir(&p)
            .status()?
            .success(),
        "lock"
    );
    git(&p, &["init", "-b", "development"])?;
    git(&p, &["add", "."])?;
    git(&p, &["commit", "-m", "fixture"])?;
    let base = git(&p, &["rev-parse", "HEAD"])?.trim().to_owned();
    git(root, &["clone", "--bare", "fixture", "source.git"])?;
    let repo = root.join("source.git");
    git(
        &repo,
        &["update-ref", "refs/remotes/source/development", &base],
    )?;
    fs::write(&file, "pub fn temp()->i32{32}\n")?;
    let diff = git(&p, &["diff", "--full-index", "--no-color"])?;
    detached_sender(root, &base)?;
    let run = |filter: &str, fast: bool, hit: bool, attempt: u8| -> Result<build::Report> {
        let data =
            format!("DOTPATCH1 WEATHER_21 {base} weather/station {filter} {attempt}\n{diff}");
        let id = transfer::object_id(data.as_bytes());
        let (mut req, patch) = transfer::envelope(data.as_bytes(), "WEATHER_21", &id)?;
        req.fast = fast;
        let ev = root.join("evidence").join(&id);
        fs::create_dir_all(&ev)?;
        build::execute(root, 1, &req, patch, &ev, hit, &memory::Meter::default())
    };
    assert!(!wire::profile().permits("native/src/lib.rs"));
    assert!(!wire::profile().accepts("desktop/board"));
    let a = run("low", false, false, 1)?;
    assert!(a.passed == 1 && !a.fast && !a.reused);
    assert_eq!(
        a.metrics.body(),
        "g1/low OBS temperature=32 residual=1.25e-12"
    );
    assert!(a.metrics.suffix().starts_with(" metrics=["));
    let b = run("high", false, true, 2)?;
    assert!(b.reused && b.passed == 1 && b.build_s == 0 && a.tree == b.tree);
    assert!(b.metrics.is_empty());
    let fail = run("breaking", false, true, 3).unwrap_err().to_string();
    assert!(
        fail.contains("left: 32") && fail.contains("right: 33"),
        "{fail}"
    );
    let cli = root.join("slot-1/target/release/weather-engine.exe");
    fs::write(&cli, b"changed file")?;
    assert!(run("high", false, true, 4)
        .unwrap_err()
        .to_string()
        .contains("reschedule build"));
    let c = run("low,high", true, false, 5)?;
    assert!(c.fast && !c.reused && c.passed == 2);
    assert!(run("low", false, true, 6).is_err());
    let d = run("low,high", false, false, 7)?;
    assert!(!d.fast && !d.reused && d.passed == 2);
    // A real screened patch must promote exactly once. A red group must not
    // start release or lose the independently passing group in the receipt.
    let combined = |filters: &str, n: u8| -> Result<_> {
        let body = format!("DOTPATCH1 WEATHER_21 {base} weather/station {filters} {n}\n{diff}");
        let id = transfer::object_id(body.as_bytes());
        let ev = root.join("evidence").join(&id);
        fs::create_dir_all(&ev)?;
        fs::write(ev.join("candidate.patch"), body)?;
        let result = host::exercise_screen(root, &id)?;
        Ok((result, ev))
    };
    let ((out, msg), ev) = combined("low,high", 31)?;
    ensure!(
        out == "pass"
            && msg.contains("1=PASS")
            && msg.contains("2=PASS")
            && msg.contains("temperature=32")
            && !msg.contains("hidden")
            && !msg.contains("temperature=999")
            && ev.join("screen-pass.json").is_file()
            && ev.join("tests.json").is_file(),
        "{msg}"
    );
    let ((out, msg), ev) = combined("low,breaking", 32)?;
    ensure!(
        out == "fail"
            && msg.contains("FAST_SCREEN")
            && msg.contains("1=PASS,2=FAIL")
            && msg.contains("assertion_line")
            && !ev.join("build.log").exists(),
        "{msg}"
    );
    assert!(root.join("slot-1/phase.txt").is_file() && !root.join("slot-1/src").exists());
    assert!(fs::read_dir(root.join("evidence"))?
        .flatten()
        .any(|e| optimize::peak(&e.path(), false) > 0));
    // A second, offline local repository acts as the trusted development
    // branch. Explicitly disallow HTTPS during this test.
    git(&repo, &["config", "protocol.https.allow", "never"])?;
    let route = format!("url.{}.insteadOf", p.to_string_lossy().replace('\\', "/"));
    git(&repo, &["config", &route, &build::url()])?;
    // A real new development commit that exists only on the fixture
    // remote. Restore two independent patches from the same new base.
    git(&p, &["add", "engine/src/lib.rs"])?;
    git(&p, &["commit", "-m", "new base"])?;
    let next = git(&p, &["rev-parse", "HEAD"])?.trim().to_string();
    assert!(git(&repo, &["cat-file", "-t", &next]).is_err());
    fs::write(&file, "pub fn temp()->i32{33}\n")?;
    let diff2 = git(&p, &["diff", "--full-index", "--no-color"])?;
    let data = format!("DOTPATCH1 WEATHER_21 {next} weather/station low 15\n{diff2}");
    let id = transfer::object_id(data.as_bytes());
    let (req, patch) = transfer::envelope(data.as_bytes(), "WEATHER_21", &id)?;
    for n in [1, 2] {
        let slot = root.join(format!("check-new-{n}"));
        let src = slot.join("src");
        fs::create_dir_all(&src)?;
        build::restore(root, &req, patch, &src, &slot.join("index"))?;
        assert_eq!(fs::read(src.join("engine/src/lib.rs"))?, fs::read(&file)?);
        assert_eq!(
            git(&repo, &["rev-parse", "refs/remotes/source/development"])?.trim(),
            next
        );
        if n == 1 {
            git(&repo, &["config", "protocol.file.allow", "never"])?;
        }
    }
    let live_message = format!("DOTREV1 WEATHER_21 {next} weather/station low");
    let live = transfer::revision(&live_message).unwrap();
    let denied = build::restore(root, &live, "", &p, &root.join("deny-index"))
        .unwrap_err()
        .to_string();
    assert!(
        denied.contains("step=fetch") && denied.contains("exit=128") && !denied.contains("://"),
        "{denied}"
    );
    git(&repo, &["config", "--unset", "protocol.file.allow"])?;
    let msg = format!("DOTREV1 WEATHER_21 {base} weather/station low");
    let mut rev = transfer::revision(&msg).unwrap();
    assert_eq!(
        rev.id,
        transfer::revision(&msg.replace(' ', "  ")).unwrap().id
    );
    for bad in [
        msg.replace(&base, "HEAD"),
        msg.replace("station", "../bad"),
        msg.replace(" low", " --help"),
        format!("{msg} extra"),
    ] {
        assert!(transfer::revision(&bad).is_none());
    }
    let ev = root.join("evidence").join(&rev.id);
    fs::create_dir_all(&ev)?;
    let result = build::execute(root, 2, &rev, "", &ev, false, &memory::Meter::default())?;
    assert!(
        result.passed == 1
            && result.tree == git(&p, &["rev-parse", &format!("{base}^{{tree}}")])?.trim()
    );
    rev.id = "e".repeat(40);
    assert!(
        build::restore(root, &rev, "", &p, &root.join("invalid-index"))
            .unwrap_err()
            .to_string()
            .contains("unbound revision")
    );
    let other = git(&p, &["rev-parse", "HEAD^{tree}"])?;
    let invalid = transfer::revision(&msg.replace(&base, other.trim())).unwrap();
    assert!(
        build::restore(root, &invalid, "", &p, &root.join("invalid-index"))
            .unwrap_err()
            .to_string()
            .contains("not a commit")
    );
    ensure!(
        root.canonicalize()?.parent() == Some(&env::temp_dir().canonicalize()?)
            && !build::reparse(root)?,
        "fixture cleanup"
    );
    fs::remove_dir_all(root)?;
    Ok(())
}

fn detached_sender(root: &Path, base: &str) -> Result<()> {
    let space = root.join("send");
    let old = space.join("before");
    let new = space.join("after");
    for path in [&old, &new] {
        fs::create_dir_all(path.join("engine/src"))?;
    }
    let bin = space.join("send.exe");
    fs::write(
        bin.with_extension("conf"),
        include_str!("../profiles/example.conf"),
    )?;
    fs::write(space.join("sender.rs"), include_str!("../sender.rs"))?;
    let compile = win::hidden("rustc")
        .current_dir(&space)
        .args(["--edition=2021", "sender.rs", "-o"])
        .arg(&bin)
        .output()?;
    ensure!(
        compile.status.success(),
        "sender build {}",
        String::from_utf8_lossy(&compile.stderr)
    );
    let hash = transfer::object_id(b"pub fn temp()->i32{31}\n");
    fs::write(old.join("engine/src/lib.rs"), b"pub fn temp()->i32{31}\n")?;
    fs::write(new.join("engine/src/lib.rs"), b"pub fn temp()->i32{32}\n")?;
    fs::write(new.join("engine/src/unrelated.rs"), "unrelated")?;
    let deleted = b"fn main(){}\n";
    fs::write(old.join("engine/src/main.rs"), deleted)?;
    fs::write(new.join("engine/src/feature.rs"), b"// sample\n")?;
    fs::write(new.join("engine/src/private.rs"), b"// ghp_example\n")?;
    fs::write(new.join("engine/src/binary.rs"), b"x\0y")?;
    let manifest = space.join("input");
    let pack = |body: &str| -> Result<std::process::Output> {
        fs::write(&manifest, format!("{base}\n{body}\n"))?;
        Ok(win::hidden(&bin)
            .current_dir(&new)
            .env("TEMP", &space)
            .env("TMP", &space)
            .args(["--pack", "WEATHER_21", "weather/station", "high", "1"])
            .arg(&old)
            .arg(&manifest)
            .output()?)
    };
    let allowed = format!("{hash} engine/src/lib.rs");
    for bad in [
        "+ engine/src/../secret.rs",
        "+ engine/src/build.rs",
        "+ engine/Cargo.toml",
        "+ engine/src/private.rs",
        "+ engine/src/binary.rs",
        "+ engine/src/lib.rs",
        &format!("-{hash} engine/src/lib.rs"),
        &format!("{} engine/src/lib.rs", "a".repeat(40)),
        &format!("{allowed}\n{allowed}"),
    ] {
        assert!(!pack(bad)?.status.success());
    }
    let out = pack(&format!(
        "{allowed}\n+ engine/src/feature.rs\n-{} engine/src/main.rs",
        transfer::object_id(deleted)
    ))?;
    ensure!(
        out.status.success(),
        "{}",
        String::from_utf8_lossy(&out.stderr)
    );
    let note = String::from_utf8(out.stdout)?;
    assert!(note.starts_with("PACKED WEATHER_21 ") && !note.contains("DOTJOB1"));
    let mut packets = fs::read_dir(&space)?
        .flatten()
        .map(|v| v.path())
        .filter(|p| p.extension().is_some_and(|s| s == "dotpatch"));
    let bytes = fs::read(packets.next().expect("export"))?;
    assert!(packets.next().is_none() && !new.join(".git").exists());
    let id = transfer::object_id(&bytes);
    assert_eq!(note.split_whitespace().nth(2), Some(id.as_str()));
    let (req, patch) = transfer::envelope(&bytes, "WEATHER_21", &id)?;
    assert_eq!(req.base, base);
    assert!(!patch.contains("unrelated"));
    let src = space.join("checkout");
    fs::create_dir(&src)?;
    build::restore(root, &req, patch, &src, &space.join("private.index"))?;
    assert!(!src.join("engine/src/main.rs").exists());
    assert_eq!(fs::read(src.join("engine/src/feature.rs"))?, b"// sample\n");
    assert_eq!(
        fs::read(src.join("engine/src/lib.rs"))?,
        fs::read(new.join("engine/src/lib.rs"))?
    );
    Ok(())
}
