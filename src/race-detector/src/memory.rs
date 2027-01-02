//! The memory that the detector itself uses. The one of the program is not counted.

use std::alloc::{GlobalAlloc, Layout, System};
use std::sync::atomic::{AtomicUsize, Ordering};

static USED: AtomicUsize = AtomicUsize::new(0);
static HIGHEST: AtomicUsize = AtomicUsize::new(0);

/// The allocator of the system, which also counts the bytes.
struct Counting;

#[global_allocator]
static ALLOCATOR: Counting = Counting;

/// The number of bytes allocated now.
pub(crate) fn used() -> usize {
    USED.load(Ordering::Relaxed)
}

/// The highest number of bytes allocated so far.
pub(crate) fn highest() -> usize {
    HIGHEST.load(Ordering::Relaxed)
}

fn add(size: usize) {
    let used = USED.fetch_add(size, Ordering::Relaxed).saturating_add(size);
    if used > HIGHEST.load(Ordering::Relaxed) {
        HIGHEST.fetch_max(used, Ordering::Relaxed);
    }
}

fn remove(size: usize) {
    USED.fetch_sub(size, Ordering::Relaxed);
}

// SAFETY: each method only forwards its arguments to the allocator of the system, and gives its result
unsafe impl GlobalAlloc for Counting {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        // SAFETY: the caller follows the rules of this method, which are the same
        let result = unsafe { System.alloc(layout) };
        if !result.is_null() {
            add(layout.size());
        }
        result
    }

    unsafe fn alloc_zeroed(&self, layout: Layout) -> *mut u8 {
        // SAFETY: the caller follows the rules of this method, which are the same
        let result = unsafe { System.alloc_zeroed(layout) };
        if !result.is_null() {
            add(layout.size());
        }
        result
    }

    unsafe fn dealloc(&self, pointer: *mut u8, layout: Layout) {
        // SAFETY: the pointer comes from the methods above, so from the same allocator with the same layout
        unsafe { System.dealloc(pointer, layout) };
        remove(layout.size());
    }

    unsafe fn realloc(&self, pointer: *mut u8, layout: Layout, size: usize) -> *mut u8 {
        // SAFETY: the pointer comes from the methods above, so from the same allocator with the same layout
        let result = unsafe { System.realloc(pointer, layout, size) };
        if !result.is_null() {
            add(size);
            remove(layout.size());
        }
        result
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_large_allocation_is_counted() {
        // The other tests run at the same time, and use much less
        const SIZE: usize = 1 << 30;
        let block: Vec<u8> = Vec::with_capacity(SIZE);
        assert!(used() >= SIZE);
        drop(block);
        assert!(used() < SIZE);
        assert!(highest() >= SIZE);
    }
}
