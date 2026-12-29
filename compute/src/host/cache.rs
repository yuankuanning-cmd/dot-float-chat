//! One background sweep at a time. Only housekeeping may wait for a slot.
//! Admission uses try_lock and permanently revokes this sweep's permission
//! when a slot is assigned, even if the new job also finishes before eviction.
use super::*;
use std::os::windows::fs::MetadataExt;
use std::sync::{Arc, Mutex};

type Permits = BTreeMap<usize, Arc<Mutex<bool>>>;
type Stamp = (SystemTime, SystemTime);
type Sizes = BTreeMap<usize, (Stamp, u64, u64)>;

#[derive(Default)]
pub(super) struct Sweep {
    next: u64,
    worker: Option<thread::JoinHandle<Result<Sizes>>>,
    permits: Permits,
    sizes: Sizes,
}
impl Sweep {
    pub(super) fn busy(&self) -> bool {
        self.worker.as_ref().is_some_and(|h| !h.is_finished())
    }
    pub(super) fn locked(&self) -> impl Iterator<Item = usize> + '_ {
        self.permits
            .iter()
            .filter_map(|(&n, token)| token.try_lock().is_err().then_some(n))
    }
    pub(super) fn assign(&mut self, n: usize) -> bool {
        if let Some(token) = self.permits.get(&n) {
            let Ok(mut allowed) = token.try_lock() else {
                return false;
            };
            *allowed = false;
        }
        self.sizes.remove(&n);
        true
    }
    pub(super) fn poll(
        &mut self,
        root: &Path,
        ledger: &Ledger,
        run: &Running,
        start: bool,
    ) -> Result<()> {
        if self.busy() {
            return Ok(());
        }
        if let Some(handle) = self.worker.take() {
            self.next = now() + 120;
            let permits = std::mem::take(&mut self.permits);
            let mut sizes = handle
                .join()
                .map_err(|_| anyhow::anyhow!("cache sweep stopped"))??;
            sizes.retain(|n, _| permits.get(n).is_some_and(|t| t.lock().is_ok_and(|a| *a)));
            self.sizes = sizes;
        }
        if !start || now() < self.next {
            return Ok(());
        }
        let mut eligible = std::collections::BTreeSet::new();
        let mut used = std::collections::BTreeSet::new();
        for job in &ledger.jobs {
            if job.slot == 0 {
                continue;
            }
            eligible.insert(job.slot);
            if job.finished == 0
                && (job.adopt || job.outcome == "draining" || job.outcome == "running")
            {
                used.insert(job.slot);
            }
        }
        self.permits = eligible
            .difference(&used)
            .filter(|n| !run.contains_key(*n))
            .map(|&n| (n, Arc::new(Mutex::new(true))))
            .collect();
        let permits = self.permits.clone();
        let sizes = std::mem::take(&mut self.sizes);
        let root = root.to_owned();
        self.next = now() + 120;
        self.worker = Some(
            thread::Builder::new()
                .name("idle-cache".into())
                .spawn(move || cleanup(&root, permits, sizes))?,
        );
        Ok(())
    }
}

