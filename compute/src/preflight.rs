//! Trusted, operator-installed resources for self-relative native loaders.
//! The request and the restored sources cannot supply a runtime or a path.
use super::*;
use std::fs::OpenOptions;

#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct Resource {
    package: String,
    path: String,
    sha256: String,
}
fn relative(path: &str) -> bool {
    path.starts_with("runtime/")
        && path.len() <= 240
        && path.split('/').all(|part| {
            !part.is_empty()
                && !part.starts_with('.')
                && !part.ends_with('.')
                && part
                    .bytes()
                    .all(|c| c.is_ascii_alphanumeric() || b"_-.".contains(&c))
        })
}
fn checked(base: &Path, path: &str, install: bool) -> Result<PathBuf> {
    ensure!(
        relative(path) && !build::reparse(base)?,
        "invalid runtime path"
    );
    let mut dir = base.to_path_buf();
    let mut parts = path.split('/').peekable();
    while let Some(part) = parts.next() {
        dir.push(part);
        if parts.peek().is_some() {
            if install && !dir.try_exists()? {
                fs::create_dir(&dir)?;
            }
            ensure!(
                !build::reparse(&dir)? && dir.is_dir(),
                "invalid runtime directory"
            );
        }
    }
    Ok(dir)
}
fn validate(path: &Path, hash: &str) -> Result<()> {
    ensure!(
        path.is_file()
            && !build::reparse(path)?
            && path.metadata()?.len() > 0
            && path.metadata()?.len() <= 128 * 1024 * 1024
            && desktop::digest(path)? == hash,
        "runtime missing or changed"
    );
    Ok(())
}
pub fn prepare(root: &Path, pkg: &str, src: &Path, ev: &Path) -> Result<()> {
    let store = root.join("test-runtime");
    let mut files = vec![];
    if store.try_exists()? {
        let manifest = store.join("manifest.json");
        ensure!(
            !build::reparse(&store)? && !build::reparse(&manifest)?,
            "invalid runtime manifest"
        );
        let list: Vec<Resource> = serde_json::from_slice(&fs::read(&manifest)?)?;
        for item in list.into_iter().filter(|it| it.package == pkg) {
            let file = checked(&store, &item.path, false)?;
            let target = checked(src, &item.path, true)?;
            let name = target.file_name().unwrap().to_string_lossy();
            validate(&file, &item.sha256).with_context(|| format!("missing or changed {name}"))?;
            let mut output = OpenOptions::new()
                .create_new(true)
                .write(true)
                .open(&target)
                .with_context(|| format!("cannot stage {name}"))?;
            std::io::copy(&mut fs::File::open(&file)?, &mut output)?;
            drop(output);
            validate(&target, &item.sha256)?;
            files.push(item);
        }
    }
    save(
        &ev.join("runtime.json"),
        &serde_json::to_vec_pretty(&files)?,
    )?;
    Ok(())
}
pub fn verify(src: &Path, ev: &Path) -> Result<()> {
    let files: Vec<Resource> = serde_json::from_slice(&fs::read(ev.join("runtime.json"))?)?;
    for item in files {
        validate(&checked(src, &item.path, false)?, &item.sha256)?;
    }
    Ok(())
}

