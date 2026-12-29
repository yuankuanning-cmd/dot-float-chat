use super::*;
use base64::{engine::general_purpose::STANDARD, Engine};
use sha1::{Digest, Sha1};
use std::io::{BufRead, BufReader, Seek, SeekFrom};
pub fn object_id(bytes: &[u8]) -> String {
    let mut h = Sha1::new();
    h.update(format!("blob {}\0", bytes.len()));
    h.update(bytes);
    format!("{:x}", h.finalize())
}
fn input(c: &mut Command, d: &[u8]) -> Result<Vec<u8>> {
    let mut h = c
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()?;
    h.stdin.take().context("stdin")?.write_all(d)?;
    let o = h.wait_with_output()?;
    ensure!(o.status.success(), "transfer exit {}", o.status);
    Ok(o.stdout)
}
fn private_object(suffix: &str) -> Result<Value> {
    // Secrets travel over anonymous pipes only, never argv, files or diagnostic messages.
    let user = input(
        win::hidden(r"C:\Program Files\Git\cmd\git.exe")
            .current_dir(home())
            .args(["-c", "credential.interactive=never", "credential", "fill"])
            .env("GIT_TERMINAL_PROMPT", "0")
            .env("GCM_INTERACTIVE", "never")
            .env("GIT_TRACE", "0"),
        format!(
            "protocol=https\nhost=github.com\npath={}.git\n\n",
            wire::profile().repository
        )
        .as_bytes(),
    )?;
    let auth = std::str::from_utf8(&user)
        .ok()
        .and_then(|s| s.lines().find_map(|l| l.strip_prefix("password=")))
        .context("private Git authentication")?;
    ensure!(
        !auth.is_empty()
            && auth
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b"_-.".contains(&b)),
        "authentication unavailable"
    );
    let get = |suffix: &str| -> Result<Value> {
        let data=input(win::hidden(r"C:\Windows\System32\curl.exe").args(["-q","--fail","--silent","--connect-timeout","10","--max-time","50","--max-filesize","8000000","--proto","=https","--config","-"])
 .arg(format!("https://api.github.com/repos/{}{}",wire::profile().repository,suffix)),
 format!("header = \"Authorization: Bearer {auth}\"\nheader = \"Accept: application/vnd.github+json\"\n").as_bytes())?;
        ensure!(data.len() < 8_000_000, "payload size");
        Ok(serde_json::from_slice(&data)?)
    };
    let meta = get("")?;
    ensure!(
        meta["private"] == true && meta["full_name"] == wire::profile().repository,
        "repository identity"
    );
    get(suffix)
}

fn verified_ref(data: &Value, reference: &str, local: &str) -> bool {
    wire::oid(local)
        && data["ref"] == reference
        && data["object"]["type"] == "commit"
        && data["object"]["sha"] == local
}

// A live ref query is sufficient only when it independently confirms
// the very same local tip. Never substitute a different branch or revision.
pub fn confirms_tip(local: &str) -> bool {
    let branch = &wire::profile().branch;
    private_object(&format!("/git/ref/heads/{branch}"))
        .is_ok_and(|data| verified_ref(&data, &format!("refs/heads/{branch}"), local))
}

#[test]
fn live_ref_checks_type_branch_and_complete_id() {
    let tip = "c".repeat(40);
    let branch = "refs/heads/task";
    let mut response = json!({"ref":branch,"object":{"type":"commit","sha":tip}});
    assert!(verified_ref(&response, branch, &tip));
    assert!(!verified_ref(&response, "refs/heads/other", &tip));
    assert!(!verified_ref(&response, branch, &"d".repeat(40)));
    response["object"]["type"] = json!("tag");
    assert!(!verified_ref(&response, branch, &tip));
}

