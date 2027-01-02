//! `ICorProfilerCallback`: what the runtime tells to a profiler.

use std::ffi::c_void;

use super::com::{Guid, Hresult, IID_UNKNOWN, Interface, UnknownVtable};
use crate::profiler;

const IID_CALLBACKS: [Guid; 11] = [
    guid(0x176F_BED1, 0xA55C, 0x4796, 0x98CA_A9DA_0EF8_83E7),
    guid(0x8A8C_C829, 0xCCF2, 0x49FE, 0xBBAE_0F02_2228_071A),
    guid(0x4FD2_ED52, 0x7731, 0x4B8D, 0x9469_03D2_CC30_86C5),
    guid(0x7B63_B2E3, 0x107D, 0x4D48, 0xB2F6_F61E_2294_70D2),
    guid(0x8DFB_A405, 0x8C9F, 0x45F8, 0xBFFA_83B1_4CEF_78B5),
    guid(0xFC13_DF4B, 0x4448, 0x4F4F, 0x950C_BA8D_19D0_0C36),
    guid(0xF76A_2DBA, 0x1D52, 0x4539, 0x866C_2AA5_18F9_EFC3),
    guid(0x5BED_9B15, 0xC079, 0x4D47, 0xBFE2_215A_140C_07E0),
    guid(0x2758_3EC3, 0xC8F5, 0x482F, 0x8052_194B_8CE4_705A),
    guid(0xCEC5_B60E, 0xC69C, 0x495F, 0x87F6_84D2_8EE1_6FFB),
    guid(0x4235_0846, 0xAAED, 0x47F7, 0xB128_FD0C_9888_1CDE),
];

const fn guid(first: u32, second: u16, third: u16, last: u64) -> Guid {
    Guid(first, second, third, last.to_be_bytes())
}

/// The object given to the runtime. It has no state: everything is in `profiler`.
static CALLBACK: Interface<CallbackVtable> = Interface { vtable: &VTABLE };

/// The pointer to give to the runtime.
pub(crate) fn instance() -> *mut c_void {
    (&raw const CALLBACK).cast_mut().cast()
}

