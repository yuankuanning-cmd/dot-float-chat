//! Named operations only. No raw selectors, arbitrary actions, script, or local paths.
use super::*;
fn count(token: &str, label: &str) -> Option<u16> {
    let field = token.strip_prefix(label)?;
    let n = field.parse::<u16>().ok()?;
    (n.to_string() == field && n <= 4096).then_some(n)
}
fn check(s: &str) -> bool {
    matches!(
        s,
        "CANVAS"
            | "PANEL"
            | "DIALOG"
            | "NO_DIALOG"
            | "LIST"
            | "NO_LIST"
            | "HAS_UNDO"
            | "HAS_REDO"
            | "HAS_TREE"
            | "NO_UNDO"
    ) || count(s, "N=").is_some()
        || count(s, "W=").is_some()
}
pub(super) fn valid(name: &str) -> bool {
    let Some(route) = name.strip_prefix("PATH.") else {
        return false;
    };
    let parts = route.split('.').collect::<Vec<_>>();
    (2..=14).contains(&parts.len())
        && matches!(parts[0], "NEW" | "IEEE14" | "RING")
        && parts[1..].iter().all(|s| {
            check(s)
                || matches!(
                    *s,
                    "ADD"
                        | "QUICK"
                        | "DOWN"
                        | "UP"
                        | "ACCEPT"
                        | "ESC"
                        | "LIBRARY"
                        | "FIT"
                        | "TREE"
                        | "UNDO"
                        | "REDO"
                        | "MONITOR"
                        | "BOARD"
                        | "VALIDATE"
                        | "SETTINGS"
                        | "POINTS"
                        | "ZOOMIN"
                        | "ZOOMOUT"
                )
        })
        && check(parts.last().unwrap())
}
pub(super) fn run(ui: &mut Ui, name: &str) -> Result<&'static str> {
    ensure!(valid(name), "only approved actions with a final assertion");
    let mut parts = name.split('.').skip(1);
    let start = parts.next().context("fixture")?;
    if start == "NEW" {
        blank(ui)?
    } else {
        open_model(ui)?
    }
    let mut insertion = 0;
    ui.stage = "隔离界面组合检查";
    for (i, token) in parts.enumerate() {
        let tag = format!("step-{:02}", i + 1);
        ui.record(&format!("{} {token}", i + 1))?;
        if check(token) {
            let goal = match token {
                "CANVAS" => Some(CANVAS),
                "PANEL" => Some(".monitor-details > summary"),
                "DIALOG" => Some("dialog[open]"),
                "NO_DIALOG" => Some("body:not(:has(dialog[open]))"),
                "LIST" => Some(".quick-items [role=option]"),
                "NO_LIST" => Some("body:not(:has(.quick-insert)) .canvas-stage canvas"),
                "HAS_UNDO" => Some(r#"button[aria-label="撤销"]:enabled"#),
                "NO_UNDO" => Some(r#"button[aria-label="撤销"]:disabled"#),
                "HAS_REDO" => Some(r#"button[aria-label="重做"]:enabled"#),
                "HAS_TREE" => Some(TREE),
                _ => None,
            };
            if let Some(sel) = goal {
                ui.step(&[&format!("wait=4|{sel}")])?
            }
            ui.snap(&tag)?;
            if goal.is_none() {
                let html = inspect(ui, &tag)?;
                let (prefix, postfix) = if let Some(n) = count(token, "N=") {
                    (n, " 个元件 · ")
                } else {
                    (count(token, "W=").context("unknown count")?, " 条连线")
                };
                let expected = format!("{prefix}{postfix}");
                ensure!(
                    html.match_indices(&expected)
                        .any(|(i, _)| i == 0 || !html.as_bytes()[i - 1].is_ascii_digit()),
                    "count mismatch at step {} {token}",
                    i + 1
                );
            }
            continue;
        }
        match token {
            "ADD" | "QUICK" => {
                ensure!(insertion < 4, "four placements per short path");
                let dx = [-128., 128., -128., 128.][insertion];
                let dy = if insertion < 2 { -64. } else { 64. };
                quick(ui, dx, dy, "branch.resistor_1ph")?;
                insertion += 1;
                if token == "ADD" {
                    ui.step(&[
                        "click=.quick-items [role=option]",
                        "wait=body:not(:has(.quick-insert)) .canvas-stage canvas",
                    ])?
                }
            }
            "UP" | "DOWN" | "ACCEPT" => {
                let key = match token {
                    "UP" => "ArrowUp",
                    "DOWN" => "ArrowDown",
                    _ => "Enter",
                };
                ui.step(&[&format!("wait=1|{QUICK}:focus"), &format!("key={key}")])?;
            }
            "ESC" => ui.step(&["key=Escape"])?,
            "ZOOMIN" | "ZOOMOUT" => ui.step(&[&format!(
                "wheel={CANVAS}|0.5|{}",
                if token == "ZOOMIN" { -100 } else { 100 }
            )])?,
            "LIBRARY" => ui.step(&[
                &format!("set={SEARCH}|电阻"),
                "wait=.library-device[data-kind*=resistor]",
            ])?,
            "POINTS" => ui.step(&[r#"click=.topbar button[aria-pressed]:enabled"#])?,
            _ => {
                let label = match token {
                    "FIT" => "显示全图",
                    "TREE" => "模型树",
                    "UNDO" => "撤销",
                    "REDO" => "重做",
                    "MONITOR" => "系统监控",
                    "BOARD" => "返回画板",
                    "VALIDATE" => "校验",
                    "SETTINGS" => "模型设置",
                    _ => bail!("unknown action"),
                };
                ui.step(&[&format!(
                    r#"click=.topbar button[aria-label="{label}"]:enabled"#
                )])?;
            }
        }
    }
    Ok("仅核对所列步骤和断言，副本已独立取证")
}
#[test]
fn constrained_actions() {
    assert!(valid("PATH.NEW.ADD.UNDO.N=0.REDO.N=1"));
    assert!(valid("PATH.RING.MONITOR.PANEL.BOARD.CANVAS"));
    for bad in [
        "PATH.IEEE14",
        "PATH.IEEE14.SAVE.CANVAS",
        "PATH.NEW.ADD",
        "PATH.NEW.N=01",
        "PATH.NEW.N=5000",
        "PATH.NEW.click=bad.CANVAS",
        "PATH.NEW.ADD..CANVAS",
        "PATH.NEW.ESC../..",
    ] {
        assert!(!valid(bad));
    }
}
