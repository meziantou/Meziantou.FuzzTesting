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
/// The type contains references. Where they are is described before the type (`gcdesc.h`).
const HAS_REFERENCES: u32 = 0x0100_0000;

/// A group of references that follow each other in an object.
#[derive(Clone, Copy, Debug)]
#[repr(C)]
struct Series {
    /// The size of the group, without the one of the object
    size: usize,
    /// From the address of the object
    start: usize,
}

/// The part of the size that is before the address of an object.
pub(crate) const HEADER_SIZE: usize = size_of::<usize>();

/// An empty string would be smaller, but the garbage collector needs this size to replace a freed object.
const MINIMUM_SIZE: usize = 3 * size_of::<usize>();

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

    size.max(MINIMUM_SIZE).saturating_sub(HEADER_SIZE)
}

/// What the values of a type contain.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Content {
    /// Nothing to follow
    Numbers,
    /// The value is a reference
    Reference,
    /// The value is a structure with references, which are described by this type
    Structure(usize),
}

/// Tells what a value contains, from the same value converted to an object, or from an array of the same type when this
/// gives null. Without any of them, there is nothing to follow.
///
/// # Safety
///
/// `value` must be the address of a value of `size` bytes, `described` the address of an object or zero, and no collection
/// must be able to start.
pub(crate) unsafe fn content_of(value: usize, size: usize, described: usize) -> Content {
    if described == 0 {
        return Content::Numbers;
    }

    let first = if size == size_of::<usize>() {
        let value: *const usize = std::ptr::with_exposed_provenance(value);
        // SAFETY: guaranteed by the caller.
        Some(unsafe { value.read_unaligned() })
    } else {
        None
    };
    if first == Some(described) {
        return Content::Reference;
    }

    let start: *const usize = std::ptr::with_exposed_provenance(described);
    // SAFETY: an object starts with the address of its type.
    let address = unsafe { start.read() };
    let method_table: *const MethodTable = std::ptr::with_exposed_provenance(address);
    // SAFETY: a type exists as long as its objects.
    let flags = unsafe { method_table.read() }.flags;
    if flags & HAS_REFERENCES == 0 {
        return Content::Numbers;
    }
    if flags & HAS_COMPONENTS == 0 {
        return Content::Structure(address);
    }

    // The elements of an array of structures are described in another way, with a negative number
    // SAFETY: the type contains references, so this number is before it.
    let is_array_of_references = unsafe { series_count(address) } > 0;
    if first == Some(0) && is_array_of_references {
        Content::Reference
    } else {
        Content::Numbers
    }
}

/// # Safety
///
/// The address must be the one of a type that contains references.
const unsafe fn series_count(method_table: usize) -> isize {
    let count: *const isize =
        std::ptr::with_exposed_provenance(method_table.saturating_sub(size_of::<isize>()));
    // SAFETY: guaranteed by the caller.
    unsafe { count.read() }
}

