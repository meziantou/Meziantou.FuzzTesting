//! Decides which threads wait, and for how long, to open the narrow windows of a program.
//!
//! The decisions only depend on a seed, on who decides, and on what it already did. Nothing here depends on the schedule
//! of the threads, so the same seed gives the same decisions to a thread that makes the same calls.

use std::collections::HashMap;
use std::time::Duration;

/// At one place, a thread waits with this probability (one in this number)...
const ONE_IN: u64 = 2;

/// ... for this number of calls. After that, the probability decreases, so a long loop doesn't become too slow.
const FREQUENT_CALLS: u64 = 4;

/// It never stops completely: a fuzzer runs the same code many times.
const RARELY_IN: u64 = 1024;

/// Who makes the decisions: a thread, or a work item.
///
/// It comes from who started it and from where, as the number of a thread depends on the schedule.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Identity {
    number: u64,
    /// The higher it is, the more there were before it. So a program with many small work items doesn't become too slow
    rank: u64,
}

impl Identity {
    /// Who starts without being given by anyone.
    pub(crate) const fn root(seed: u64) -> Self {
        Self {
            number: mix(0, seed),
            rank: 1,
        }
    }

    /// The identity of each run of something that runs several times, such as the callback of a timer.
    pub(crate) const fn run(self, count: u64) -> Self {
        Self {
            number: mix(self.number, count),
            rank: self.rank.saturating_mul(count),
        }
    }

    pub(crate) const fn number(self) -> u64 {
        self.number
    }
}

/// A place in the program. It must be the same in all the executions.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) struct Place(pub(crate) u64);

impl Place {
    pub(crate) fn new(name: &str, method: u32, offset: u32) -> Self {
        let name = name
            .bytes()
            .fold(0, |hash, byte| mix(hash, u64::from(byte)));
        Self(mix(mix(name, u64::from(method)), u64::from(offset)))
    }
}

/// What a thread or a work item decided so far.
#[derive(Clone, Debug)]
pub(crate) struct Decider {
    identity: Identity,
    /// The number of calls at each place
    calls: HashMap<Place, u64>,
    /// The number of work items that it gave, at each place
    given: HashMap<(Place, Place), u64>,
}

impl Decider {
    pub(crate) fn new(identity: Identity) -> Self {
        Self {
            identity,
            calls: HashMap::new(),
            given: HashMap::new(),
        }
    }

    pub(crate) const fn identity(&self) -> Identity {
        self.identity
    }

    /// The identity of the next work item given at a place. .NET can give its own ones during the same call, which
    /// depends on the schedule: `kind` distinguishes them.
    pub(crate) fn give(&mut self, place: Place, kind: Place) -> Identity {
        let count = next(&mut self.given, (place, kind));
        let start = Identity {
            number: mix(mix(self.identity.number, place.0), kind.0),
            rank: self.identity.rank,
        };
        let given = start.run(count);
        Identity {
            // A work item that gives the next one makes a loop too
            rank: given.rank.saturating_add(1),
            ..given
        }
    }

    /// How long to wait at a place. `None` most of the time.
    pub(crate) fn decide(&mut self, place: Place) -> Option<Duration> {
        let count = next(&mut self.calls, place);
        let random = mix(mix(self.identity.number, place.0), count);
        let range = count
            .saturating_mul(self.identity.rank)
            .checked_div(FREQUENT_CALLS)
            .unwrap_or(0)
            .max(1)
            .saturating_mul(ONE_IN)
            .min(RARELY_IN);
        if random.checked_rem(range) != Some(0) {
            return None;
        }

        // A short wait is enough between two running threads, but a thread needs more time to start
        let random = mix(random, 1);
        let (shortest, range) = match random.checked_rem(4) {
            Some(0) => (1, 50),
            Some(1) => (50, 450),
            Some(2) => (500, 2500),
            _ => (3000, 7000),
        };
        let length = mix(random, 2)
            .checked_rem(range)
            .unwrap_or(0)
            .saturating_add(shortest);
        Some(Duration::from_micros(length))
    }
}

/// Counts from 1.
fn next<K: Eq + std::hash::Hash>(counts: &mut HashMap<K, u64>, key: K) -> u64 {
    let count = counts.entry(key).or_insert(0);
    *count = count.saturating_add(1);
    *count
}

/// Mixes the bits of two numbers (the finalizer of `SplitMix64`).
const fn mix(hash: u64, value: u64) -> u64 {
    let mut mixed = hash.rotate_left(23) ^ value.wrapping_add(0x9e37_79b9_7f4a_7c15);
    mixed = (mixed ^ (mixed >> 30)).wrapping_mul(0xbf58_476d_1ce4_e5b9);
    mixed = (mixed ^ (mixed >> 27)).wrapping_mul(0x94d0_49bb_1331_11eb);
    mixed ^ (mixed >> 31)
}

