//! Vector clocks.

use std::collections::HashMap;
use std::sync::Arc;

/// The number of a strand: a sequence of actions that are ordered because they run one after the other.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub(crate) struct Strand(pub(crate) usize);

/// A point in the execution of a strand.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Epoch {
    pub(crate) strand: Strand,
    pub(crate) time: u64,
}

/// The number of strands in each part of a clock.
const PART: usize = 32;

type Part = [u64; PART];

/// For each strand, the last time whose actions are known to be finished.
///
/// Most clocks only differ by a few strands. They share the parts that are the same, until one of them changes.
#[derive(Clone, Debug, Default)]
pub(crate) struct Clock {
    parts: Vec<Option<Arc<Part>>>,
}

impl Clock {
    /// The time known for a strand. 0 means that nothing is known.
    pub(crate) fn get(&self, strand: Strand) -> u64 {
        let (part, index) = position(strand);
        self.parts
            .get(part)
            .and_then(Option::as_ref)
            .and_then(|part| part.get(index))
            .copied()
            .unwrap_or(0)
    }

    pub(crate) fn set(&mut self, strand: Strand, time: u64) {
        let (part, index) = position(strand);
        if self.parts.len() <= part {
            self.parts.resize(part.saturating_add(1), None);
        }

        if let Some(part) = self.parts.get_mut(part) {
            let times = Arc::make_mut(part.get_or_insert_with(|| Arc::new([0; PART])));
            if let Some(slot) = times.get_mut(index) {
                *slot = time;
            }
        }
    }

    /// Makes the next actions of a strand distinct from the previous ones.
    pub(crate) fn tick(&mut self, strand: Strand) {
        self.set(strand, self.get(strand).saturating_add(1));
    }

    /// Learns everything that the other clock knows. Returns whether something was new.
    pub(crate) fn join(&mut self, other: &Self) -> bool {
        if self.parts.len() < other.parts.len() {
            self.parts.resize(other.parts.len(), None);
        }

        let mut changed = false;
        for (slot, theirs) in self.parts.iter_mut().zip(&other.parts) {
            let Some(theirs) = theirs else {
                continue;
            };
            match slot {
                Some(mine) if Arc::ptr_eq(mine, theirs) || is_known(theirs, mine) => {}
                Some(mine) if !is_known(mine, theirs) => {
                    for (mine, theirs) in Arc::make_mut(mine).iter_mut().zip(theirs.iter()) {
                        *mine = (*mine).max(*theirs);
                    }
                    changed = true;
                }
                _ => {
                    *slot = Some(Arc::clone(theirs));
                    changed = true;
                }
            }
        }

        changed
    }

    /// Whether this clock knows everything that the other one knows.
    pub(crate) fn contains(&self, other: &Self) -> bool {
        other.parts.iter().enumerate().all(|(index, theirs)| {
            let mine = self.parts.get(index).and_then(Option::as_ref);
            match (theirs, mine) {
                (None, _) => true,
                (Some(theirs), None) => theirs.iter().all(|time| *time == 0),
                (Some(theirs), Some(mine)) => Arc::ptr_eq(mine, theirs) || is_known(theirs, mine),
            }
        })
    }

    /// Whether what happened at this epoch is ordered before the owner of this clock.
    pub(crate) fn covers(&self, epoch: Epoch) -> bool {
        epoch.time <= self.get(epoch.strand)
    }

    /// Removes what was finished at the mark. Returns whether something remains.
    pub(crate) fn forget(&mut self, forgetting: &mut Forgetting) -> bool {
        for (index, slot) in self.parts.iter_mut().enumerate() {
            forgetting.forget(index, slot);
        }
        while self.parts.pop_if(|part| part.is_none()).is_some() {}
        !self.parts.is_empty()
    }
}

/// Where a strand is in a clock: the part, and the index in this part.
fn position(strand: Strand) -> (usize, usize) {
    (
        strand.0.checked_div(PART).unwrap_or(0),
        strand.0.checked_rem(PART).unwrap_or(0),
    )
}

/// Whether the second part knows everything that the first one knows.
fn is_known(part: &Part, other: &Part) -> bool {
    part.iter().zip(other).all(|(time, known)| time <= known)
}

/// A point in the execution of the program: the time of each strand.
#[derive(Clone, Debug, Default)]
pub(crate) struct Mark(pub(crate) Vec<u64>);

impl Mark {
    /// Whether this epoch is at the mark, or before.
    pub(crate) fn covers(&self, epoch: Epoch) -> bool {
        self.0
            .get(epoch.strand.0)
            .is_some_and(|time| epoch.time <= *time)
    }
}

