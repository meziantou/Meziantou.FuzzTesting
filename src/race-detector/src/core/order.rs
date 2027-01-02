//! The order between strands, created by the synchronization.

use std::collections::{HashMap, VecDeque};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

use super::clock::{Clock, Epoch, Forgetting, Mark, Strand};
use super::moves::Moves;

/// The number of a finished strand is used again only when this many others finished after it.
///
/// A new strand that takes an old number looks like its continuation, which can hide a race between the two. Waiting
/// makes that unlikely, and keeps the clocks small.
const RETIRED_STRANDS: usize = 1024;

/// What an address is used for. The same object can be a lock and a work item: these orders are not related.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) enum SyncKind {
    /// A lock, identified by its object
    Lock,
    /// The end of the writes of a reader-writer lock, which everyone that enters the lock follows
    Writers,
    /// The end of the reads of a reader-writer lock, which only the writers follow
    Readers,
    /// The end of the reads that can become writes: only one thread at a time can make them
    Upgradeable,
    /// An object given by a strand to another one that it starts, or that waits for it
    Handoff,
    /// The end of the callbacks of a timer, identified by the timer
    Callbacks,
    /// A handle of the system that a strand signals, such as an event
    WaitHandle,
    /// All the handles that .NET signals without giving their object
    AnyWaitHandle,
    /// All the handles for which .NET calls a method when they are signaled
    RegisteredWait,
    /// An object that a strand uses to wake another one: a semaphore, or a monitor that is pulsed
    Signal,
    /// An object given with its content, but without ordering the strands
    Content,
    /// A location used with atomic operations
    Atomic,
    /// A static constructor, identified by the number of its type
    StaticConstructor,
    /// The lock of the static synchronized methods of a type, identified by the number of the type
    StaticLock,
    /// The data sent through the system, identified by the number of the connection or of the file
    Channel,
    /// What a thread keeps for itself between its work items, identified by the number of the thread
    ThreadData,
}

impl SyncKind {
    /// Whether the address is the one of an object, which can move.
    const fn is_in_memory(self) -> bool {
        matches!(
            self,
            Self::Lock
                | Self::Writers
                | Self::Readers
                | Self::Upgradeable
                | Self::Handoff
                | Self::Callbacks
                | Self::WaitHandle
                | Self::Signal
                | Self::Content
                | Self::Atomic
        )
    }
}

impl SyncKind {
    /// Whether the methods that use it call each other, so that it must be followed inside a service too.
    pub(crate) const fn is_reader_writer(self) -> bool {
        matches!(self, Self::Writers | Self::Readers | Self::Upgradeable)
    }

    /// Whether the order only comes from the schedule: two threads that use a lock one after the other can also do it in
    /// the other order.
    pub(crate) const fn is_lock(self) -> bool {
        self.is_reader_writer() || matches!(self, Self::Lock | Self::StaticLock)
    }
}

/// Something that orders the strands that use it.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) struct Sync {
    pub(crate) kind: SyncKind,
    pub(crate) address: usize,
}

impl Sync {
    /// The same object after a collection, or `None` if it doesn't exist anymore.
    pub(crate) fn relocate(self, moves: &Moves) -> Option<Self> {
        if !self.kind.is_in_memory() {
            return Some(self);
        }

        moves
            .locate(self.address)
            .map(|address| Self { address, ..self })
    }
}

/// What a strand knows. Its thread uses it at each access, without the rest of the order.
///
/// An access is recorded while this is locked. So once a mark has the time of a strand, all that this strand did before is
/// in the history.
pub(crate) type SharedClock = Arc<Mutex<Clock>>;

pub(crate) fn lock(clock: &Mutex<Clock>) -> MutexGuard<'_, Clock> {
    clock.lock().unwrap_or_else(PoisonError::into_inner)
}

/// The clocks of the strands and of the synchronization objects.
#[derive(Debug, Default)]
pub(crate) struct Order {
    strands: Vec<SharedClock>,
    syncs: HashMap<Sync, Clock>,
    retired: VecDeque<Strand>,
    /// When each strand started to use its number
    starts: Vec<u64>,
    /// What the strands whose number was used again knew
    forgotten: Clock,
}

