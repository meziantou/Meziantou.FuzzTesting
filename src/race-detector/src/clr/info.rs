//! `ICorProfilerInfo`: what a profiler can ask to the runtime.

use std::ffi::c_void;

use super::com::{ComRef, Guid, Hresult, UNKNOWN_SLOTS, UnknownVtable, narrow, size_of_buffer};
use crate::platform::allocate_for_runtime;

use super::metadata::{
    EmitVtable, IID_METADATA_EMIT, IID_METADATA_IMPORT2, ImportVtable, Metadata,
};

pub(crate) const IID_PROFILER_INFO5: Guid = Guid(
    0x0760_2928,
    0xCE38,
    0x4B83,
    [0x81, 0xE7, 0x74, 0xAD, 0xAF, 0x78, 0x12, 0x14],
);

/// The module is created at run time by the program.
pub(crate) const MODULE_DYNAMIC: u32 = 0x4;
/// The module only contains resources.
pub(crate) const MODULE_RESOURCE: u32 = 0x10;

pub(crate) const MONITOR_MODULE_LOADS: u32 = 0x4;
pub(crate) const MONITOR_JIT_COMPILATION: u32 = 0x20;
pub(crate) const MONITOR_EXCEPTIONS: u32 = 0x40;
pub(crate) const MONITOR_GC: u32 = 0x80;
pub(crate) const DISABLE_ALL_NGEN_IMAGES: u32 = 0x8000_0000;

/// Opens the metadata for reading and writing.
const OPEN_READ_WRITE: u32 = 1;

/// A range of memory of the garbage collector.
#[derive(Clone, Copy, Debug, Default)]
#[repr(C)]
pub(crate) struct GenerationRange {
    pub(crate) generation: u32,
    pub(crate) start: usize,
    pub(crate) length: usize,
    pub(crate) reserved: usize,
}

/// An instruction in the original method, and in the new one.
#[derive(Clone, Copy, Debug)]
#[repr(C)]
struct OffsetMap {
    old: u32,
    new: u32,
    is_accurate: i32,
}

/// A module, a function… They are only meaningful for the runtime.
pub(crate) type Id = usize;

/// `ICorProfilerInfo` to `ICorProfilerInfo5`. The functions that are not used are only counted.
#[derive(Debug)]
#[repr(C)]
pub(crate) struct InfoVtable {
    unknown: UnknownVtable,
    skipped_3: [usize; 12],
    get_function_info:
        unsafe extern "system" fn(*mut c_void, Id, *mut Id, *mut Id, *mut u32) -> Hresult,
    skipped_16: [usize; 5],
    get_module_metadata:
        unsafe extern "system" fn(*mut c_void, Id, u32, *const Guid, *mut *mut c_void) -> Hresult,
    get_il_function_body:
        unsafe extern "system" fn(*mut c_void, Id, u32, *mut *const u8, *mut u32) -> Hresult,
    get_il_function_body_allocator:
        unsafe extern "system" fn(*mut c_void, Id, *mut *mut c_void) -> Hresult,
    set_il_function_body: unsafe extern "system" fn(*mut c_void, Id, u32, *const u8) -> Hresult,
    skipped_25: [usize; 4],
    set_il_instrumented_code_map:
        unsafe extern "system" fn(*mut c_void, Id, i32, u32, *mut OffsetMap) -> Hresult,
    skipped_30: [usize; 24],
    get_generation_bounds:
        unsafe extern "system" fn(*mut c_void, u32, *mut u32, *mut GenerationRange) -> Hresult,
    skipped_55: [usize; 12],
    get_runtime_information: unsafe extern "system" fn(
        *mut c_void,
        *mut u16,
        *mut u32,
        *mut u16,
        *mut u16,
        *mut u16,
        *mut u16,
        u32,
        *mut u32,
        *mut u16,
    ) -> Hresult,
    skipped_68: [usize; 2],
    get_module_info2: unsafe extern "system" fn(
        *mut c_void,
        Id,
        *mut *const u8,
        u32,
        *mut u32,
        *mut u16,
        *mut Id,
        *mut u32,
    ) -> Hresult,
    skipped_71: [usize; 9],
    get_object_size2: unsafe extern "system" fn(*mut c_void, usize, *mut usize) -> Hresult,
    skipped_81: [usize; 1],
    set_event_mask2: unsafe extern "system" fn(*mut c_void, u32, u32) -> Hresult,
}

