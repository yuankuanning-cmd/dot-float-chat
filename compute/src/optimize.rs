//! Verified per-slot reuse. An input hint can only influence scheduling.
//! The restored tree, full build identity and hashes decide reuse independently.
use super::*;
use sha2::{Digest, Sha256};

pub fn hash(b: &[u8]) -> String {
    format!("{:x}", Sha256::digest(b))
}
pub fn hint(r: &Req, patch: &str) -> String {
    hash(format!("{}\0{}\0{}\0{}", r.base, r.target, r.fast, patch).as_bytes())
}
pub fn read(path: &Path) -> Value {
    fs::read(path)
        .ok()
        .and_then(|b| serde_json::from_slice(&b).ok())
        .unwrap_or_default()
}
pub fn manifest(slot: &Path) -> PathBuf {
    slot.join("target/verified-v2.json")
}
pub fn profile_manifest(slot: &Path, fast: bool) -> PathBuf {
    if fast {
        slot.join("target/verified-dev-v2.json")
    } else {
        manifest(slot)
    }
}
pub fn evidence(root: &Path, origin: &str, meta: &Value) -> PathBuf {
    let ev = root.join("evidence").join(origin);
    if meta["screen"] == true {
        ev.join("screen")
    } else {
        ev
    }
}
pub fn identity(
    spec: &Value,
    vars: &std::collections::BTreeMap<String, String>,
    cargo: &Path,
) -> Result<String> {
    let mut inputs = vec![];
    let home = PathBuf::from(env::var_os("USERPROFILE").context("profile")?);
    for path in [
        cargo.to_owned(),
        cargo.with_file_name("rustc.exe"),
        home.join(".cargo/config"),
        home.join(".cargo/config.toml"),
    ] {
        if path.is_file() {
            inputs.push((path.clone(), hash(&fs::read(path)?)))
        }
    }
    Ok(hash(&serde_json::to_vec(&json!([
        spec["tree"],
        spec["command"],
        spec["toolchain"],
        spec["slot"],
        spec["job"]["target"],
        vars,
        inputs
    ]))?))
}
fn check_exe(exe: &Path, target: &Path, sha: &str) -> Result<()> {
    ensure!(
        sha.len() == 64
            && exe.extension().is_some_and(|x| x == "exe")
            && !build::reparse(exe)?
            && exe.canonicalize()?.starts_with(target.canonicalize()?)
            && hash(&fs::read(exe)?) == sha,
        "invalid cached binary"
    );
    Ok(())
}
pub fn verified(origin: &Path, target: &Path, key: &str, kind: &str, pkg: &str) -> Result<Vec<u8>> {
    let old = read(&origin.join("spec.json"));
    ensure!(old["build_id"] == key, "stale build");
    let log = fs::read(origin.join("build.log"))?;
    let mut finished = false;
    let mut tests = 0;
    let mut cli = 0;
    for line in std::str::from_utf8(&log)?.lines() {
        let Ok(v) = serde_json::from_str::<Value>(line) else {
            continue;
        };
        if v["reason"] == "build-finished" {
            finished = v["success"] == true;
        }
        if v["reason"] != "compiler-artifact" {
            continue;
        }
        let Some(exe) = v["executable"].as_str() else {
            continue;
        };
        if v["profile"]["test"] == true
            && ((kind == "lib"
                && v["target"]["kind"]
                    .as_array()
                    .is_some_and(|a| a.iter().any(|t| t == "lib")))
                || (kind != "lib"
                    && v["target"]["kind"] == json!(["test"])
                    && v["target"]["name"] == kind))
        {
            check_exe(
                Path::new(exe),
                target,
                &fs::read_to_string(origin.join("binary.sha256"))?,
            )?;
            tests += 1;
        }
        if kind != "lib"
            && v["target"]["kind"] == json!(["bin"])
            && v["target"]["name"]
                == wire::profile()
                    .package(pkg)
                    .context("unknown package")?
                    .cargo
        {
            check_exe(
                Path::new(exe),
                target,
                &fs::read_to_string(origin.join("cli.sha256"))?,
            )?;
            cli += 1;
        }
    }
    ensure!(
        finished && tests == 1 && cli <= 1 && (cli == 1) == origin.join("cli.sha256").exists(),
        "incomplete cache"
    );
    Ok(log)
}
pub fn estimate(history: &[u64], target: &str, fast: bool, hit: bool) -> u64 {
    let cold = wire::profile()
        .package(target)
        .map(|p| p.cold)
        .unwrap_or(6144);
    let floor = if hit {
        1024
    } else if fast {
        2048
    } else {
        cold * 2 / 3
    };
    let initial = if hit {
        2048
    } else if fast {
        4096.min(cold)
    } else {
        cold
    };
    let mut samples = history.to_vec();
    samples.sort_unstable();
    if samples.is_empty() {
        return initial;
    }
    (samples[samples.len() * 9 / 10] * 5 / 4 + 384).clamp(floor, 11 * 1024)
}
pub fn peak(ev: &Path, tests: bool) -> u64 {
    fs::read_dir(ev)
        .into_iter()
        .flatten()
        .flatten()
        .filter_map(|e| {
            let p = e.path();
            if p.extension()? != "peak-mib" || p.file_name()?.to_str()?.contains("test-") != tests {
                return None;
            }
            fs::read_to_string(p)
                .ok()?
                .parse::<u64>()
                .ok()
                .filter(|x| (1..=11264).contains(x))
        })
        .max()
        .unwrap_or(0)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reserve_measured() {
        assert_eq!(estimate(&[], "desktop/a", false, false), 9216);
        assert_eq!(estimate(&[7600, 4100], "desktop/a", false, false), 9884);
        assert!(
            estimate(&[128], "desktop/a", false, true) < estimate(&[], "desktop/a", false, false)
        );
        assert_eq!(estimate(&[11000], "desktop/a", false, false), 11264);
    }
}
