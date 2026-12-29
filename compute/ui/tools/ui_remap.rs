//! Local Windows packaging helper for native #[path] aliases of shared sources.
//! Build directly with rustc and use as RUSTC_WRAPPER for the isolated build.
//! Keep the package tool's original source and artifact audits enabled.
use std::{
    env,
    ffi::OsStr,
    process::{Command, ExitCode},
};

fn main() -> std::io::Result<ExitCode> {
    let mut args = env::args_os().skip(1);
    let mut rustc = Command::new(args.next().expect("cargo rustc"));
    let args: Vec<_> = args.collect();
    rustc.args(&args);
    // Release builds can concatenate an application literal containing a slash
    // with the next inline dependency's diagnostic location. Remap only
    // public dependency roots. The packaging audit itself remains unchanged.
    let name = args
        .windows(2)
        .find(|a| a[0] == OsStr::new("--crate-name"))
        .and_then(|a| a[1].to_str())
        .unwrap_or("");
    if matches!(
        name,
        "url" | "block_buffer" | "encoding_rs" | "generic_array"
    ) {
        for arg in &args {
            let file = std::path::Path::new(arg);
            if file.ends_with("src/lib.rs") && file.is_file() {
                let s = file.to_string_lossy();
                for alias in [s.to_string(), s.replace('/', "\\"), s.replace('\\', "/")] {
                    rustc.arg(format!("--remap-path-prefix={alias}=/c/r/{name}"));
                }
                eprintln!("UI build: mapped public {name} crate root");
            }
        }
    }
    if args
        .windows(2)
        .any(|a| a[0] == OsStr::new("--crate-name") && a[1] == OsStr::new("stafsim_desktop"))
    {
        if args
            .windows(2)
            .any(|a| a[0] == OsStr::new("--crate-type") && a[1] == OsStr::new("bin"))
            && !args.iter().any(|s| s.to_string_lossy().contains("/STACK:"))
        {
            rustc.args(["-C", "link-arg=/STACK:33554432"]);
        }
        for (i, file) in [
            "bridge_control",
            "bridge_flow",
            "placement_defaults",
            "run_id",
            "study_events",
        ]
        .iter()
        .enumerate()
        {
            for root in ["workbench/desktop/src", "src"] {
                for rel in ["../..", "drawing/../../..", "stream/../../.."] {
                    let path = format!("{root}/{rel}/common/{file}.rs");
                    for form in [&path, &path.replace('/', "\\")] {
                        rustc.arg(format!("--remap-path-prefix={form}=/s/common/{i:x}"));
                    }
                }
            }
        }
        eprintln!("UI build: mapped native shared-source aliases for stafsim_desktop");
    }
    Ok(match rustc.status()?.code() {
        Some(0) => ExitCode::SUCCESS,
        _ => ExitCode::FAILURE,
    })
}
