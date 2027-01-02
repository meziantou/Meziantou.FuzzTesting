//! The objects whose content is visible to whoever finds them, without an order between the strands.
//!
//! .NET guarantees that a reference gives access to what was written to its object before the reference was stored. This
//! says nothing about the rest of the memory, so it must not order the strands: it only excuses the accesses to the
//! object that were made before its publication.

use std::collections::BTreeMap;

use super::clock::{Clock, Epoch, Forgetting};
use super::moves::Moves;

#[derive(Debug)]
struct Content {
    length: usize,
    /// What was finished when the object was published
    clock: Clock,
}

/// The published objects, by address.
#[derive(Debug, Default)]
pub(crate) struct Published {
    objects: BTreeMap<usize, Content>,
}

impl Published {
    /// Makes what this clock knows visible in an object. Returns whether the object was not known.
    pub(crate) fn add(&mut self, address: usize, length: usize, clock: &Clock) -> bool {
        let mut is_new = false;
        let content = self.objects.entry(address).or_insert_with(|| {
            is_new = true;
            Content {
                length,
                clock: Clock::default(),
            }
        });
        content.clock.join(clock);
        is_new
    }

    /// What was finished when the object that contains this address was published.
    pub(crate) fn clock(&self, address: usize) -> Option<&Clock> {
        let (start, content) = self.objects.range(..=address).next_back()?;
        (address.saturating_sub(*start) < content.length).then_some(&content.clock)
    }

    /// Whether what happened at this epoch in the object that contains this address is visible to everyone.
    pub(crate) fn covers(&self, address: usize, epoch: Epoch) -> bool {
        self.clock(address).is_some_and(|clock| clock.covers(epoch))
    }

    /// The addresses of the objects, with their lengths.
    pub(crate) fn objects(&self) -> impl Iterator<Item = (usize, usize)> {
        self.objects
            .iter()
            .map(|(address, content)| (*address, content.length))
    }

    /// Forgets what was finished at a mark: the accesses that it excuses are forgotten too.
    pub(crate) fn forget(&mut self, forgetting: &mut Forgetting) {
        self.objects
            .retain(|_, content| content.clock.forget(forgetting));
    }

    /// Follows the objects that moved, and forgets those that don't exist anymore.
    pub(crate) fn relocate(&mut self, moves: &Moves) {
        self.objects = std::mem::take(&mut self.objects)
            .into_iter()
            .filter_map(|(address, content)| moves.locate(address).map(|new| (new, content)))
            .collect();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::core::clock::{Mark, Strand};

    fn clock(time: u64) -> Clock {
        let mut clock = Clock::default();
        clock.set(Strand(0), time);
        clock
    }

    const fn at(time: u64) -> Epoch {
        Epoch {
            strand: Strand(0),
            time,
        }
    }

    #[test]
    fn only_the_past_of_the_object_is_visible() {
        let mut published = Published::default();
        published.add(0x1000, 0x20, &clock(3));

        assert!(published.covers(0x1000, at(3)));
        assert!(published.covers(0x101f, at(1)));
        assert!(!published.covers(0x1008, at(4)), "after the publication");
        assert!(!published.covers(0x1020, at(1)), "the next object");
        assert!(!published.covers(0x0fff, at(1)), "the previous object");
    }

    #[test]
    fn a_second_publication_adds_to_the_first_one() {
        let mut published = Published::default();
        published.add(0x1000, 0x20, &clock(5));
        published.add(0x1000, 0x20, &clock(3));
        assert!(published.covers(0x1000, at(5)));
    }

    #[test]
    fn a_collection_moves_the_objects() {
        let mut published = Published::default();
        published.add(0x1000, 0x20, &clock(3));
        published.add(0x1020, 0x20, &clock(3));
        let mut moves = Moves::default();
        moves.collect(0x1000, 0x1000);
        moves.keep(0x1020, 0x1000, 0x20);
        moves.prepare();
        published.relocate(&moves);

        assert_eq!(published.objects().collect::<Vec<_>>(), [(0x1000, 0x20)]);
        assert!(published.covers(0x1010, at(3)));
        assert!(!published.covers(0x1020, at(3)));
    }

    #[test]
    fn what_was_finished_at_the_mark_is_forgotten() {
        let mut published = Published::default();
        published.add(0x1000, 0x20, &clock(3));
        published.add(0x2000, 0x20, &clock(5));
        let mark = Mark(vec![3]);
        published.forget(&mut Forgetting::new(&mark));

        assert_eq!(published.objects().collect::<Vec<_>>(), [(0x2000, 0x20)]);
        assert!(published.covers(0x2000, at(5)));
    }
}