/// `IMethodMalloc`: gives the memory of the new methods.
#[derive(Debug)]
#[repr(C)]
struct AllocatorVtable {
    unknown: UnknownVtable,
    alloc: unsafe extern "system" fn(*mut c_void, u32) -> *mut u8,
}

const _: () = {
    const SLOT: usize = size_of::<usize>();
    assert!(size_of::<UnknownVtable>() == UNKNOWN_SLOTS * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, get_function_info) == 15 * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, get_module_metadata) == 21 * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, set_il_function_body) == 24 * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, set_il_instrumented_code_map) == 29 * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, get_generation_bounds) == 54 * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, get_runtime_information) == 67 * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, get_module_info2) == 70 * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, get_object_size2) == 80 * SLOT);
    assert!(std::mem::offset_of!(InfoVtable, set_event_mask2) == 82 * SLOT);
};

pub(crate) type Info = ComRef<InfoVtable>;

/// The path of a module, and its flags.
#[derive(Debug)]
pub(crate) struct ModuleInfo {
    pub(crate) path: String,
    pub(crate) flags: u32,
}

impl Info {
    pub(crate) fn set_event_mask(&self, low: u32, high: u32) -> Result<(), Hresult> {
        // SAFETY: the interface is valid.
        unsafe { (self.vtable().set_event_mask2)(self.this(), low, high) }.check()
    }

    /// The major version of .NET.
    pub(crate) fn runtime_version(&self) -> Result<u16, Hresult> {
        let mut major = 0;
        let none = std::ptr::null_mut;
        // SAFETY: the results that are not needed can be null.
        unsafe {
            (self.vtable().get_runtime_information)(
                self.this(),
                none(),
                std::ptr::null_mut(),
                &raw mut major,
                none(),
                none(),
                none(),
                0,
                std::ptr::null_mut(),
                none(),
            )
        }
        .check()?;
        Ok(major)
    }

    /// The module and the token of a function.
    pub(crate) fn function(&self, function: Id) -> Result<(Id, u32), Hresult> {
        let (mut class, mut module, mut token) = (0, 0, 0);
        // SAFETY: the arguments are valid for the duration of the call.
        unsafe {
            (self.vtable().get_function_info)(
                self.this(),
                function,
                &raw mut class,
                &raw mut module,
                &raw mut token,
            )
        }
        .check()?;
        Ok((module, token))
    }

    pub(crate) fn module(&self, module: Id) -> Result<ModuleInfo, Hresult> {
        let mut name = [0_u16; 4096];
        let (mut address, mut length, mut assembly, mut flags) = (std::ptr::null(), 0, 0, 0);
        // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the buffer.
        unsafe {
            (self.vtable().get_module_info2)(
                self.this(),
                module,
                &raw mut address,
                size_of_buffer(&name),
                &raw mut length,
                name.as_mut_ptr(),
                &raw mut assembly,
                &raw mut flags,
            )
        }
        .check()?;
        Ok(ModuleInfo {
            path: narrow(&name, length),
            flags,
        })
    }

    pub(crate) fn metadata(&self, module: Id) -> Result<Metadata, Hresult> {
        let open = |iid: &Guid| {
            let mut result = std::ptr::null_mut();
            // SAFETY: the arguments are valid for the duration of the call.
            unsafe {
                (self.vtable().get_module_metadata)(
                    self.this(),
                    module,
                    OPEN_READ_WRITE,
                    iid,
                    &raw mut result,
                )
            }
            .check()
            .map(|()| result)
        };
        let import = open(&IID_METADATA_IMPORT2)?;
        let emit = open(&IID_METADATA_EMIT)?;
        // SAFETY: the runtime gave this interface for its identifier, and it is never released.
        let import = unsafe { ComRef::<ImportVtable>::new(import) };
        // SAFETY: same as above.
        let emit = unsafe { ComRef::<EmitVtable>::new(emit) };
        import
            .zip(emit)
            .map(|(import, emit)| Metadata::new(import, emit))
            .ok_or(Hresult::FAIL)
    }

