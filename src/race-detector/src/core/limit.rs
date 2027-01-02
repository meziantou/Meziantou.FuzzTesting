//! The limit of the memory used by the detector.
//!
//! Forgetting an access can only hide a race, but forgetting an order would give false ones. So both are forgotten up to
//! the same point of the execution: an order is only needed for the accesses that are still remembered.

use std::collections::VecDeque;

use super::clock::{Forgetting, Mark};
use super::history::History;
use super::locks::Locks;
use super::order::Order;
use super::published::Published;

/// The part of the limit that is forgotten at once: one of this number.
const STEPS: usize = 8;

/// Each mark has the time of all the strands, so there can't be too many of them.
const MAXIMUM_MARKS: usize = 32;

/// What can be forgotten.
pub(crate) struct Memory<'detector> {
    pub(crate) order: &'detector mut Order,
    pub(crate) history: &'detector History,
    pub(crate) published: &'detector mut Published,
    pub(crate) locks: Option<&'detector mut Locks>,
}

impl Memory<'_> {
    fn forget(&mut self, mark: &Mark) {
        let mut forgetting = Forgetting::new(mark);
        // The other threads can access the memory at the same time, so the orders are forgotten last
        self.history.forget(mark);
        self.published.forget(&mut forgetting);
        self.order.forget_finished(&mut forgetting);
        if let Some(locks) = &mut self.locks {
            locks.forget();
        }
    }
}

/// Decides when to forget.
#[derive(Debug)]
pub(crate) struct Limit {
    /// In bytes
    maximum: usize,
    /// More than the maximum when what can't be forgotten already uses it
    ceiling: usize,
    /// Points of the execution, from the oldest one
    marks: VecDeque<Mark>,
    /// The memory used at the last mark, or less when some was freed since
    marked: usize,
}

impl Limit {
    pub(crate) const fn new(maximum: usize) -> Self {
        Self {
            maximum,
            ceiling: maximum,
            marks: VecDeque::new(),
            marked: 0,
        }
    }

    const fn step(&self) -> usize {
        self.maximum.div_ceil(STEPS)
    }

    /// Forgets the oldest accesses when too much memory is used. Returns whether something was forgotten.
    ///
    /// `used` gives the number of bytes used by the detector.
    pub(crate) fn apply(&mut self, used: impl Fn(&Memory) -> usize, memory: &mut Memory) -> bool {
        let now = used(memory);
        let step = self.step();
        self.marked = self.marked.min(now);
        self.ceiling = self.ceiling.min(now.saturating_add(step)).max(self.maximum);
        if now > self.ceiling {
            self.forget(used, memory);
            return true;
        }

        if now >= self.marked.saturating_add(step) {
            self.marks.push_back(memory.order.mark());
            self.marked = now;
            if self.marks.len() > MAXIMUM_MARKS {
                let mut is_kept = false;
                self.marks.retain(|_| {
                    is_kept = !is_kept;
                    is_kept
                });
            }
        }

        false
    }

