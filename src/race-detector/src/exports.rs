//! The functions that the runtime looks for in the library.

use std::ffi::c_void;

use crate::clr::callback;
use crate::clr::com::{Guid, Hresult, IID_CLASS_FACTORY, IID_UNKNOWN, Interface, UnknownVtable};

/// The value of `CORECLR_PROFILER`: `{65CDE301-BC68-4514-BE29-81B5C6FCAED4}`.
const CLASS: Guid = Guid(
    0x65CD_E301,
    0xBC68,
    0x4514,
    [0xBE, 0x29, 0x81, 0xB5, 0xC6, 0xFC, 0xAE, 0xD4],
);

/// `IClassFactory`
#[repr(C)]
struct FactoryVtable {
    unknown: UnknownVtable,
    create_instance: unsafe extern "system" fn(
        *mut c_void,
        *mut c_void,
        *const Guid,
        *mut *mut c_void,
    ) -> Hresult,
    lock_server: extern "system" fn(*mut c_void, i32) -> Hresult,
}

static FACTORY: Interface<FactoryVtable> = Interface {
    vtable: &FactoryVtable {
        unknown: UnknownVtable {
            query_interface,
            add_ref: add_or_release,
            release: add_or_release,
        },
        create_instance,
        lock_server,
    },
};

unsafe extern "system" fn query_interface(
    this: *mut c_void,
    iid: *const Guid,
    result: *mut *mut c_void,
) -> Hresult {
    // SAFETY: the runtime gives a valid identifier.
    let iid = unsafe { *iid };
    let is_known = iid == IID_UNKNOWN || iid == IID_CLASS_FACTORY;
    // SAFETY: the runtime gives a valid place for the result.
    unsafe { *result = if is_known { this } else { std::ptr::null_mut() } };
    if is_known {
        Hresult::OK
    } else {
        Hresult::NO_INTERFACE
    }
}

/// The object is static, so the references are not counted.
const extern "system" fn add_or_release(_: *mut c_void) -> u32 {
    1
}

unsafe extern "system" fn create_instance(
    _: *mut c_void,
    _outer: *mut c_void,
    iid: *const Guid,
    result: *mut *mut c_void,
) -> Hresult {
    // SAFETY: the object is valid, and all the interfaces start with the functions of `IUnknown`.
    let Some(callback) =
        (unsafe { crate::clr::com::ComRef::<UnknownVtable>::new(callback::instance()) })
    else {
        return Hresult::FAIL;
    };
    // SAFETY: the runtime gives a valid identifier, and a valid place for the result.
    unsafe { (callback.vtable().query_interface)(callback.this(), iid, result) }
}

const extern "system" fn lock_server(_: *mut c_void, _lock: i32) -> Hresult {
    Hresult::OK
}

/// Gives the object that creates the profiler.
///
/// # Safety
///
/// Called by the runtime, with valid identifiers and a valid place for the result.
#[expect(
    unreachable_pub,
    reason = "exported for the runtime, not for other crates"
)]
// SAFETY: no other function of the process that loads the library by its path has to have this name.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllGetClassObject(
    class: *const Guid,
    iid: *const Guid,
    result: *mut *mut c_void,
) -> Hresult {
    // SAFETY: guaranteed by the caller.
    if unsafe { *class } != CLASS {
        return Hresult::CLASS_NOT_AVAILABLE;
    }

    let factory = (&raw const FACTORY).cast_mut().cast();
    // SAFETY: guaranteed by the caller.
    unsafe { query_interface(factory, iid, result) }
}

/// The library is never unloaded: managed code has its addresses.
#[expect(
    unreachable_pub,
    reason = "exported for the runtime, not for other crates"
)]
// SAFETY: same as above.
#[unsafe(no_mangle)]
pub const extern "system" fn DllCanUnloadNow() -> Hresult {
    Hresult::FALSE
}
