//! Physical headroom and commit headroom are separate constraints. Windows
//! already subtracts allocations in both counters. Reserve only future growth.
use super::*;
use std::{
    mem::{size_of, zeroed},
    os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle},
    ptr::{null, null_mut},
    sync::{Arc, Mutex, Weak},
};
use windows_sys::Win32::System::{JobObjects::*, ProcessStatus::*, Threading::*};

// Keep the full user-selected RAM margin and a separate commit guard.
// Commit is a distinct ceiling, not another reservation of physical RAM.
pub const COMMIT_GUARD_MIB: u64 = 3072;

#[derive(Default, Clone, Copy, Debug, PartialEq, Eq)]
pub struct MiB {
    pub physical: u64,
    pub commit: u64,
}
impl MiB {
    pub fn system() -> Self {
        unsafe {
            let mut perf: PERFORMANCE_INFORMATION = zeroed();
            if K32GetPerformanceInfo(&mut perf, size_of::<PERFORMANCE_INFORMATION>() as u32) == 0 {
                // Cannot verify the system budget. Keep existing work running.
                return Self::default();
            }
            let mib = |pages: usize| (pages.saturating_mul(perf.PageSize) >> 20) as u64;
            Self {
                physical: mib(perf.PhysicalAvailable),
                commit: mib(perf.CommitLimit.saturating_sub(perf.CommitTotal)),
            }
        }
    }
    pub fn smaller(self, other: Self) -> Self {
        Self {
            physical: self.physical.min(other.physical),
            commit: self.commit.min(other.commit),
        }
    }
    pub fn remainder(self, peak: u64) -> Self {
        Self {
            physical: peak.saturating_sub(self.physical),
            commit: peak.saturating_sub(self.commit),
        }
    }
    pub fn add(&mut self, other: Self) {
        self.physical = self.physical.saturating_add(other.physical);
        self.commit = self.commit.saturating_add(other.commit);
    }
    pub fn remaining(self, reserve: u64, growth: Self) -> Self {
        Self {
            physical: self
                .physical
                .saturating_sub(growth.physical)
                .saturating_sub(reserve),
            commit: self
                .commit
                .saturating_sub(growth.commit)
                .saturating_sub(COMMIT_GUARD_MIB),
        }
    }
    pub fn available(self, reserve: u64, growth: Self) -> u64 {
        let left = self.remaining(reserve, growth);
        left.physical.min(left.commit)
    }
    pub fn limiting_resource(self) -> &'static str {
        if self.commit < self.physical {
            "commit"
        } else {
            "memory"
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Sample {
    pub usage: MiB,
    pub peak: u64,
    pub linking: bool,
}

// A weak handle expires at each subprocess boundary. No cross-job PID scan,
// cached peaks or shared DLL pages can become credits for a new build.
#[derive(Default, Clone)]
pub struct Meter(Arc<Mutex<Weak<OwnedHandle>>>, Option<Instant>);
impl Meter {
    pub fn timed(seconds: u64) -> Self {
        Self(
            Default::default(),
            Some(Instant::now() + Duration::from_secs(seconds)),
        )
    }
    pub fn time_left(&self, phase: Duration) -> Result<Duration> {
        let left = self
            .1
            .map(|d| d.saturating_duration_since(Instant::now()))
            .unwrap_or(phase);
        ensure!(!left.is_zero(), "timeout");
        Ok(left.min(phase))
    }
    pub fn new_job(&self) -> Result<Arc<OwnedHandle>> {
        let raw = unsafe { CreateJobObjectW(null(), null()) };
        ensure!(!raw.is_null(), "job object unavailable");
        // SAFETY: the newly created handle has exactly one owner.
        let handle = Arc::new(unsafe { OwnedHandle::from_raw_handle(raw) });
        *self
            .0
            .lock()
            .map_err(|_| anyhow::anyhow!("job meter unavailable"))? = Arc::downgrade(&handle);
        Ok(handle)
    }
    #[cfg(test)]
    pub fn snapshot(&self) -> Option<MiB> {
        self.sample().map(|s| s.usage)
    }
    pub fn sample(&self) -> Option<Sample> {
        let handle = self.0.lock().ok()?.upgrade()?;
        // Same layout as JOBOBJECT_BASIC_PROCESS_ID_LIST with room for
        // the configured maximum number of processes in a build job.
        #[repr(C)]
        struct List {
            assigned: u32,
            count: u32,
            pids: [usize; 64],
        }
        unsafe {
            let job = handle.as_raw_handle();
            let mut list: List = zeroed();
            if QueryInformationJobObject(
                job,
                JobObjectBasicProcessIdList,
                (&mut list as *mut List).cast(),
                size_of::<List>() as u32,
                null_mut(),
            ) == 0
                || list.count == 0
                || list.count != list.assigned
            {
                return None;
            }
            let mut total = MiB::default();
            let mut linking = false;
            let ids = list.pids.get(..list.count as usize)?;
            for (i, &id) in ids.iter().enumerate() {
                if ids[..i].contains(&id) {
                    return None;
                }
                let raw = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, id.try_into().ok()?);
                if raw.is_null() {
                    return None;
                }
                let process = OwnedHandle::from_raw_handle(raw);
                let mut member = 0;
                if IsProcessInJob(process.as_raw_handle(), job, &mut member) == 0 || member == 0 {
                    return None;
                }
                let path = win::image_from_handle(process.as_raw_handle())?;
                let name = path.file_name()?.to_str()?;
                linking |= [
                    "link.exe",
                    "lld-link.exe",
                    "rust-lld.exe",
                    "ld.exe",
                    "ld.lld.exe",
                ]
                .iter()
                .any(|s| name.eq_ignore_ascii_case(s));
                let mut info: PROCESS_MEMORY_COUNTERS_EX2 = zeroed();
                info.cb = size_of::<PROCESS_MEMORY_COUNTERS_EX2>() as u32;
                if K32GetProcessMemoryInfo(
                    process.as_raw_handle(),
                    (&mut info as *mut PROCESS_MEMORY_COUNTERS_EX2).cast(),
                    info.cb,
                ) == 0
                {
                    return None;
                }
                // Round credits down; a raced exit or unsupported counter can
                // only reduce the credit. Do not credit paged-out RAM.
                let private = info.PrivateUsage;
                let resident = info
                    .PrivateWorkingSetSize
                    .min(info.WorkingSetSize)
                    .min(private);
                total.add(MiB {
                    physical: (resident >> 20) as u64,
                    commit: (private >> 20) as u64,
                });
            }
            let mut info: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = zeroed();
            if QueryInformationJobObject(
                job,
                JobObjectExtendedLimitInformation,
                (&mut info as *mut JOBOBJECT_EXTENDED_LIMIT_INFORMATION).cast(),
                size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32,
                null_mut(),
            ) == 0
            {
                return None;
            }
            Some(Sample {
                usage: total,
                peak: info.PeakJobMemoryUsed.div_ceil(1 << 20) as u64,
                linking,
            })
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn private_allocation_fixture() {
        if env::var_os("DOT_MEMORY_TEST").is_none() {
            return;
        }
        let mut data = vec![0u8; 24 << 20];
        for (i, p) in data.chunks_mut(4096).enumerate() {
            p[0] = (i % 251 + 1) as u8;
        }
        std::hint::black_box(&data);
        std::thread::sleep(Duration::from_millis(1600));
        std::hint::black_box(&data);
    }
    #[test]
    fn read_private_working_set_in_a_real_windows_job() -> Result<()> {
        let root = home().join("memory-sample");
        fs::create_dir_all(&root)?;
        let usage = Meter::default();
        let child = usage.clone();
        let cwd = root.clone();
        let exe = env::current_exe()?;
        let worker = std::thread::spawn(move || {
            let vars = std::collections::BTreeMap::from([
                ("SystemRoot".into(), env::var("SystemRoot")?),
                ("DOT_MEMORY_TEST".into(), "1".into()),
            ]);
            child.run(
                &exe,
                &[
                    "--exact".into(),
                    "memory::tests::private_allocation_fixture".into(),
                ],
                &cwd,
                &cwd.join("probe.log"),
                &vars,
                None,
                Duration::from_secs(12),
                &cwd.join("STOP"),
            )
        });
        let mut best = MiB::default();
        let mut observed_peak = 0;
        while !worker.is_finished() {
            if let Some(reading) = usage.sample() {
                let sample = reading.usage;
                observed_peak = observed_peak.max(reading.peak);
                if sample.physical > best.physical {
                    best = sample
                }
            }
            std::thread::sleep(Duration::from_millis(50));
        }
        let exit = worker.join().unwrap();
        let result = fs::read_to_string(root.join("probe.log"))?;
        fs::remove_file(root.join("probe.log"))?;
        let peak = root.join("probe.peak-mib");
        if peak.is_file() {
            fs::remove_file(peak)?;
        }
        fs::remove_dir(root)?;
        assert_eq!(exit?, 0, "{result}");
        assert!(result.contains("1 passed"), "{result}");
        eprintln!("24 MiB child sample: {best:?}");
        assert!(
            best.physical >= 21 && best.commit >= best.physical,
            "{best:?}"
        );
        assert!(usage.snapshot().is_none());
        assert!(observed_peak >= best.commit && observed_peak >= 21);
        Ok(())
    }
    fn pair(physical: u64, commit: u64) -> MiB {
        MiB { physical, commit }
    }
    #[test]
    fn concurrent_builds_only_charge_remaining_growth() {
        let mut growth = pair(2000, 2048).remainder(9216);
        growth.add(pair(2769, 2800).remainder(5672));
        assert_eq!(growth, pair(10119, 10040));
        let free = pair(31776, 42000).available(8192, growth);
        assert_eq!(free, 13465);
        assert!(free >= 9216);
        // A newly admitted job has no current usage. It still needs its full budget.
        growth.add(MiB::default().remainder(9216));
        assert!(pair(31776, 42000).available(8192, growth) < 9216);
    }
    #[test]
    fn resident_and_commit_are_not_interchangeable() {
        let growth = pair(1024, 5120).remainder(6144);
        assert_eq!(growth, pair(5120, 1024));
        assert_eq!(pair(16384, 64000).available(8192, growth), 3072);
        assert_eq!(pair(64000, 5120).available(8192, growth), 1024);
        assert_eq!(pair(15000, 15000).remainder(8192), MiB::default());
        assert_eq!(pair(3000, 9000).available(8192, growth), 0);
    }
    #[test]
    fn windows_commit_limit_is_visible_even_with_free_ram() {
        let left = pair(17163, 6246).remaining(8192, MiB::default());
        assert_eq!(left, pair(8971, 3174));
        assert_eq!(left.limiting_resource(), "commit");
        assert_eq!(pair(4000, 4150).limiting_resource(), "memory");
    }
    #[test]
    fn unavailable_measurement_never_frees_capacity() {
        let meter = Meter::default();
        assert_eq!(meter.snapshot(), None);
        let job = meter.new_job().unwrap();
        assert_eq!(meter.snapshot(), None);
        drop(job);
        assert_eq!(
            meter.snapshot().unwrap_or_default().remainder(8192),
            pair(8192, 8192)
        );
    }
}
