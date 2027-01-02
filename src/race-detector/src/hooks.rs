//! The functions called by the rewritten methods.
//!
//! They are called with the convention of managed code, which is the one of C on all the supported platforms for
//! arguments that fit in registers. The runtime doesn't know that the thread left managed code: a garbage collection
//! waits for the end of the hook, so the addresses received stay valid. In return, a hook must be short, and must
//! never call the runtime.

use std::cell::Cell;

use crate::channel::{Channel, Channels};
use crate::clr::object::{
    Content, characters, content_length, content_of, handle_value, references,
};
use crate::core::delays::Place;
use crate::core::history::AccessKind;
use crate::core::order::{Sync, SyncKind};
use crate::core::stacks::Site;
use crate::detector::{self, FIRST_VALID_ADDRESS, Target, Value};
use crate::il::signature::{BYREF, I4, I8, NATIVE_INT, OBJECT, TypeSig, U1};

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) enum Hook {
    Enter,
    Leave,
    Visit,
    Read,
    Write,
    /// An atomic operation that changes a number
    Update,
    /// Creates, reads or changes a collection of .NET
    UseCollection,
    /// Reads or writes a reference to an object
    ReadReference,
    WriteReference,
    /// Looks at a value that can be a reference, or contain some. The next hook uses the answer
    ObserveValue,
    /// After an atomic operation that gives a reference, or a read that is not checked
    ObtainReference,
    AtomicAcquire,
    AtomicRelease,
    /// After the read of a read-only field, which can give a lock
    NameObject,
    /// Before a thread waits for a lock. A negative time limit is no limit
    LockRequest,
    LockAcquire,
    LockRelease,
    WriteLockRequest,
    WaitHandleRequest,
    /// The same for a `SemaphoreSlim`
    SemaphoreRequest,
    SemaphoreAcquire,
    SemaphoreRelease,
    /// After the creation of an object that can be a lock
    MutexCreate,
    SemaphoreCreate,
    SlimSemaphoreCreate,
    /// Around `Monitor.Wait`
    MonitorSuspend,
    MonitorResume,
    MonitorPulse,
    /// At the start of a thread, with its `Thread`
    RunThread,
    /// Around the wait for the end of a task or of a thread
    Block,
    Unblock,
    ReadLockAcquire,
    ReadLockRelease,
    WriteLockAcquire,
    WriteLockRelease,
    UpgradeableLockAcquire,
    UpgradeableLockRelease,
    HandoffAcquire,
    HandoffRelease,
    WaitHandleAcquire,
    WaitHandleRelease,
    /// After a wait for several handles
    WaitHandlesAcquire,
    AnyWaitHandleRelease,
    RegisteredWaitAcquire,
    /// After the end of the previous callbacks of a timer
    CallbacksAcquire,
    CallbacksRelease,
    /// The content of an object is given to who takes the object, but the strands are not ordered
    ContentAcquire,
    ContentRelease,
    StartWork,
    /// Starts a strand that is only ordered after the callbacks of a timer
    StartNotification,
    EndWork,
    EnterService,
    LeaveService,
    /// Around the tasks that a scheduler runs itself
    EnterScheduler,
    LeaveScheduler,
    /// After a library created a collection that it keeps for itself
    IgnoreCollection,
    /// Before the access to a static field, whose address proves that the static constructor ran
    StaticFieldAcquire,
    StaticConstructorAcquire,
    StaticConstructorRelease,
    EnterSynchronized,
    LeaveSynchronized,
    EnterStaticSynchronized,
    LeaveStaticSynchronized,
    /// Before the use of data that belongs to the current thread
    UseThreadData,
    /// Before data is sent by a `SafeSocketHandle`
    SocketRelease,
    /// After a `SafeSocketHandle` received data
    SocketAcquire,
    /// At the end of an asynchronous operation of a `SafeSocketHandle`, which can be a reception
    SocketOperationAcquire,
    /// Before a file is written, and after it is read. The file is given by its path
    FileRelease,
    FileAcquire,
    /// The same for what has no identity
    SharedChannelRelease,
    SharedChannelAcquire,
    /// Waits for a short random time. Unlike the others, it lets a collection run
    Delay,
}