impl Order {
    /// Starts a strand that is not ordered after any other one.
    pub(crate) fn start(&mut self) -> Strand {
        if self.retired.len() > RETIRED_STRANDS
            && let Some(strand) = self.retired.pop_front()
        {
            // The times continue, so what the previous strand did is never taken for an action of the new one
            let time = self.now(strand).time.saturating_add(1);
            let mut clock = Clock::default();
            clock.set(strand, time);
            if let Some(slot) = self.strands.get(strand.0) {
                let mut slot = lock(slot);
                self.forgotten.join(&slot);
                *slot = clock;
            }
            if let Some(start) = self.starts.get_mut(strand.0) {
                *start = time;
            }

            return strand;
        }

        let strand = Strand(self.strands.len());
        let mut clock = Clock::default();
        clock.set(strand, 1);
        self.strands.push(Arc::new(Mutex::new(clock)));
        self.starts.push(1);
        strand
    }

    /// Ends a strand. Its number can be given to another one later.
    pub(crate) fn finish(&mut self, strand: Strand) {
        self.retired.push_back(strand);
    }

    /// The current point of the execution of a strand.
    pub(crate) fn now(&self, strand: Strand) -> Epoch {
        let time = self.clock(strand).map_or(0, |clock| clock.get(strand));
        Epoch { strand, time }
    }

