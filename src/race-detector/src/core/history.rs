//! The history of the memory: who accessed each byte, and when.

use std::collections::HashMap;

use super::clock::{Epoch, Strand};
use super::moves::Moves;
use super::order::Order;
use super::stacks::StackId;

/// The accesses are grouped by blocks of this size. The objects of .NET are aligned on it, so a block never contains
/// parts of two objects, and moves as a whole.
const BLOCK_SIZE: usize = 8;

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

#[derive(Clone, Copy, Debug)]
struct Record {
    access: PastAccess,
    /// A bit for each byte of the block
    bytes: u8,
}

/// The accesses that can still be part of a race.
#[derive(Debug, Default)]
pub(crate) struct History {
    blocks: HashMap<usize, Vec<Record>>,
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
        let records = self.blocks.entry(block).or_default();
        for record in records.iter_mut() {
            let past = record.access;
            let is_write = access.kind == AccessKind::Write;
            if record.bytes & bytes == 0 {
                continue;
            }

            if order.is_before(past.epoch, strand) {
                // Whatever races with the old access later also races with this one, so the old one is not needed
                if is_write || past.kind != AccessKind::Write {
                    record.bytes &= !bytes;
                }
            } else if (is_write || past.kind == AccessKind::Write) && !races.contains(&past) {
                races.push(past);
            }
        }

        records.retain(|record| record.bytes != 0);
        match records.iter_mut().find(|record| record.access == current) {
            Some(record) => record.bytes |= bytes,
            None => records.push(Record {
                access: current,
                bytes,
            }),
        }
    }

    /// The writes of this address that are not ordered before the strand.
    pub(crate) fn unordered_writes(
        &self,
        order: &Order,
        strand: Strand,
        address: usize,
    ) -> Vec<PastAccess> {
        let offset = address.checked_rem(BLOCK_SIZE).unwrap_or(0);
        let records = self.blocks.get(&address.saturating_sub(offset));
        let bytes = byte_mask(offset, 1);
        records
            .into_iter()
            .flatten()
            .filter(|record| record.bytes & bytes != 0)
            .map(|record| record.access)
            .filter(|past| past.kind == AccessKind::Write && !order.is_before(past.epoch, strand))
            .collect()
    }

    /// Follows the objects that moved, and forgets those that don't exist anymore.
    pub(crate) fn relocate(&mut self, moves: &Moves) {
        self.blocks = std::mem::take(&mut self.blocks)
            .into_iter()
            .filter_map(|(block, records)| moves.locate(block).map(|block| (block, records)))
            .collect();
    }

    /// The number of blocks that are remembered.
    pub(crate) fn block_count(&self) -> usize {
        self.blocks.len()
    }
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
}
