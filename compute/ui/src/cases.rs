//! Trusted local recipes. Cloud text selects a name only. A successful recipe
//! applies exclusively to the operations enumerated in its receipt.
use super::*;
use desktop::Ui;
mod route;
pub const MODELS: [&str; 2] = ["hybrid_ieee14", "hybrid_ring10"];
pub fn model(profile: &str) -> &'static str {
    if profile.starts_with("PATH.RING.") {
        return "hybrid_ring10";
    }
    if matches!(profile, "OPEN" | "MONITOR" | "CANCEL" | "RUNSTOP" | "FLOW") {
        "hybrid_ring10"
    } else {
        "hybrid_ieee14"
    }
}
pub fn known(s: &str) -> bool {
    if s == "SAVE" {
        return true;
    }
    if s.starts_with("PATH.") {
        return route::valid(s);
    }
    matches!(
        s,
        "OPEN"
            | "DRAFT"
            | "RECOVER"
            | "WIRE"
            | "FIND"
            | "NEW"
            | "MONITOR"
            | "CANCEL"
            | "RUNSTOP"
            | "FLOW"
            | "TREE"
    )
}
const CANVAS: &str = ".canvas-stage canvas";
const QUICK: &str = r#"input[aria-label="快速插入元件"]"#;
const TREE: &str = r#"input[aria-label="查找模型元件"]"#;
const SEARCH: &str = r#"input[aria-label="搜索元件库"]"#;
const CHANGES: &str = r#"dialog[aria-labelledby="changes-title"][open]"#;
fn inspect(ui: &Ui, name: &str) -> Result<String> {
    Ok(fs::read_to_string(ui.proof.join(format!("{name}.html")))?)
}
fn open_copy(ui: &mut Ui, ready: &str) -> Result<String> {
    ui.stage = "文件菜单打开工程副本";
    ui.step(&[
        "click=.menu-label",
        "wait=[data-file=open]",
        "click=[data-file=open]",
        "400",
        "pick=fixture",
    ])?;
    ui.step(&["wait=18|.canvas-stage canvas", ready, "500"])?;
    ui.snap("opened")?;
    inspect(ui, "opened")
}
fn open_model(ui: &mut Ui) -> Result<()> {
    let h = open_copy(ui, r#"wait=15|input[aria-label="仿真时长"]"#)?;
    ensure!(
        !h.contains("打开失败")
            && (h.contains("121 个元件 · 125 条连线") || h.contains("55 个元件 · 61 条连线")),
        "check opened model topology"
    );
    Ok(())
}
pub(super) fn gallery_open(ui: &mut Ui, model: &Value) -> Result<&'static str> {
    // Power-flow projects do not have a transient duration input.
    let h = open_copy(
        ui,
        "wait=15|.status-details > span:first-child:not([class])",
    )?;
    ui.stage = "核对内置工程元件、连线和任务数";
    let count = |v: &Value| v.as_array().map(Vec::len).context("missing project list");
    let devices = count(&model["project"]["devices"])?;
    let connections = count(&model["project"]["connections"])?;
    let jobs = count(&model["studyset"]["jobs"])?;
    let topology = format!("{devices} 个元件 · {connections} 条连线");
    ui.record(&format!("expected {topology}, jobs={jobs}"))?;
    ensure!(
        devices > 0 && jobs > 0 && !h.contains("打开失败") && h.contains(&format!(">{topology}<")),
        "unexpected gallery topology"
    );
    ensure!(
        jobs <= 1 || h.contains(&format!(">{jobs} 个任务<")),
        "unexpected gallery job count"
    );
    Ok("文件菜单打开安装包内置工程副本，核对画板拓扑计数与多任务计数。未执行数值验收")
}
fn blank(ui: &mut Ui) -> Result<()> {
    ui.stage = "新建空白画板";
    ui.step(&[
        "click=button.start-action-card.primary",
        "wait=dialog.new-model[open]",
        "click=dialog.new-model[open] button[type=submit]",
        "wait=body:not(:has(dialog.new-model[open])) .canvas-stage canvas",
        "400",
    ])?;
    ui.snap("blank")?;
    Ok(())
}
fn tree(ui: &mut Ui) -> Result<()> {
    if !inspect(ui, "opened")?.contains("查找模型元件") {
        ui.step(&[r#"click=.topbar button[aria-label="模型树"]"#])?;
    }
    ui.step(&[&format!("wait={TREE}")])
}
fn edit(ui: &mut Ui, id: &str, value: &str) -> Result<()> {
    ui.step(&[&format!("set={TREE}|{id}")])?;
    let entry = format!("button[title^=\"{id} ·\"]");
    ui.step(&[&format!("wait={entry}")])?;
    ui.double(&entry)?;
    let input = format!("dialog.device-dialog[open] input[aria-label=\"{id} resistance\"]");
    ui.step(&[
        &format!("wait={input}"),
        &format!("set={input}|{value}"),
        "key=Tab",
    ])?;
    ui.assert_input(&input, value)?;
    Ok(())
}
fn reposition(ui: &mut Ui, id: &str, dx: u32, dy: u32) -> Result<()> {
    let sel = format!(
        r#"dialog.device-dialog[open]:has([aria-label="{id} resistance"]) .device-heading"#
    );
    let [x, y, r, b] = ui.bounds(&sel)?;
    ui.step(&[&format!(
        "drag={},{},{dx},{dy}",
        x + 80_f64.min((r - x) / 3.),
        (y + b) / 2.
    )])
}
fn quick(ui: &mut Ui, dx: f64, dy: f64, kind: &str) -> Result<()> {
    let [x, y, r, b] = ui.bounds(CANVAS)?;
    let px = (x + r) / 2. + dx;
    let py = (y + b) / 2. + dy;
    ensure!(
        px > x && px < r && py > y && py < b,
        "invalid canvas coordinates"
    );
    ui.step(&[
        &format!("double={px},{py}"),
        &format!("wait={QUICK}"),
        &format!("set={QUICK}|{kind}"),
        "wait=.quick-items [role=option]",
    ])
}
pub fn run(ui: &mut Ui, name: &str) -> Result<&'static str> {
    if name.starts_with("PATH.") {
        return route::run(ui, name);
    }
    if name == "CANCEL" {
        ui.stage = "文件选择器取消";
        ui.step(&[
            "click=.menu-label",
            "wait=[data-file=open]",
            "click=[data-file=open]",
            "500",
            "native-png=picker",
            "pick=cancel-picker",
            "400",
            "wait=button.start-action-card.primary:enabled",
        ])?;
        ui.snap("cancel-picker")?;
        return Ok("文件菜单打开系统选择器，取消后新建入口可用");
    }
    if matches!(name, "FIND" | "NEW" | "WIRE") {
        blank(ui)?;
    } else {
        open_model(ui)?;
    }
    match name {
        "NEW" => Ok("新建空白画板、渲染画布"),
        "TREE" => {
            ui.stage = "模型树查询与打开参数窗口";
            tree(ui)?;
            ui.step(&[
                &format!("set={TREE}|LN01-02"),
                r#"wait=button[title^="LN01-02 ·"]"#,
            ])?;
            ui.double(r#"button[title^="LN01-02 ·"]"#)?;
            ui.step(&[
                r#"wait=dialog.device-dialog[open] input[aria-label="LN01-02 resistance"]"#,
            ])?;
            ui.snap("tree-parameter")?;
            Ok("IEEE14 模型树检索、双击打开对应线路参数窗口")
        }
        "RUNSTOP" => {
            ui.stage = "十馈线提交与停止";
            ui.step(&[
                r#"set=input[aria-label="仿真时长"]|100"#,
                "key=Enter",
                "click=.run-start",
                "wait=18|.run-stop:enabled",
                "click=.run-stop",
            ])?;
            ui.step(&[r#"wait=20|.statusbar[data-run-status="cancelled"]"#])?;
            ui.snap("stopped")?;
            Ok("十馈线真实提交后点停止，状态栏为已取消，未测重复提交和残留消息")
        }
        "FLOW" => {
            ui.stage = "十馈线画板潮流显示";
            ui.step(&[r#"click=button[title^="在画板显示本次潮流"]"#])?;
            ui.step(&["wait=24|.board-flow-overlay span"])?;
            ui.snap("power-flow")?;
            Ok("十馈线首个工况显示画板潮流标注，未做数值比对")
        }
        "OPEN" => {
            ui.stage = "十馈线内容和工况核对";
            let h = inspect(ui, "opened")?;
            ensure!(
                h.contains("121 个元件 · 125 条连线")
                    && h.contains("5 个任务")
                    && h.contains("01 无扰动"),
                "wrong ring case"
            );
            ui.assert_input(r#"input[aria-label="仿真时长"]"#, "0.1")?;
            Ok("文件菜单打开十馈线副本，121 元件、125 连线、5 个任务，首工况时长 0.1 秒，未运行求解")
        }
        "MONITOR" => {
            ui.stage = "打开监控";
            ui.step(&[r#"click=button[aria-label="系统监控"]"#])?;
            // A detached monitor has its own renderer. A controller session
            // opened before the click remains attached to the drawing.
            for attempt in 0..5 {
                sleep(Duration::from_millis(350));
                match ui.step(&["wait=2|.monitor-details > summary"]) {
                    Ok(()) => break,
                    Err(e) if attempt < 4 && e.to_string().contains("等待 UI 状态超时") => {
                        continue
                    }
                    Err(e) => return Err(e),
                }
            }
            ui.snap("monitor")?;
            let h = inspect(ui, "monitor")?;
            ensure!(
                h.contains("观测测点") && h.contains("模型测点") && h.contains("LN01.p.01"),
                "missing monitor points"
            );
            Ok("从十馈线副本打开监控，找到观测点面板")
        }
        "DRAFT" => {
            ui.stage = "模型树与双窗草稿";
            tree(ui)?;
            edit(ui, "LN01-02", "0.925")?;
            reposition(ui, "LN01-02", 1380, 810)?;
            edit(ui, "LN01-05", "1e999")?;
            reposition(ui, "LN01-05", 24, 185)?;
            ui.snap("two-drafts")?;
            ui.stage = "运行前草稿选择及取消";
            ui.step(&["click=.run-start", "wait=dialog.parameter-drafts[open]"])?;
            ui.snap("draft-guard")?;
            ui.step(&[
                "wait=2|dialog.parameter-drafts[open] button.tb-btn-primary:disabled",
                "wait=2|dialog.parameter-drafts[open] [role=alert]",
            ])?;
            let h = inspect(ui, "draft-guard")?;
            ensure!(
                h.contains("LN01-02、LN01-05") || h.contains("LN01-05、LN01-02"),
                "both draft names were not in guard"
            );
            ui.step(&[
                "click=dialog.parameter-drafts[open] .changes-actions button:first-child",
                "wait=body:not(:has(dialog.parameter-drafts[open])) dialog.device-dialog[open]",
                r#"wait=input[aria-label="LN01-02 resistance"]"#,
                r#"wait=input[aria-label="LN01-05 resistance"]"#,
            ])?;
            ui.snap("cancel-run")?;
            ui.assert_input(r#"input[aria-label="LN01-02 resistance"]"#, "0.925")?;
            ui.assert_input(r#"input[aria-label="LN01-05 resistance"]"#, "1e999")?;
            Ok("IEEE14 双草稿 0.925 和超出有限数值范围的 1e999 同时提示，全部应用禁用，取消后两值保留且原文件未变。未测按已生效值运行")
        }
        "SAVE" => {
            ui.stage = "保存已打开的独立模型副本";
            tree(ui)?;
            edit(ui, "LN01-02", "0.925")?;
            ui.step(&[
                r#"click=dialog.device-dialog[open] button[type="submit"]:enabled"#,
                "wait=body:not(:has(dialog.device-dialog[open])) .canvas-stage canvas",
                r#"wait=button.file-save[aria-label="保存 *"]:enabled"#,
            ])?;
            ui.snap("edited")?;
            ui.step(&["click=button.file-save", "700"])?;
            ui.snap("saved")?;
            ui.step(&[r#"wait=4|button.file-save[aria-label="保存"]"#])?;
            ui.stage = "已保存副本关闭再打开核对线路电阻";
            ui.step(&[
                "click=.menu-label",
                "click=[data-file=close]",
                "500",
                "wait=button.start-action-card.primary:enabled",
            ])?;
            ui.snap("closed")?;
            ui.step(&[
                "click=.menu-label",
                "click=[data-file=open]",
                "400",
                "pick=fixture",
                r#"wait=15|input[aria-label="仿真时长"]"#,
                "500",
            ])?;
            ui.snap("reopen")?;
            if !inspect(ui, "reopen")?.contains("查找模型元件") {
                ui.step(&[r#"click=.topbar button[aria-label="模型树"]"#])?;
            }
            ui.step(&[
                &format!("set={TREE}|LN01-02"),
                r#"wait=button[title^="LN01-02 ·"]"#,
            ])?;
            ui.double(r#"button[title^="LN01-02 ·"]"#)?;
            ui.assert_input(r#"input[aria-label="LN01-02 resistance"]"#, "0.925")?;
            ui.snap("saved-value")?;
            Ok("IEEE14 副本修改 LN01-02 阻值并保存，实测文件字节改变，关闭重开仍为 0.925")
        }
        "RECOVER" => {
            ui.stage = "编辑工程后取消关闭";
            tree(ui)?;
            edit(ui, "LN01-02", "0.925")?;
            ui.snap("unsaved")?;
            ui.step(&[
                "click=.menu-label",
                "click=[data-file=close]",
                &format!("wait={CHANGES}"),
            ])?;
            ui.snap("guard")?;
            ensure!(
                inspect(ui, "guard")?.contains("1 个元件有未应用的参数"),
                "missing pending draft warning"
            );
            ui.step(&[
                &format!("click={CHANGES} .changes-actions button:first-child"),
                &format!("wait=body:not(:has({CHANGES})) dialog.device-dialog[open]"),
                r#"wait=input[aria-label="LN01-02 resistance"]"#,
            ])?;
            ui.snap("kept")?;
            ui.assert_input(r#"input[aria-label="LN01-02 resistance"]"#, "0.925")?;
            Ok("IEEE14 草稿触发关闭保护，取消后编辑值 0.925 保留、原文件字节不变。未测写入或退出")
        }
        "FIND" => {
            ui.stage = "元件库筛选";
            ui.step(&[
                &format!("wait={SEARCH}"),
                &format!("set={SEARCH}|电阻"),
                "wait=.library-device[data-kind*=resistor]",
            ])?;
            ui.snap("library")?;
            ui.stage = "画板快速插入筛选并取消";
            quick(ui, 0., 0., "branch.resistor_1ph")?;
            ui.snap("quick")?;
            ensure!(inspect(ui, "quick")?.contains("R1"), "quick choices");
            ui.step(&[
                "key=Escape",
                "wait=body:not(:has(.quick-insert)) .canvas-stage canvas",
            ])?;
            ui.snap("cancel")?;
            Ok("元件库按电阻筛选、画板双击按标识筛选、Esc 退出。未测输入法和重复按键")
        }
        "WIRE" => {
            ui.stage = "空板放置接线元件";
            for (dx, dy) in [(-160., 0.), (160., 0.), (0., -128.)] {
                quick(ui, dx, dy, "branch.resistor_1ph")?;
                ui.step(&[
                    "click=.quick-items [role=option]",
                    "wait=body:not(:has(.quick-insert)) .canvas-stage canvas",
                ])?;
            }
            ui.snap("terminals")?;
            let placed = inspect(ui, "terminals")?;
            ensure!(placed.contains("3 个元件 · 0 条连线"), "initial components");
            let scale = placed
                .split("data-world-scale=\"")
                .nth(1)
                .and_then(|s| s.split('"').next())
                .and_then(|v| v.parse::<f64>().ok())
                .context("board scale")?;
            ensure!((0.5..=1.8).contains(&scale), "check board scale");
            let [x, y, r, b] = ui.bounds(CANVAS)?;
            // Placement is snapped in world units, not physical pixels.
            let offset = |attr: &str| {
                placed
                    .split(&format!("data-world-offset-{attr}=\""))
                    .nth(1)
                    .and_then(|v| v.split('"').next())
                    .and_then(|s| s.parse::<f64>().ok())
                    .context("canvas origin")
            };
            let (ox, oy) = (x + offset("x")?, y + offset("y")?);
            let snap = |v: f64, o: f64| o + ((v - o) / (16. * scale)).round() * 16. * scale;
            let (cx, mid_y) = ((x + r) / 2., (y + b) / 2.);
            let pin = 36. * scale;
            let (left, right) = (snap(cx - 160., ox) + pin, snap(cx + 160., ox) - pin);
            let cy = snap(mid_y, oy);
            let (bx, by) = (snap(cx, ox) - pin, snap(mid_y - 128., oy));
            ensure!(
                x < left && left < bx && bx < right && right < r && y < by && by < cy && cy < b,
                "invalid board geometry"
            );
            ui.stage = "主线端子拖线";
            ui.step(&[&format!("drag={left},{cy},{right},{cy}"), "300"])?;
            ui.snap("base-wire")?;
            ensure!(
                inspect(ui, "base-wire")?.contains("3 个元件 · 1 条连线"),
                "primary wire"
            );
            ui.stage = "第三元件从已有导线分支";
            ui.step(&[&format!("drag={bx},{by},{bx},{cy}"), "300"])?;
            ui.snap("branched")?;
            ensure!(
                inspect(ui, "branched")?.contains("3 个元件 · 2 条连线"),
                "tap branch"
            );
            ui.stage = "分支撤销重做";
            ui.step(&[r#"click=button[aria-label="撤销"]:enabled"#])?;
            ui.snap("undo")?;
            ensure!(
                inspect(ui, "undo")?.contains("3 个元件 · 1 条连线"),
                "undo branch"
            );
            ui.step(&[r#"click=button[aria-label="重做"]:enabled"#])?;
            ui.snap("redo")?;
            ensure!(
                inspect(ui, "redo")?.contains("3 个元件 · 2 条连线"),
                "redo branch"
            );
            Ok("空板放置三电阻，端子拖线、从已有线分支、撤销重做，连线计数 0→1→2→1→2。未测交叉、缩放和重开")
        }
        _ => bail!("unknown recipe"),
    }
}