impl Hook {
    /// The address of the function.
    #[expect(
        clippy::as_conversions,
        reason = "there is no other way to get the address of a function"
    )]
    pub(crate) fn address(self) -> usize {
        match self {
            Self::Enter => enter as *const (),
            Self::NameObject => name_object as *const (),
            Self::LockRequest => lock_request as *const (),
            Self::WriteLockRequest => write_lock_request as *const (),
            Self::WaitHandleRequest => wait_handle_request as *const (),
            Self::SemaphoreRequest => semaphore_request as *const (),
            Self::SemaphoreAcquire => semaphore_acquire as *const (),
            Self::SemaphoreRelease => semaphore_release as *const (),
            Self::MutexCreate => mutex_create as *const (),
            Self::SemaphoreCreate => semaphore_create as *const (),
            Self::SlimSemaphoreCreate => slim_semaphore_create as *const (),
            Self::MonitorSuspend => monitor_suspend as *const (),
            Self::MonitorResume => monitor_resume as *const (),
            Self::MonitorPulse => monitor_pulse as *const (),
            Self::RunThread => run_thread as *const (),
            Self::Block => block as *const (),
            Self::Unblock => unblock as *const (),
            Self::Leave => leave as *const (),
            Self::Visit => visit as *const (),
            Self::Read => read as *const (),
            Self::Write => write as *const (),
            Self::Update => update as *const (),
            Self::UseCollection => use_collection as *const (),
            Self::ReadReference => read_reference as *const (),
            Self::WriteReference => write_reference as *const (),
            Self::ObserveValue => observe_value as *const (),
            Self::ObtainReference => obtain_reference as *const (),
            Self::AtomicAcquire => atomic_acquire as *const (),
            Self::AtomicRelease => atomic_release as *const (),
            Self::LockAcquire => lock_acquire as *const (),
            Self::LockRelease => lock_release as *const (),
            Self::ReadLockAcquire => read_lock_acquire as *const (),
            Self::ReadLockRelease => read_lock_release as *const (),
            Self::WriteLockAcquire => write_lock_acquire as *const (),
            Self::WriteLockRelease => write_lock_release as *const (),
            Self::UpgradeableLockAcquire => upgradeable_lock_acquire as *const (),
            Self::UpgradeableLockRelease => upgradeable_lock_release as *const (),
            Self::HandoffAcquire => handoff_acquire as *const (),
            Self::HandoffRelease => handoff_release as *const (),
            Self::WaitHandleAcquire => wait_handle_acquire as *const (),
            Self::WaitHandleRelease => wait_handle_release as *const (),
            Self::WaitHandlesAcquire => wait_handles_acquire as *const (),
            Self::AnyWaitHandleRelease => any_wait_handle_release as *const (),
            Self::RegisteredWaitAcquire => registered_wait_acquire as *const (),
            Self::CallbacksAcquire => callbacks_acquire as *const (),
            Self::CallbacksRelease => callbacks_release as *const (),
            Self::ContentAcquire => content_acquire as *const (),
            Self::ContentRelease => content_release as *const (),
            Self::StartWork => start_work as *const (),
            Self::StartNotification => start_notification as *const (),
            Self::EndWork => end_work as *const (),
            Self::EnterService => enter_service as *const (),
            Self::LeaveService => leave_service as *const (),
            Self::EnterScheduler => enter_scheduler as *const (),
            Self::LeaveScheduler => leave_scheduler as *const (),
            Self::IgnoreCollection => ignore_collection as *const (),
            Self::StaticFieldAcquire => static_field_acquire as *const (),
            Self::StaticConstructorAcquire => static_constructor_acquire as *const (),
            Self::StaticConstructorRelease => static_constructor_release as *const (),
            Self::EnterSynchronized => enter_synchronized as *const (),
            Self::LeaveSynchronized => leave_synchronized as *const (),
            Self::EnterStaticSynchronized => enter_static_synchronized as *const (),
            Self::LeaveStaticSynchronized => leave_static_synchronized as *const (),
            Self::UseThreadData => use_thread_data as *const (),
            Self::SocketRelease => socket_release as *const (),
            Self::SocketAcquire => socket_acquire as *const (),
            Self::SocketOperationAcquire => socket_operation_acquire as *const (),
            Self::FileRelease => file_release as *const (),
            Self::FileAcquire => file_acquire as *const (),
            Self::SharedChannelRelease => shared_channel_release as *const (),
            Self::SharedChannelAcquire => shared_channel_acquire as *const (),
            Self::Delay => delay as *const (),
        }
        .expose_provenance()
    }

    /// Whether the thread leaves managed code during the hook, so that it can wait without blocking a collection.
    pub(crate) const fn is_unmanaged(self) -> bool {
        matches!(self, Self::Delay)
    }

    /// The types of the arguments, for the signature of the call.
    pub(crate) fn parameters(self) -> Vec<TypeSig> {
        let address = || TypeSig(vec![BYREF, U1]);
        let object = || TypeSig::primitive(OBJECT);
        let frame = || TypeSig::primitive(NATIVE_INT);
        let number = || TypeSig::primitive(I4);
        match self {
            Self::Leave
            | Self::EndWork
            | Self::EnterService
            | Self::LeaveService
            | Self::EnterScheduler
            | Self::LeaveScheduler
            | Self::Unblock => vec![frame()],
            Self::IgnoreCollection => vec![object()],
            Self::AnyWaitHandleRelease
            | Self::RegisteredWaitAcquire
            | Self::Enter
            | Self::Visit
            | Self::SharedChannelRelease
            | Self::SharedChannelAcquire
            | Self::UseThreadData => vec![frame(), number()],
            Self::Read | Self::Write | Self::Update | Self::StaticFieldAcquire => {
                vec![address(), number(), frame(), number()]
            }
            Self::ReadReference | Self::WriteReference => {
                vec![address(), object(), frame(), number()]
            }
            Self::ObserveValue => vec![frame(), number(), object()],
            Self::Delay => vec![frame(), TypeSig::primitive(I8)],
            Self::ObtainReference => vec![address(), object(), frame()],
            Self::AtomicAcquire | Self::AtomicRelease => vec![address(), frame(), number()],
            Self::UseCollection
            | Self::LockAcquire
            | Self::ReadLockAcquire
            | Self::WriteLockAcquire
            | Self::UpgradeableLockAcquire
            | Self::HandoffAcquire
            | Self::SocketAcquire
            | Self::SocketOperationAcquire
            | Self::LockRequest
            | Self::WriteLockRequest
            | Self::WaitHandleRequest
            | Self::SemaphoreRequest
            | Self::SemaphoreAcquire
            | Self::MutexCreate
            | Self::SemaphoreCreate
            | Self::SlimSemaphoreCreate
            | Self::Block
            | Self::WaitHandleAcquire => {
                vec![object(), number(), frame(), number()]
            }
            Self::LockRelease
            | Self::ReadLockRelease
            | Self::WriteLockRelease
            | Self::UpgradeableLockRelease
            | Self::HandoffRelease
            | Self::ContentAcquire
            | Self::ContentRelease
            | Self::CallbacksAcquire
            | Self::CallbacksRelease
            | Self::WaitHandleRelease
            | Self::SocketRelease
            | Self::FileRelease
            | Self::FileAcquire
            | Self::StartWork
            | Self::StartNotification
            | Self::NameObject
            | Self::SemaphoreRelease
            | Self::MonitorSuspend
            | Self::MonitorResume
            | Self::MonitorPulse
            | Self::RunThread
            | Self::EnterSynchronized
            | Self::LeaveSynchronized => vec![object(), frame(), number()],
            Self::WaitHandlesAcquire => vec![address(), number(), number(), frame(), number()],
            Self::StaticConstructorAcquire
            | Self::StaticConstructorRelease
            | Self::EnterStaticSynchronized
            | Self::LeaveStaticSynchronized => vec![number(), frame(), number()],
        }
    }
}

