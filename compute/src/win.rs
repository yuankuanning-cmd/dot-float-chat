use super::*;
use std::{
    ffi::OsStr,
    io,
    mem::{size_of, zeroed},
    os::windows::{ffi::OsStrExt, io::AsRawHandle, process::CommandExt},
    ptr::{null, null_mut},
};
use windows_sys::Win32::{
    Foundation::*,
    Security::{Authorization::*, Isolation::*, *},
    Storage::FileSystem::GetDiskFreeSpaceExW,
    System::{JobObjects::*, StationsAndDesktops::*, SystemInformation::*, Threading::*},
};
fn w(s: impl AsRef<OsStr>) -> Vec<u16> {
    s.as_ref().encode_wide().chain([0]).collect()
}
pub struct Load([u64; 3]);
impl Load {
    fn get() -> [u64; 3] {
        let mut a: [FILETIME; 3] = unsafe { zeroed() };
        unsafe {
            GetSystemTimes(&mut a[0], &mut a[1], &mut a[2]);
        }
        a.map(|ft| ((ft.dwHighDateTime as u64) << 32) | ft.dwLowDateTime as u64)
    }
    pub fn new() -> Self {
        Self(Self::get())
    }
    pub fn sample(&mut self) -> u64 {
        let new = Self::get();
        let old = std::mem::replace(&mut self.0, new);
        let ticks = (new[1] + new[2]).saturating_sub(old[1] + old[2]);
        if ticks == 0 {
            return 100;
        }
        100u64.saturating_sub(100 * new[0].saturating_sub(old[0]) / ticks)
    }
}
fn ok(x: i32, op: &str) -> Result<()> {
    if x == 0 {
        bail!("{op}: {}", io::Error::last_os_error())
    }
    Ok(())
}
pub fn hidden(program: impl AsRef<OsStr>) -> Command {
    let mut c = Command::new(program);
    c.creation_flags(CREATE_NO_WINDOW).stdin(Stdio::null());
    c
}
pub fn image(pid: u32) -> Option<PathBuf> {
    unsafe {
        let proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if proc.is_null() {
            return None;
        }
        let h = Handle(proc);
        image_from_handle(h.0)
    }
}
pub fn image_from_handle(process: HANDLE) -> Option<PathBuf> {
    use std::os::windows::ffi::OsStringExt;
    unsafe {
        let mut name = vec![0u16; 32768];
        let mut size = name.len() as u32;
        if QueryFullProcessImageNameW(process, 0, name.as_mut_ptr(), &mut size) == 0 {
            return None;
        }
        Some(PathBuf::from(std::ffi::OsString::from_wide(
            &name[..size as usize],
        )))
    }
}
pub fn work_free() -> u64 {
    free(&home().to_string_lossy())
}
pub fn orphan_images(root: &Path, active: &[usize]) -> Result<Vec<(usize, u32)>> {
    use windows_sys::Win32::System::ProcessStatus::K32EnumProcesses;
    let mut pids = vec![0u32; 16384];
    let mut bytes = 0;
    ensure!(
        unsafe { K32EnumProcesses(pids.as_mut_ptr(), (pids.len() * 4) as u32, &mut bytes) } != 0,
        "process inventory"
    );
    let mut log = vec![];
    for &pid in &pids[..bytes as usize / 4] {
        let Some(exe) = image(pid) else { continue };
        let Ok(relative) = exe.strip_prefix(root) else {
            continue;
        };
        let Some(slot) = relative.components().next().and_then(|n| {
            n.as_os_str()
                .to_str()?
                .strip_prefix("slot-")?
                .parse::<usize>()
                .ok()
        }) else {
            continue;
        };
        if !active.contains(&slot) {
            log.push((slot, pid))
        }
    }
    Ok(log)
}
pub fn system_free() -> u64 {
    free(&env::var("SystemRoot").unwrap_or_default())
}
pub fn free(p: &str) -> u64 {
    let mut b = 0;
    unsafe {
        GetDiskFreeSpaceExW(w(p).as_ptr(), &mut b, null_mut(), null_mut());
    }
    b >> 20
}
pub fn ram() -> u64 {
    unsafe {
        let mut m: MEMORYSTATUSEX = zeroed();
        m.dwLength = size_of::<MEMORYSTATUSEX>() as u32;
        if GlobalMemoryStatusEx(&mut m) == 0 {
            0
        } else {
            m.ullAvailPhys >> 20
        }
    }
}
pub fn replace(from: &Path, to: &Path) -> Result<()> {
    use windows_sys::Win32::Storage::FileSystem::*;
    unsafe {
        ok(
            MoveFileExW(
                w(from).as_ptr(),
                w(to).as_ptr(),
                MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH,
            ),
            "atomic rename",
        )
    }
}
struct Handle(HANDLE);
impl Drop for Handle {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}
pub struct Boxed {
    sid: PSID,
    name: Vec<u16>,
    sid_str: String,
    desktop: HDESK,
    apps: Vec<PathBuf>,
}
impl Drop for Boxed {
    fn drop(&mut self) {
        for p in &self.apps {
            let _ = hidden(r"C:\Windows\System32\icacls.exe")
                .arg(p)
                .args(["/remove:g", &format!("*{}", self.sid_str)])
                .output();
        }
        unsafe {
            if !self.desktop.is_null() {
                CloseDesktop(self.desktop);
            }
            if !self.sid.is_null() {
                DeleteAppContainerProfile(self.name.as_ptr());
                FreeSid(self.sid);
            }
        }
    }
}
impl Boxed {
    pub fn new(id: &str) -> Result<Self> {
        let name = w(format!("Local.DotCompute.{}.{}", std::process::id(), id));
        let mut b = Self {
            sid: null_mut(),
            name,
            sid_str: String::new(),
            desktop: null_mut(),
            apps: vec![],
        };
        unsafe {
            let r = CreateAppContainerProfile(
                b.name.as_ptr(),
                b.name.as_ptr(),
                b.name.as_ptr(),
                null(),
                0,
                &mut b.sid,
            );
            ensure!(r >= 0 && !b.sid.is_null(), "AppContainer {r:x}");
            let mut p = null_mut();
            ok(ConvertSidToStringSidW(b.sid, &mut p), "get SID")?;
            let mut n = 0;
            while *p.add(n) != 0 {
                n += 1;
            }
            b.sid_str = String::from_utf16_lossy(std::slice::from_raw_parts(p, n));
            LocalFree(p.cast());
            let mut raw = null_mut();
            ok(
                OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut raw),
                "token",
            )?;
            let token = Handle(raw);
            let mut bytes = 0;
            GetTokenInformation(token.0, TokenUser, null_mut(), 0, &mut bytes);
            let mut mem = vec![0usize; (bytes as usize).div_ceil(size_of::<usize>())];
            ok(
                GetTokenInformation(
                    token.0,
                    TokenUser,
                    mem.as_mut_ptr().cast(),
                    bytes,
                    &mut bytes,
                ),
                "token sid",
            )?;
            let sid = (*(mem.as_ptr() as *const TOKEN_USER)).User.Sid;
            let mut owner = null_mut();
            ok(ConvertSidToStringSidW(sid, &mut owner), "owner SID")?;
            let mut len = 0;
            while *owner.add(len) != 0 {
                len += 1;
            }
            let owner_id = String::from_utf16_lossy(std::slice::from_raw_parts(owner, len));
            LocalFree(owner.cast());
            let sddl = w(format!(
                "D:P(A;;GA;;;SY)(A;;GA;;;{owner_id})(A;;GA;;;{})S:(ML;;NW;;;LW)",
                b.sid_str
            ));
            let mut desc = null_mut();
            ok(
                ConvertStringSecurityDescriptorToSecurityDescriptorW(
                    sddl.as_ptr(),
                    SDDL_REVISION_1,
                    &mut desc,
                    null_mut(),
                ),
                "desktop permissions",
            )?;
            let sa = SECURITY_ATTRIBUTES {
                nLength: size_of::<SECURITY_ATTRIBUTES>() as u32,
                lpSecurityDescriptor: desc,
                bInheritHandle: 0,
            };
            b.desktop = CreateDesktopW(b.name.as_ptr(), null(), null(), 0, 0x000f01ff, &sa);
            LocalFree(desc);
            ensure!(
                !b.desktop.is_null(),
                "private desktop: {}",
                io::Error::last_os_error()
            );
        }
        Ok(b)
    }
    pub fn scratch(&self) -> Result<PathBuf> {
        let id = String::from_utf16(&self.name[..self.name.len() - 1])?;
        let path = PathBuf::from(env::var_os("LOCALAPPDATA").context("package path")?)
            .join("Packages")
            .join(id)
            .join("LocalState");
        fs::create_dir_all(&path)?;
        Ok(path)
    }
    pub fn grant(&self, path: &Path) -> Result<()> {
        let ic = |args: &[&str]| -> Result<()> {
            let r = hidden(r"C:\Windows\System32\icacls.exe")
                .arg(path)
                .args(args)
                .output()?;
            ensure!(r.status.success(), "isolated ACL error {}", r.status);
            Ok(())
        };
        ic(&["/grant", &format!("*{}:(OI)(CI)RX", self.sid_str)])?;
        Ok(())
    }
    pub fn cli(&mut self, path: &Path) -> Result<()> {
        let result = hidden(r"C:\Windows\System32\icacls.exe")
            .arg(path)
            .args(["/grant", &format!("*{}:RX", self.sid_str)])
            .output()?;
        ensure!(result.status.success(), "CLI read permission");
        self.apps.push(path.to_path_buf());
        Ok(())
    }
}
struct Attrs(LPPROC_THREAD_ATTRIBUTE_LIST);
impl Drop for Attrs {
    fn drop(&mut self) {
        unsafe { DeleteProcThreadAttributeList(self.0) }
    }
}
impl Attrs {
    unsafe fn set<T>(&self, k: u32, t: &T) -> Result<()> {
        ok(
            UpdateProcThreadAttribute(
                self.0,
                0,
                k as usize,
                (t as *const T).cast(),
                size_of::<T>(),
                null_mut(),
                null(),
            ),
            "attribute",
        )
    }
}
fn inheritable(file: &fs::File) -> Result<Handle> {
    unsafe {
        let cur = GetCurrentProcess();
        let mut h = null_mut();
        ok(
            DuplicateHandle(
                cur,
                file.as_raw_handle(),
                cur,
                &mut h,
                0,
                1,
                DUPLICATE_SAME_ACCESS,
            ),
            "inherit output",
        )?;
        Ok(Handle(h))
    }
}
fn quote(s: &str) -> String {
    format!("\"{}\"", s)
}
impl memory::Meter {
    pub fn run(
        &self,
        exe: &Path,
        args: &[String],
        cwd: &Path,
        log: &Path,
        env: &std::collections::BTreeMap<String, String>,
        sandbox: Option<&Boxed>,
        limit: Duration,
        stop: &Path,
    ) -> Result<u32> {
        let limit = self.time_left(limit)?;
        let file = fs::File::create(log)?;
        let input = inheritable(&fs::File::open("NUL")?)?;
        let stdout = inheritable(&file)?;
        let handles = [input.0, stdout.0];
        ensure!(
            args.iter()
                .all(|s| !s.contains(['"', '\0']) && !s.ends_with('\\')),
            "unsupported argument"
        );
        let mut command = w(std::iter::once(quote(&exe.to_string_lossy()))
            .chain(args.iter().map(|v| quote(v)))
            .collect::<Vec<_>>()
            .join(" "));
        let mut block: Vec<u16> = env
            .iter()
            .flat_map(|(k, v)| w(format!("{k}={v}")))
            .collect();
        block.push(0);
        unsafe {
            let job_handle = self.new_job()?;
            let job = job_handle.as_raw_handle();
            let mut limits: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = zeroed();
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                | JOB_OBJECT_LIMIT_JOB_MEMORY
                | JOB_OBJECT_LIMIT_ACTIVE_PROCESS;
            limits.JobMemoryLimit = 11usize << 30;
            let child_cli = sandbox.is_some_and(|b| !b.apps.is_empty());
            limits.BasicLimitInformation.ActiveProcessLimit = if child_cli {
                4
            } else if sandbox.is_some() {
                1
            } else {
                64
            };
            ok(
                SetInformationJobObject(
                    job,
                    JobObjectExtendedLimitInformation,
                    (&limits as *const JOBOBJECT_EXTENDED_LIMIT_INFORMATION).cast(),
                    size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32,
                ),
                "job limits",
            )?;
            let ct = if child_cli {
                2
            } else if sandbox.is_some() {
                3
            } else {
                1
            };
            let mut bytes = 0;
            InitializeProcThreadAttributeList(null_mut(), ct, 0, &mut bytes);
            let mut memory = vec![0usize; bytes.div_ceil(size_of::<usize>())];
            let list = memory.as_mut_ptr().cast();
            ok(
                InitializeProcThreadAttributeList(list, ct, 0, &mut bytes),
                "attribute list",
            )?;
            let attrs = Attrs(list);
            attrs.set(PROC_THREAD_ATTRIBUTE_HANDLE_LIST, &handles)?;
            let mut si: STARTUPINFOEXW = zeroed();
            si.StartupInfo.cb = size_of::<STARTUPINFOEXW>() as u32;
            si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            si.StartupInfo.hStdInput = input.0;
            si.StartupInfo.hStdOutput = stdout.0;
            si.StartupInfo.hStdError = stdout.0;
            let mut caps: SECURITY_CAPABILITIES = zeroed();
            let child_policy = 1u32;
            if let Some(b) = sandbox {
                caps.AppContainerSid = b.sid;
                attrs.set(PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES, &caps)?;
                if !child_cli {
                    attrs.set(PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY, &child_policy)?;
                }
                si.StartupInfo.lpDesktop = b.name.as_ptr().cast_mut();
            }
            si.lpAttributeList = list;
            let mut pi: PROCESS_INFORMATION = zeroed();
            ok(
                CreateProcessW(
                    w(exe).as_ptr(),
                    command.as_mut_ptr(),
                    null(),
                    null(),
                    1,
                    CREATE_SUSPENDED
                        | EXTENDED_STARTUPINFO_PRESENT
                        | if sandbox.is_some() {
                            DETACHED_PROCESS
                        } else {
                            CREATE_NO_WINDOW
                        }
                        | BELOW_NORMAL_PRIORITY_CLASS
                        | CREATE_UNICODE_ENVIRONMENT,
                    block.as_ptr().cast(),
                    w(cwd).as_ptr(),
                    &si.StartupInfo,
                    &mut pi,
                ),
                "start isolated job",
            )?;
            let proc = Handle(pi.hProcess);
            let _thread = Handle(pi.hThread);
            if AssignProcessToJobObject(job, proc.0) == 0 {
                let e = io::Error::last_os_error();
                TerminateProcess(proc.0, 50);
                bail!("assign job {e}")
            }
            ensure!(ResumeThread(_thread.0) != u32::MAX, "resume job");
            let start = Instant::now();
            // Includes the compiler, linker and any subprocesses in this job only.
            let record_peak = || {
                let mut usage: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = zeroed();
                if QueryInformationJobObject(
                    job,
                    JobObjectExtendedLimitInformation,
                    (&mut usage as *mut JOBOBJECT_EXTENDED_LIMIT_INFORMATION).cast(),
                    size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32,
                    null_mut(),
                ) != 0
                {
                    let mib = usage.PeakJobMemoryUsed.div_ceil(1 << 20);
                    if mib > 0 {
                        let _ = save(&log.with_extension("peak-mib"), mib.to_string().as_bytes());
                    }
                }
            };
            loop {
                let reason = if stop.exists() {
                    "stopped"
                } else if start.elapsed() >= limit {
                    "timeout"
                } else if file.metadata()?.len() > 32 * 1024 * 1024 {
                    "log limit"
                } else if work_free() < 40960 || system_free() < 15360 || ram() < 3072 {
                    "resource guard"
                } else {
                    ""
                };
                if !reason.is_empty() {
                    record_peak();
                    TerminateJobObject(job, 51);
                    WaitForSingleObject(proc.0, 3000);
                    bail!("{reason}")
                }
                match WaitForSingleObject(proc.0, 1000) {
                    WAIT_OBJECT_0 => break,
                    WAIT_TIMEOUT => {}
                    _ => bail!("wait failed"),
                }
            }
            let mut code = 0;
            record_peak();
            ok(GetExitCodeProcess(proc.0, &mut code), "exit code")?;
            Ok(code)
        }
    }
}
