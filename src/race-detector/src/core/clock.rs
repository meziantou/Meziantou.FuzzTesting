//! Vector clocks.

/// The number of a strand: a sequence of actions that are ordered because they run one after the other.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub(crate) struct Strand(pub(crate) usize);

/// A point in the execution of a strand.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Epoch {
    pub(crate) strand: Strand,
    pub(crate) time: u64,
}

/// For each strand, the last time whose actions are known to be finished.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub(crate) struct Clock {
    times: Vec<u64>,
}

impl Clock {
    /// The time known for a strand. 0 means that nothing is known.
    pub(crate) fn get(&self, strand: Strand) -> u64 {
        self.times.get(strand.0).copied().unwrap_or(0)
    }

    pub(crate) fn set(&mut self, strand: Strand, time: u64) {
        if self.times.len() <= strand.0 {
            self.times.resize(strand.0.saturating_add(1), 0);
        }

        if let Some(slot) = self.times.get_mut(strand.0) {
            *slot = time;
        }
    }

    /// Learns everything that the other clock knows. Returns whether something was new.
    pub(crate) fn join(&mut self, other: &Self) -> bool {
        if self.times.len() < other.times.len() {
            self.times.resize(other.times.len(), 0);
        }

        let mut changed = false;
        for (mine, theirs) in self.times.iter_mut().zip(&other.times) {
            if *mine < *theirs {
                *mine = *theirs;
                changed = true;
            }
        }

        changed
    }

    /// Whether this clock knows everything that the other one knows.
    pub(crate) fn contains(&self, other: &Self) -> bool {
        other
            .times
            .iter()
            .enumerate()
            .all(|(index, time)| *time <= self.get(Strand(index)))
    }

    /// Whether what happened at this epoch is ordered before the owner of this clock.
    pub(crate) fn covers(&self, epoch: Epoch) -> bool {
        epoch.time <= self.get(epoch.strand)
    }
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
}
