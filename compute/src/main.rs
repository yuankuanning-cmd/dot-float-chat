#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
use anyhow::{bail, ensure, Context, Result};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::{
    env, fs,
    io::Write,
    path::{Path, PathBuf},
    process::{Command, Stdio},
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};
mod build;
mod desktop;
mod diagnostics;
mod host;
mod memory;
mod optimize;
mod panel;
mod patrol;
mod preflight;
#[cfg(test)]
mod scenario;
mod success;
mod transfer;
mod ui_lane;
mod win;
#[allow(dead_code)]
#[path = "../sender.rs"]
mod wire;
fn home() -> &'static Path {
    static ROOT: std::sync::OnceLock<PathBuf> = std::sync::OnceLock::new();
    ROOT.get_or_init(|| {
        if cfg!(test) {
            return env::temp_dir().join(format!("DotComputeTest-{}", std::process::id()));
        }
        let exe = env::current_exe().expect("program path");
        let parent = exe.parent().expect("program directory");
        if parent.file_name().is_some_and(|n| n == "bin") {
            parent.parent().unwrap().to_owned()
        } else {
            parent.to_owned()
        }
    })
}
fn now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap()
        .as_secs()
}
fn save(p: &Path, content: &[u8]) -> Result<()> {
    let part = p.with_extension(format!("part-{}", std::process::id()));
    fs::write(&part, content)?;
    // Readers on Windows may briefly hold the destination without delete share.
    for delay_ms in [15, 35, 75, 150] {
        if win::replace(&part, p).is_ok() {
            return Ok(());
        }
        if !part.is_file() {
            break;
        }
        std::thread::sleep(Duration::from_millis(delay_ms));
    }
    win::replace(&part, p)
}
#[derive(Debug, Clone, Serialize, Deserialize)]
struct Req {
    task: String,
    base: String,
    id: String,
    target: String,
    filters: String,
    probe: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    fast: bool,
}
fn main() -> Result<()> {
    let args = env::args().collect::<Vec<_>>();
    if args
        .get(1)
        .is_some_and(|s| matches!(s.as_str(), "attach" | "validate-workspace"))
    {
        let response =
            desktop::run(&args).unwrap_or_else(|e| json!({"ok":false,"error":e.to_string()}));
        println!("{response}");
        return Ok(());
    }
    let root = home();
    ensure!(
        !build::reparse(root)?
            && !build::reparse(&root.join("project.conf"))?
            && wire::load(&fs::read_to_string(root.join("project.conf"))?),
        "invalid project policy"
    );
    if args.get(1).is_some_and(|s| s == "check-config") {
        build::validate_repo(root)?;
        return Ok(());
    }
    if args.len() == 1 || args[1] == "watch" {
        return patrol::watch(
            root,
            args.get(2).map(String::as_str),
            args.get(3).is_some_and(|s| s == "--after-current"),
        );
    }
    if args.get(1).is_some_and(|s| s == "serve") {
        return host::serve(root);
    }
    if args.get(1).is_some_and(|s| s == "serve-when-idle") {
        let queued = match args.get(3..).unwrap_or_default() {
            [] => None,
            [flag, pid] if flag == "--after-stage" => Some(pid.parse::<u32>()?),
            _ => bail!("invalid staging arguments"),
        };
        return patrol::serve_when_idle(
            root,
            args.get(2).context("missing previous image")?,
            queued,
        );
    }
    if args.get(1).is_some_and(|s| s == "probe") {
        let b = transfer::fetch(&wire::profile().sender)?;
        println!("verified sender {}", b.len());
        return Ok(());
    }
    bail!("Use watch, serve, check-config or probe")
}
