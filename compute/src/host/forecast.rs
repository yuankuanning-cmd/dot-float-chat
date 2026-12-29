//! Learn from the actual Cargo job, never from system-wide utilization.
//! Timing forecasts only delay starts. Releasing a reservation always requires
//! a measured high-water mark followed by sustained low private usage.
use super::*;
use memory::Sample;

const MIB: u64 = 1024;
const STABLE_SECS: u64 = 15;
const MAX_GAP: u64 = 7;

#[derive(Clone, Copy, Debug, Default, Serialize, Deserialize)]
#[serde(default)]
pub(super) struct Profile {
    peak_at: u64,
    link_at: u64,
    tail_mib: u64,
}

#[derive(Default)]
pub(super) struct Trace {
    history: Profile,
    high: u64,
    previous: Option<(u64, u64)>,
    low_since: Option<u64>,
    samples: u32,
    released: bool,
}

impl Trace {
    // Called only for this worker's actual compilation, never a cache hit,
    // a check, a test, a previous attempt or a reconstructed legacy worker.
    pub(super) fn observe(
        &mut self,
        age: u64,
        sample: Option<Sample>,
        full: u64,
        prior: Profile,
    ) -> u64 {
        let Some(s) = sample.filter(|s| s.peak > 0 && s.usage.commit > 0) else {
            self.previous = None;
            self.low_since = None;
            return full;
        };
        self.samples += 1;
        let current = s.usage.commit;
        let peak = s.peak.max(current);
        let new_peak = peak > self.high;
        if new_peak {
            self.high = peak;
            self.history.peak_at = age;
        }
        if s.linking && self.history.link_at == 0 {
            self.history.link_at = age;
        }
        if self.released {
            // A new high between polls is evidence of a second burst.
            self.history.tail_mib =
                self.history
                    .tail_mib
                    .max(if new_peak { peak } else { current });
        }
        let previous = self.previous.replace((age, current));
        let stable =
            previous.is_some_and(|(t, v)| age > t && age - t <= MAX_GAP && current <= v + 256);
        if full < 6 * MIB
            || !stable
            || s.linking
            || new_peak
            || peak < self.high
            || peak * 4 < full * 3
            || current * 2 > peak
        {
            self.low_since = None;
            return full;
        }
        let since = *self.low_since.get_or_insert(age);
        if age.saturating_sub(since) < STABLE_SECS {
            return full;
        }
        self.released = true;
        self.history.tail_mib = self.history.tail_mib.max(current);
        // Keep the observed tail plus a margin, and room for a further GiB
        // of growth. A large rebound in this or a previous run cancels relief.
        let tail = self.history.tail_mib.max(prior.tail_mib);
        full.min((full * 2 / 5).max(current + MIB).max(tail * 5 / 4 + 384))
    }

    pub(super) fn finish(&self) -> Option<Profile> {
        (self.samples >= 5 && self.high > 0 && self.history.peak_at > 0).then_some(self.history)
    }
}

// Same test target and build mode. Timing from dissimilar cold and warm runs
// is too noisy to block a launch, but their observed tails still matter.
pub(super) fn predict(l: &Ledger, j: &Record) -> Profile {
    fn median(mut a: Vec<u64>) -> u64 {
        a.retain(|t| (1..=6000).contains(t));
        if a.len() < 2 {
            return 0;
        }
        a.sort_unstable();
        let mid = a[a.len() / 2];
        if a[a.len() * 3 / 4] - a[a.len() / 4] > (mid / 3).max(30) {
            0
        } else {
            mid
        }
    }
    let sample = l
        .jobs
        .iter()
        .rev()
        .filter(|v| v.finished > 0 && v.fast == j.fast && v.target == j.target)
        .filter_map(|v| v.timing)
        .take(12)
        .collect::<Vec<_>>();
    Profile {
        peak_at: median(sample.iter().map(|s| s.peak_at).collect()),
        link_at: median(sample.iter().map(|s| s.link_at).collect()),
        tail_mib: sample
            .iter()
            .map(|s| s.tail_mib)
            .max()
            .unwrap_or(0)
            .min(11 * MIB),
    }
}

#[derive(Default)]
pub(super) struct Window {
    events: Vec<u64>,
    pub linking: bool,
}
impl Window {
    pub(super) fn track(&mut self, p: Profile, age: u64, linking: bool) {
        self.linking |= linking;
        for offset in [p.peak_at, p.link_at] {
            if offset > age {
                self.events.push(offset - age);
            }
        }
    }
    pub(super) fn overlaps(&self, p: Profile) -> bool {
        self.linking
            || [p.peak_at, p.link_at].into_iter().any(|offset| {
                offset > 0
                    && self
                        .events
                        .iter()
                        .any(|t| t.abs_diff(offset) < (offset / 10).clamp(15, 90))
            })
    }
}