    /// What a strand knows.
    pub(crate) fn clock(&self, strand: Strand) -> Option<MutexGuard<'_, Clock>> {
        self.strands.get(strand.0).map(|clock| lock(clock))
    }

    /// The same, for the thread that runs this strand.
    pub(crate) fn share(&self, strand: Strand) -> SharedClock {
        self.strands.get(strand.0).cloned().unwrap_or_default()
    }

    /// Whether the epoch is ordered before the next action of the strand.
    #[cfg(test)]
    pub(crate) fn is_before(&self, epoch: Epoch, strand: Strand) -> bool {
        self.clock(strand).is_some_and(|clock| clock.covers(epoch))
    }

    /// Puts the strand after the releases of the same object. Returns whether it learned something.
    pub(crate) fn acquire(&self, strand: Strand, sync: Sync) -> bool {
        match (self.clock(strand), self.syncs.get(&sync)) {
            (Some(mut clock), Some(released)) => clock.join(released),
            _ => false,
        }
    }

    /// Makes what the strand did so far visible to whoever acquires the same object later.
    pub(crate) fn release(&mut self, strand: Strand, sync: Sync) {
        if let Some(clock) = self.strands.get(strand.0) {
            let mut clock = lock(clock);
            self.syncs.entry(sync).or_default().join(&clock);
            // What the strand does next is not covered by this release
            clock.tick(strand);
        }
    }

    /// Puts a strand after what another one did so far.
    pub(crate) fn follow(&self, strand: Strand, previous: Strand) {
        // Two clocks are never locked at the same time
        let Some(known) = self.clock(previous).map(|clock| clock.clone()) else {
            return;
        };
        if let Some(mut clock) = self.clock(strand) {
            clock.join(&known);
        }
        self.tick(previous);
    }

    /// Makes the next actions of a strand distinct from the previous ones.
    pub(crate) fn tick(&self, strand: Strand) {
        if let Some(mut clock) = self.clock(strand) {
            clock.tick(strand);
        }
    }

    /// What was finished for a strand at this epoch.
    ///
    /// Keeping each past clock would need too much memory. So the result also contains what the strand learned later from
    /// the others, which can only hide a race.
    pub(crate) fn knowledge(&self, epoch: Epoch) -> Clock {
        let is_same_strand = self
            .starts
            .get(epoch.strand.0)
            .is_some_and(|start| *start <= epoch.time);
        let known = if is_same_strand {
            self.clock(epoch.strand).map(|clock| clock.clone())
        } else {
            Some(self.forgotten.clone())
        };
        let mut clock = known.unwrap_or_default();
        clock.set(epoch.strand, epoch.time);
        clock
    }

    /// Whether a strand already knows all of this.
    pub(crate) fn knows(&self, strand: Strand, clock: &Clock) -> bool {
        self.clock(strand)
            .is_some_and(|known| known.contains(clock))
    }

    /// What was finished at the last release of an object.
    pub(crate) fn released(&self, sync: Sync) -> Option<&Clock> {
        self.syncs.get(&sync)
    }

    /// Marks this point of the execution. What comes next is distinct from what is already done.
    pub(crate) fn mark(&self) -> Mark {
        let times = self
            .strands
            .iter()
            .enumerate()
            .map(|(index, clock)| {
                let strand = Strand(index);
                let mut clock = lock(clock);
                let time = clock.get(strand);
                clock.tick(strand);
                time
            })
            .collect();
        Mark(times)
    }

    /// Forgets the orders of what was finished at a mark. The accesses made before it must be forgotten too: they would
    /// look unordered.
    pub(crate) fn forget_finished(&mut self, forgetting: &mut Forgetting) {
        for clock in &self.strands {
            // The time of the strand itself is after the mark, so it is kept
            lock(clock).forget(forgetting);
        }
        self.forgotten.forget(forgetting);
        self.syncs.retain(|_, clock| clock.forget(forgetting));
        if self.syncs.capacity() > self.syncs.len().saturating_mul(4) {
            self.syncs.shrink_to_fit();
        }
    }

    /// Forgets all the orders. Nothing that was done before must be compared with what comes next.
    pub(crate) fn forget_all(&mut self) {
        for (index, clock) in self.strands.iter().enumerate() {
            let mut clock = lock(clock);
            let time = clock.get(Strand(index));
            *clock = Clock::default();
            clock.set(Strand(index), time);
        }
        self.forgotten = Clock::default();
        self.syncs = HashMap::new();
    }

    /// The addresses that are used with atomic operations.
    pub(crate) fn atomics(&self) -> impl Iterator<Item = usize> {
        self.syncs
            .keys()
            .filter(|sync| sync.kind == SyncKind::Atomic)
            .map(|sync| sync.address)
    }

    /// Forgets what was released with an object.
    pub(crate) fn forget(&mut self, sync: Sync) {
        self.syncs.remove(&sync);
    }

    /// Follows the objects that moved, and forgets those that don't exist anymore.
    pub(crate) fn relocate(&mut self, moves: &Moves) {
        self.syncs = std::mem::take(&mut self.syncs)
            .into_iter()
            .filter_map(|(sync, clock)| sync.relocate(moves).map(|sync| (sync, clock)))
            .collect();
    }

    /// The number of synchronization objects that are remembered.
    pub(crate) fn sync_count(&self) -> usize {
        self.syncs.len()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const LOCK: Sync = Sync {
        kind: SyncKind::Lock,
        address: 0x1000,
    };

    #[test]
    fn a_release_is_before_the_next_acquire() {
        let mut order = Order::default();
        let (first, second) = (order.start(), order.start());
        let before = order.now(first);
        order.release(first, LOCK);
        let after = order.now(first);

        assert!(!order.is_before(before, second));
        assert!(order.acquire(second, LOCK));
        assert!(order.is_before(before, second));
        assert!(
            !order.is_before(after, second),
            "what comes after the release is not ordered"
        );
    }

    #[test]
    fn a_strand_follows_what_another_one_did_so_far() {
        let mut order = Order::default();
        let (first, second) = (order.start(), order.start());
        let before = order.now(first);
        order.follow(second, first);

        assert!(order.is_before(before, second));
        assert!(!order.is_before(order.now(first), second));
        assert!(!order.is_before(order.now(second), first));
    }

    #[test]
    fn the_kinds_of_synchronization_of_an_address_are_not_related() {
        let mut order = Order::default();
        let (first, second) = (order.start(), order.start());
        order.release(first, LOCK);

        assert!(!order.acquire(
            second,
            Sync {
                kind: SyncKind::Handoff,
                ..LOCK
            }
        ));
    }

    #[test]
    fn a_number_used_again_does_not_confuse_the_old_and_new_strands() {
        let mut order = Order::default();
        let observer = order.start();
        let old = order.start();
        order.release(old, LOCK);
        order.finish(old);
        assert!(order.acquire(observer, LOCK));

        let reused = loop {
            let strand = order.start();
            if strand == old {
                break strand;
            }
            order.finish(strand);
        };
        assert!(
            !order.is_before(order.now(reused), observer),
            "the observer knows nothing about the new strand"
        );
        assert!(
            !order.is_before(order.now(observer), reused),
            "the new strand doesn't know what the old one knew"
        );
    }

    #[test]
    fn a_lock_keeps_its_order_when_its_object_moves() {
        let mut order = Order::default();
        let (first, second) = (order.start(), order.start());
        let before = order.now(first);
        order.release(first, LOCK);

        let mut moves = Moves::default();
        moves.collect(0x1000, 0x1000);
        moves.keep(0x1000, 0x1800, 0x20);
        moves.prepare();
        order.relocate(&moves);

        assert!(!order.acquire(second, LOCK), "the old address is free");
        assert!(order.acquire(
            second,
            Sync {
                address: 0x1800,
                ..LOCK
            }
        ));
        assert!(order.is_before(before, second));
    }

    #[test]
    fn what_belongs_to_a_type_does_not_move() {
        let constructor = Sync {
            kind: SyncKind::StaticConstructor,
            ..LOCK
        };
        let mut order = Order::default();
        let (first, second) = (order.start(), order.start());
        let before = order.now(first);
        order.release(first, constructor);

        // An object at the same address is collected
        let mut moves = Moves::default();
        moves.collect(0x1000, 0x1000);
        moves.prepare();
        order.relocate(&moves);

        assert!(order.acquire(second, constructor));
        assert!(order.is_before(before, second));
    }

    #[test]
    fn the_knowledge_at_an_epoch_has_no_later_action() {
        let mut order = Order::default();
        let (first, second, third) = (order.start(), order.start(), order.start());
        let before = order.now(first);
        order.release(first, LOCK);
        order.acquire(second, LOCK);
        let stored = order.now(second);
        order.tick(second);
        let after = order.now(second);

        let knowledge = order.knowledge(stored);
        assert!(knowledge.covers(before), "learned from the lock");
        assert!(knowledge.covers(stored));
        assert!(!knowledge.covers(after));
        assert!(!order.knows(third, &knowledge));
        assert!(order.knows(second, &knowledge));
    }

    #[test]
    fn the_knowledge_of_an_old_strand_survives_the_reuse_of_its_number() {
        let mut order = Order::default();
        let first = order.start();
        let before = order.now(first);
        order.release(first, LOCK);
        let old = order.start();
        order.acquire(old, LOCK);
        let stored = order.now(old);
        order.finish(old);
        while order.start() != old {
            let other = order.start();
            order.finish(other);
        }

        assert!(order.knowledge(stored).covers(before));
    }

    #[test]
    fn the_orders_of_what_follows_a_mark_are_kept() {
        let mut order = Order::default();
        let (first, second, third) = (order.start(), order.start(), order.start());
        let old_lock = Sync {
            address: 0x2000,
            ..LOCK
        };
        order.release(first, old_lock);
        let old = order.now(first);
        let mark = order.mark();
        let recent = order.now(first);
        order.release(first, LOCK);
        assert!(mark.covers(old));
        assert!(!mark.covers(recent), "the mark separates the two");

        order.forget_finished(&mut Forgetting::new(&mark));

        assert_eq!(order.sync_count(), 1, "nothing remains for the old lock");
        assert_eq!(order.now(first).strand, first);
        assert!(order.now(first).time > recent.time, "the time continues");
        assert!(order.acquire(second, LOCK));
        assert!(order.is_before(recent, second));
        assert!(!order.is_before(recent, third));
    }
}