/// The references in a structure: where each one is, and its object. The absent ones are not given.
///
/// # Safety
///
/// `value` must be the address of a structure of `size` bytes, whose type was given by `content_of`, and no collection must
/// be able to start.
pub(crate) unsafe fn references(
    value: usize,
    size: usize,
    method_table: usize,
) -> Vec<(usize, usize)> {
    const SLOT: usize = size_of::<usize>();

    let description: *const MethodTable = std::ptr::with_exposed_provenance(method_table);
    // SAFETY: the type of a value exists as long as the value.
    let base_size = usize::try_from(unsafe { description.read() }.base_size).unwrap_or(0);
    // The object has a header and the address of its type before the value. A `Nullable<T>` is converted to an object
    // that only contains its value, which is at its end
    let content = base_size.saturating_sub(SLOT.saturating_mul(2));
    let shift = size.saturating_sub(content);
    // SAFETY: the type contains references.
    let count = usize::try_from(unsafe { series_count(method_table) }).unwrap_or(0);
    let mut result = Vec::new();
    for index in 1..=count {
        let distance = SLOT.saturating_add(index.saturating_mul(size_of::<Series>()));
        let series: *const Series =
            std::ptr::with_exposed_provenance(method_table.saturating_sub(distance));
        // SAFETY: the groups are before their number.
        let series = unsafe { series.read() };
        let start = series.start.saturating_sub(SLOT).saturating_add(shift);
        let length = series.size.wrapping_add(base_size);
        for offset in (start..start.saturating_add(length)).step_by(SLOT) {
            if offset.saturating_add(SLOT) > size {
                break;
            }
            let reference: *const usize =
                std::ptr::with_exposed_provenance(value.saturating_add(offset));
            // SAFETY: the reference is in the structure.
            let object = unsafe { reference.read_unaligned() };
            if object != 0 {
                result.push((offset, object));
            }
        }
    }

    result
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

#[cfg(test)]
mod tests {
    use super::*;

    /// What is before a type with two groups of references, and the type.
    #[repr(C)]
    struct Type {
        series: [Series; 2],
        count: isize,
        method_table: MethodTable,
    }

    /// A structure of 40 bytes: a reference, a number, two references and a number.
    const fn structure() -> Type {
        const BASE_SIZE: u32 = 56;
        const fn series(start: usize, length: usize) -> Series {
            Series {
                start,
                size: length.wrapping_sub(56),
            }
        }
        Type {
            series: [series(24, 16), series(8, 8)],
            count: 2,
            method_table: MethodTable {
                flags: HAS_REFERENCES,
                base_size: BASE_SIZE,
            },
        }
    }

    fn address<T>(value: &T) -> usize {
        std::ptr::from_ref(value).expose_provenance()
    }

    #[test]
    fn the_references_of_a_structure_are_found() {
        let description = structure();
        let method_table = address(&description).strict_add(40);
        assert_eq!(method_table, address(&description.method_table));
        let boxed = [method_table, 0xA, 1, 0, 0xB, 2];
        let value = [0xA_usize, 1, 0, 0xB, 2];
        // SAFETY: the addresses are the ones of the variables above.
        let content = unsafe { content_of(address(&value), 40, address(&boxed)) };
        assert_eq!(content, Content::Structure(method_table));
        // SAFETY: same as above.
        let found = unsafe { references(address(&value), 40, method_table) };
        assert_eq!(found, [(0, 0xA), (24, 0xB)]);

        // The same structure in a `Nullable<T>`
        let value = [1_usize, 0xA, 1, 0xC, 0xB, 2];
        // SAFETY: same as above.
        let found = unsafe { references(address(&value), 48, method_table) };
        assert_eq!(found, [(8, 0xA), (24, 0xC), (32, 0xB)]);
    }

    #[test]
    fn null_is_a_reference_when_an_array_says_so() {
        let array = |count, flags| {
            let mut description = structure();
            description.count = count;
            description.method_table.flags = flags | HAS_COMPONENTS | 8;
            description
        };
        for (description, expected) in [
            (array(1, HAS_REFERENCES), Content::Reference),
            (array(-1, HAS_REFERENCES), Content::Numbers),
            (array(1, 0), Content::Numbers),
        ] {
            let object = [address(&description).strict_add(40), 0];
            // SAFETY: the addresses are the ones of the variables above.
            let content = unsafe { content_of(address(&0_usize), 8, address(&object)) };
            assert_eq!(content, expected);
        }
    }

    #[test]
    fn a_string_has_a_minimum_size() {
        let description = MethodTable {
            flags: HAS_COMPONENTS | 2,
            base_size: 22,
        };
        for (characters, length) in [(0, 16), (1, 16), (4, 22)] {
            let object = [address(&description), characters];
            // SAFETY: the object is the variable above.
            assert_eq!(unsafe { content_length(address(&object)) }, length);
        }
    }

    #[test]
    fn a_reference_is_its_own_object() {
        let value = address(&0xA_usize);
        for (described, expected) in [(0xA, Content::Reference), (0, Content::Numbers)] {
            // SAFETY: the object is not read, as it is absent or the same as the value.
            let content = unsafe { content_of(value, 8, described) };
            assert_eq!(content, expected);
        }
    }
}