pub fn fetch(id: &str) -> Result<Vec<u8>> {
    ensure!(wire::oid(id), "invalid object");
    let v = private_object(&format!("/git/blobs/{id}"))?;
    ensure!(v["sha"] == id && v["encoding"] == "base64", "blob type");
    let data = STANDARD.decode(
        v["content"]
            .as_str()
            .context("no content")?
            .replace(['\r', '\n'], ""),
    )?;
    ensure!(
        data.len() <= 4 * 1024 * 1024 + 1024 && object_id(&data) == id,
        "object verification"
    );
    Ok(data)
}
pub fn envelope<'a>(bytes: &'a [u8], key: &str, sha: &str) -> Result<(Req, &'a str)> {
    ensure!(
        wire::key(key) && wire::oid(sha) && object_id(bytes) == sha,
        "bad job id"
    );
    let (header, patch) = std::str::from_utf8(bytes)?
        .split_once('\n')
        .context("missing header")?;
    let a = header.split(' ').collect::<Vec<_>>();
    ensure!(
        a.len() == 6
            && a[0] == "DOTPATCH1"
            && a[1] == key
            && wire::oid(a[2])
            && wire::request(a[3], a[4])
            && a[5].parse::<u16>().is_ok(),
        "wrong envelope"
    );
    ensure!(wire::check_patch(patch), "disallowed patch");
    Ok((
        Req {
            task: key.into(),
            id: sha.into(),
            base: a[2].into(),
            target: a[3].into(),
            filters: a[4].into(),
            probe: false,
            fast: false,
        },
        patch,
    ))
}
// A read-only request for a precise, already published revision. No patch,
// branch name, URL, command or path may come from the chat.
pub fn revision(line: &str) -> Option<Req> {
    let mut it = line.trim().trim_matches('\u{60}').split_ascii_whitespace();
    if it.next()? != "DOTREV1" {
        return None;
    }
    let (task, base, target, filters) = (it.next()?, it.next()?, it.next()?, it.next()?);
    if it.next().is_some()
        || !wire::key(task)
        || !wire::oid(base)
        || !wire::request(target, filters)
    {
        return None;
    }
    Some(Req {
        task: task.into(),
        base: base.into(),
        target: target.into(),
        filters: filters.into(),
        id: revision_id(task, base, target, filters),
        probe: false,
        fast: false,
    })
}
pub fn revision_id(task: &str, base: &str, target: &str, filters: &str) -> String {
    object_id(format!("DOTREV1 {task} {base} {target} {filters}").as_bytes())
}
pub fn parse(line: &str) -> Option<(&str, &str)> {
    let mut it = line.trim().trim_matches('\u{60}').split_ascii_whitespace();
    if it.next()? != "DOTJOB1" {
        return None;
    }
    let k = it.next()?;
    let id = it.next()?;
    (it.next().is_none() && wire::key(k) && wire::oid(id)).then_some((k, id))
}
pub fn queue(dir: &Path) -> Result<Value> {
    let s = fs::read_to_string(dir.join("queue.json"))?;
    let q: Value = serde_json::from_str(s.trim_start_matches('\u{feff}'))?;
    ensure!(
        q["Items"].is_array() && q["InFlight"].is_array() && q["CompletedTaskKeys"].is_array(),
        "bad queue"
    );
    Ok(q)
}
pub fn active<'a>(q: &'a Value, key: &str) -> Option<&'a str> {
    q["InFlight"]
        .as_array()?
        .iter()
        .find(|i| i["TaskKey"] == key && i["WaitingReason"].as_str().unwrap_or("").is_empty())?
        .get("Id")?
        .as_str()
}
pub fn mirror(dir: &Path, at: u64) -> Result<(Vec<Value>, u64)> {
    let mut file = fs::File::open(dir.join("chat_mirror.jsonl"))?;
    let mut offset = at.min(file.metadata()?.len());
    if offset != at {
        offset = 0;
    }
    file.seek(SeekFrom::Start(offset))?;
    let mut buf = BufReader::new(file);
    let mut rows = vec![];
    let mut line = String::new();
    loop {
        line.clear();
        let n = buf.read_line(&mut line)?;
        if !line.ends_with('\n') {
            break;
        }
        offset += n as u64;
        if let Ok(v) = serde_json::from_str::<Value>(line.trim_start_matches('\u{feff}')) {
            rows.push(v)
        }
        if rows.len() >= 500 {
            break;
        }
    }
    Ok((rows, offset))
}
pub fn post(dir: &Path, q: &Value, body: &str) -> Result<()> {
    let current = q["ParallelReminder"].as_str().unwrap_or("");
    if current.trim() == body.trim() {
        return Ok(());
    }
    ensure!(body.chars().count() < 6800, "oversized update");
    let path = dir.join("inbox.json");
    if path.exists()
        || dir.join("inbox.json.processing").exists()
        || dir.join("inbox.json.error").exists()
    {
        return Ok(());
    }
    put(
        dir,
        q,
        json!({"ClearExisting":false,"ParallelReminder":body,"Items":[]}),
    )
}
pub fn put(dir: &Path, q: &Value, data: Value) -> Result<()> {
    let path = dir.join("inbox.json");
    if path.exists()
        || dir.join("inbox.json.processing").exists()
        || dir.join("inbox.json.error").exists()
    {
        return Ok(());
    }
    let data = serde_json::to_vec(&data)?;
    let t = dir.join(format!("dot-compute-{}.tmp", std::process::id()));
    let current = queue(dir)?;
    if current["ParallelReminder"] != q["ParallelReminder"]
        || current["IsPaused"] != q["IsPaused"]
        || current["InFlight"] != q["InFlight"]
    {
        return Ok(());
    }
    fs::write(&t, data)?;
    // Windows std::fs::rename replaces destinations. Use fail-if-present here.
    use std::os::windows::ffi::OsStrExt;
    let wide = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
    if unsafe {
        windows_sys::Win32::Storage::FileSystem::MoveFileW(wide(&t).as_ptr(), wide(&path).as_ptr())
    } == 0
    {
        let e = std::io::Error::last_os_error();
        let _ = fs::remove_file(t);
        if !path.exists() {
            return Err(e.into());
        }
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    const SHA: &str = "0123456789012345678901234567890123456789";
    #[test]
    fn strict() {
        assert_eq!(parse(&format!("DOTJOB1 P2_X {SHA}")), Some(("P2_X", SHA)));
        for bad in [
            format!("DOTJOB1 x {SHA}"),
            format!("message DOTJOB1 P2 {SHA}"),
            format!("DOTJOB1 P2 {SHA} run"),
            format!("DOTJOB1 P2 {SHA}/."),
        ] {
            assert!(parse(&bad).is_none())
        }
    }
    #[test]
    fn scope() {
        for p in [
            "native/src/lib.rs",
            "regional/src/thing.rs",
            "workbench/desktop/tests/board.rs",
        ] {
            assert!(wire::allowed(p))
        }
        for p in [
            "native/src/../../x.rs",
            "native/build.rs",
            "native/src/b.c",
            "native/src/lib.rs:ads",
            "Cargo.toml",
            "regional/.cargo/config.toml",
        ] {
            assert!(!wire::allowed(p))
        }
        for t in [
            "../../test",
            "native/--help",
            "desktop/../bin",
            "test",
            "desktop/bad-name",
        ] {
            assert!(!wire::request(t, "ALL"))
        }
        assert!(!wire::request("desktop", "-j4"));
        assert!(!wire::request("desktop", ";echo"));
        assert!(wire::request(
            "desktop/board_capabilities",
            "zip,foo::tests"
        ));
    }
    #[test]
    fn identity() {
        let text=format!("DOTPATCH1 P2 {SHA} devices arc 0\ndiff --git a/native/src/lib.rs b/native/src/lib.rs\n@@ -1 +1 @@\n-x\n+y\n");
        let id = object_id(text.as_bytes());
        assert!(envelope(text.as_bytes(), "P2", &id).is_ok());
        assert!(envelope(text.as_bytes(), "P3", &id).is_err());
        assert!(envelope(text.as_bytes(), "P2", SHA).is_err());
    }
    #[test]
    fn partial_mirror() {
        let dir =
            env::temp_dir().join(format!("dot-compute-test-{}-{}", std::process::id(), now()));
        fs::create_dir(&dir).unwrap();
        let log = dir.join("chat_mirror.jsonl");
        fs::write(&log, b"{\"text\":\"one\"}\n{\"text\":").unwrap();
        let (rows, cursor) = mirror(&dir, 0).unwrap();
        assert_eq!(rows.len(), 1);
        fs::OpenOptions::new()
            .append(true)
            .open(&log)
            .unwrap()
            .write_all(b"\"two\"}\n")
            .unwrap();
        let (rows, _) = mirror(&dir, cursor).unwrap();
        assert_eq!(rows[0]["text"], "two");
        fs::remove_file(log).unwrap();
        fs::remove_dir(dir).unwrap();
    }
    #[test]
    fn transaction() {
        let dir = env::temp_dir().join(format!(
            "dot-compute-inbox-{}-{}",
            std::process::id(),
            now()
        ));
        fs::create_dir(&dir).unwrap();
        let path = dir.join("queue.json");
        let ib = dir.join("inbox.json");
        fs::write(&path,"\u{feff}{\"Items\":[],\"InFlight\":[],\"CompletedTaskKeys\":[],\"ParallelReminder\":\"old\"}").unwrap();
        let q = queue(&dir).unwrap();
        fs::write(&ib, "busy").unwrap();
        post(&dir, &q, "new").unwrap();
        assert_eq!(fs::read_to_string(&ib).unwrap(), "busy");
        fs::remove_file(&ib).unwrap();
        post(&dir, &q, "new").unwrap();
        let msg: Value = serde_json::from_slice(&fs::read(&ib).unwrap()).unwrap();
        assert_eq!(msg["ParallelReminder"], "new");
        assert_eq!(msg["ClearExisting"], false);
        assert_eq!(q, queue(&dir).unwrap());
        fs::remove_file(path).unwrap();
        fs::remove_file(ib).unwrap();
        fs::remove_dir(dir).unwrap();
    }
}