    fn forget(&mut self, used: impl Fn(&Memory) -> usize, memory: &mut Memory) {
        let step = self.step();
        let target = self.maximum.saturating_sub(step);
        while used(memory) > target {
            let Some(mark) = self.marks.pop_front() else {
                // Everything that is already done
                let mark = memory.order.mark();
                memory.forget(&mark);
                break;
            };
            memory.forget(&mark);
        }

        self.marked = used(memory);
        // Trying again at each access would be too slow, and would not remember anything
        self.ceiling = self.maximum.max(self.marked.saturating_add(step));
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Mutex;
    use std::sync::atomic::{AtomicUsize, Ordering};

    use super::*;
    use crate::core::clock::Strand;
    use crate::core::history::{Access, AccessKind};
    use crate::core::order::{self, SharedClock, Sync, SyncKind};
    use crate::core::stacks::{Site, StackId, Stacks};

    const LOCK: Sync = Sync {
        kind: SyncKind::Lock,
        address: 0x1000,
    };

    /// A program whose detector uses one byte for each block.
    struct Program {
        order: Order,
        history: History,
        published: Published,
        limit: Limit,
        stack: StackId,
        /// The memory used by what can't be forgotten
        other: usize,
        forgotten: usize,
    }

    impl Program {
        fn new(maximum: usize) -> Self {
            Self {
                order: Order::default(),
                history: History::default(),
                published: Published::default(),
                limit: Limit::new(maximum),
                stack: Stacks::default().add(None, Site(0)),
                other: 0,
                forgotten: 0,
            }
        }

        fn write(&mut self, strand: Strand, block: usize) -> usize {
            let access = Access {
                address: block.saturating_mul(8),
                size: 8,
                kind: AccessKind::Write,
                stack: self.stack,
                origin: 0,
            };
            let races = self.history.access(&self.order, strand, &access).len();
            let other = self.other;
            let mut memory = Memory {
                order: &mut self.order,
                history: &mut self.history,
                published: &mut self.published,
                locks: None,
            };
            if self.limit.apply(
                |memory| memory.history.block_count().saturating_add(other),
                &mut memory,
            ) {
                self.forgotten = self.forgotten.saturating_add(1);
            }
            races
        }
    }

    #[test]
    fn nothing_is_forgotten_below_the_limit() {
        let mut program = Program::new(800);
        let (first, second) = (program.order.start(), program.order.start());
        for block in 0..800 {
            program.write(first, block);
        }
        assert_eq!(program.forgotten, 0);
        for block in 0..800 {
            assert_eq!(program.write(second, block), 1, "block {block}");
        }
    }

    #[test]
    fn the_oldest_accesses_are_forgotten_first() {
        let mut program = Program::new(800);
        let (first, second) = (program.order.start(), program.order.start());
        for block in 0..1000 {
            program.write(first, block);
            assert!(program.history.block_count() <= 801);
        }
        assert!(program.forgotten > 0);

        let found: Vec<usize> = (0..1000)
            .filter(|block| {
                let access = program
                    .history
                    .unordered_writes(&program.order, second, block * 8);
                !access.is_empty()
            })
            .collect();
        assert!(found.len() >= 600, "only {} are remembered", found.len());
        assert_eq!(found, (1000 - found.len()..1000).collect::<Vec<_>>());
    }

    #[test]
    fn forgetting_gives_no_false_race() {
        let mut program = Program::new(100);
        let strands = [program.order.start(), program.order.start()];
        for turn in 0..200 {
            for strand in strands {
                program.order.acquire(strand, LOCK);
                for block in 0..30 {
                    assert_eq!(program.write(strand, block), 0, "turn {turn}");
                }
                program.order.release(strand, LOCK);
                for block in 0..20 {
                    let own = 1000 + (turn * 2 + strand.0) * 100;
                    assert_eq!(program.write(strand, own + block), 0, "turn {turn}");
                }
            }
        }
        assert!(program.forgotten > 10);
        // What is still remembered races when nothing orders it
        let third = program.order.start();
        assert_eq!(program.write(third, 0), 1);
    }

    #[test]
    fn what_cannot_be_forgotten_does_not_prevent_from_remembering() {
        let mut program = Program::new(800);
        program.other = 5000;
        let (first, second) = (program.order.start(), program.order.start());
        for block in 0..1000 {
            program.write(first, block);
        }
        assert!(program.forgotten < 20, "{} times", program.forgotten);
        assert_eq!(program.write(second, 999), 1);

        // The limit is the one that was asked again when this memory is freed
        program.other = 0;
        for block in 2000..4000 {
            program.write(first, block);
            assert!(program.history.block_count() <= 801);
        }
    }

    #[test]
    fn the_marks_are_limited() {
        let mut program = Program::new(800);
        let strand = program.order.start();
        for turn in 0..200 {
            for block in 0..150 {
                program.write(strand, turn * 1000 + block);
            }
            program.history = History::default(); // All the objects are dead
        }
        assert_eq!(program.forgotten, 0);
        assert!(program.limit.marks.len() <= MAXIMUM_MARKS);
        assert!(!program.limit.marks.is_empty());
    }

    #[test]
    fn the_marks_follow_the_memory_that_was_freed() {
        let mut program = Program::new(800);
        let (first, second) = (program.order.start(), program.order.start());
        for block in 0..790 {
            program.write(first, block);
        }
        program.history = History::default(); // All the objects are dead
        for block in 1000..1900 {
            program.write(first, block);
        }

        assert!(program.forgotten > 0);
        let count = program.history.block_count();
        assert!(count >= 600, "only {count} are remembered");
        assert_eq!(program.write(second, 1899), 1);
    }

    #[test]
    fn what_is_known_about_the_forgotten_accesses_is_forgotten_too() {
        let mut program = Program::new(800);
        let strand = program.order.start();
        for block in 0..4000 {
            program.write(strand, block);
            let done = program.order.knowledge(program.order.now(strand));
            program.published.add(block * 8, 8, &done);
            let lock = Sync {
                address: 0x10_0000 + block * 8,
                ..LOCK
            };
            program.order.release(strand, lock);
        }

        assert!(program.forgotten > 0);
        let published = program.published.objects().count();
        assert!(published <= 900, "{published} objects are remembered");
        let locks = program.order.sync_count();
        assert!(locks <= 900, "{locks} locks are remembered");
    }

    /// The threads record their accesses without waiting for the one that forgets. An order must never be forgotten before
    /// the accesses that need it.
    #[test]
    fn forgetting_during_the_accesses_gives_no_false_race() {
        const THREADS: usize = 4;
        const TURNS: usize = 3_000;

        let history = History::default();
        let stack = Stacks::default().add(None, Site(0));
        let order = Mutex::new(Order::default());
        let turn = Mutex::new(());
        let running = AtomicUsize::new(THREADS);
        let forgotten = AtomicUsize::new(0);
        let access = |clock: &SharedClock, strand, address| {
            let clock = &mut order::lock(clock);
            let access = Access {
                address,
                size: 8,
                kind: AccessKind::Write,
                stack,
                origin: 0,
            };
            let races = history.record(clock, strand, &access).len();
            clock.tick(strand);
            races
        };
        std::thread::scope(|scope| {
            for thread in 0..THREADS {
                let (access, order, turn, running) = (&access, &order, &turn, &running);
                scope.spawn(move || {
                    let (strand, clock) = {
                        let mut order = order.lock().unwrap();
                        let strand = order.start();
                        (strand, order.share(strand))
                    };
                    let mut races = 0_usize;
                    for index in 0..TURNS {
                        // What only this thread uses, then what all of them change with a lock
                        let own = 0x10_0000 * (thread + 1) + index * 8;
                        races = races.strict_add(access(&clock, strand, own));
                        let turn = turn.lock().unwrap();
                        order.lock().unwrap().acquire(strand, LOCK);
                        for address in (0x2000..0x2100).step_by(8) {
                            races = races.strict_add(access(&clock, strand, address));
                        }
                        order.lock().unwrap().release(strand, LOCK);
                        drop(turn);
                    }
                    running.fetch_sub(1, Ordering::Relaxed);
                    assert_eq!(races, 0);
                });
            }
            scope.spawn(|| {
                let mut published = Published::default();
                while running.load(Ordering::Relaxed) != 0 {
                    let mut order = order.lock().unwrap();
                    let mark = order.mark();
                    let mut memory = Memory {
                        order: &mut order,
                        history: &history,
                        published: &mut published,
                        locks: None,
                    };
                    memory.forget(&mark);
                    drop(order);
                    forgotten.fetch_add(1, Ordering::Relaxed);
                    std::thread::yield_now();
                }
            });
        });
        assert!(forgotten.load(Ordering::Relaxed) > 10);
    }
}
