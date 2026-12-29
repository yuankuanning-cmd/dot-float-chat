//! Use the official controller as the sole launcher and input path. A private
//! job owns the complete application process tree, including picker windows.
use super::*;
use std::net::TcpStream;
use tungstenite::Message;
use windows_sys::Win32::Foundation::CloseHandle;
use windows_sys::Win32::System::Threading::{
    OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION,
};
fn controller(cfg: &Env, temp: &Path) -> Command {
    let mut c = Command::new(cfg.controller());
    c.creation_flags(CREATE_NO_WINDOW | BELOW_NORMAL_PRIORITY_CLASS)
        .current_dir(cfg.root.join("src"))
        .env("TMP", temp)
        .env("TEMP", temp)
        .env_remove("PANEL")
        .env_remove("ELECTRON_RUN_AS_NODE")
        .env_remove("NODE_OPTIONS")
        .env_remove("STAFSIM_DEV_URL")
        .env_remove("STAFSIM_NATIVE_EXE")
        .env_remove("STAFSIM_WORKSPACE_ROOT")
        .env_remove("STAFSIM_ELECTRON_SMOKE_OUT")
        .stdin(Stdio::null());
    c
}
struct Guard(Child);
impl Guard {
    fn stop(&mut self) {
        if !matches!(self.0.try_wait(), Ok(Some(_))) {
            let _ = self.0.kill();
        }
        let _ = self.0.wait();
    }
}
impl Drop for Guard {
    fn drop(&mut self) {
        self.stop()
    }
}
fn capture(cmd: &mut Command, timeout: u64) -> Result<String> {
    let mut child = Guard(cmd.stdout(Stdio::piped()).stderr(Stdio::piped()).spawn()?);
    let start = Instant::now();
    let exit = loop {
        if let Some(rc) = child.0.try_wait()? {
            break rc;
        }
        ensure!(
            start.elapsed() < Duration::from_secs(timeout),
            "controller timeout"
        );
        sleep(Duration::from_millis(40));
    };
    let mut text = String::new();
    child.0.stdout.take().unwrap().read_to_string(&mut text)?;
    let mut err = String::new();
    child.0.stderr.take().unwrap().read_to_string(&mut err)?;
    ensure!(exit.success(), "controller exited {exit}: {err}");
    Ok(text)
}
pub fn preflight(cfg: &Env) -> Result<()> {
    let output = capture(
        controller(cfg, &cfg.root.join("sessions"))
            .arg("--preflight")
            .arg(cfg.app()),
        20,
    )?;
    ensure!(
        output.contains("desktop=STAFSim-UI-") && output.contains("inheritance=verified"),
        "desktop inheritance"
    );
    fs::write(cfg.runtime("preflight.txt"), output)?;
    Ok(())
}
fn exe_path(pid: u32) -> Result<PathBuf> {
    let mut buf = vec![0u16; 32768];
    let mut count = buf.len() as u32;
    unsafe {
        let h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        ensure!(!h.is_null(), "target not alive");
        let ok = QueryFullProcessImageNameW(h, 0, buf.as_mut_ptr(), &mut count);
        CloseHandle(h);
        ensure!(ok != 0, "target image unavailable");
    }
    Ok(String::from_utf16(&buf[..count as usize])?.into())
}
fn marker(label: &str, pid: u32, s: &str) -> bool {
    let row = s.lines().next().unwrap_or_default();
    let words: Vec<_> = row.split_whitespace().collect();
    words.len() == 5
        && words[0] == format!("desktop={label}")
        && words[1] == format!("pid={pid}")
        && words[2]
            .strip_prefix("private_windows=")
            .and_then(|n| n.parse::<u32>().ok())
            .is_some_and(|v| v > 0)
        && words[3] == "caller_desktop_windows=0"
        && words[4] == "input=false"
}
struct Scratch(PathBuf);
fn check_tree(root: &Path) -> Result<()> {
    regular(root)?;
    if root.is_dir() {
        for e in fs::read_dir(root)? {
            check_tree(&e?.path())?;
        }
    }
    Ok(())
}
impl Drop for Scratch {
    fn drop(&mut self) {
        let p = &self.0;
        if !p.file_name().and_then(|v| v.to_str()).is_some_and(oid)
            || p.parent()
                .and_then(Path::file_name)
                .and_then(|n| n.to_str())
                != Some("sessions")
        {
            return;
        }
        for _ in 0..14 {
            if check_tree(p).is_ok() && fs::remove_dir_all(p).is_ok() {
                return;
            }
            sleep(Duration::from_millis(350));
        }
        eprintln!("temporary session retained: {}", p.display());
    }
}
pub struct Ui<'a> {
    cfg: &'a Env,
    dir: PathBuf,
    temp: PathBuf,
    pub proof: PathBuf,
    label: String,
    pid: u32,
    owner: Guard,
    start: Instant,
    pub stage: &'static str,
    log: File,
}
impl Ui<'_> {
    pub fn record(&mut self, s: &str) -> Result<()> {
        writeln!(self.log, "{s}")?;
        Ok(())
    }
    fn check_image(&self) -> Result<()> {
        ensure!(
            self.dir.join("test-desktop").is_file()
                && fs::read_to_string(self.dir.join("test-desktop"))? == self.label,
            "session marker"
        );
        ensure!(
            exe_path(self.pid)?.canonicalize()?
                == self
                    .dir
                    .parent()
                    .unwrap()
                    .join("runtime/STAFSim Workbench.exe")
                    .canonicalize()?,
            "wrong isolated process"
        );
        Ok(())
    }
    pub fn step(&mut self, args: &[&str]) -> Result<()> {
        ensure!(
            self.start.elapsed() < Duration::from_secs(195) && self.owner.0.try_wait()?.is_none(),
            "test timeout or exit"
        );
        self.check_image()?;
        let out = capture(
            controller(self.cfg, &self.temp).arg(&self.dir).args(args),
            32,
        )?;
        ensure!(
            marker(&self.label, self.pid, &out),
            "target desktop isolation"
        );
        writeln!(
            self.log,
            "{}ms {} {} {:?}",
            self.start.elapsed().as_millis(),
            self.stage,
            out.lines().next().unwrap(),
            args
        )?;
        Ok(())
    }
    pub fn snap(&mut self, name: &str) -> Result<()> {
        self.step(&[&format!("surface={name}"), &format!("html={name}")])?;
        for ext in ["png", "html"] {
            let n = format!("{name}.{ext}");
            let source = self.dir.join(&n);
            regular(&source)?;
            ensure!(source.metadata()?.len() > 300, "empty {ext} evidence");
            fs::copy(source, self.proof.join(n))?;
        }
        Ok(())
    }
    // Read-only geometry and input values. Interaction is sent by window.exe.
    // No evaluation of scripts, page navigation, or client-supplied CDP commands.
    pub fn bounds(&mut self, sel: &str) -> Result<[f64; 4]> {
        self.inspect(sel, None)
    }
    pub fn assert_input(&mut self, sel: &str, expected: &str) -> Result<()> {
        self.inspect(sel, Some(expected))?;
        Ok(())
    }
    fn inspect(&mut self, sel: &str, expected: Option<&str>) -> Result<[f64; 4]> {
        if expected.is_none() {
            self.step(&[&format!("reveal={sel}")])?;
        } else {
            self.step(&[&format!("wait=2|{sel}")])?;
        }
        let file = self.dir.join("profile/DevToolsActivePort");
        regular(&file)?;
        let port = fs::read_to_string(file)?
            .lines()
            .next()
            .context("port")?
            .parse::<u16>()?;
        let tcp = || -> Result<TcpStream> {
            let s =
                TcpStream::connect_timeout(&([127, 0, 0, 1], port).into(), Duration::from_secs(2))?;
            s.set_read_timeout(Some(Duration::from_secs(4)))?;
            s.set_write_timeout(Some(Duration::from_secs(4)))?;
            Ok(s)
        };
        let mut stream = tcp()?;
        write!(
            stream,
            "GET /json/list HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n"
        )?;
        let mut body = Vec::new();
        let pages = loop {
            let mut chunk = [0u8; 4096];
            let n = stream.read(&mut chunk)?;
            ensure!(n > 0 && body.len() < 1024 * 1024, "renderer list");
            body.extend_from_slice(&chunk[..n]);
            if let Some(i) = body.windows(4).position(|v| v == b"\r\n\r\n") {
                if let Ok(a) = serde_json::from_slice::<Vec<Value>>(&body[i + 4..]) {
                    break a;
                }
            }
        };
        let target = pages
            .iter()
            .find(|v| v["type"] == "page")
            .context("renderer missing")?;
        let url = target["webSocketDebuggerUrl"]
            .as_str()
            .context("renderer endpoint")?;
        ensure!(
            url.starts_with(&format!("ws://127.0.0.1:{port}/devtools/page/")),
            "wrong endpoint"
        );
        let mut ws = tungstenite::client(url, tcp()?)?.0;
        let mut id = 0;
        let mut call = |method: &str, params: Value| -> Result<Value> {
            id += 1;
            ws.send(Message::Text(
                json!({"id":id,"method":method,"params":params})
                    .to_string()
                    .into(),
            ))?;
            for _ in 0..30 {
                let answer: Value = serde_json::from_str(ws.read()?.to_text()?)?;
                if answer["id"] == id {
                    ensure!(answer.get("error").is_none(), "missing DOM geometry");
                    return Ok(answer["result"].clone());
                }
            }
            bail!("no renderer response")
        };
        let root = call("DOM.getDocument", json!({"depth":0}))?["root"]["nodeId"].clone();
        let node = call("DOM.querySelector", json!({"nodeId":root,"selector":sel}))?["nodeId"]
            .as_u64()
            .context("selector")?;
        ensure!(node > 0, "selector absent");
        if let Some(want) = expected {
            let backend = call("DOM.describeNode", json!({"nodeId":node}))?["node"]
                ["backendNodeId"]
                .as_u64()
                .context("input field identity")?;
            let snapshot = call("DOMSnapshot.captureSnapshot", json!({"computedStyles":[]}))?;
            let nodes = &snapshot["documents"][0]["nodes"];
            let index = nodes["backendNodeId"]
                .as_array()
                .and_then(|v| v.iter().position(|n| *n == backend))
                .context("missing input")?;
            let fields = &nodes["inputValue"];
            let i = fields["index"]
                .as_array()
                .and_then(|v| v.iter().position(|n| *n == index))
                .context("missing input value")?;
            let raw = fields["value"][i].as_u64().context("field data")?;
            let actual = snapshot["strings"][raw as usize]
                .as_str()
                .context("field string")?;
            writeln!(
                self.log,
                "checked {sel} actual={actual:?}, expected={want:?}"
            )?;
            ensure!(actual == want, "unexpected value for {sel}");
            return Ok([0.; 4]);
        }
        let rect = call("DOM.getBoxModel", json!({"nodeId":node}))?;
        let mut out = [0.; 4];
        for (x, i) in out.iter_mut().zip([0, 1, 4, 5]) {
            *x = rect["model"]["border"][i].as_f64().context("no box")?;
        }
        ensure!(out[2] > out[0] && out[3] > out[1], "empty box");
        Ok(out)
    }
    pub fn double(&mut self, sel: &str) -> Result<()> {
        let [x, y, r, b] = self.bounds(sel)?;
        let (a, c) = ((x + r) / 2., (y + b) / 2.);
        ensure!(
            a > 0. && c > 0. && a < 1440. && c < 900.,
            "outside viewport"
        );
        self.step(&[&format!("double={a},{c}")])
    }
}
fn start<'a>(cfg: &'a Env, fixture: &Path, proof: &Path, temp: &Path) -> Result<Ui<'a>> {
    let log = proof.join("launch.log");
    let mut owner = Guard(
        controller(cfg, temp)
            .arg("--desktop")
            .arg(cfg.app())
            .arg(fixture)
            .arg("240")
            .stdout(File::create(&log)?)
            .stderr(File::create(proof.join("launch.err"))?)
            .spawn()?,
    );
    let start = Instant::now();
    loop {
        ensure!(
            owner.0.try_wait()?.is_none() && start.elapsed() < Duration::from_secs(60),
            "isolated application startup"
        );
        let paths = fs::read_dir(temp)?
            .filter_map(|d| d.ok())
            .filter(|d| d.file_name().to_string_lossy().starts_with("stafsim-ui-"))
            .collect::<Vec<_>>();
        ensure!(paths.len() <= 1, "multiple application copies");
        if let Some(root) = paths.first() {
            let dir = root.path().join("app/ui-evidence");
            if dir.join("pid").is_file() && dir.join("profile/DevToolsActivePort").is_file() {
                for p in [
                    root.path(),
                    root.path().join("app"),
                    dir.clone(),
                    dir.join("test-desktop"),
                    dir.join("profile"),
                    dir.join("pid"),
                ] {
                    regular(&p)?;
                }
                let pid = fs::read_to_string(dir.join("pid"))?.trim().parse::<u32>()?;
                let label = fs::read_to_string(dir.join("test-desktop"))?;
                let log_text = fs::read_to_string(&log)?;
                ensure!(
                    label.starts_with("STAFSim-UI-")
                        && log_text.contains(&format!("desktop={label} inheritance=verified")),
                    "missing owner identity"
                );
                let mut ui = Ui {
                    cfg,
                    dir,
                    temp: temp.to_owned(),
                    proof: proof.into(),
                    label,
                    pid,
                    owner,
                    start,
                    stage: "启动",
                    log: File::create(proof.join("steps.log"))?,
                };
                sleep(Duration::from_millis(1400));
                ui.step(&["background", "size=1440x900", "wait=20|.menu-label"])?;
                ui.snap("initial")?;
                return Ok(ui);
            }
        }
        sleep(Duration::from_millis(200));
    }
}
pub fn run(cfg: &Env, job: &str, profile: &str) -> Result<(String, String)> {
    ensure!(oid(job) && cases::known(profile), "unknown test");
    let model = cases::model(profile);
    run_copy(cfg, job, profile, model, &cfg.fixture(model))
}
// Local only. No cloud task can select a fixture path or enqueue this sweep.
pub fn gallery(cfg: &Env, selected: &[String]) -> Result<()> {
    let root = cfg
        .app()
        .join("runtime/resources/stafsim-workspace/projects");
    let pin = read(cfg.runtime("pinned.json"))?;
    ensure!(cfg.fingerprint()? == pin, "untrusted payload");
    regular(&root)?;
    let mut names = Vec::new();
    for entry in fs::read_dir(&root)? {
        let path = entry?.path();
        regular(&path)?;
        if path.extension().and_then(|e| e.to_str()) != Some("staf") {
            continue;
        }
        let name = path
            .file_stem()
            .and_then(|s| s.to_str())
            .context("project name")?;
        ensure!(
            path.is_file()
                && name
                    .bytes()
                    .all(|c| c.is_ascii_alphanumeric() || b"_-".contains(&c)),
            "unsafe project name"
        );
        names.push(name.to_owned());
    }
    names.sort();
    ensure!(!names.is_empty(), "no packaged projects");
    let total = names.len();
    if !selected.is_empty() {
        names.retain(|name| selected.contains(name));
        ensure!(
            names.len() == selected.len(),
            "unknown or duplicate gallery project"
        );
    }
    let batch = id(&format!(
        "gallery/{}/{}/{}",
        cfg.rev,
        now(),
        std::process::id()
    ));
    let report = cfg
        .root
        .join("evidence")
        .join(format!("gallery-{batch}.json"));
    let mut results = Vec::new();
    let mut passed = 0;
    for model in &names {
        let job = id(&format!("{batch}/{model}"));
        let (state, _) = run_copy(
            cfg,
            &job,
            "GALLERY",
            model,
            &root.join(format!("{model}.staf")),
        )?;
        if state == "STEPS_OK" {
            passed += 1
        }
        println!("{model} {state} {job}");
        results.push(json!({"model":model,"job":job,"state":state}));
        write(
            &report,
            &json!({"rev":cfg.rev,"payload":pin["payload"],"packaged":total,"projects":names.len(),"passed":passed,"results":results}),
            true,
        )?;
    }
    ensure!(
        passed == names.len(),
        "gallery {passed}/{} opened",
        names.len()
    );
    Ok(())
}
fn run_copy(
    cfg: &Env,
    job: &str,
    profile: &str,
    model: &str,
    fixture: &Path,
) -> Result<(String, String)> {
    let proof = cfg.root.join("evidence").join(job);
    fs::create_dir(&proof)?;
    let pin = read(cfg.runtime("pinned.json"))?;
    ensure!(
        cfg.fingerprint()? == pin,
        "payload or controller has changed"
    );
    preflight(cfg)?;
    let folder = cfg.root.join("sessions").join(job);
    fs::create_dir(&folder)?;
    let temp = Scratch(folder);
    let expected = digest(fixture)?;
    let mut ui = start(cfg, fixture, &proof, &temp.0)?;
    let before = digest(&ui.dir.join("fixture.staf"))?;
    ensure!(before == expected, "wrong fixture copy");
    let mut result = if profile == "GALLERY" {
        cases::gallery_open(&mut ui, &read(fixture)?)
    } else {
        cases::run(&mut ui, profile)
    };
    let after = digest(&ui.dir.join("fixture.staf"))?;
    if (profile != "SAVE" && before != after)
        || (profile == "SAVE" && result.is_ok() && before == after)
    {
        ui.stage = "原始副本字节核对";
        result = Err(anyhow::anyhow!("unexpected change of fixture bytes"));
    }
    let stage = ui.stage;
    let (outcome, msg) = match result {
        Ok(s) => ("STEPS_OK", s.to_string()),
        Err(e) => {
            fs::write(proof.join("error.txt"), format!("{e:#}"))?;
            let _ = ui.snap("last");
            (
                "CHECK_INCOMPLETE",
                format!("在「{stage}」未完成，请核对证据，未判定产品缺陷"),
            )
        }
    };
    let _ = ui.step(&["quit"]);
    sleep(Duration::from_millis(400));
    ui.owner.stop();
    for _ in 0..40 {
        if exe_path(ui.pid).is_err() {
            break;
        }
        sleep(Duration::from_millis(100));
    }
    ensure!(exe_path(ui.pid).is_err(), "isolated process still running");
    let secs = ui.start.elapsed().as_secs();
    write(
        &proof.join("result.json"),
        &json!({"id":job,"rev":cfg.rev,"kind":pin["kind"],"base":pin["base"],"profile":profile,"fixture":model,"before":before,"after":after,
 "outcome":outcome,"details":msg,"stage":stage,"seconds":secs,"isolated":true,"closed":true,"payload":pin["payload"],"controller":pin["controller"]}),
        false,
    )?;
    drop(ui);
    drop(temp);
    ensure!(
        !cfg.root.join("sessions").join(job).exists(),
        "session cleanup incomplete"
    );
    let label = if pin["kind"] == "tree" {
        "候选树实测，"
    } else {
        ""
    };
    Ok((
        outcome.into(),
        format!("{label}{msg}，耗时{secs}秒，隔离副本已退出"),
    ))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_desktop_proof() {
        let ok =
            "desktop=STAFSim-UI-4 pid=12 private_windows=3 caller_desktop_windows=0 input=false";
        assert!(marker("STAFSim-UI-4", 12, ok));
        for bad in [
            ok.replace("=3", "=0"),
            ok.replace("=0", "=1"),
            ok.replace("false", "true"),
            ok.replace("pid=12", "pid=13"),
            ok.replace("-4", "-5"),
        ] {
            assert!(!marker("STAFSim-UI-4", 12, &bad));
        }
    }
}
