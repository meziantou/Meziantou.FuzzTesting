//! The history of the memory: who accessed each byte, and when.

use std::collections::HashMap;
use std::ops::Range;

use super::clock::{Epoch, Mark, Strand};
use super::moves::Moves;
use super::order::Order;
use super::stacks::StackId;

/// The accesses are grouped by blocks of this size. The objects of .NET are aligned on it, so a block never contains
/// parts of two objects, and moves as a whole.
const BLOCK_SIZE: usize = 8;

/// The blocks are grouped by pages of this number of blocks, as an entry for each block would need more memory.
const PAGE_BLOCKS: usize = 32;
const PAGE_SIZE: usize = BLOCK_SIZE * PAGE_BLOCKS;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) enum AccessKind {
    Read,
    Write,
    /// An atomic operation that changes a number. Only an ordinary write conflicts with it
    Update,
}

/// An access to memory.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Access {
    pub(crate) address: usize,
    pub(crate) size: usize,
    pub(crate) kind: AccessKind,
    pub(crate) stack: StackId,
    /// Only for the reports: who the caller says that it is
    pub(crate) origin: u32,
}

impl Access {
    /// What is remembered of the access, when it happens at this point.
    pub(crate) const fn at(&self, epoch: Epoch) -> PastAccess {
        PastAccess {
            epoch,
            kind: self.kind,
            stack: self.stack,
            origin: self.origin,
        }
    }
}

/// An access in the past.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct PastAccess {
    pub(crate) epoch: Epoch,
    pub(crate) kind: AccessKind,
    pub(crate) stack: StackId,
    pub(crate) origin: u32,
}

/// A past access to a block. There can be millions of them, so the fields are as small as possible.
#[derive(Clone, Copy, Debug)]
struct Record {
    time: u64,
    strand: u32,
    stack: StackId,
    origin: u32,
    kind: AccessKind,
    /// A bit for each byte of the block
    bytes: u8,
    /// The index of the block in the page
    block: u8,
}

impl Record {
    fn new(access: &PastAccess, block: u8, bytes: u8) -> Self {
        Self {
            time: access.epoch.time,
            strand: u32::try_from(access.epoch.strand.0).unwrap_or(u32::MAX),
            stack: access.stack,
            origin: access.origin,
            kind: access.kind,
            bytes,
            block,
        }
    }

    fn access(&self) -> PastAccess {
        PastAccess {
            epoch: Epoch {
                strand: Strand(usize::try_from(self.strand).unwrap_or(usize::MAX)),
                time: self.time,
            },
            kind: self.kind,
            stack: self.stack,
            origin: self.origin,
        }
    }
}

/// The records of a page, sorted by block.
#[derive(Debug, Default)]
struct Page {
    records: Vec<Record>,
}

impl Page {
    fn block(&self, block: u8) -> Range<usize> {
        let start = self.records.partition_point(|record| record.block < block);
        let length = self
            .records
            .iter()
            .skip(start)
            .take_while(|record| record.block == block)
            .count();
        start..start.saturating_add(length)
    }

    fn insert(&mut self, index: usize, record: Record) {
        let length = self.records.len();
        if length == self.records.capacity() {
            // Doubling the capacity would waste a lot of memory
            self.records
                .reserve_exact(length.div_ceil(4).saturating_add(2));
        }
        self.records.insert(index.min(length), record);
    }
}

/// The accesses that can still be part of a race.
#[derive(Debug, Default)]
pub(crate) struct History {
    pages: HashMap<usize, Page>,
}

impl History {
    /// Records an access, and returns the past accesses that it races with.
    pub(crate) fn access(
        &mut self,
        order: &Order,
        strand: Strand,
        access: &Access,
    ) -> Vec<PastAccess> {
        let mut races = Vec::new();
        let end = access.address.saturating_add(access.size);
        let mut start = access.address;
        while start < end {
            let offset = start.checked_rem(BLOCK_SIZE).unwrap_or(0);
            let block = start.saturating_sub(offset);
            let next = block.saturating_add(BLOCK_SIZE).min(end);
            let bytes = byte_mask(offset, next.saturating_sub(start));
            self.access_block(order, strand, access, block, bytes, &mut races);
            if next <= start {
                break; // The end of the address space
            }
            start = next;
        }

        races
    }

