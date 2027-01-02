//! The header of the objects.
//!
//! The runtime refuses to give the size of an object to a hook, as it is not called from a callback. So it is read in the
//! same place as the garbage collector does (`gcenv.object.h`). Each collection compares the sizes with those of the
//! runtime, which accepts to give them at that time.

/// The start of the description of a type.
#[derive(Clone, Copy, Debug)]
#[repr(C)]
struct MethodTable {
    /// The size of a component is in the lower half, when there is one
    flags: u32,
    base_size: u32,
}

/// The type has elements, whose size is in the flags.
const HAS_COMPONENTS: u32 = 0x8000_0000;
const COMPONENT_SIZE: u32 = 0xFFFF;

/// The part of the size that is before the address of an object.
pub(crate) const HEADER_SIZE: usize = size_of::<usize>();

/// The number of bytes from the address of an object to its end.
///
/// # Safety
///
/// The address must be the one of an object, and no collection must be able to start.
pub(crate) unsafe fn content_length(object: usize) -> usize {
    let start: *const *const MethodTable = std::ptr::with_exposed_provenance(object);
    // SAFETY: an object starts with the address of its type.
    let method_table = unsafe { start.read() };
    // SAFETY: a type exists as long as its objects.
    let method_table = unsafe { method_table.read() };
    let mut size = usize::try_from(method_table.base_size).unwrap_or(0);
    if method_table.flags & HAS_COMPONENTS != 0 {
        let count: *const u32 =
            std::ptr::with_exposed_provenance(object.saturating_add(size_of::<usize>()));
        // SAFETY: the number of components comes after the address of the type.
        let count = unsafe { count.read() };
        let count = usize::try_from(count).unwrap_or(0);
        let component = usize::try_from(method_table.flags & COMPONENT_SIZE).unwrap_or(0);
        size = size.saturating_add(count.saturating_mul(component));
    }

    size.saturating_sub(HEADER_SIZE)
}

/// The number that a `SafeHandle` protects, which is its first field.
///
/// # Safety
///
/// The address must be the one of a `SafeHandle`, and no collection must be able to start.
pub(crate) const unsafe fn handle_value(object: usize) -> usize {
    let value: *const usize =
        std::ptr::with_exposed_provenance(object.saturating_add(size_of::<usize>()));
    // SAFETY: the fields come after the address of the type, and the runtime puts the largest ones first.
    unsafe { value.read() }
}

/// The characters of a string.
///
/// # Safety
///
/// The address must be the one of a string, and no collection must be able to start as long as the result is used.
pub(crate) unsafe fn characters<'a>(object: usize) -> &'a [u16] {
    let length: *const u32 =
        std::ptr::with_exposed_provenance(object.saturating_add(size_of::<usize>()));
    // SAFETY: the length comes after the address of the type.
    let count = usize::try_from(unsafe { length.read() }).unwrap_or(0);
    // SAFETY: the characters come after the length, in the same object.
    unsafe { std::slice::from_raw_parts(length.wrapping_add(1).cast(), count) }
}
