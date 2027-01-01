//! The few functions needed from the system, declared by hand.

use std::ffi::c_void;

/// The lowest and the highest address of the stack of the current thread.
#[derive(Clone, Copy, Debug)]
pub(crate) struct StackRange {
    low: usize,
    high: usize,
}

impl StackRange {
    pub(crate) fn contains(self, address: usize) -> bool {
        (self.low..self.high).contains(&address)
    }

    /// The range of the current thread. It is empty when the system doesn't give it.
    pub(crate) fn current() -> Self {
        current().unwrap_or(Self { low: 0, high: 0 })
    }
}

#[cfg(target_os = "macos")]
fn current() -> Option<StackRange> {
    unsafe extern "C" {
        safe fn pthread_self() -> usize;
        fn pthread_get_stackaddr_np(thread: usize) -> usize;
        fn pthread_get_stacksize_np(thread: usize) -> usize;
    }

    let thread = pthread_self();
    // SAFETY: the thread is the current one, so it exists.
    let high = unsafe { pthread_get_stackaddr_np(thread) };
    // SAFETY: same as above.
    let size = unsafe { pthread_get_stacksize_np(thread) };
    Some(StackRange {
        low: high.checked_sub(size)?,
        high,
    })
}

#[cfg(target_os = "linux")]
fn current() -> Option<StackRange> {
    use std::mem::MaybeUninit;

    /// Larger than `pthread_attr_t` of glibc and musl, which is 56 or 64 bytes
    #[repr(C, align(16))]
    struct Attributes([u8; 128]);

    unsafe extern "C" {
        safe fn pthread_self() -> usize;
        fn pthread_getattr_np(thread: usize, attributes: *mut Attributes) -> i32;
        fn pthread_attr_getstack(
            attributes: *const Attributes,
            address: *mut usize,
            size: *mut usize,
        ) -> i32;
        fn pthread_attr_destroy(attributes: *mut Attributes) -> i32;
    }

    let mut attributes = MaybeUninit::<Attributes>::zeroed();
    // SAFETY: the thread is the current one, and the buffer is large enough.
    if unsafe { pthread_getattr_np(pthread_self(), attributes.as_mut_ptr()) } != 0 {
        return None;
    }

    let (mut low, mut size) = (0, 0);
    // SAFETY: the attributes were initialized by the previous call.
    let result = unsafe { pthread_attr_getstack(attributes.as_ptr(), &raw mut low, &raw mut size) };
    // SAFETY: same as above, and they are not used after.
    unsafe { pthread_attr_destroy(attributes.as_mut_ptr()) };
    (result == 0).then_some(StackRange {
        low,
        high: low.checked_add(size)?,
    })
}

#[cfg(target_os = "windows")]
#[expect(
    clippy::unnecessary_wraps,
    reason = "the function can fail on the other systems"
)]
fn current() -> Option<StackRange> {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetCurrentThreadStackLimits(low: *mut usize, high: *mut usize);
    }

    let (mut low, mut high) = (0, 0);
    // SAFETY: the arguments are valid for the duration of the call.
    unsafe { GetCurrentThreadStackLimits(&raw mut low, &raw mut high) };
    Some(StackRange { low, high })
}

/// Allocates memory that the runtime will free, or returns null. It is `CoTaskMemAlloc`, which is `malloc` in the
/// versions of .NET for the other systems than Windows.
pub(crate) fn allocate_for_runtime(size: usize) -> *mut c_void {
    #[cfg(target_os = "windows")]
    #[link(name = "ole32")]
    unsafe extern "system" {
        #[link_name = "CoTaskMemAlloc"]
        fn allocate(size: usize) -> *mut c_void;
    }
    #[cfg(not(target_os = "windows"))]
    unsafe extern "C" {
        #[link_name = "malloc"]
        fn allocate(size: usize) -> *mut c_void;
    }

    // SAFETY: any size is valid.
    unsafe { allocate(size) }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_local_variable_is_on_the_stack() {
        let check = || {
            let local = 0_u32;
            let on_heap = Box::new(0_u32);
            let range = StackRange::current();
            assert!(range.contains((&raw const local).addr()));
            assert!(!range.contains((&raw const *on_heap).addr()));
        };
        check();
        std::thread::spawn(check).join().unwrap();
    }
}