// Reserve the largest single rebound in full and bound the combined credit
// independently of lane count. Every new job still needs its full estimate.
#[derive(Default)]
pub(super) struct Pool {
    total: u64,
    largest: u64,
    max_job: u64,
}
impl Pool {
    pub(super) fn include(&mut self, full: u64, tail: u64) {
        let delta = full.saturating_sub(tail);
        self.total += delta;
        self.largest = self.largest.max(delta);
        if delta != 0 {
            self.max_job = self.max_job.max(full);
        }
    }
    pub(super) fn guard(&self) -> u64 {
        self.largest
            .max(self.total.saturating_sub(self.max_job * 2 / 3))
    }
    pub(super) fn credit(&self) -> u64 {
        self.total - self.guard()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use memory::MiB;
    const FULL: u64 = 11264;
    fn sample(ram: u64, commit: u64, peak: u64) -> Sample {
        Sample {
            usage: MiB {
                physical: ram,
                commit,
            },
            peak,
            linking: false,
        }
    }
    fn after_peak(t: &mut Trace, s: Sample, p: Profile) -> u64 {
        assert_eq!(
            t.observe(90, Some(sample(8930, 9190, s.peak)), FULL, p),
            FULL
        );
        for age in (93..108).step_by(3) {
            assert_eq!(t.observe(age, Some(s), FULL, p), FULL);
        }
        t.observe(108, Some(s), FULL, p)
    }
    #[test]
    fn replay_three_compilers_before_and_after_real_peaks() {
        let free = MiB {
            physical: 40277,
            commit: 35876,
        };
        let mut old = MiB::default();
        let mut revised = MiB::default();
        let mut pool = Pool::default();
        for s in [
            sample(1669, 1720, 9440),
            sample(1839, 1890, 10009),
            sample(3187, 3309, 9440),
        ] {
            let mut trace = Trace::default();
            for age in (3..90).step_by(3) {
                let early = sample(s.usage.physical, s.usage.commit, 5200);
                assert_eq!(
                    trace.observe(age, Some(early), FULL, Profile::default()),
                    FULL
                );
            }
            let tail = after_peak(&mut trace, s, Profile::default());
            pool.include(FULL, tail);
            old.add(s.usage.remainder(FULL));
            revised.add(s.usage.remainder(tail));
        }
        revised.add(MiB {
            physical: pool.guard(),
            commit: pool.guard(),
        });
        let strict = free.available(8192, old);
        let adaptive = free.available(8192, revised);
        eprintln!(
            "sustained post-peak replay: {strict} -> {adaptive} MiB, guard {} MiB",
            pool.guard()
        );
        assert_eq!(strict, 4988);
        assert_eq!(adaptive, strict + pool.credit());
        assert!(admit(adaptive, FULL, true, 60));
        assert!(!admit(adaptive, FULL, true, 1));
        assert!(!admit(
            MiB {
                commit: 20000,
                ..free
            }
            .available(8192, revised),
            FULL,
            true,
            60
        ));
        assert!(!admit(
            MiB {
                physical: 26000,
                ..free
            }
            .available(8192, revised),
            FULL,
            true,
            60
        ));
        revised.add(MiB::default().remainder(FULL));
        assert!(free.available(8192, revised) < FULL);
    }
    #[test]
    fn a_single_rebound_always_has_room_and_total_credit_is_bounded() {
        let mut p = Pool::default();
        p.include(FULL, 4505);
        assert_eq!(p.guard(), 6759);
        assert_eq!(p.credit(), 0);
        for _ in 0..25 {
            p.include(FULL, 4505);
        }
        assert!(p.guard() >= 6759);
        assert_eq!(p.credit(), FULL * 2 / 3);
    }
    #[test]
    fn missing_rising_linking_or_missed_samples_cancel_relief() {
        let s = sample(1750, 1900, 9600);
        for (at, next) in [
            (111, None),
            (111, Some(Sample { linking: true, ..s })),
            (111, Some(sample(3200, 3500, 9600))),
            (111, Some(sample(2000, 2100, 9800))),
            (123, Some(s)),
        ] {
            let mut t = Trace::default();
            assert!(after_peak(&mut t, s, Profile::default()) < FULL);
            assert_eq!(t.observe(at, next, FULL, Profile::default()), FULL);
            assert_eq!(t.observe(at + 3, Some(s), FULL, Profile::default()), FULL);
        }
    }
    #[test]
    fn learned_second_peak_blocks_optimism() {
        let mut trace = Trace::default();
        let s = sample(1750, 1900, 9600);
        assert!(after_peak(&mut trace, s, Profile::default()) < FULL);
        trace.observe(
            111,
            Some(sample(8850, 9350, 9600)),
            FULL,
            Profile::default(),
        );
        let p = trace.finish().unwrap();
        assert_eq!(p.tail_mib, 9350);
        assert_eq!(after_peak(&mut Trace::default(), s, p), FULL);
    }
    #[test]
    fn only_comparable_history_delays_colliding_peaks_and_links() {
        let j = Record {
            target: "sample/station".into(),
            ..Default::default()
        };
        let mut l = Ledger::default();
        for (target, fast, t) in [
            ("sample/station", false, 120),
            ("other", false, 450),
            ("sample/station", true, 900),
        ] {
            l.jobs.push(Record {
                target: target.into(),
                fast,
                finished: 10,
                timing: Some(Profile {
                    peak_at: t,
                    link_at: 400,
                    tail_mib: 1250,
                }),
                ..Default::default()
            });
        }
        assert_eq!(predict(&l, &j).peak_at, 0);
        l.jobs.push(l.jobs[0].clone());
        let p = predict(&l, &j);
        assert_eq!(p.peak_at, 120);
        let mut w = Window::default();
        w.track(p, 280, false);
        assert!(w.overlaps(p)); // incoming peak would coincide with an ongoing job's link
        let mut later = Window::default();
        later.track(p, 315, false);
        assert!(!later.overlaps(p));
        later.track(p, 401, true);
        assert!(later.overlaps(Profile::default()));
        let mut outlier = l.jobs[0].clone();
        outlier.timing.as_mut().unwrap().peak_at = 1600;
        l.jobs.push(outlier);
        assert_eq!(predict(&l, &j).peak_at, 0);
        let old: Record = serde_json::from_value(serde_json::to_value(&j).unwrap()).unwrap();
        assert!(old.timing.is_none());
    }
}
