//! What the detector does when the runtime calls it.

use std::ffi::c_void;
use std::hash::{BuildHasher as _, RandomState};
use std::sync::OnceLock;

use crate::clr::com::{ComRef, Hresult, UnknownVtable};
use crate::clr::info::{
    DISABLE_ALL_NGEN_IMAGES, IID_PROFILER_INFO5, Info, InfoVtable, MODULE_DYNAMIC, MODULE_RESOURCE,
    MONITOR_EXCEPTIONS, MONITOR_GC, MONITOR_JIT_COMPILATION, MONITOR_MODULE_LOADS,
};
use crate::clr::object::HEADER_SIZE;
use crate::log::{self, Object};
use crate::settings::{self, Mode, Settings};
use crate::{detector, rewriter};

/// The versions of .NET whose known methods were checked.
const SUPPORTED_VERSIONS: [u16; 2] = [10, 11];

/// The number of sizes compared with those of the runtime at each collection.
const CHECKED_SIZES: usize = 16;

#[derive(Debug)]
struct Profiler {
    info: Info,
    settings: Settings,
}

static PROFILER: OnceLock<Profiler> = OnceLock::new();

/// The runtime loads the detector.
///
/// # Safety
///
/// The argument must be null or an object that implements `ICorProfilerInfo`.
pub(crate) unsafe extern "system" fn initialize(_: *mut c_void, info: *mut c_void) -> Hresult {
    // Without a log, the process that started this one sees that the detector didn't answer
    if settings::log_path().is_none_or(|path| log::open(&path).is_err()) {
        return Hresult::FAIL;
    }

    let result = Settings::read().and_then(|settings| {
        // SAFETY: guaranteed by the caller.
        unsafe { start(info, settings) }
    });
    match result {
        Ok(()) => Hresult::OK,
        Err(message) => {
            log::write(&Object::new("error").string("message", &message));
            Hresult::FAIL
        }
    }
}

/// # Safety
///
/// The pointer must be null or an object that implements `ICorProfilerInfo`.
unsafe fn start(info: *mut c_void, settings: Settings) -> Result<(), String> {
    // SAFETY: guaranteed by the caller. The runtime keeps the object until the end of the process.
    let unknown =
        unsafe { ComRef::<UnknownVtable>::new(info) }.ok_or("the runtime gave no information")?;
    // SAFETY: this is the identifier of the interface.
    let info = unsafe { unknown.query::<InfoVtable>(&IID_PROFILER_INFO5) }
        .map_err(|error| format!("ICorProfilerInfo5 is not available: {error}"))?;
    let version = info
        .runtime_version()
        .map_err(|error| format!("the version of .NET is unknown: {error}"))?;
    if !SUPPORTED_VERSIONS.contains(&version) {
        return Err(format!("this version of .NET is not supported: {version}"));
    }

    let events = match settings.mode {
        Mode::Probe => MONITOR_MODULE_LOADS,
        // MONITOR_GC also disables the concurrent collections, so nothing moves while the program runs
        Mode::Race => {
            MONITOR_MODULE_LOADS
                | MONITOR_JIT_COMPILATION
                | MONITOR_EXCEPTIONS
                | MONITOR_GC
                | DISABLE_ALL_NGEN_IMAGES
        }
    };
    info.set_event_mask(events, 0)
        .map_err(|error| format!("the runtime refused the events: {error}"))?;
    detector::lock().limit_memory(settings.memory);
    rewriter::select(settings.patterns.clone());
    if settings.deadlocks {
        detector::lock().follow_locks();
    }
    if settings.trace {
        detector::lock().trace_orders();
    }
    let mut ready = Object::new("ready");
    if settings.delay {
        let seed = settings.seed.unwrap_or_else(random_seed);
        detector::delay(seed, settings.trace);
        ready = ready.number("seed", seed);
    }

    PROFILER.get_or_init(|| Profiler { info, settings });
    log::write(
        &ready
            .number("version", crate::probe::VERSION)
            .number("process", std::process::id())
            .number("runtime", version)
            .string("system", std::env::consts::OS)
            .string("architecture", std::env::consts::ARCH),
    );
    Ok(())
}

/// A number that is different each time, and short enough to be typed again.
fn random_seed() -> u64 {
    RandomState::new().hash_one(0) >> 32
}

pub(crate) extern "system" fn shutdown(_: *mut c_void) -> Hresult {
    detector::lock().finish();
    Hresult::OK
}

pub(crate) extern "system" fn module_load_finished(
    _: *mut c_void,
    module: usize,
    status: Hresult,
) -> Hresult {
    if let Some(profiler) = PROFILER.get()
        && status.check().is_ok()
        && let Ok(module_info) = profiler.info.module(module)
        && module_info.flags & (MODULE_DYNAMIC | MODULE_RESOURCE) == 0
    {
        rewriter::rewrite_module(profiler.info, module, module_info.path, &profiler.settings);
    }

    Hresult::OK
}