    fn access_block(
        &mut self,
        order: &Order,
        strand: Strand,
        access: &Access,
        block: usize,
        bytes: u8,
        races: &mut Vec<PastAccess>,
    ) {
        let current = access.at(order.now(strand));
        let is_write = access.kind == AccessKind::Write;
        let (page, block) = position(block);
        let page = self.pages.entry(page).or_default();
        let range = page.block(block);
        let mut is_recorded = false;
        let mut is_replaced = false;
        for record in page.records.get_mut(range.clone()).unwrap_or_default() {
            let past = record.access();
            if record.bytes & bytes != 0 {
                if order.is_before(past.epoch, strand) {
                    // Whatever races with the old access later also races with this one, so the old one is not needed
                    if is_write || past.kind != AccessKind::Write {
                        record.bytes &= !bytes;
                    }
                } else if (is_write || past.kind == AccessKind::Write) && !races.contains(&past) {
                    races.push(past);
                }
            }

            if past == current && !is_recorded {
                record.bytes |= bytes;
                is_recorded = true;
            }
            is_replaced |= record.bytes == 0;
        }

        if !is_recorded {
            page.insert(range.end, Record::new(&current, block, bytes));
        }
        if is_replaced {
            page.records.retain(|record| record.bytes != 0);
        }
    }

    /// The writes of this address that are not ordered before the strand.
    pub(crate) fn unordered_writes(
        &self,
        order: &Order,
        strand: Strand,
        address: usize,
    ) -> Vec<PastAccess> {
        let bytes = byte_mask(address.checked_rem(BLOCK_SIZE).unwrap_or(0), 1);
        let (page, block) = position(address);
        self.pages
            .get(&page)
            .and_then(|page| page.records.get(page.block(block)))
            .unwrap_or_default()
            .iter()
            .filter(|record| record.bytes & bytes != 0)
            .map(Record::access)
            .filter(|past| past.kind == AccessKind::Write && !order.is_before(past.epoch, strand))
            .collect()
    }

    /// Follows the objects that moved, and forgets those that don't exist anymore.
    pub(crate) fn relocate(&mut self, moves: &Moves) {
        // Most of the memory doesn't change, and the program waits. An object can move to a page that stays here
        let changed: Vec<(usize, Page)> = self
            .pages
            .extract_if(|page, _| !moves.is_unchanged(page.saturating_mul(PAGE_SIZE), PAGE_SIZE))
            .collect();
        // The old pages are freed one by one while the new ones are added
        for (page, old) in changed {
            for records in old
                .records
                .chunk_by(|left, right| left.block == right.block)
            {
                let Some(first) = records.first() else {
                    continue;
                };
                let offset = usize::from(first.block).saturating_mul(BLOCK_SIZE);
                let address = page.saturating_mul(PAGE_SIZE).saturating_add(offset);
                let Some(address) = moves.locate(address) else {
                    continue;
                };
                let (page, block) = position(address);
                let page = self.pages.entry(page).or_default();
                let mut index = page.block(block).end;
                for record in records {
                    page.insert(index, Record { block, ..*record });
                    index = index.saturating_add(1);
                }
            }
        }
    }

    /// Forgets the accesses made before a mark.
    pub(crate) fn forget(&mut self, mark: &Mark) {
        self.pages.retain(|_, page| {
            page.records
                .retain(|record| !mark.covers(record.access().epoch));
            let length = page.records.len();
            if page.records.capacity() > length.saturating_add(length.div_ceil(4)) {
                page.records.shrink_to_fit();
            }
            length != 0
        });
        if self.pages.capacity() > self.pages.len().saturating_mul(4) {
            self.pages.shrink_to_fit();
        }
    }