const fn sync(kind: SyncKind, address: usize) -> Sync {
    Sync { kind, address }
}

extern "C" fn enter(frame: usize, site: u32) {
    detector::enter(frame, Site(site));
}

extern "C" fn leave(frame: usize) {
    detector::leave(frame);
}

extern "C" fn visit(frame: usize, site: u32) {
    detector::visit(frame, Site(site));
}

/// A collection can move the objects during this hook: it must not receive any.
extern "C" fn delay(frame: usize, place: u64) {
    detector::wait(frame, Place(place));
}

extern "C" fn read(address: usize, length: u32, frame: usize, site: u32) {
    let length = usize::try_from(length).unwrap_or(0);
    detector::access(address, length, AccessKind::Read, frame, Site(site));
}

extern "C" fn write(address: usize, length: u32, frame: usize, site: u32) {
    let length = usize::try_from(length).unwrap_or(0);
    detector::access(address, length, AccessKind::Write, frame, Site(site));
}

extern "C" fn update(address: usize, length: u32, frame: usize, site: u32) {
    let length = usize::try_from(length).unwrap_or(0);
    detector::access(address, length, AccessKind::Update, frame, Site(site));
}

/// The usage is `None` when the collection is only created.
pub(crate) const fn collection_usage(kind: Option<AccessKind>) -> u32 {
    match kind {
        Some(AccessKind::Read) => 1,
        Some(AccessKind::Write | AccessKind::Update) => 2,
        None => 0,
    }
}