/// The runtime needs the map of a rewritten method before it is compiled, to keep the lines of the stack traces.
pub(crate) extern "system" fn jit_compilation_started(
    _: *mut c_void,
    function: usize,
    _is_safe_to_block: i32,
) -> Hresult {
    if let Some(profiler) = PROFILER.get()
        && let Ok((module, token)) = profiler.info.function(function)
        && let Some(map) = rewriter::take_offsets(module, token)
    {
        profiler.info.set_offsets(function, &map);
    }

    Hresult::OK
}

/// # Safety
///
/// The result must be a valid address.
pub(crate) unsafe extern "system" fn jit_inlining(
    _: *mut c_void,
    _caller: usize,
    callee: usize,
    should_inline: *mut i32,
) -> Hresult {
    if hooked_method(callee).is_some() {
        // SAFETY: guaranteed by the caller.
        unsafe { *should_inline = 0 };
    }

    Hresult::OK
}

/// The index of a function in the detector, if it has its own frame.
fn hooked_method(function: usize) -> Option<u32> {
    let (module, token) = PROFILER.get()?.info.function(function).ok()?;
    rewriter::hooked_method(module, token)
}

pub(crate) extern "system" fn exception_unwind_function_enter(
    _: *mut c_void,
    function: usize,
) -> Hresult {
    detector::start_unwinding(hooked_method(function));
    Hresult::OK
}

pub(crate) extern "system" fn exception_unwind_function_leave(_: *mut c_void) -> Hresult {
    detector::finish_unwinding();
    Hresult::OK
}

/// # Safety
///
/// The list must have `count` values, one for each generation.
pub(crate) unsafe extern "system" fn garbage_collection_started(
    _: *mut c_void,
    count: i32,
    collected: *const i32,
    _reason: u32,
) -> Hresult {
    // SAFETY: guaranteed by the caller.
    let collected = unsafe { list(collected, count.cast_unsigned()) };
    let ranges = PROFILER
        .get()
        .and_then(|profiler| profiler.info.generation_ranges().ok())
        .unwrap_or_default();
    let ranges = ranges.into_iter().filter_map(|range| {
        let generation = usize::try_from(range.generation).ok()?;
        (*collected.get(generation)? != 0)
            .then_some((range.start, range.reserved.max(range.length)))
    });
    detector::lock().start_collection(ranges);
    Hresult::OK
}

/// # Safety
///
/// Each list must have `count` values.
pub(crate) unsafe extern "system" fn moved_references(
    _: *mut c_void,
    count: u32,
    old: *const usize,
    new: *const usize,
    lengths: *const usize,
) -> Hresult {
    // SAFETY: guaranteed by the caller.
    let old = unsafe { list(old, count) };
    // SAFETY: same as above.
    let new = unsafe { list(new, count) };
    // SAFETY: same as above.
    let lengths = unsafe { list(lengths, count) };
    let mut detector = detector::lock();
    for ((old, new), length) in old.iter().zip(new).zip(lengths) {
        detector.keep(*old, *new, *length);
    }

    Hresult::OK
}

/// # Safety
///
/// Each list must have `count` values.
pub(crate) unsafe extern "system" fn surviving_references(
    this: *mut c_void,
    count: u32,
    starts: *const usize,
    lengths: *const usize,
) -> Hresult {
    // SAFETY: guaranteed by the caller. These objects stay where they are.
    unsafe { moved_references(this, count, starts, starts, lengths) }
}

pub(crate) extern "system" fn garbage_collection_finished(_: *mut c_void) -> Hresult {
    if let Some(profiler) = PROFILER.get() {
        detector::lock().finish_collection(profiler.settings.gc);
        let objects = detector::lock().published_objects();
        if let Some((_, length)) = objects.iter().take(CHECKED_SIZES).find(|(object, length)| {
            // SAFETY: the objects that don't exist anymore were just forgotten.
            let size = unsafe { profiler.info.object_size(*object) };
            size != Ok(length.saturating_add(HEADER_SIZE))
        }) {
            let message = format!("the size of an object is not the expected one: {length}");
            log::write(&Object::new("error").string("message", &message));
        }
    }

    Hresult::OK
}

/// A list given by the runtime.
///
/// # Safety
///
/// The pointer must be null, or an array of `count` values that lives as long as the result.
unsafe fn list<'a, T>(values: *const T, count: u32) -> &'a [T] {
    let count = usize::try_from(count).unwrap_or(0);
    if values.is_null() {
        return &[];
    }

    // SAFETY: guaranteed by the caller.
    unsafe { std::slice::from_raw_parts(values, count) }
}