    /// The number of blocks that are remembered.
    pub(crate) fn block_count(&self) -> usize {
        self.pages
            .values()
            .map(|page| {
                page.records
                    .chunk_by(|left, right| left.block == right.block)
                    .count()
            })
            .sum()
    }
}

/// The page of an address, and the index of its block in this page.
fn position(address: usize) -> (usize, u8) {
    let block = address
        .checked_rem(PAGE_SIZE)
        .and_then(|offset| offset.checked_div(BLOCK_SIZE))
        .and_then(|block| u8::try_from(block).ok());
    (
        address.checked_div(PAGE_SIZE).unwrap_or(0),
        block.unwrap_or(0),
    )
}

/// A bit for each of the `length` bytes from `offset`.
fn byte_mask(offset: usize, length: usize) -> u8 {
    (offset..offset.saturating_add(length))
        .filter_map(|index| u32::try_from(index).ok())
        .filter_map(|index| 1_u8.checked_shl(index))
        .fold(0, |mask, bit| mask | bit)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::core::clock::Forgetting;
    use crate::core::order::{Sync, SyncKind};
    use crate::core::stacks::{Site, Stacks};

    struct Memory {
        order: Order,
        history: History,
        stack: StackId,
    }

    impl Memory {
        fn new() -> Self {
            Self {
                order: Order::default(),
                history: History::default(),
                stack: Stacks::default().add(None, Site(0)),
            }
        }

        fn races(
            &mut self,
            strand: Strand,
            kind: AccessKind,
            address: usize,
            size: usize,
        ) -> usize {
            let access = Access {
                address,
                size,
                kind,
                stack: self.stack,
                origin: 0,
            };
            self.history.access(&self.order, strand, &access).len()
        }
    }

    #[test]
    fn two_strands_race_only_if_one_writes() {
        let mut memory = Memory::new();
        let (first, second) = (memory.order.start(), memory.order.start());
        assert_eq!(memory.races(first, AccessKind::Read, 0x100, 4), 0);
        assert_eq!(memory.races(second, AccessKind::Read, 0x100, 4), 0);
        assert_eq!(memory.races(second, AccessKind::Write, 0x100, 4), 1);
        assert_eq!(memory.races(first, AccessKind::Read, 0x100, 4), 1);
    }

    #[test]
    fn a_byte_does_not_race_with_the_next_one() {
        let mut memory = Memory::new();
        let (first, second) = (memory.order.start(), memory.order.start());
        assert_eq!(memory.races(first, AccessKind::Write, 0x100, 1), 0);
        assert_eq!(memory.races(second, AccessKind::Write, 0x101, 1), 0);
        assert_eq!(memory.races(second, AccessKind::Write, 0x0fc, 5), 1);
    }

    #[test]
    fn a_large_access_covers_all_its_blocks() {
        let mut memory = Memory::new();
        let (first, second) = (memory.order.start(), memory.order.start());
        assert_eq!(memory.races(first, AccessKind::Write, 0x104, 40), 0);
        assert_eq!(memory.races(second, AccessKind::Read, 0x103, 1), 0);
        assert_eq!(memory.races(second, AccessKind::Read, 0x12b, 1), 1);
        assert_eq!(memory.races(second, AccessKind::Read, 0x12c, 1), 0);
    }

    #[test]
    fn a_lock_orders_the_accesses() {
        let mut memory = Memory::new();
        let (first, second) = (memory.order.start(), memory.order.start());
        let lock = Sync {
            kind: SyncKind::Lock,
            address: 0x200,
        };
        assert_eq!(memory.races(first, AccessKind::Write, 0x100, 4), 0);
        memory.order.release(first, lock);
        memory.order.acquire(second, lock);
        assert_eq!(memory.races(second, AccessKind::Write, 0x100, 4), 0);
        assert_eq!(memory.races(first, AccessKind::Write, 0x100, 4), 1);
    }

    #[test]
    fn an_object_that_moves_keeps_its_history_and_its_old_address_is_new() {
        let mut memory = Memory::new();
        let (first, second) = (memory.order.start(), memory.order.start());
        memory.races(first, AccessKind::Write, 0x1008, 4);
        memory.races(first, AccessKind::Write, 0x1028, 4);

        let mut moves = Moves::default();
        moves.collect(0x1000, 0x1000);
        moves.keep(0x1020, 0x1000, 0x20);
        moves.prepare();
        memory.history.relocate(&moves);

        assert_eq!(memory.history.block_count(), 1);
        assert_eq!(memory.races(second, AccessKind::Write, 0x1028, 4), 0);
        assert_eq!(memory.races(second, AccessKind::Write, 0x1008, 4), 1);
    }

    #[test]
    fn a_record_is_small() {
        assert_eq!(size_of::<Record>(), 24);
    }

    #[test]
    fn the_blocks_of_a_page_are_independent() {
        let mut memory = Memory::new();
        let (first, second) = (memory.order.start(), memory.order.start());
        // In an order that is not the one of the addresses, and across two pages
        for address in [0x1f8, 0x100, 0x200, 0x180, 0x108] {
            assert_eq!(memory.races(first, AccessKind::Write, address, 8), 0);
            assert_eq!(memory.races(first, AccessKind::Read, address, 8), 0);
        }
        assert_eq!(memory.history.block_count(), 5);
        for address in [0x108, 0x100, 0x180, 0x200, 0x1f8] {
            assert_eq!(memory.races(second, AccessKind::Read, address, 8), 1);
        }
        assert_eq!(memory.races(second, AccessKind::Write, 0x110, 8), 0);
    }

    #[test]
    fn only_the_accesses_before_the_mark_are_forgotten() {
        let mut memory = Memory::new();
        let (first, second) = (memory.order.start(), memory.order.start());
        memory.races(first, AccessKind::Write, 0x100, 4);
        memory.races(first, AccessKind::Write, 0x108, 4);
        let mark = memory.order.mark();
        memory.races(first, AccessKind::Write, 0x108, 4);
        memory.races(first, AccessKind::Write, 0x110, 4);

        memory.history.forget(&mark);
        memory.order.forget_finished(&mut Forgetting::new(&mark));

        assert_eq!(memory.history.block_count(), 2);
        assert_eq!(memory.races(second, AccessKind::Write, 0x100, 4), 0);
        assert_eq!(memory.races(second, AccessKind::Write, 0x108, 4), 1);
        assert_eq!(memory.races(second, AccessKind::Write, 0x110, 4), 1);
    }

    #[test]
    fn an_object_can_move_to_a_page_that_stays() {
        let mut memory = Memory::new();
        let (first, second) = (memory.order.start(), memory.order.start());
        for address in [0x1000, 0x1020, 0x1210, 0x1230] {
            memory.races(first, AccessKind::Write, address, 8);
        }

        let mut moves = Moves::default();
        moves.collect(0x1200, 0x100);
        moves.keep(0x1210, 0x1010, 8);
        moves.prepare();
        memory.history.relocate(&moves);

        assert_eq!(memory.history.block_count(), 3);
        for (address, races) in [
            (0x1000, 1),
            (0x1010, 1),
            (0x1020, 1),
            (0x1210, 0),
            (0x1230, 0),
        ] {
            assert_eq!(
                memory.races(second, AccessKind::Write, address, 8),
                races,
                "{address:#x}"
            );
        }
    }

    #[test]
    fn forgetting_frees_the_memory_of_the_pages_that_remain() {
        let mut memory = Memory::new();
        let strand = memory.order.start();
        for block in 0..32 {
            memory.races(strand, AccessKind::Write, 0x1000 + block * 8, 8);
        }
        let mark = memory.order.mark();
        memory.races(strand, AccessKind::Write, 0x1000, 8);
        memory.history.forget(&mark);

        assert_eq!(memory.history.block_count(), 1);
        let page = memory.history.pages.values().next().unwrap();
        assert!(page.records.capacity() < 8, "{}", page.records.capacity());
    }
}
