//! What a garbage collection did to the objects.

/// A range of addresses whose content was kept, and where it is now.
#[derive(Clone, Copy, Debug)]
struct Kept {
    old: usize,
    new: usize,
    length: usize,
}

/// The ranges collected, and what remains of them.
#[derive(Debug, Default)]
pub(crate) struct Moves {
    collected: Vec<(usize, usize)>,
    kept: Vec<Kept>,
}

impl Moves {
    /// Adds a range of memory that is collected: what is not kept there doesn't exist anymore.
    pub(crate) fn collect(&mut self, start: usize, length: usize) {
        self.collected.push((start, length));
    }

    /// Adds a range of memory whose objects survived.
    pub(crate) fn keep(&mut self, old: usize, new: usize, length: usize) {
        self.kept.push(Kept { old, new, length });
    }

    /// Must be called after the last range, before the first call to `locate`.
    pub(crate) fn prepare(&mut self) {
        self.collected.sort_unstable();
        self.kept.sort_unstable_by_key(|range| range.old);
    }

    /// Where the content of an address is now, or `None` if it was freed.
    pub(crate) fn locate(&self, address: usize) -> Option<usize> {
        let index = self.kept.partition_point(|range| range.old <= address);
        if let Some(range) = index.checked_sub(1).and_then(|index| self.kept.get(index)) {
            let offset = address.wrapping_sub(range.old);
            if offset < range.length {
                return Some(range.new.wrapping_add(offset));
            }
        }

        let index = self
            .collected
            .partition_point(|(start, _)| *start <= address);
        let collected = index
            .checked_sub(1)
            .and_then(|index| self.collected.get(index))
            .is_some_and(|(start, length)| address.wrapping_sub(*start) < *length);
        (!collected).then_some(address)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn locate_follows_keeps_and_forgets() {
        let mut moves = Moves::default();
        moves.collect(0x2000, 0x1000);
        moves.collect(0x1000, 0x800);
        moves.keep(0x2100, 0x1000, 0x40);
        moves.keep(0x1400, 0x1400, 0x10);
        moves.prepare();

        assert_eq!(moves.locate(0x2100), Some(0x1000));
        assert_eq!(moves.locate(0x213f), Some(0x103f));
        assert_eq!(moves.locate(0x2140), None, "just after a kept range");
        assert_eq!(moves.locate(0x20ff), None, "just before a kept range");
        assert_eq!(moves.locate(0x1408), Some(0x1408), "kept in place");
        assert_eq!(moves.locate(0x1000), None);
        assert_eq!(moves.locate(0x0fff), Some(0x0fff), "not collected");
        assert_eq!(moves.locate(0x1800), Some(0x1800), "not collected");
        assert_eq!(moves.locate(0x3000), Some(0x3000), "not collected");
    }
}
