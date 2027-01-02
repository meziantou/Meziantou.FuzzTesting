//! Replays random lists of events, and compares the result with an implementation that is simple and slow: it keeps
//! all the events, and looks for a path between each pair of accesses.

use super::clock::Strand;
use super::history::{Access, AccessKind, History};
use super::order::{Order, Sync, SyncKind};
use super::stacks::{Site, Stacks};

#[derive(Clone, Copy, Debug)]
enum Event {
    Acquire {
        strand: usize,
        lock: usize,
    },
    Release {
        strand: usize,
        lock: usize,
    },
    Read {
        strand: usize,
        at: usize,
        size: usize,
    },
    Write {
        strand: usize,
        at: usize,
        size: usize,
    },
    Update {
        strand: usize,
        at: usize,
        size: usize,
    },
}

impl Event {
    const fn strand(self) -> usize {
        match self {
            Self::Acquire { strand, .. }
            | Self::Release { strand, .. }
            | Self::Read { strand, .. }
            | Self::Write { strand, .. }
            | Self::Update { strand, .. } => strand,
        }
    }

    /// The bytes accessed, and how.
    const fn access(self) -> Option<(usize, usize, AccessKind)> {
        match self {
            Self::Read { at, size, .. } => Some((at, size, AccessKind::Read)),
            Self::Write { at, size, .. } => Some((at, size, AccessKind::Write)),
            Self::Update { at, size, .. } => Some((at, size, AccessKind::Update)),
            _ => None,
        }
    }
}

/// The events that race with an earlier one, according to the detector.
fn detect(events: &[Event]) -> Vec<usize> {
    let mut order = Order::default();
    let mut history = History::default();
    let strands: Vec<Strand> = (0..STRANDS).map(|_| order.start()).collect();
    let stack = Stacks::default().add(None, Site(0));
    let sync = |lock| Sync {
        kind: SyncKind::Lock,
        address: lock,
    };

    let mut racy = Vec::new();
    for (index, event) in events.iter().enumerate() {
        let strand = strands[event.strand()];
        match *event {
            Event::Acquire { lock, .. } => {
                order.acquire(strand, sync(lock));
            }
            Event::Release { lock, .. } => order.release(strand, sync(lock)),
            Event::Read { .. } | Event::Write { .. } | Event::Update { .. } => {
                let (at, size, kind) = event.access().unwrap();
                let access = Access {
                    address: at,
                    size,
                    kind,
                    stack,
                    origin: 0,
                };
                if !history.access(&order, strand, &access).is_empty() {
                    racy.push(index);
                }
            }
        }
    }

    racy
}

/// The same result, from the definitions of the specification.
fn define(events: &[Event]) -> Vec<usize> {
    // before[b][a]: a is ordered before b
    let mut before: Vec<Vec<bool>> = Vec::new();
    let mut racy = Vec::new();
    for (b, event) in events.iter().enumerate() {
        let mut row = vec![false; b];
        for a in (0..b).rev() {
            let direct = events[a].strand() == event.strand()
                || matches!((events[a], *event),
                    (Event::Release { lock: released, .. }, Event::Acquire { lock: acquired, .. })
                        if released == acquired);
            if direct {
                row[a] = true;
                for (known, earlier) in row.iter_mut().zip(&before[a]) {
                    *known |= *earlier;
                }
            }
        }

        if let Some((at, size, kind)) = event.access() {
            let is_racy = (0..b).any(|a| {
                events[a]
                    .access()
                    .is_some_and(|(other, length, other_kind)| {
                        !row[a]
                            && (kind == AccessKind::Write || other_kind == AccessKind::Write)
                            && at < other.strict_add(length)
                            && other < at.strict_add(size)
                    })
            });
            if is_racy {
                racy.push(b);
            }
        }
        before.push(row);
    }

    racy
}

const STRANDS: usize = 4;

/// A small generator of random numbers (xorshift), so a failure can be reproduced from its seed.
struct Random(u64);

impl Random {
    fn below(&mut self, limit: usize) -> usize {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        let limit = u64::try_from(limit).unwrap();
        usize::try_from((self.0 >> 16).checked_rem(limit).unwrap()).unwrap()
    }

    fn event(&mut self) -> Event {
        let strand = self.below(STRANDS);
        let lock = self.below(3).strict_add(1);
        let at = self.below(20).strict_add(0x100);
        let size = [1, 2, 4, 8, 16][self.below(5)];
        match self.below(7) {
            0 => Event::Acquire { strand, lock },
            1 => Event::Release { strand, lock },
            2 | 3 => Event::Read { strand, at, size },
            4 => Event::Update { strand, at, size },
            _ => Event::Write { strand, at, size },
        }
    }
}

/// Removes the events that are not needed to see the difference.
fn reduce(mut events: Vec<Event>) -> Vec<Event> {
    let mut index = 0;
    while index < events.len() {
        let mut shorter = events.clone();
        shorter.remove(index);
        if detect(&shorter) == define(&shorter) {
            index = index.strict_add(1);
        } else {
            events = shorter;
            index = 0;
        }
    }

    events
}

#[test]
fn random_events_give_the_result_of_the_definition() {
    let mut racy = 0_usize;
    for seed in 1..=5_000_u64 {
        let mut random = Random(seed.wrapping_mul(0x9E37_79B9_7F4A_7C15));
        let count = random.below(60).strict_add(2);
        let events: Vec<Event> = (0..count).map(|_| random.event()).collect();
        let expected = define(&events);
        if detect(&events) != expected {
            let reduced = reduce(events);
            panic!(
                "seed {seed}: {reduced:#?}\nexpected {:?}\nactual {:?}",
                define(&reduced),
                detect(&reduced)
            );
        }
        racy = racy.strict_add(expected.len());
    }

    assert!(racy > 1_000, "the lists must contain races: {racy}");
}