unsafe extern "system" fn query_interface(
    this: *mut c_void,
    iid: *const Guid,
    result: *mut *mut c_void,
) -> Hresult {
    // SAFETY: the runtime gives a valid identifier.
    let iid = unsafe { *iid };
    let is_known = iid == IID_UNKNOWN || IID_CALLBACKS.contains(&iid);
    let object = if is_known { this } else { std::ptr::null_mut() };
    // SAFETY: the runtime gives a valid place for the result.
    unsafe { *result = object };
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

/// Declares the functions in the order of the interface. Those without a handler do nothing.
macro_rules! callbacks {
    ($($name:ident($($argument:ty),*) $(=> $handler:path)?;)*) => {
        #[repr(C)]
        struct CallbackVtable {
            unknown: UnknownVtable,
            $($name: unsafe extern "system" fn(*mut c_void $(, $argument)*) -> Hresult,)*
        }

        static VTABLE: CallbackVtable = CallbackVtable {
            unknown: UnknownVtable {
                query_interface,
                add_ref: add_or_release,
                release: add_or_release,
            },
            $($name: callbacks!(@function ($($argument),*) $($handler)?),)*
        };
    };
    (@function ($($argument:ty),*)) => {{
        const extern "system" fn ignore(_: *mut c_void $(, _: $argument)*) -> Hresult {
            Hresult::OK
        }
        ignore
    }};
    (@function ($($argument:ty),*) $handler:path) => {
        $handler
    };
}

type Ids = *const usize;
type Text = *const u16;
type Pointer = *mut c_void;

callbacks! {
    // ICorProfilerCallback
    initialize(Pointer) => profiler::initialize;
    shutdown() => profiler::shutdown;
    app_domain_creation_started(usize);
    app_domain_creation_finished(usize, Hresult);
    app_domain_shutdown_started(usize);
    app_domain_shutdown_finished(usize, Hresult);
    assembly_load_started(usize);
    assembly_load_finished(usize, Hresult);
    assembly_unload_started(usize);
    assembly_unload_finished(usize, Hresult);
    module_load_started(usize);
    module_load_finished(usize, Hresult) => profiler::module_load_finished;
    module_unload_started(usize);
    module_unload_finished(usize, Hresult);
    module_attached_to_assembly(usize, usize);
    class_load_started(usize);
    class_load_finished(usize, Hresult);
    class_unload_started(usize);
    class_unload_finished(usize, Hresult);
    function_unload_started(usize);
    jit_compilation_started(usize, i32) => profiler::jit_compilation_started;
    jit_compilation_finished(usize, Hresult, i32);
    jit_cached_function_search_started(usize, *mut i32);
    jit_cached_function_search_finished(usize, u32);
    jit_function_pitched(usize);
    jit_inlining(usize, usize, *mut i32) => profiler::jit_inlining;
    thread_created(usize);
    thread_destroyed(usize);
    thread_assigned_to_os_thread(usize, u32);
    remoting_client_invocation_started();
    remoting_client_sending_message(*const Guid, i32);
    remoting_client_receiving_reply(*const Guid, i32);
    remoting_client_invocation_finished();
    remoting_server_receiving_message(*const Guid, i32);
    remoting_server_invocation_started();
    remoting_server_invocation_returned();
    remoting_server_sending_reply(*const Guid, i32);
    unmanaged_to_managed_transition(usize, u32);
    managed_to_unmanaged_transition(usize, u32);
    runtime_suspend_started(u32);
    runtime_suspend_finished();
    runtime_suspend_aborted();
    runtime_resume_started();
    runtime_resume_finished();
    runtime_thread_suspended(usize);
    runtime_thread_resumed(usize);
    moved_references(u32, Ids, Ids, *const u32);
    object_allocated(usize, usize);
    objects_allocated_by_class(u32, Ids, *const u32);
    object_references(usize, usize, u32, Ids);
    root_references(u32, Ids);
    exception_thrown(usize);
    exception_search_function_enter(usize);
    exception_search_function_leave();
    exception_search_filter_enter(usize);
    exception_search_filter_leave();
    exception_search_catcher_found(usize);
    exception_os_handler_enter(usize);
    exception_os_handler_leave(usize);
    exception_unwind_function_enter(usize) => profiler::exception_unwind_function_enter;
    exception_unwind_function_leave() => profiler::exception_unwind_function_leave;
    exception_unwind_finally_enter(usize);
    exception_unwind_finally_leave();
    exception_catcher_enter(usize, usize);
    exception_catcher_leave();
    com_classic_vtable_created(usize, *const Guid, Pointer, u32);
    com_classic_vtable_destroyed(usize, *const Guid, Pointer);
    exception_clr_catcher_found();
    exception_clr_catcher_execute();
    // ICorProfilerCallback2
    thread_name_changed(usize, u32, Text);
    garbage_collection_started(i32, *const i32, u32) => profiler::garbage_collection_started;
    surviving_references(u32, Ids, *const u32);
    garbage_collection_finished() => profiler::garbage_collection_finished;
    finalizeable_object_queued(u32, usize);
    root_references2(u32, Ids, *const u32, *const u32, Ids);
    handle_created(usize, usize);
    handle_destroyed(usize);
    // ICorProfilerCallback3
    initialize_for_attach(Pointer, Pointer, u32);
    profiler_attach_complete();
    profiler_detach_succeeded();
    // ICorProfilerCallback4
    rejit_compilation_started(usize, usize, i32);
    get_rejit_parameters(usize, u32, Pointer);
    rejit_compilation_finished(usize, usize, Hresult, i32);
    rejit_error(usize, u32, usize, Hresult);
    moved_references2(u32, Ids, Ids, Ids) => profiler::moved_references;
    surviving_references2(u32, Ids, Ids) => profiler::surviving_references;
    // ICorProfilerCallback5
    conditional_weak_table_element_references(u32, Ids, Ids, Ids);
    // ICorProfilerCallback6
    get_assembly_references(Text, Pointer);
    // ICorProfilerCallback7
    module_in_memory_symbols_updated(usize);
    // ICorProfilerCallback8
    dynamic_method_jit_compilation_started(usize, i32, *const u8, u32);
    dynamic_method_jit_compilation_finished(usize, Hresult, i32);
    // ICorProfilerCallback9
    dynamic_method_unloaded(usize);
    // ICorProfilerCallback10
    event_pipe_event_delivered(
        usize, u32, u32, u32, *const u8, u32, *const u8, *const Guid, *const Guid, usize, u32, Ids
    );
    event_pipe_provider_created(usize);
    // ICorProfilerCallback11
    load_as_notification_only(*mut i32);
}

/// 98 functions, as in `corprof.idl`.
const _: () = assert!(size_of::<CallbackVtable>() == 98 * size_of::<usize>());
