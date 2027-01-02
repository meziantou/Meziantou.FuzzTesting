//! Tells quickly that an address has nothing special.

use std::sync::atomic::{AtomicBool, Ordering, fence};

/// The addresses are grouped by ranges of this size.
const RANGE: usize = 256;
const SLOTS: usize = 1 << 16;

/// A set of addresses that can also contain others. The threads can read it at any time, without waiting.
#[derive(Debug)]
pub(crate) struct Filter {
    slots: Vec<AtomicBool>,
}

impl Default for Filter {
    fn default() -> Self {
        Self {
            slots: (0..SLOTS).map(|_| AtomicBool::new(false)).collect(),
        }
    }
}

impl Filter {
    /// Adds the addresses of an object.
    pub(crate) fn add(&self, address: usize, length: usize) {
        let first = range(address);
        let last = range(address.saturating_add(length.max(1).saturating_sub(1)));
        // After this number, all the slots are used
        for range in (first..=last).take(SLOTS) {
            if let Some(slot) = self.slot(range) {
                slot.store(true, Ordering::Release);
            }
        }
    }

    /// Whether this address can be in the set.
    pub(crate) fn can_contain(&self, address: usize) -> bool {
        // The program read the address just before. The other thread added it before the program could find it
        fence(Ordering::Acquire);
        self.slot(range(address))
            .is_none_or(|slot| slot.load(Ordering::Acquire))
    }

    pub(crate) fn clear(&self) {
        for slot in &self.slots {
            slot.store(false, Ordering::Release);
        }
    }

    fn slot(&self, range: usize) -> Option<&AtomicBool> {
        self.slots.get(range.checked_rem(SLOTS)?)
    }
}

fn range(address: usize) -> usize {
    address.checked_div(RANGE).unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn all_the_addresses_of_an_object_are_found() {
        let filter = Filter::default();
        filter.add(0x1080, 0x300);
        for address in (0x1080..0x1380).step_by(8) {
            assert!(filter.can_contain(address), "{address:x}");
        }
        assert!(!filter.can_contain(0x0FF8));
        assert!(!filter.can_contain(0x1400));

        filter.clear();
        assert!(!filter.can_contain(0x1080));
    }

    #[test]
    fn a_huge_object_uses_all_the_slots() {
        let filter = Filter::default();
        filter.add(0x1000, usize::MAX);
        assert!(filter.can_contain(0x10));
    }
}