/// Removes what was finished at a mark from all the clocks.
#[derive(Debug)]
pub(crate) struct Forgetting<'mark> {
    mark: &'mark Mark,
    /// The parts that several clocks share, by address, with what remains of them. The clocks must still share it.
    /// Keeping the old part guarantees that no other one takes its address.
    shared: HashMap<usize, (Arc<Part>, Option<Arc<Part>>)>,
}

impl<'mark> Forgetting<'mark> {
    pub(crate) fn new(mark: &'mark Mark) -> Self {
        Self {
            mark,
            shared: HashMap::new(),
        }
    }

    fn forget(&mut self, index: usize, slot: &mut Option<Arc<Part>>) {
        let start = index.saturating_mul(PART);
        let (Some(part), Some(mark)) = (slot.as_mut(), self.mark.0.get(start..)) else {
            return;
        };
        if !part.iter().zip(mark).any(|(time, mark)| time <= mark) {
            return;
        }

        if let Some(own) = Arc::get_mut(part) {
            if !forget_times(own, mark) {
                *slot = None;
            }
            return;
        }

        let (_, remaining) = self
            .shared
            .entry(Arc::as_ptr(part).addr())
            .or_insert_with(|| {
                let mut copy = **part;
                let remaining = forget_times(&mut copy, mark).then(|| Arc::new(copy));
                (Arc::clone(part), remaining)
            });
        slot.clone_from(remaining);
    }
}

/// Returns whether something remains.
fn forget_times(part: &mut Part, mark: &[u64]) -> bool {
    for (time, mark) in part.iter_mut().zip(mark) {
        if *time <= *mark {
            *time = 0;
        }
    }

    part.iter().any(|time| *time != 0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn join_keeps_the_latest_time_of_each_strand() {
        let mut left = Clock::default();
        left.set(Strand(0), 5);
        left.set(Strand(1), 1);
        let mut right = Clock::default();
        right.set(Strand(1), 3);
        right.set(Strand(2), 2);

        assert!(left.join(&right));
        assert_eq!(
            [
                left.get(Strand(0)),
                left.get(Strand(1)),
                left.get(Strand(2)),
                left.get(Strand(3))
            ],
            [5, 3, 2, 0]
        );
        assert!(!left.join(&right), "nothing new the second time");
    }

    #[test]
    fn covers_compares_with_the_time_of_the_same_strand() {
        let mut clock = Clock::default();
        clock.set(Strand(1), 3);

        let at = |strand, time| Epoch {
            strand: Strand(strand),
            time,
        };
        assert!(clock.covers(at(1, 3)));
        assert!(!clock.covers(at(1, 4)));
        assert!(!clock.covers(at(7, 1)), "an unknown strand is not ordered");
    }

    fn clock(times: &[(usize, u64)]) -> Clock {
        let mut clock = Clock::default();
        for (strand, time) in times {
            clock.set(Strand(*strand), *time);
        }
        clock
    }

    #[test]
    fn contains_compares_all_the_strands() {
        let small = clock(&[(0, 2), (100, 1)]);
        let large = clock(&[(0, 2), (40, 7), (100, 3)]);
        assert!(large.contains(&small));
        assert!(!small.contains(&large));
        assert!(small.contains(&Clock::default()));
        assert!(!Clock::default().contains(&small));
    }

    #[test]
    fn a_change_does_not_affect_the_clocks_that_share_a_part() {
        let mut first = clock(&[(1, 1), (100, 1)]);
        let mut second = Clock::default();
        assert!(second.join(&first));
        assert!(Arc::ptr_eq(
            first.parts[0].as_ref().unwrap(),
            second.parts[0].as_ref().unwrap()
        ));

        first.set(Strand(1), 9);
        assert_eq!(second.get(Strand(1)), 1);
        second.set(Strand(2), 4);
        assert_eq!(first.get(Strand(2)), 0);

        assert!(second.join(&first), "each one knows something else");
        assert_eq!(
            [1, 2, 100].map(|strand| second.get(Strand(strand))),
            [9, 4, 1]
        );
    }

    #[test]
    fn what_was_finished_at_the_mark_is_forgotten() {
        let mut first = clock(&[(0, 5), (1, 3), (40, 2)]);
        let mut second = first.clone();
        let mut own = clock(&[(0, 4)]);
        let mark = Mark(vec![4, 3, 9]);
        let mut forgetting = Forgetting::new(&mark);

        assert!(first.forget(&mut forgetting));
        assert!(second.forget(&mut forgetting));
        assert!(!own.forget(&mut forgetting), "nothing remains");
        assert_eq!(
            [0, 1, 40].map(|strand| first.get(Strand(strand))),
            [5, 0, 2],
            "a strand that started after the mark is kept"
        );
        assert!(
            Arc::ptr_eq(
                first.parts[0].as_ref().unwrap(),
                second.parts[0].as_ref().unwrap()
            ),
            "the clocks still share their memory"
        );
    }
}