/// Cargo integration tests can spawn a separately linked binary via CARGO_BIN_EXE_*.
/// It loads libraries next to its own image, independently of local-test.exe.
#[derive(Default)]
pub struct Companions(Vec<(PathBuf, String)>);
impl Drop for Companions {
    fn drop(&mut self) {
        for (path, hash) in &self.0 {
            if validate(path, hash).is_ok() {
                let _ = fs::remove_file(path);
            }
        }
    }
}
impl Companions {
    pub fn stage(
        &mut self,
        exe: &Path,
        src: &Path,
        ev: &Path,
        boxed: &mut win::Boxed,
    ) -> Result<()> {
        let dir = exe.parent().context("application parent")?;
        let files: Vec<Resource> = serde_json::from_slice(&fs::read(ev.join("runtime.json"))?)?;
        for item in files {
            let input = checked(src, &item.path, false)?;
            validate(&input, &item.sha256)?;
            let target = checked(dir, &item.path, true)?;
            if !target.try_exists()? {
                let mut dst = OpenOptions::new()
                    .create_new(true)
                    .write(true)
                    .open(&target)?;
                std::io::copy(&mut fs::File::open(&input)?, &mut dst)?;
                drop(dst);
                self.0.push((target.clone(), item.sha256.clone()));
            }
            validate(&target, &item.sha256)?;
            boxed.cli(&target)?;
        }
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn self_relative_only() {
        assert!(relative("runtime/resources/hdf5/hdf5.dll"));
        for bad in [
            "../a",
            "runtime/foo/../x",
            "runtime/a:b",
            "runtime/a\\b",
            "runtime//b",
            "runtime/.",
            "C:/x",
            "runtime/../bin/x",
        ] {
            assert!(!relative(bad));
        }
    }
    #[test]
    fn staged_files_are_pinned_and_cannot_overwrite_sources() -> Result<()> {
        let root = home().join("runtime-fixture");
        let rt = root.join("test-runtime");
        let src = root.join("work");
        let file = rt.join("runtime/res/test.dll");
        fs::create_dir_all(file.parent().unwrap())?;
        fs::create_dir_all(&src)?;
        let it = json!({"package":"demo","path":"runtime/res/test.dll","sha256":optimize::hash(b"valid")});
        fs::write(rt.join("manifest.json"), serde_json::to_vec(&json!([it]))?)?;
        assert!(prepare(&root, "demo", &src, &root).is_err());
        fs::write(&file, b"invalid")?;
        assert!(prepare(&root, "demo", &src, &root).is_err());
        fs::write(&file, b"valid")?;
        prepare(&root, "demo", &src, &root)?;
        verify(&src, &root)?;
        fs::write(src.join("runtime/res/test.dll"), b"changed")?;
        assert!(verify(&src, &root).is_err());
        assert!(prepare(&root, "demo", &src, &root).is_err());
        fs::remove_dir_all(&root)?;
        Ok(())
    }
    // Opt-in only. A copy of a recorded test image runs in the same zero-capability
    // AppContainer and private desktop as an ordinary worker. Never attach to a slot.
    #[test]
    #[ignore = "needs an operator-selected local evidence directory and matching image"]
    fn replay_verified_image() -> Result<()> {
        // The normal runner always has a workspace. Give the test binary one for the disk guard.
        fs::create_dir_all(home())?;
        let root = PathBuf::from(env::var_os("DOT_TEST_ROOT").context("root")?);
        let id = env::var("DOT_TEST_ID")?;
        ensure!(wire::oid(&id), "id");
        let prior = root.join("evidence").join(&id);
        let spec = optimize::read(&prior.join("spec.json"));
        let job: Req = serde_json::from_value(spec["job"].clone())?;
        let pkg = job.target.split('/').next().unwrap();
        ensure!(id == job.id && !job.fast, "job");
        let image = PathBuf::from(env::var_os("DOT_TEST_IMAGE").context("image")?);
        let sha = fs::read_to_string(prior.join("binary.sha256"))?;
        let ev = image
            .parent()
            .context("parent")?
            .join(format!("replay-{}", now()));
        fs::create_dir(&ev)?;
        let src = ev.join("work");
        fs::create_dir(&src)?;
        let exe = src.join("local-test.exe");
        let mut companions = Companions::default();
        let mut boxed = win::Boxed::new(&format!("replay.{}.{}", std::process::id(), now()))?;
        boxed.grant(&src)?;
        fs::copy(&image, &exe)?;
        validate(&exe, sha.trim())?;
        prepare(&root, pkg, &src, &ev)?;
        verify(&src, &ev)?;
        if prior.join("cli.sha256").is_file() {
            let slot = spec["slot"].as_u64().context("slot")?;
            let rt = optimize::read(&root.join("runtime/status.json"));
            ensure!(
                rt["resource"] == "paused"
                    && rt["active"]
                        .as_array()
                        .is_some_and(|jobs| jobs.iter().all(|j| j["slot"] != slot)),
                "the original CLI slot must be idle and reserved for replay"
            );
            let app = PathBuf::from(env::var_os("DOT_TEST_CLI").context("CLI")?).canonicalize()?;
            let target = root
                .join(format!("slot-{slot}/target/release"))
                .canonicalize()?;
            ensure!(
                app.parent() == Some(target.as_path()) && target.starts_with(root.canonicalize()?),
                "CLI location"
            );
            let digest = fs::read_to_string(prior.join("cli.sha256"))?;
            validate(&app, digest.trim())?;
            boxed.cli(&app)?;
            companions.stage(&app, &src, &ev, &mut boxed)?;
            fs::write(ev.join("cli.sha256"), digest)?;
        }
        let vars = build::variables(&boxed.scratch()?, false)?;
        let meter = memory::Meter::default();
        let mut results = vec![];
        let original = optimize::read(&prior.join("tests.json"));
        let mut metrics = success::Capture::default();
        for (i, filter) in job.filters.split(',').enumerate() {
            let log = ev.join(format!("test-{i}.log"));
            let group = &original["groups"][i];
            let expected = group["passed"].as_u64().unwrap_or(0).max(1);
            let ignored = group["ignored"].as_u64().unwrap_or(0);
            let threads = if prior.join("cli.sha256").is_file() {
                1
            } else {
                2
            };
            let mut args = vec![
                format!("--test-threads={threads}"),
                "--color=never".into(),
                "--show-output".into(),
            ];
            if filter != "ALL" {
                args.push(filter.into());
            }
            let rc = meter.run(
                &exe,
                &args,
                &src,
                &log,
                &vars,
                Some(&boxed),
                Duration::from_secs(180),
                &ev.join("STOP"),
            )?;
            let data = fs::read_to_string(log)?;
            ensure!(
                build::counts(&data, rc) == Some((expected, ignored)),
                "replay group {i}: {rc}, {}",
                diagnostics::failure(&diagnostics::failures_only(&data))
            );
            metrics.add_group(i + 1, &data);
            results.push(json!({"filter":filter,"exit":rc,"passed":expected,"ignored":ignored}));
        }
        fs::write(
            ev.join("verified.json"),
            serde_json::to_vec_pretty(
                &json!({"id":id,"binary":sha,"tree":spec["tree"],"groups":results,"metrics":metrics,"sandbox":spec["sandbox"]}),
            )?,
        )?;
        fs::remove_dir_all(src)?;
        println!("replay evidence {}", ev.display());
        Ok(())
    }
}
