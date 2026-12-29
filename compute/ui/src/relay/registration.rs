//! Registration notices are metadata, never tasks or test outcomes.
use super::*;

#[derive(Serialize, Deserialize, Debug)]
pub(super) struct Ready {
    pub(super) id: String,
    rev: String,
    registered: u64,
    pub(super) message: String,
    pub(super) sent: u64,
    pub(super) ack: u64,
    // If Dot has already used the registered build, no reminder is needed.
    used: bool,
    #[serde(skip)]
    live: bool,
}
impl Ready {
    fn new(rev: &str, hash: &str, registered: u64) -> Self {
        let id = hash[..40].to_owned();
        let message=format!("LOCALRESULT1 UI_ENV {id} UI READY rev={rev} Windows 隔离界面已登记并通过桌面预检。请立即按需发 DOTUI1 任务号 {rev} 检查名 尝试号，回 LOCALACK1 {id}。仅代表环境就绪，不结束任务。");
        Self {
            id,
            rev: rev.into(),
            registered,
            message,
            sent: 0,
            ack: 0,
            used: false,
            live: true,
        }
    }
    pub(super) fn observe(&mut self, body: &str, tm: u64) {
        if self.sent == 0 && tm >= self.registered && body.lines().any(|s| s.trim() == self.message)
        {
            self.sent = tm;
        }
    }
    pub(super) fn pending(&self) -> bool {
        self.live && self.sent == 0 && !self.used
    }
}

// Pin writes the manifest and then the signal atomically. A missing or outdated
// signal must never announce a partial build or an old version on a reused path.
const REQUIRED: [&str; 5] = [
    "bin/window.exe",
    "dist/app/STAFSim Workbench.exe",
    "dist/app/stafsim.exe",
    "dist/app/runtime/STAFSim Workbench.exe",
    "dist/app/runtime/resources/app.asar",
];
fn verified(root: &Path, rev: &str) -> Result<(String, u64)> {
    let rt = root.join("runtime");
    let pin = rt.join("pinned.json");
    let signal = rt.join("ui-ready.json");
    let proof = rt.join("preflight.txt");
    for p in [root, &rt, &signal, &pin, &proof, &root.join("commit.txt")] {
        regular(p)?;
    }
    for path in REQUIRED {
        let p = root.join(path);
        regular(&p)?;
        ensure!(p.is_file(), "application unavailable");
    }
    let marker = read(signal)?;
    let raw = fs::read(&pin)?;
    let fp: Value = serde_json::from_slice(&raw)?;
    let hash = format!("{:x}", Sha256::digest(&raw));
    ensure!(
        oid(rev)
            && marker["rev"] == rev
            && marker["pin"] == hash
            && fp["rev"] == rev
            && fs::read_to_string(root.join("commit.txt"))?.trim() == rev
            && matches!(fp["kind"].as_str(), Some("commit" | "tree"))
            && fp["tree"].as_str().is_some_and(oid)
            && ["payload", "controller"].iter().all(|&key| fp[key]
                .as_str()
                .is_some_and(|v| v.len() == 64 && v.bytes().all(|b| b.is_ascii_hexdigit()))),
        "unverified registration"
    );
    let proof = fs::read_to_string(proof)?;
    ensure!(
        proof.contains("desktop=STAFSim-UI-") && proof.contains("inheritance=verified"),
        "unverified desktop"
    );
    let registered = pin
        .metadata()?
        .modified()?
        .duration_since(UNIX_EPOCH)?
        .as_secs();
    Ok((hash, registered))
}

fn visit(l: &mut Lane, root: &Path, rev: &str) {
    let Ok((hash, registered)) = verified(root, rev) else {
        return;
    };
    let a = match l.registrations.iter().position(|r| r.id == hash[..40]) {
        Some(i) => &mut l.registrations[i],
        None => {
            l.registrations.push(Ready::new(rev, &hash, registered));
            l.registrations.last_mut().unwrap()
        }
    };
    a.live = true;
    a.used |= l.jobs.iter().any(|j| {
        j.rev == a.rev
            && j.started >= a.registered
            && j.outcome == "STEPS_OK"
            && j.sent > 0
            && j.ack >= j.sent
    });
}

