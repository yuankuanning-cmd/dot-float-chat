//! Optional, explicitly paired UI controller. It never takes a compute slot.
use super::*;
pub(super) fn launch(root: &Path) -> Result<()> {
    let Some(name) = root.file_name().and_then(|n| n.to_str()) else {
        return Ok(());
    };
    let ui = root.with_file_name(format!("{name}-UI"));
    let settings = std::path::PathBuf::from(env::var_os("LOCALAPPDATA").context("profile")?)
        .join("DotFloatChat/ui-link.json");
    if cfg!(test) || !settings.is_file() {
        return Ok(());
    }
    let link: Value = serde_json::from_slice(&fs::read(settings)?)?;
    if link["compute"].as_str() != root.to_str() || link["enabled"] != true {
        return Ok(());
    }
    let bin = ui.join("bin");
    let exe = bin.join("dot-ui.exe");
    for p in [&ui, &bin, &exe] {
        ensure!(!build::reparse(p)?, "UI link reparse point");
    }
    if ui.join("runtime/stop").exists()
        || desktop::locked(&ui.join("runtime/ui.lock")).unwrap_or(true)
    {
        return Ok(());
    }
    ensure!(
        link["image"] == desktop::digest(&exe)?,
        "UI program revision"
    );
    win::hidden(&exe)
        .arg(&ui)
        .arg("serve")
        .current_dir(bin)
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .stdin(Stdio::null())
        .spawn()?;
    Ok(())
}