extern "C" fn use_collection(collection: usize, usage: u32, frame: usize, site: u32) {
    let kind = match usage {
        1 => Some(AccessKind::Read),
        2 => Some(AccessKind::Write),
        _ => None,
    };
    detector::use_collection(collection, kind, frame, Site(site));
}

/// Describes the object of a reference that a hook received.
fn describe(object: usize) -> Option<Target> {
    (object != 0).then(|| Target {
        address: object,
        // SAFETY: the address comes from a reference, and a collection waits for the end of the hook.
        length: unsafe { content_length(object) },
    })
}

/// What is known about the value of the next access.
#[derive(Clone, Copy, Debug)]
struct Observed {
    /// The address of a local variable with the same value
    value: usize,
    size: usize,
    content: Content,
}

impl Observed {
    /// Without an observation, the value is a reference.
    fn take() -> Self {
        OBSERVED.take().unwrap_or(Self {
            value: 0,
            size: size_of::<usize>(),
            content: Content::Reference,
        })
    }

    /// A structure of this size only contains its reference.
    fn value(&self) -> Value {
        Value {
            size: self.size,
            is_reference: self.content != Content::Numbers && self.size == size_of::<usize>(),
        }
    }
}

thread_local! {
    static OBSERVED: Cell<Option<Observed>> = const { Cell::new(None) };
}

/// Calls an action with what was read, and the references inside it. `object` is the value when it is a reference.
fn with_value(object: usize, action: impl FnOnce(Value, &[(usize, Target)])) {
    let observed = Observed::take();
    let value = observed.value();
    match observed.content {
        Content::Numbers => action(value, &[]),
        Content::Reference => {
            action(value, describe(object).map(|object| (0, object)).as_slice());
        }
        Content::Structure(method_table) => {
            // SAFETY: the variable belongs to the method that called the two hooks, and it didn't change between them.
            let references = unsafe { references(observed.value, observed.size, method_table) };
            let references: Vec<_> = references
                .into_iter()
                .filter_map(|(offset, object)| Some((offset, describe(object)?)))
                .collect();
            action(value, &references);
        }
    }
}

extern "C" fn read_reference(address: usize, object: usize, frame: usize, site: u32) {
    with_value(object, |value, references| {
        detector::read_reference(address, value, references, frame, Site(site));
    });
}

extern "C" fn write_reference(address: usize, _object: usize, frame: usize, site: u32) {
    // The objects are only needed by who reads them
    detector::write_reference(address, Observed::take().value(), frame, Site(site));
}

extern "C" fn obtain_reference(address: usize, object: usize, frame: usize) {
    with_value(object, |_, references| {
        detector::obtain_references(address, references, frame);
    });
}

/// `value` is the address of a local variable. `described` is the same value converted to an object: for a reference, it is
/// the reference itself. When this gives null, it is an array of the same type.
extern "C" fn observe_value(value: usize, size: u32, described: usize) {
    let size = usize::try_from(size).unwrap_or(0);
    // SAFETY: the variable has this size, and the method that called the hook owns it. A collection waits for the end of the
    // hook.
    let content = unsafe { content_of(value, size, described) };
    OBSERVED.set(Some(Observed {
        value,
        size,
        content,
    }));
}

extern "C" fn atomic_acquire(address: usize, frame: usize, site: u32) {
    detector::acquire(sync(SyncKind::Atomic, address), frame, Site(site));
}

extern "C" fn atomic_release(address: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Atomic, address), frame, Site(site));
}

/// Something that belongs to a type and not to an object.
fn type_sync(kind: SyncKind, type_number: u32) -> Sync {
    sync(kind, usize::try_from(type_number).unwrap_or(0))
}

