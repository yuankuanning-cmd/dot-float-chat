//! Launch just the interface test executable on a non-input desktop before
//! .NET creates any COM, clipboard or Windows Forms handles.
use std::{
    env,
    mem::{size_of, zeroed},
    os::windows::ffi::OsStrExt,
    path::{Path, PathBuf},
    process::Command,
    ptr::null,
};
use windows_sys::Win32::{
    Foundation::*,
    System::{StationsAndDesktops::*, Threading::*},
};
fn prepare(dir: &Path) -> anyhow::Result<()> {
    let engine = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
    let repo = engine.parent().unwrap();
    let binary = env::current_exe()?
        .parent()
        .unwrap()
        .parent()
        .unwrap()
        .join("dot-compute.exe");
    anyhow::ensure!(
        binary.is_file(),
        "Build the engine first with cargo build --release --locked"
    );
    let fixture = dir.join("fixture");
    std::fs::create_dir_all(&fixture)?;
    let git = fixture.join("source.git");
    if !git.try_exists()? {
        anyhow::ensure!(Command::new("git")
            .args(["init", "--bare", "--quiet"])
            .arg(&git)
            .status()?
            .success());
        anyhow::ensure!(Command::new("git")
            .arg("--git-dir")
            .arg(&git)
            .args([
                "remote",
                "add",
                "origin",
                "https://github.com/example-org/forecast.git"
            ])
            .status()?
            .success());
    }
    std::fs::copy(
        engine.join("profiles/example.conf"),
        fixture.join("project.conf"),
    )?;
    std::fs::write(fixture.join("round-complete"), "fixture")?;
    let mut csc = Command::new(
        PathBuf::from(env::var_os("WINDIR").unwrap())
            .join("Microsoft.NET/Framework64/v4.0.30319/csc.exe"),
    );
    csc.current_dir(repo)
        .args([
            "/nologo",
            "/target:exe",
            "/platform:x64",
            "/optimize+",
            "/codepage:65001",
            "/define:DOT_ISOLATED_TEST",
            "/main:DotFloatChat.CenterTests",
        ])
        .arg(format!("/out:{}", dir.join("CenterTests.exe").display()));
    for lib in [
        "System",
        "System.Core",
        "System.Drawing",
        "System.Windows.Forms",
        "System.Web.Extensions",
    ] {
        csc.arg(format!("/r:{lib}.dll"));
    }
    for lib in [
        "Microsoft.Web.WebView2.Core.dll",
        "Microsoft.Web.WebView2.WinForms.dll",
        "WebView2Loader.dll",
    ] {
        if lib.starts_with("Microsoft") {
            csc.arg(format!("/r:lib\\{lib}"));
        }
        csc.arg(format!("/resource:lib\\{lib},{lib}"));
    }
    for file in ["ReplyMonitor.js", "QueueSender.js"] {
        csc.arg(format!("/resource:src\\{file},DotFloatChat.{file}"));
    }
    csc.arg(format!(
        "/resource:{},DotFloatChat.Compute",
        binary.display()
    ))
    .args(["src\\*.cs", "tests\\CenterTests.cs"]);
    anyhow::ensure!(csc.status()?.success(), "UI test compilation failed");
    Ok(())
}
fn main() -> anyhow::Result<()> {
    let dir = env::temp_dir().join(format!(
        "DotUI-{}-{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)?
            .as_secs()
    ));
    std::fs::create_dir_all(&dir)?;
    anyhow::ensure!(dir.is_absolute() && dir.is_dir(), "absolute test directory");
    prepare(&dir)?;
    let exe = dir.join("CenterTests.exe");
    let name = format!(
        "DotTest-{}-{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)?
            .as_nanos()
    );
    let mut desktop = name.encode_utf16().chain([0]).collect::<Vec<_>>();
    let mut cmd = format!("\"{}\" \"{}\" {}", exe.display(), dir.display(), name)
        .encode_utf16()
        .chain([0])
        .collect::<Vec<_>>();
    let path = exe.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
    unsafe {
        let desk = CreateDesktopW(desktop.as_ptr(), null(), null(), 0, 0x000f01ff, null());
        anyhow::ensure!(!desk.is_null(), "isolated desktop unavailable");
        let mut si: STARTUPINFOW = zeroed();
        si.cb = size_of::<STARTUPINFOW>() as u32;
        si.lpDesktop = desktop.as_mut_ptr();
        let mut pi: PROCESS_INFORMATION = zeroed();
        if CreateProcessW(
            path.as_ptr(),
            cmd.as_mut_ptr(),
            null(),
            null(),
            1,
            CREATE_NO_WINDOW,
            null(),
            null(),
            &si,
            &mut pi,
        ) == 0
        {
            let e = std::io::Error::last_os_error();
            CloseDesktop(desk);
            return Err(e.into());
        }
        CloseHandle(pi.hThread);
        let res = WaitForSingleObject(pi.hProcess, 45000);
        if res != WAIT_OBJECT_0 {
            TerminateProcess(pi.hProcess, 73);
            WaitForSingleObject(pi.hProcess, 5000);
        }
        let mut rc = 99;
        GetExitCodeProcess(pi.hProcess, &mut rc);
        CloseHandle(pi.hProcess);
        CloseDesktop(desk);
        anyhow::ensure!(
            rc == 0,
            "isolated UI test returned {rc} in {}",
            dir.display()
        );
    }
    let private =
        PathBuf::from(std::fs::read_to_string(dir.join("verified-run.txt"))?).canonicalize()?;
    anyhow::ensure!(
        private.parent() == Some(dir.canonicalize()?.as_path())
            && private
                .file_name()
                .is_some_and(|s| s.to_string_lossy().starts_with("private-")),
        "test workspace mismatch"
    );
    std::fs::remove_dir_all(private)?;
    println!(
        "{} assertions passed, evidence at {}",
        std::fs::read_to_string(dir.join("assertions.txt"))?,
        dir.display()
    );
    Ok(())
}
