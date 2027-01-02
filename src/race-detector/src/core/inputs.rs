//! Which input of the fuzzer each action belongs to.
//!
//! The inputs run one after the other on the same strand, but the work that an input leaves running continues during the
//! next ones. So the time of an action is not enough: it belongs to the last input whose start is ordered before it.

use std::collections::HashMap;

use super::clock::{Clock, Epoch, Strand};

/// The start of an input.
#[derive(Clone, Copy, Debug)]
struct Start {
    time: u64,
    input: u64,
}

/// The inputs that started.
#[derive(Debug, Default)]
pub(crate) struct Inputs {
    /// The starts on each strand, from the first one to the last one. There is usually a single strand
    strands: Vec<(Strand, Vec<Start>)>,
    last: Option<u64>,
}

impl Inputs {
    /// An input starts at this point.
    pub(crate) fn start(&mut self, epoch: Epoch, input: u64) {
        let start = Start {
            time: epoch.time,
            input,
        };
        self.last = Some(input);
        match self
            .strands
            .iter_mut()
            .find(|(strand, _)| *strand == epoch.strand)
        {
            Some((_, starts)) => starts.push(start),
            None => self.strands.push((epoch.strand, vec![start])),
        }
    }

    /// The input of a strand that knows all of this. Without any order with an input, `None`.
    pub(crate) fn of(&self, clock: &Clock) -> Option<u64> {
        self.strands
            .iter()
            .filter_map(|(strand, starts)| {
                let time = clock.get(*strand);
                let count = starts.partition_point(|start| start.time <= time);
                Some(starts.get(count.checked_sub(1)?)?.input)
            })
            .max()
    }

    /// The last input that started.
    pub(crate) const fn last(&self) -> Option<u64> {
        self.last
    }
}

/// Who made an access: a thread, for an input.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub(crate) struct Origin {
    pub(crate) thread: u32,
    pub(crate) input: Option<u64>,
}

/// Gives a number to each origin, as the history has no place for more.
#[derive(Debug, Default)]
pub(crate) struct Origins {
    all: Vec<Origin>,
    numbers: HashMap<Origin, u32>,
}

impl Origins {
    pub(crate) fn number(&mut self, origin: Origin) -> u32 {
        *self.numbers.entry(origin).or_insert_with(|| {
            self.all.push(origin);
            u32::try_from(self.all.len())
                .unwrap_or(u32::MAX)
                .saturating_sub(1)
        })
    }

    pub(crate) fn get(&self, number: u32) -> Origin {
        usize::try_from(number)
            .ok()
            .and_then(|number| self.all.get(number))
            .copied()
            .unwrap_or_default()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const RUNNER: Strand = Strand(3);
    const OTHER: Strand = Strand(4);

    fn knowing(strand: Strand, time: u64) -> Clock {
        let mut clock = Clock::default();
        clock.set(strand, time);
        clock
    }

    fn started(inputs: &mut Inputs, strand: Strand, time: u64, input: u64) {
        inputs.start(Epoch { strand, time }, input);
    }

    #[test]
    fn the_work_of_an_input_belongs_to_it_even_during_the_next_one() {
        let mut inputs = Inputs::default();
        started(&mut inputs, RUNNER, 5, 10);
        started(&mut inputs, RUNNER, 8, 11);
        for (time, expected) in [(5, 10), (7, 10), (8, 11), (100, 11)] {
            assert_eq!(
                inputs.of(&knowing(RUNNER, time)),
                Some(expected),
                "at {time}"
            );
        }
    }

    #[test]
    fn what_nothing_orders_has_no_input() {
        let mut inputs = Inputs::default();
        assert_eq!(inputs.of(&knowing(RUNNER, 9)), None);
        assert_eq!(inputs.last(), None);
        started(&mut inputs, RUNNER, 5, 10);
        started(&mut inputs, RUNNER, 8, 11);
        assert_eq!(inputs.of(&Clock::default()), None);
        assert_eq!(inputs.of(&knowing(RUNNER, 4)), None);
        assert_eq!(inputs.of(&knowing(OTHER, 100)), None);
        assert_eq!(inputs.last(), Some(11));
    }

    #[test]
    fn the_inputs_can_start_on_several_strands() {
        let mut inputs = Inputs::default();
        started(&mut inputs, RUNNER, 5, 10);
        started(&mut inputs, OTHER, 2, 11);
        assert_eq!(inputs.of(&knowing(RUNNER, 6)), Some(10));
        assert_eq!(inputs.of(&knowing(OTHER, 2)), Some(11));
        let mut both = knowing(RUNNER, 6);
        both.set(OTHER, 2);
        assert_eq!(inputs.of(&both), Some(11));
    }

    #[test]
    fn each_origin_has_one_number() {
        let mut origins = Origins::default();
        let first = Origin {
            thread: 1,
            input: None,
        };
        let second = Origin {
            thread: 1,
            input: Some(2),
        };
        let numbers = [first, second, first].map(|origin| origins.number(origin));
        assert_eq!(numbers, [0, 1, 0]);
        assert_eq!(origins.get(0), first);
        assert_eq!(origins.get(1), second);
        assert_eq!(origins.get(2), Origin::default());
    }
}