pub(super) fn discover(cfg: &Env, l: &mut Lane) {
    for a in &mut l.registrations {
        a.live = false;
    }
    visit(l, &cfg.root, &cfg.rev);
    let versions = cfg.root.join("revisions");
    if versions.is_dir() && regular(&versions).is_ok() {
        let Ok(entries) = fs::read_dir(versions) else {
            return;
        };
        for entry in entries.flatten() {
            let name = entry.file_name();
            if let Some(rev) = name.to_str().filter(|s| oid(s) && *s != cfg.rev) {
                visit(l, &entry.path(), rev);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_echo_and_ack_are_separate() {
        let (mut q, mut r) = super::super::tests::fixture();
        let mut l: Lane = serde_json::from_value(json!({"jobs":[],"offset":0})).unwrap();
        let stamp = epoch(&r).unwrap();
        let mut a = Ready::new(&"a".repeat(40), &"1".repeat(64), stamp);
        let id = a.id.clone();
        let line = a.message.clone();
        a.observe(&line, stamp - 1);
        assert_eq!(a.sent, 0);
        l.registrations.push(a);
        let original = q["ParallelReminder"].clone();
        let body = notice(&q, &l).unwrap();
        assert!(body.starts_with(&line));
        q["ParallelReminder"] = body.clone().into();
        assert!(notice(&q, &l).is_none());
        r["text"] = format!("LOCALACK1 {id}").into();
        row(&mut l, &q, &r);
        assert_eq!(l.registrations[0].ack, 0);
        r["role"] = "user".into();
        r["text"] = line.trim_end_matches('。').into();
        row(&mut l, &q, &r);
        assert_eq!(l.registrations[0].sent, 0);
        r["text"] = body.into();
        row(&mut l, &q, &r);
        assert_eq!(notice(&q, &l).unwrap(), original);
        assert_eq!(l.registrations[0].sent, stamp);
        r["role"] = "assistant".into();
        r["text"] = format!("~~~\nLOCALACK1 {id}\n~~~").into();
        row(&mut l, &q, &r);
        assert_eq!(l.registrations[0].ack, 0);
        r["text"] = format!("LOCALACK1 {id}").into();
        row(&mut l, &q, &r);
        assert_eq!(l.registrations[0].ack, stamp);
        assert!(l.jobs.is_empty());
    }
    #[test]
    fn registration_retries_and_survives_restart() -> Result<()> {
        let root = env::temp_dir().join(format!("ui-reg-{}-{}", std::process::id(), now()));
        fs::create_dir(&root)?;
        let cfg = Env {
            rev: "b".repeat(40),
            chat: root.clone(),
            compute: root.clone(),
            root: root.clone(),
        };
        let rev = "a".repeat(40);
        let dir = root.join("revisions").join(&rev);
        let rt = dir.join("runtime");
        fs::create_dir_all(&rt)?;
        fs::write(dir.join("commit.txt"), &rev)?;
        for s in REQUIRED {
            let p = dir.join(s);
            fs::create_dir_all(p.parent().unwrap())?;
            fs::write(p, "fixture")?;
        }
        let pin = rt.join("pinned.json");
        let signal = rt.join("ui-ready.json");
        let proof = rt.join("preflight.txt");
        let mut fp = json!({"rev":rev,"kind":"commit","controller":"a".repeat(64),"payload":"b".repeat(64),"tree":"e".repeat(40)});
        write(&pin, &fp, true)?;
        let (_, mut echo) = super::super::tests::fixture();
        let stamp = epoch(&echo).unwrap();
        File::options()
            .write(true)
            .open(&pin)?
            .set_modified(UNIX_EPOCH + Duration::from_secs(stamp - 10))?;
        let mirror = root.join("chat_mirror.jsonl");
        fs::write(&mirror, "")?;
        fs::write(root.join("state.txt"), "ready")?;
        fs::create_dir(root.join("runtime"))?;
        write(
            &cfg.runtime("status.json"),
            &json!({"available_mib":25000,"free_d_mib":50000,"free_c_mib":20000,"cpu_pct":5}),
            true,
        )?;
        let mut l = Lane::default();
        discover(&cfg, &mut l);
        assert!(l.registrations.is_empty());
        write(&signal, &json!({"rev":rev,"pin":digest(&pin)?}), true)?;
        fs::write(&proof, "failed")?;
        discover(&cfg, &mut l);
        assert!(l.registrations.is_empty());
        fs::write(&proof, "desktop=STAFSim-UI-test inheritance=verified")?;
        discover(&cfg, &mut l);
        assert_eq!(l.registrations.len(), 1);
        let entry = &l.registrations[0];
        assert!(entry.pending());
        assert_eq!(entry.id, digest(&pin)?[..40]);
        let line = entry.message.clone();
        let mut q = json!({"IsPaused":false,"InFlight":[],"ParallelReminder":"external\n【本机计算】result"});
        let queue = root.join("queue.json");
        let inbox = root.join("inbox.json");
        write(&queue, &q, true)?;
        write(&inbox, &json!({"other":true}), false)?;
        tick(&cfg, &mut l)?;
        assert_eq!(read(&inbox)?["other"], true);
        fs::remove_file(&inbox)?;
        q["IsPaused"] = true.into();
        write(&queue, &q, true)?;
        tick(&cfg, &mut l)?;
        assert!(!inbox.exists());
        q["IsPaused"] = false.into();
        write(&queue, &q, true)?;
        let mut l = load_lane(&cfg)?;
        tick(&cfg, &mut l)?;
        let delivery = read(&inbox)?;
        assert_eq!(delivery["ClearExisting"], false);
        assert_eq!(delivery["Items"], json!([]));
        assert_eq!(
            delivery["ParallelReminder"],
            format!("{}\nexternal\n【本机计算】result", line)
        );
        fs::remove_file(&inbox)?;
        let original = q["ParallelReminder"].clone();
        q["ParallelReminder"] = delivery["ParallelReminder"].clone();
        write(&queue, &q, true)?;
        echo["role"] = "user".into();
        echo["text"] = delivery["ParallelReminder"].clone();
        let mut ack = echo.clone();
        ack["role"] = "assistant".into();
        ack["text"] = format!("LOCALACK1 {}", l.registrations[0].id).into();
        fs::write(&mirror, format!("{echo}\n{ack}\n"))?;
        tick(&cfg, &mut l)?;
        assert_eq!(read(&inbox)?["ParallelReminder"], original);
        fs::remove_file(&inbox)?;
        q["ParallelReminder"] = original;
        write(&queue, &q, true)?;
        let mut l = load_lane(&cfg)?;
        tick(&cfg, &mut l)?;
        assert_eq!(l.registrations[0].sent, stamp);
        assert_eq!(l.registrations[0].ack, stamp);
        assert!(!inbox.exists());
        assert!(l.jobs.is_empty());
        assert!(notice(&q, &l).is_none());
        assert_eq!(l.registrations.len(), 1);
        fp["payload"] = "d".repeat(64).into();
        write(&pin, &fp, true)?;
        discover(&cfg, &mut l);
        assert!(notice(&q, &l).is_none());
        write(&signal, &json!({"rev":rev,"pin":digest(&pin)?}), true)?;
        discover(&cfg, &mut l);
        assert!(notice(&q, &l).is_some());
        assert_eq!(l.registrations.len(), 2);
        fs::remove_file(&signal)?;
        discover(&cfg, &mut l);
        assert!(notice(&q, &l).is_none());
        fs::remove_dir_all(root)?;
        Ok(())
    }
}