/// Something that the whole process shares.
const fn shared(kind: SyncKind) -> Sync {
    sync(kind, FIRST_VALID_ADDRESS)
}

/// `taken` is a `bool` of .NET: only its first byte is meaningful.
const fn is_true(taken: u32) -> bool {
    taken & 0xFF != 0
}

extern "C" fn lock_acquire(object: usize, taken: u32, frame: usize, site: u32) {
    if is_true(taken) {
        detector::acquire(sync(SyncKind::Lock, object), frame, Site(site));
    }
}

extern "C" fn lock_release(object: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Lock, object), frame, Site(site));
}

extern "C" fn name_object(object: usize, _frame: usize, site: u32) {
    detector::name_object(object, Site(site));
}

/// `limit` is a number of milliseconds, where a negative one is no limit.
fn request(lock: Sync, limit: u32, frame: usize, site: u32) {
    let is_limited = i32::try_from(limit).is_ok();
    detector::request_lock(lock, is_limited, frame, Site(site));
}

extern "C" fn lock_request(object: usize, limit: u32, frame: usize, site: u32) {
    request(sync(SyncKind::Lock, object), limit, frame, site);
}

extern "C" fn write_lock_request(lock: usize, limit: u32, frame: usize, site: u32) {
    request(sync(SyncKind::Writers, lock), limit, frame, site);
}

extern "C" fn wait_handle_request(handle: usize, limit: u32, frame: usize, site: u32) {
    request(sync(SyncKind::WaitHandle, handle), limit, frame, site);
}

extern "C" fn semaphore_request(semaphore: usize, limit: u32, frame: usize, site: u32) {
    request(sync(SyncKind::Signal, semaphore), limit, frame, site);
}

extern "C" fn semaphore_acquire(semaphore: usize, taken: u32, frame: usize, site: u32) {
    if is_true(taken) {
        detector::acquire(sync(SyncKind::Signal, semaphore), frame, Site(site));
    }
}

extern "C" fn semaphore_release(semaphore: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Signal, semaphore), frame, Site(site));
}

extern "C" fn mutex_create(mutex: usize, is_owned: u32, frame: usize, _site: u32) {
    detector::add_mutex(sync(SyncKind::WaitHandle, mutex), is_true(is_owned), frame);
}

extern "C" fn semaphore_create(semaphore: usize, count: u32, _frame: usize, _site: u32) {
    detector::add_semaphore(sync(SyncKind::WaitHandle, semaphore), count);
}

extern "C" fn slim_semaphore_create(semaphore: usize, count: u32, _frame: usize, _site: u32) {
    detector::add_semaphore(sync(SyncKind::Signal, semaphore), count);
}

extern "C" fn monitor_suspend(object: usize, frame: usize, site: u32) {
    detector::suspend(sync(SyncKind::Lock, object), frame, Site(site));
}

extern "C" fn monitor_resume(object: usize, frame: usize, site: u32) {
    detector::resume(sync(SyncKind::Lock, object), frame, Site(site));
    detector::acquire(sync(SyncKind::Signal, object), frame, Site(site));
}

extern "C" fn monitor_pulse(object: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Signal, object), frame, Site(site));
}

extern "C" fn run_thread(thread: usize, frame: usize, _site: u32) {
    detector::run_thread(thread, frame);
}

extern "C" fn block(work: usize, limit: u32, frame: usize, _site: u32) {
    if i32::try_from(limit).is_err() {
        detector::block(work, frame);
    }
}

extern "C" fn unblock(frame: usize) {
    detector::unblock(frame);
}

/// A reader comes after the writers, but not after the other readers.
extern "C" fn read_lock_acquire(lock: usize, taken: u32, frame: usize, site: u32) {
    if is_true(taken) {
        detector::acquire(sync(SyncKind::Writers, lock), frame, Site(site));
    }
}

/// Only the writers come after a reader.
extern "C" fn read_lock_release(lock: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Readers, lock), frame, Site(site));
}

/// A writer comes after everyone.
extern "C" fn write_lock_acquire(lock: usize, taken: u32, frame: usize, site: u32) {
    if is_true(taken) {
        detector::acquire(sync(SyncKind::Writers, lock), frame, Site(site));
        detector::acquire(sync(SyncKind::Readers, lock), frame, Site(site));
    }
}

/// Everyone comes after a writer.
extern "C" fn write_lock_release(lock: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Writers, lock), frame, Site(site));
}

