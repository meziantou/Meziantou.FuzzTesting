//! The parts of COM that the runtime uses on all the platforms.

use std::ffi::c_void;
use std::ptr::NonNull;

/// The result of a call. Negative for an error.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(transparent)]
pub(crate) struct Hresult(i32);

impl Hresult {
    pub(crate) const OK: Self = Self(0);
    pub(crate) const FALSE: Self = Self(1);
    pub(crate) const NO_INTERFACE: Self = Self(0x8000_4002_u32.cast_signed());
    pub(crate) const FAIL: Self = Self(0x8000_4005_u32.cast_signed());
    pub(crate) const CLASS_NOT_AVAILABLE: Self = Self(0x8004_0111_u32.cast_signed());

    pub(crate) const fn check(self) -> Result<(), Self> {
        if self.0 < 0 { Err(self) } else { Ok(()) }
    }
}

impl std::fmt::Display for Hresult {
    fn fmt(&self, formatter: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(formatter, "0x{:08X}", self.0)
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(C)]
pub(crate) struct Guid(
    pub(crate) u32,
    pub(crate) u16,
    pub(crate) u16,
    pub(crate) [u8; 8],
);

pub(crate) const IID_UNKNOWN: Guid = Guid(0, 0, 0, [0xC0, 0, 0, 0, 0, 0, 0, 0x46]);
pub(crate) const IID_CLASS_FACTORY: Guid = Guid(1, 0, 0, [0xC0, 0, 0, 0, 0, 0, 0, 0x46]);

/// What a pointer to an interface points to.
#[derive(Debug)]
#[repr(C)]
pub(crate) struct Interface<V: 'static> {
    pub(crate) vtable: &'static V,
}

/// The start of all the interfaces.
#[derive(Debug)]
#[repr(C)]
pub(crate) struct UnknownVtable {
    pub(crate) query_interface:
        unsafe extern "system" fn(*mut c_void, *const Guid, *mut *mut c_void) -> Hresult,
    pub(crate) add_ref: unsafe extern "system" fn(*mut c_void) -> u32,
    pub(crate) release: unsafe extern "system" fn(*mut c_void) -> u32,
}

/// The number of entries of `UnknownVtable`, for the interfaces that skip them.
pub(crate) const UNKNOWN_SLOTS: usize = 3;

/// An object of the runtime. `V` is the table of its functions.
///
/// The reference is never released: these objects live as long as the process or the module.
#[derive(Debug)]
pub(crate) struct ComRef<V: 'static>(NonNull<Interface<V>>);

impl<V> Clone for ComRef<V> {
    fn clone(&self) -> Self {
        *self
    }
}

impl<V> Copy for ComRef<V> {}

// SAFETY: the interfaces of the profiling API and of the metadata can be used from any thread.
unsafe impl<V> Send for ComRef<V> {}

// SAFETY: same as above.
unsafe impl<V> Sync for ComRef<V> {}

impl<V> ComRef<V> {
    /// # Safety
    ///
    /// The pointer must be null, or an interface with this table of functions that is never released.
    pub(crate) const unsafe fn new(pointer: *mut c_void) -> Option<Self> {
        match NonNull::new(pointer) {
            Some(pointer) => Some(Self(pointer.cast())),
            None => None,
        }
    }

    pub(crate) const fn vtable(self) -> &'static V {
        // SAFETY: guaranteed by the caller of `new`.
        let interface = unsafe { self.0.as_ref() };
        interface.vtable
    }

    pub(crate) const fn this(self) -> *mut c_void {
        self.0.as_ptr().cast()
    }

    /// Asks an object for another of its interfaces.
    ///
    /// # Safety
    ///
    /// `T` must be the table of functions of the interface `iid`.
    pub(crate) unsafe fn query<T>(&self, iid: &Guid) -> Result<ComRef<T>, Hresult> {
        // SAFETY: all the interfaces start with the functions of `IUnknown`.
        let unknown = unsafe { self.0.cast::<Interface<UnknownVtable>>().as_ref() };
        let mut result = std::ptr::null_mut();
        // SAFETY: the arguments are valid for the duration of the call.
        unsafe { (unknown.vtable.query_interface)(self.this(), iid, &raw mut result) }.check()?;
        // SAFETY: the object gave this interface, and the reference is never released.
        unsafe { ComRef::new(result) }.ok_or(Hresult::FAIL)
    }
}

/// Converts a string to what the runtime uses, with the final zero.
pub(crate) fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain([0]).collect()
}

/// Converts a string of the runtime, whose length includes the final zero.
pub(crate) fn narrow(buffer: &[u16], length: u32) -> String {
    let length = usize::try_from(length).unwrap_or(0).saturating_sub(1);
    String::from_utf16_lossy(buffer.get(..length).unwrap_or(buffer))
}

/// The size of a buffer, as the runtime wants it.
pub(crate) fn size_of_buffer<T>(buffer: &[T]) -> u32 {
    u32::try_from(buffer.len()).unwrap_or(u32::MAX)
}

/// Copies the bytes that the runtime gives with a pointer and a size.
///
/// # Safety
///
/// The pointer must be null, or valid for reading this number of bytes.
pub(crate) unsafe fn copy_bytes(pointer: *const u8, length: u32) -> Vec<u8> {
    let length = usize::try_from(length).unwrap_or(0);
    if pointer.is_null() {
        return Vec::new();
    }

    // SAFETY: guaranteed by the caller.
    unsafe { std::slice::from_raw_parts(pointer, length) }.to_vec()
}