    /// A copy of the body of a method.
    pub(crate) fn il_body(&self, module: Id, method: u32) -> Result<Vec<u8>, Hresult> {
        let (mut body, mut size) = (std::ptr::null(), 0);
        // SAFETY: the arguments are valid for the duration of the call.
        unsafe {
            (self.vtable().get_il_function_body)(
                self.this(),
                module,
                method,
                &raw mut body,
                &raw mut size,
            )
        }
        .check()?;
        // SAFETY: the runtime gave the address and the size of the body, which lives as long as the module.
        Ok(unsafe { super::com::copy_bytes(body, size) })
    }

    /// Replaces the body of a method, which must not be compiled yet.
    pub(crate) fn set_il_body(&self, module: Id, method: u32, body: &[u8]) -> Result<(), Hresult> {
        let mut allocator = std::ptr::null_mut();
        // SAFETY: the arguments are valid for the duration of the call.
        unsafe {
            (self.vtable().get_il_function_body_allocator)(self.this(), module, &raw mut allocator)
        }
        .check()?;
        // SAFETY: the runtime gave this interface, and it is never released.
        let allocator =
            unsafe { ComRef::<AllocatorVtable>::new(allocator) }.ok_or(Hresult::FAIL)?;
        // SAFETY: the interface is valid.
        let memory = unsafe { (allocator.vtable().alloc)(allocator.this(), size_of_buffer(body)) };
        if memory.is_null() {
            return Err(Hresult::FAIL);
        }

        // SAFETY: the memory was just allocated with this size, so nothing else uses it.
        unsafe { std::ptr::copy_nonoverlapping(body.as_ptr(), memory, body.len()) };
        // SAFETY: the body is complete, and its memory belongs to the runtime.
        unsafe { (self.vtable().set_il_function_body)(self.this(), module, method, memory) }.check()
    }

    /// Tells where the instructions of a rewritten method were. Without it, only the lines of the stack traces are
    /// wrong, so an error is ignored.
    pub(crate) fn set_offsets(&self, function: Id, offsets: &[(u32, u32)]) {
        let map: Vec<OffsetMap> = offsets
            .iter()
            .map(|(old, new)| OffsetMap {
                old: *old,
                new: *new,
                is_accurate: 1,
            })
            .collect();
        let memory = allocate_for_runtime(size_of_val(map.as_slice())).cast::<OffsetMap>();
        if memory.is_null() {
            return;
        }

        // SAFETY: the memory was just allocated with this size, so nothing else uses it.
        unsafe { std::ptr::copy_nonoverlapping(map.as_ptr(), memory, map.len()) };
        // SAFETY: the map is complete, and its memory now belongs to the runtime.
        unsafe {
            (self.vtable().set_il_instrumented_code_map)(
                self.this(),
                function,
                1,
                size_of_buffer(&map),
                memory,
            )
        }
        .check()
        .ok();
    }

    /// The ranges of memory of the garbage collector.
    pub(crate) fn generation_ranges(&self) -> Result<Vec<GenerationRange>, Hresult> {
        let mut ranges = vec![GenerationRange::default(); 64];
        loop {
            let mut count = 0;
            // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the buffer.
            unsafe {
                (self.vtable().get_generation_bounds)(
                    self.this(),
                    size_of_buffer(&ranges),
                    &raw mut count,
                    ranges.as_mut_ptr(),
                )
            }
            .check()?;
            let count = usize::try_from(count).unwrap_or(0);
            let is_complete = count <= ranges.len();
            ranges.resize(count, GenerationRange::default());
            if is_complete {
                return Ok(ranges);
            }
        }
    }

    /// The size of an object, with its header. Only works during a callback.
    ///
    /// # Safety
    ///
    /// The address must be the one of an object.
    pub(crate) unsafe fn object_size(&self, object: usize) -> Result<usize, Hresult> {
        let mut size = 0;
        // SAFETY: the caller guarantees that the object exists, and the other arguments are valid.
        unsafe { (self.vtable().get_object_size2)(self.this(), object, &raw mut size) }.check()?;
        Ok(size)
    }
}