/// Only one thread at a time can be an upgradeable reader.
extern "C" fn upgradeable_lock_acquire(lock: usize, taken: u32, frame: usize, site: u32) {
    if is_true(taken) {
        detector::acquire(sync(SyncKind::Writers, lock), frame, Site(site));
        detector::acquire(sync(SyncKind::Upgradeable, lock), frame, Site(site));
    }
}

/// The writers and the other upgradeable readers come after an upgradeable reader.
extern "C" fn upgradeable_lock_release(lock: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Readers, lock), frame, Site(site));
    detector::release(sync(SyncKind::Upgradeable, lock), frame, Site(site));
}

extern "C" fn handoff_acquire(object: usize, finished: u32, frame: usize, site: u32) {
    if is_true(finished) {
        detector::acquire(sync(SyncKind::Handoff, object), frame, Site(site));
    }
}

extern "C" fn handoff_release(object: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Handoff, object), frame, Site(site));
}

extern "C" fn content_acquire(object: usize, frame: usize, _site: u32) {
    if object != 0 {
        // SAFETY: the address comes from a reference, and a collection waits for the end of the hook.
        let length = unsafe { content_length(object) };
        let target = Target {
            address: object,
            length,
        };
        detector::acquire_content(target, frame);
    }
}

extern "C" fn content_release(object: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Content, object), frame, Site(site));
}

extern "C" fn start_work(item: usize, frame: usize, site: u32) {
    detector::start_work(sync(SyncKind::Handoff, item), frame, Site(site));
}

extern "C" fn wait_handle_acquire(handle: usize, signaled: u32, frame: usize, site: u32) {
    if is_true(signaled) {
        detector::acquire(sync(SyncKind::WaitHandle, handle), frame, Site(site));
        detector::acquire(shared(SyncKind::AnyWaitHandle), frame, Site(site));
    }
}

extern "C" fn wait_handle_release(handle: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::WaitHandle, handle), frame, Site(site));
    detector::release(shared(SyncKind::RegisteredWait), frame, Site(site));
}

/// The memory of a `ReadOnlySpan<WaitHandle>`.
#[repr(C)]
struct WaitHandles {
    first: *const usize,
    count: i32,
}

/// `result` is the index of the handle that ended the wait, even when the method waits for all of them. Another number
/// means that the wait failed.
extern "C" fn wait_handles_acquire(
    handles: usize,
    wait_all: u32,
    result: u32,
    frame: usize,
    site: u32,
) {
    let handles: *const WaitHandles = std::ptr::with_exposed_provenance(handles);
    // SAFETY: it is the address of an argument of the method that called the hook.
    let handles = unsafe { handles.read() };
    let (Ok(count), Ok(result)) = (usize::try_from(handles.count), usize::try_from(result)) else {
        return;
    };
    if result >= count {
        return;
    }

    let signaled = if is_true(wait_all) {
        0..count
    } else {
        result..result.saturating_add(1)
    };
    for index in signaled {
        let handle = handles.first.wrapping_add(index);
        // SAFETY: the index is valid, and a collection waits for the end of the hook.
        let handle = unsafe { handle.read() };
        detector::acquire(sync(SyncKind::WaitHandle, handle), frame, Site(site));
    }
    detector::acquire(shared(SyncKind::AnyWaitHandle), frame, Site(site));
}

extern "C" fn any_wait_handle_release(frame: usize, site: u32) {
    detector::release(shared(SyncKind::AnyWaitHandle), frame, Site(site));
}

extern "C" fn registered_wait_acquire(frame: usize, site: u32) {
    detector::acquire(shared(SyncKind::RegisteredWait), frame, Site(site));
}

extern "C" fn callbacks_acquire(timer: usize, frame: usize, site: u32) {
    detector::acquire(sync(SyncKind::Callbacks, timer), frame, Site(site));
}

extern "C" fn callbacks_release(timer: usize, frame: usize, site: u32) {
    detector::release(sync(SyncKind::Callbacks, timer), frame, Site(site));
}

extern "C" fn start_notification(timer: usize, frame: usize, site: u32) {
    detector::start_work(sync(SyncKind::Callbacks, timer), frame, Site(site));
}

extern "C" fn end_work(frame: usize) {
    detector::end_work(frame);
}

extern "C" fn enter_service(frame: usize) {
    detector::enter_service(frame);
}

