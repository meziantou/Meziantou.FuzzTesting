//! The few functions needed from the system, declared by hand.

use std::ffi::c_void;

/// The highest address of the stack of a thread. The stack grows down, so the code that runs uses what is below it.
#[derive(Clone, Copy, Debug)]
pub(crate) struct StackEnd(usize);

impl StackEnd {
    /// The one of the current thread. It is zero when the system doesn't give it.
    pub(crate) fn current() -> Self {
        Self(current().unwrap_or(0))
    }

    /// Whether the address is in the part of the stack that the callers of this function use. Must be called by the
    /// thread of the stack.
    pub(crate) fn is_used(self, address: usize) -> bool {
        (position()..self.0).contains(&address)
    }
}

/// An address in the frame of the caller, or below it.
#[inline(never)]
fn position() -> usize {
    let local = std::hint::black_box(0_u8);
    (&raw const local).addr()
}

#[cfg(target_os = "macos")]
#[expect(
    clippy::unnecessary_wraps,
    reason = "the function can fail on the other systems"
)]
fn current() -> Option<usize> {
    unsafe extern "C" {
        safe fn pthread_self() -> usize;
        fn pthread_get_stackaddr_np(thread: usize) -> usize;
    }

    // SAFETY: the thread is the current one, so it exists.
    Some(unsafe { pthread_get_stackaddr_np(pthread_self()) })
}

#[cfg(target_os = "linux")]
fn current() -> Option<usize> {
    use std::fs;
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

    // `pthread_getattr_np` must not be called on the main thread. To find the size of its stack, musl calls `mremap` on
    // each page until one is not mapped, which damages the other mappings when nothing separates them from the stack.
    if is_main_thread(fs::read_link("/proc/thread-self").ok()?.to_str()?) {
        return mapping_end(&fs::read_to_string("/proc/self/maps").ok()?, position());
    }

    let mut attributes = MaybeUninit::<Attributes>::zeroed();
    // SAFETY: the thread is the current one, and the buffer is large enough.
    if unsafe { pthread_getattr_np(pthread_self(), attributes.as_mut_ptr()) } != 0 {
        return None;
    }

    let (mut low, mut size) = (0_usize, 0);
    // SAFETY: the attributes were initialized by the previous call.
    let result = unsafe { pthread_attr_getstack(attributes.as_ptr(), &raw mut low, &raw mut size) };
    // SAFETY: same as above, and they are not used after.
    unsafe { pthread_attr_destroy(attributes.as_mut_ptr()) };
    (result == 0).then(|| low.checked_add(size))?
}

/// The link is `<process>/task/<thread>`, and the main thread has the number of the process.
#[cfg(any(target_os = "linux", test))]
fn is_main_thread(link: &str) -> bool {
    link.split_once("/task/")
        .is_some_and(|(process, thread)| process == thread)
}

/// The end of the mapping that contains the address, in the format of `/proc/self/maps`.
#[cfg(any(target_os = "linux", test))]
fn mapping_end(maps: &str, address: usize) -> Option<usize> {
    maps.lines().find_map(|line| {
        let (start, end) = line.split_once(' ')?.0.split_once('-')?;
        let start = usize::from_str_radix(start, 16).ok()?;
        let end = usize::from_str_radix(end, 16).ok()?;
        (start..end).contains(&address).then_some(end)
    })
}

#[cfg(target_os = "windows")]
#[expect(
    clippy::unnecessary_wraps,
    reason = "the function can fail on the other systems"
)]
fn current() -> Option<usize> {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetCurrentThreadStackLimits(low: *mut usize, high: *mut usize);
    }

    let (mut low, mut high) = (0, 0);
    // SAFETY: the arguments are valid for the duration of the call.
    unsafe { GetCurrentThreadStackLimits(&raw mut low, &raw mut high) };
    Some(high)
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
            let stack = StackEnd::current();
            assert!(stack.is_used((&raw const local).addr()));
            assert!(!stack.is_used((&raw const *on_heap).addr()));
        };
        check();
        std::thread::spawn(check).join().unwrap();
    }

    #[test]
    fn the_main_thread_has_the_number_of_the_process() {
        assert!(is_main_thread("12/task/12"));
        assert!(!is_main_thread("12/task/13"));
        assert!(!is_main_thread("other"));
    }

    #[test]
    fn the_end_of_the_stack_is_the_end_of_its_mapping() {
        let maps = "7f0000000000-7f0000001000 r-xp 00000000 00:3f 539 /lib/libc.so\n\
                    7ffc00000000-7ffc00021000 rw-p 00000000 00:00 0 [stack]\n";
        assert_eq!(mapping_end(maps, 0x7ffc_0002_0ff8), Some(0x7ffc_0002_1000));
        assert_eq!(mapping_end(maps, 0x7ffc_0002_1000), None);
    }
}