#[cfg(test)]
mod tests {
    use super::*;

    const fn root(seed: u64) -> Identity {
        Identity::root(seed)
    }

    const FIRST: Place = Place(1);
    const SECOND: Place = Place(2);

    fn decisions(decider: &mut Decider, place: Place, count: usize) -> Vec<Option<Duration>> {
        (0..count).map(|_| decider.decide(place)).collect()
    }

    #[test]
    fn the_same_calls_give_the_same_decisions() {
        let mut left = Decider::new(root(7));
        let mut right = Decider::new(root(7));
        // What happens at another place changes nothing
        decisions(&mut right, SECOND, 5);
        let expected = decisions(&mut left, FIRST, 100);
        assert_eq!(decisions(&mut right, FIRST, 100), expected);

        for other in [root(8), root(7).run(1)] {
            assert_ne!(
                decisions(&mut Decider::new(other), FIRST, 100),
                expected,
                "another seed or another thread"
            );
        }
        assert_ne!(
            decisions(&mut Decider::new(root(7)), SECOND, 100),
            expected,
            "another place"
        );
    }

    #[test]
    fn the_work_items_have_different_identities() {
        let kind = Place(10);
        let give = |seed| {
            let mut decider = Decider::new(root(seed));
            let first = decider.give(FIRST, kind);
            decider.give(FIRST, Place(11)); // What .NET starts is not counted with the others
            [first, decider.give(FIRST, kind), decider.give(SECOND, kind)]
        };
        let items = give(7);
        assert_eq!(items, give(7));
        assert_ne!(items, give(8));
        assert_ne!(items[0], items[1]);
        assert_ne!(items[0], items[2]);
        let mut without_others = Decider::new(root(7));
        without_others.give(FIRST, kind);
        assert_eq!(without_others.give(FIRST, kind), items[1]);

        let of_kind = |kind| Decider::new(root(7)).give(FIRST, kind);
        assert_ne!(
            of_kind(kind),
            of_kind(Place(11)),
            "another method started it"
        );
    }

    #[test]
    fn a_long_loop_waits_less_and_less() {
        let (mut first, mut all, mut longest) = (0, 0, Duration::ZERO);
        let mut total = Duration::ZERO;
        for seed in 0..50 {
            let decisions = decisions(&mut Decider::new(root(seed)), FIRST, 100_000);
            first += decisions.iter().take(16).flatten().count();
            all += decisions.iter().flatten().count();
            total += decisions.iter().flatten().sum::<Duration>();
            longest = longest.max(decisions.into_iter().flatten().max().unwrap());
        }

        assert!((120..280).contains(&first), "{first} of 800");
        assert!((50 * 80..50 * 140).contains(&all), "{all}");
        assert!(longest > Duration::from_millis(9));
        assert!(longest < Duration::from_millis(10));
        assert!(total < Duration::from_secs(20), "{total:?}");
    }

    #[test]
    fn many_small_work_items_wait_less_and_less() {
        let mut parent = Decider::new(root(7));
        let waits = |identity| {
            decisions(&mut Decider::new(identity), FIRST, 2)
                .into_iter()
                .flatten()
                .count()
        };
        let waits: Vec<usize> = (0..10_000)
            .map(|_| waits(parent.give(FIRST, SECOND)))
            .collect();
        assert!(waits.iter().take(4).sum::<usize>() > 0);
        let all: usize = waits.iter().sum();
        assert!((20..150).contains(&all), "{all}");

        // A work item that gives the next one
        let mut identity = root(7);
        let mut all = 0;
        for _ in 0..10_000 {
            let mut decider = Decider::new(identity);
            all += decisions(&mut decider, FIRST, 2).iter().flatten().count();
            identity = decider.give(FIRST, SECOND);
        }
        assert!((20..150).contains(&all), "{all}");
    }

    #[test]
    fn each_callback_of_a_timer_makes_its_own_decisions() {
        let timer = Decider::new(root(7)).give(FIRST, SECOND);
        let decisions = |identity| decisions(&mut Decider::new(identity), FIRST, 100);
        assert_eq!(decisions(timer.run(1)), decisions(timer.run(1)));
        assert_ne!(decisions(timer.run(1)), decisions(timer.run(2)));
    }

    #[test]
    fn a_place_depends_on_all_its_parts() {
        let place = Place::new("App.dll", 1, 2);
        assert_eq!(place, Place::new("App.dll", 1, 2));
        for other in [
            Place::new("Lib.dll", 1, 2),
            Place::new("App.dll", 2, 2),
            Place::new("App.dll", 2, 1),
            Place::new("App.dll", 1, 3),
        ] {
            assert_ne!(place, other);
        }
    }
}