extern "C" fn leave_service(frame: usize) {
    detector::leave_service(frame);
}

extern "C" fn enter_scheduler(frame: usize) {
    detector::enter_scheduler(frame);
}

extern "C" fn leave_scheduler(frame: usize) {
    detector::leave_scheduler(frame);
}

extern "C" fn ignore_collection(collection: usize) {
    detector::ignore_collection(collection);
}

/// The address is not needed: computing it makes the runtime run the static constructor, or wait for its end.
extern "C" fn static_field_acquire(_address: usize, type_number: u32, frame: usize, site: u32) {
    static_constructor_acquire(type_number, frame, site);
}

extern "C" fn static_constructor_acquire(type_number: u32, frame: usize, site: u32) {
    let constructor = type_sync(SyncKind::StaticConstructor, type_number);
    detector::acquire(constructor, frame, Site(site));
}

extern "C" fn static_constructor_release(type_number: u32, frame: usize, site: u32) {
    let constructor = type_sync(SyncKind::StaticConstructor, type_number);
    detector::release(constructor, frame, Site(site));
}

extern "C" fn enter_synchronized(object: usize, frame: usize, site: u32) {
    detector::enter_synchronized(sync(SyncKind::Lock, object), frame, Site(site));
}

extern "C" fn leave_synchronized(object: usize, frame: usize, site: u32) {
    detector::leave_synchronized(sync(SyncKind::Lock, object), frame, Site(site));
}

extern "C" fn enter_static_synchronized(type_number: u32, frame: usize, site: u32) {
    let lock = type_sync(SyncKind::StaticLock, type_number);
    detector::enter_synchronized(lock, frame, Site(site));
}

extern "C" fn leave_static_synchronized(type_number: u32, frame: usize, site: u32) {
    let lock = type_sync(SyncKind::StaticLock, type_number);
    detector::leave_synchronized(lock, frame, Site(site));
}

extern "C" fn use_thread_data(frame: usize, site: u32) {
    detector::use_thread_data(frame, Site(site));
}

const fn channel_sync(channel: Channel) -> Sync {
    sync(
        SyncKind::Channel,
        channel.0.saturating_add(FIRST_VALID_ADDRESS),
    )
}

fn channels(socket: usize) -> Channels {
    if socket == 0 {
        return Channels::SHARED;
    }

    // SAFETY: the address comes from a reference to a `SafeSocketHandle`, and a collection waits for the end of the hook.
    detector::socket_channels(socket, unsafe { handle_value(socket) })
}

extern "C" fn socket_release(socket: usize, frame: usize, site: u32) {
    detector::release(channel_sync(channels(socket).send), frame, Site(site));
}

/// `count` is the number of bytes received, where zero is the end of the connection, or a negative number.
extern "C" fn socket_acquire(socket: usize, count: u32, frame: usize, site: u32) {
    if i32::try_from(count).is_ok() {
        detector::acquire(channel_sync(channels(socket).receive), frame, Site(site));
    }
}

/// `operation` is a `SocketAsyncOperation`.
extern "C" fn socket_operation_acquire(socket: usize, operation: u32, frame: usize, site: u32) {
    const RECEIVE: u32 = 4;
    const RECEIVE_MESSAGE_FROM: u32 = 6;
    if (RECEIVE..=RECEIVE_MESSAGE_FROM).contains(&operation) {
        socket_acquire(socket, 0, frame, site);
    }
}

/// The path is absent when the program gave the handle of the file.
fn file_sync(path: usize) -> Sync {
    channel_sync(if path == 0 {
        Channel::SHARED
    } else {
        // SAFETY: the address comes from a reference to a string, and a collection waits for the end of the hook.
        Channel::of_file(unsafe { characters(path) })
    })
}

extern "C" fn file_release(path: usize, frame: usize, site: u32) {
    detector::release(file_sync(path), frame, Site(site));
}

extern "C" fn file_acquire(path: usize, frame: usize, site: u32) {
    detector::acquire(file_sync(path), frame, Site(site));
}

extern "C" fn shared_channel_release(frame: usize, site: u32) {
    detector::release(channel_sync(Channel::SHARED), frame, Site(site));
}

extern "C" fn shared_channel_acquire(frame: usize, site: u32) {
    detector::acquire(channel_sync(Channel::SHARED), frame, Site(site));
}