fn measured(path: &Path) -> Result<u64> {
    let mut total = 0u64;
    for item in fs::read_dir(path)? {
        let entry = item?;
        // On Windows the directory enumeration already includes this metadata.
        let meta = entry.metadata()?;
        if meta.file_attributes() & 0x400 != 0 {
            continue;
        }
        total = total.saturating_add(if meta.is_dir() {
            measured(&entry.path())?
        } else {
            meta.len()
        });
    }
    Ok(total)
}
fn stamp(root: &Path, n: usize) -> Result<Option<Stamp>> {
    let slot = root.join(format!("slot-{n}"));
    let target = slot.join("target");
    if !slot.is_dir()
        || build::reparse(&slot)?
        || !target.is_dir()
        || build::reparse(&target)?
        || phase(root, n) != "idle"
    {
        return Ok(None);
    }
    Ok(Some((
        fs::metadata(slot.join("phase.txt"))?.modified()?,
        fs::metadata(target)?.modified()?,
    )))
}
fn inventory(root: &Path, permits: &Permits, previous: &Sizes) -> Result<(Sizes, usize)> {
    let mut sizes = Sizes::new();
    let mut reused = 0usize;
    for (&n, token) in permits {
        let allowed = token.lock().map_err(|_| anyhow::anyhow!("cache lease"))?;
        if !*allowed {
            continue;
        }
        let Some(version) = stamp(root, n)? else {
            continue;
        };
        let entry = match previous.get(&n) {
            Some(&(v, bytes, at)) if v == version && now().saturating_sub(at) < 900 => {
                reused += 1;
                (v, bytes, at)
            }
            _ => (
                version,
                measured(&root.join(format!("slot-{n}/target")))?,
                now(),
            ),
        };
        sizes.insert(n, entry);
    }
    Ok((sizes, reused))
}
fn cleanup(root: &Path, permits: Permits, previous: Sizes) -> Result<Sizes> {
    let (mut sizes, reused) = inventory(root, &permits, &previous)?;
    let mut order: Vec<_> = sizes.keys().copied().collect();
    order.sort_by_key(|n| (sizes[n].0).0);
    let mut retained = sizes.values().map(|x| x.1).sum::<u64>();
    let mut removed = 0;
    for n in order {
        let (version, bytes, _) = sizes[&n];
        let allowed = permits[&n]
            .lock()
            .map_err(|_| anyhow::anyhow!("cache lease"))?;
        if !*allowed || stamp(root, n)? != Some(version) {
            sizes.remove(&n);
            retained = retained.saturating_sub(bytes);
            continue;
        }
        if win::work_free() < 80 * 1024
            || version.0.elapsed().unwrap_or_default().as_secs() > desktop::limits().age * 60
            || retained > desktop::limits().cache * 1024 * 1024
            || bytes > 3 * 1024 * 1024 * 1024
        {
            build::clean(&root.join(format!("slot-{n}")), true)?;
            sizes.remove(&n);
            retained = retained.saturating_sub(bytes);
            removed += bytes;
        }
    }
    save(
        &root.join("runtime/cleanup.json"),
        &serde_json::to_vec(
            &json!({"checked":now(),"retained_idle":retained,"removed":removed,"reused":reused}),
        )?,
    )?;
    Ok(sizes)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn assignment_never_waits_or_allows_stale_eviction() {
        let mut sweep = Sweep::default();
        let token = Arc::new(Mutex::new(true));
        sweep.permits.insert(3, token.clone());
        let guard = token.lock().unwrap();
        assert_eq!(sweep.locked().collect::<Vec<_>>(), vec![3]);
        assert!(!sweep.assign(3));
        assert!(sweep.assign(2));
        drop(guard);
        assert!(sweep.assign(3));
        assert!(!*token.lock().unwrap());
    }
    #[test]
    fn unchanged_idle_cache_is_counted_once_and_reassigned_cache_is_skipped() -> Result<()> {
        let root = home().join("sweep-test");
        let slot = root.join("slot-7");
        let target = slot.join("target/release");
        fs::create_dir_all(&target)?;
        fs::create_dir_all(root.join("runtime"))?;
        fs::write(slot.join("phase.txt"), "idle")?;
        fs::write(target.join("sample"), b"12345")?;
        let permits = Permits::from([(7, Arc::new(Mutex::new(true)))]);
        let (sizes, first) = inventory(&root, &permits, &Sizes::new())?;
        assert_eq!(first, 0);
        assert_eq!(sizes[&7].1, 5);
        let (mut sizes, reused) = inventory(&root, &permits, &sizes)?;
        assert_eq!(reused, 1);
        sizes.get_mut(&7).unwrap().2 = now() - 901;
        fs::write(target.join("sample"), b"123456")?;
        let (sizes, reused) = inventory(&root, &permits, &sizes)?;
        assert_eq!(reused, 0);
        assert_eq!(sizes[&7].1, 6);
        *permits[&7].lock().unwrap() = false;
        assert!(cleanup(&root, permits, sizes)?.is_empty());
        assert_eq!(fs::read(target.join("sample"))?, b"123456");
        fs::remove_dir_all(root)?;
        Ok(())
    }
}
