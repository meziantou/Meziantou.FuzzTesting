//! The methods of .NET whose meaning is known.
//!
//! Most of the synchronization of .NET is followed through its atomic operations, without being listed. These methods
//! are the exceptions: the locks, which would otherwise order the threads that only wait for them, and the services
//! that the whole process shares, which would order everyone that uses them.

use crate::il::signature::{BOOLEAN, BYREF, I4, MethodSig, TypeSig};

/// Where the object of an action comes from.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Source {
    /// An argument, where 0 is `this`
    Argument(u8),
    /// The field `_startHelper` of `this`, which the new thread receives
    StartHelper,
    /// `Thread.CurrentThread`
    CurrentThread,
    /// The value that the method returns
    Result,
    /// The `ReadOnlySpan<WaitHandle>` of the first argument
    Handles,
    /// The path of an argument, which is a `SafeFileHandle`
    Path(u8),
    /// The path of the file of an asynchronous operation
    OperationPath,
    /// The `SafeSocketHandle` of an asynchronous operation
    OperationSocket,
}

/// When an action at the end of a method happens.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Condition {
    Always,
    /// The method returns `true`
    Result,
    /// The argument, a `ref bool`, is `true`
    Argument(u8),
}

/// Who can hold a reader-writer lock at the same time.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Share {
    Read,
    Write,
    Upgradeable,
}

/// What is added to a method of .NET.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Model {
    /// Takes the lock of an object
    Acquire(Source, Condition),
    /// Releases the lock of an object
    Release(Source),
    /// Takes a reader-writer lock
    AcquireShared(Source, Share, Condition),
    /// Releases a reader-writer lock
    ReleaseShared(Source, Share),
    /// `Monitor.Wait`: releases the lock, then takes it again
    Wait(Source),
    /// Gives an object to who will run it
    Give(Source),
    /// Gives an object to a service that will run it
    GiveToService(Source),
    /// Uses what was given before
    Receive(Source),
    /// Signals a handle of the system
    Signal(Source),
    /// Signals a handle without its object
    SignalAny,
    /// Waits for a handle of the system
    WaitHandle(Source),
    /// Waits for several handles. The second argument tells whether all of them must be signaled
    WaitHandles,
    /// Signals the handle of the first argument, then waits for the second one
    SignalAndWait,
    /// Runs when a registered handle is signaled
    RegisteredWait,
    /// Gives the content of an object to a service, which will give it to someone else
    GiveContent(Source),
    /// Takes an object from a service, with its content
    TakeContent(Source),
    /// Uses what belongs to the current thread
    UseThreadData,
    /// Runs an object, whose strand is only ordered after those who gave it
    Run(Source),
    /// Runs a task for its scheduler, as a part of the caller
    RunScheduled,
    /// Runs the first method of a thread
    RunThread(Source),
    /// Runs the callback of a timer, whose strand is only ordered after those who set it
    RunCallback(Source),
    /// Tells that all the callbacks of a timer are finished
    NotifyEnd(Source),
    /// Stops a timer. The callbacks that are not finished yet are followed by `NotifyEnd`
    Stop(Source),
    /// Calls the method that takes the exclusive part of a reader-writer lock
    RequestWriteLock(Source),
    /// Creates a mutex. The first argument tells whether the thread already has it
    CreateMutex,
    /// The same with a name: another process can have it
    CreateNamedMutex,
    /// Creates a semaphore. The first argument is its initial count
    CreateSemaphore,
    /// The same for a `SemaphoreSlim`
    CreateSlimSemaphore,
    /// Waits for a `SemaphoreSlim`
    TakeSemaphore(Source),
    /// Releases a `SemaphoreSlim`
    ReleaseSemaphore(Source),
    /// Wakes the threads that wait for a monitor
    Pulse(Source),
    /// Blocks the thread until the end of a task
    Block(Source),
    /// Waits for the end of a thread
    Join(Source, Condition),
    /// Relies on ordinary reads of fields that other threads change with atomic operations
    AcquireReads,
    /// Only uses locks and caches that the whole process shares
    Service,
    /// Handles something that is not ordered after the thread that gives it
    RunAlone,
    /// Sends data, or the end of the data, with a `SafeSocketHandle`
    Send(Source),
    /// Receives data with a `SafeSocketHandle`, where a negative result is a failure
    ReceiveData(Source, Condition),
    /// The end of an asynchronous operation of a socket
    FinishSocketOperation,
    /// Sends data that can't be told apart
    SendShared,
    /// Receives data that can't be told apart
    ReceiveShared,
    /// The same, when the method starts with the data
    ReceiveSharedFirst,
    /// Writes to a file, given by its `SafeFileHandle`
    WriteFile(Source),
    /// Reads a file, given by its `SafeFileHandle`
    ReadFile(Source),
    /// The end of an asynchronous operation of a file
    FinishFileOperation,
}

impl Model {
    const fn source(self) -> Option<Source> {
        Some(match self {
            Self::Acquire(source, _)
            | Self::AcquireShared(source, _, _)
            | Self::ReleaseShared(source, _)
            | Self::Release(source)
            | Self::Wait(source)
            | Self::Give(source)
            | Self::GiveToService(source)
            | Self::GiveContent(source)
            | Self::TakeContent(source)
            | Self::Run(source)
            | Self::RunThread(source)
            | Self::RunCallback(source)
            | Self::Receive(source)
            | Self::Signal(source)
            | Self::WaitHandle(source)
            | Self::NotifyEnd(source)
            | Self::Stop(source)
            | Self::Send(source)
            | Self::ReceiveData(source, _)
            | Self::WriteFile(source)
            | Self::ReadFile(source)
            | Self::RequestWriteLock(source)
            | Self::TakeSemaphore(source)
            | Self::ReleaseSemaphore(source)
            | Self::Pulse(source)
            | Self::Block(source)
            | Self::Join(source, _) => source,
            Self::CreateMutex
            | Self::CreateNamedMutex
            | Self::CreateSemaphore
            | Self::CreateSlimSemaphore
            | Self::SignalAndWait => THIS,
            Self::WaitHandles => Source::Handles,
            Self::Service
            | Self::RunScheduled
            | Self::AcquireReads
            | Self::UseThreadData
            | Self::SignalAny
            | Self::RunAlone
            | Self::FinishSocketOperation
            | Self::SendShared
            | Self::ReceiveShared
            | Self::ReceiveSharedFirst
            | Self::FinishFileOperation
            | Self::RegisteredWait => {
                return None;
            }
        })
    }

    /// The method runs in its own strand.
    pub(crate) const fn is_work(self) -> bool {
        matches!(
            self,
            Self::Run(_)
                | Self::RunAlone
                | Self::RunThread(_)
                | Self::RunCallback(_)
                | Self::NotifyEnd(_)
        )
    }

    /// The synchronization made by the method is an implementation detail.
    pub(crate) const fn is_service(self) -> bool {
        matches!(
            self,
            Self::Acquire(..)
                | Self::AcquireShared(..)
                | Self::ReleaseShared(..)
                | Self::Release(_)
                | Self::Wait(_)
                | Self::GiveToService(_)
                | Self::GiveContent(_)
                | Self::TakeContent(_)
                | Self::Stop(_)
                | Self::Signal(_)
                | Self::SignalAny
                | Self::WaitHandle(_)
                | Self::WaitHandles
                | Self::SignalAndWait
                | Self::Pulse(_)
                | Self::Service
        )
    }
}

const THIS: Source = Source::Argument(0);

/// A method with a known meaning, and the number of its parameters.
struct Known(&'static str, &'static str, usize, Model);

const KNOWN: &[Known] = &[
    Known(
        "System.Threading.Monitor",
        "Enter",
        1,
        Model::Acquire(THIS, Condition::Always),
    ),
    Known(
        "System.Threading.Monitor",
        "Enter",
        2,
        Model::Acquire(THIS, Condition::Always),
    ),
    Known(
        "System.Threading.Monitor",
        "TryEnter",
        1,
        Model::Acquire(THIS, Condition::Result),
    ),
    Known(
        "System.Threading.Monitor",
        "TryEnter",
        2,
        Model::Acquire(THIS, Condition::Result),
    ),
    Known(
        "System.Threading.Monitor",
        "TryEnter",
        3,
        Model::Acquire(THIS, Condition::Argument(2)),
    ),
    Known("System.Threading.Monitor", "Exit", 1, Model::Release(THIS)),
    Known("System.Threading.Monitor", "Wait", 2, Model::Wait(THIS)),
    Known(
        "System.Threading.Lock",
        "Enter",
        0,
        Model::Acquire(THIS, Condition::Always),
    ),
    Known(
        "System.Threading.Lock",
        "EnterScope",
        0,
        Model::Acquire(THIS, Condition::Always),
    ),
    Known(
        "System.Threading.Lock",
        "TryEnter",
        0,
        Model::Acquire(THIS, Condition::Result),
    ),
    Known(
        "System.Threading.Lock",
        "TryEnter",
        1,
        Model::Acquire(THIS, Condition::Result),
    ),
    Known("System.Threading.Lock", "Exit", 0, Model::Release(THIS)),
    Known("System.Threading.Lock", "Exit", 1, Model::Release(THIS)),
    Known(
        "System.Threading.Thread",
        "StartCore",
        0,
        Model::Give(Source::StartHelper),
    ),
    Known(
        "System.Threading.Thread+StartHelper",
        "Run",
        0,
        Model::RunThread(THIS),
    ),
    Known(
        "System.Threading.Thread",
        "Join",
        1,
        Model::Join(THIS, Condition::Result),
    ),
    Known(
        "System.Threading.Tasks.Task",
        "ScheduleAndStart",
        1,
        Model::Give(THIS),
    ),
    Known(
        "System.Threading.Tasks.Task",
        "InternalRunSynchronously",
        2,
        Model::Give(THIS),
    ),
    Known(
        "System.Threading.Tasks.Task",
        "ExecuteWithThreadLocal",
        2,
        Model::Run(THIS),
    ),
    // The schedulers that are not the thread pool can rely on running their tasks one after the other
    Known(
        "System.Threading.Tasks.TaskScheduler",
        "TryExecuteTask",
        1,
        Model::RunScheduled,
    ),
    // What the scheduler of a synchronization context posts
    Known(
        "System.Threading.Tasks.SynchronizationContextTaskScheduler+<>c",
        "<.cctor>b__8_0",
        1,
        Model::RunScheduled,
    ),
    Known(
        "System.Threading.ThreadPoolWorkQueue",
        "Enqueue",
        2,
        Model::GiveToService(Source::Argument(1)),
    ),
    Known(
        "System.Threading.ThreadPoolWorkQueue",
        "EnqueueAtHighPriority",
        1,
        Model::GiveToService(Source::Argument(1)),
    ),
    Known(
        "System.Threading.ThreadPoolWorkQueue",
        "DispatchWorkItem",
        2,
        Model::Run(THIS),
    ),
    // Their own synchronization orders the readers with each other
    Known(
        "System.Threading.ReaderWriterLockSlim",
        "TryEnterReadLockCore",
        1,
        Model::AcquireShared(THIS, Share::Read, Condition::Result),
    ),
    Known(
        "System.Threading.ReaderWriterLockSlim",
        "ExitReadLock",
        0,
        Model::ReleaseShared(THIS, Share::Read),
    ),
    Known(
        "System.Threading.ReaderWriterLockSlim",
        "TryEnterWriteLockCore",
        1,
        Model::AcquireShared(THIS, Share::Write, Condition::Result),
    ),
    // The other methods that take the lock without a time limit call these ones
    Known(
        "System.Threading.ReaderWriterLockSlim",
        "TryEnterWriteLock",
        1,
        Model::RequestWriteLock(THIS),
    ),
    Known(
        "System.Threading.ReaderWriterLockSlim",
        "TryEnterUpgradeableReadLock",
        1,
        Model::RequestWriteLock(THIS),
    ),
    Known(
        "System.Threading.ReaderWriterLockSlim",
        "ExitWriteLock",
        0,
        Model::ReleaseShared(THIS, Share::Write),
    ),
    Known(
        "System.Threading.ReaderWriterLockSlim",
        "TryEnterUpgradeableReadLockCore",
        1,
        Model::AcquireShared(THIS, Share::Upgradeable, Condition::Result),
    ),
    Known(
        "System.Threading.ReaderWriterLockSlim",
        "ExitUpgradeableReadLock",
        0,
        Model::ReleaseShared(THIS, Share::Upgradeable),
    ),
    // A task that waits for another one looks for it in the queue, which all the threads of the pool use
    Known(
        "System.Threading.ThreadPoolWorkQueue",
        "LocalFindAndPop",
        1,
        Model::Service,
    ),
    // .NET 10 doesn't use an atomic operation when the result is already there
    Known(
        "System.Threading.Tasks.Sources.ManualResetValueTaskSourceCore`1",
        "OnCompleted",
        4,
        Model::AcquireReads,
    ),
    // The system orders who signals a handle and who waits for it
    Known(
        "System.Threading.EventWaitHandle",
        "Set",
        0,
        Model::Signal(THIS),
    ),
    Known(
        "System.Threading.EventWaitHandle",
        "Set",
        1,
        Model::SignalAny,
    ),
    Known(
        "System.Threading.EventWaitHandle",
        "Reset",
        0,
        Model::Service,
    ),
    Known(
        "System.Threading.Mutex",
        "ReleaseMutex",
        0,
        Model::Signal(THIS),
    ),
    Known(
        "System.Threading.Semaphore",
        "ReleaseCore",
        1,
        Model::Signal(THIS),
    ),
    Known(
        "System.Threading.Mutex",
        "CreateMutexCore",
        1,
        Model::CreateMutex,
    ),
    Known(
        "System.Threading.Mutex",
        "CreateMutexCore",
        4,
        Model::CreateNamedMutex,
    ),
    Known(
        "System.Threading.Semaphore",
        "CreateSemaphoreCore",
        2,
        Model::CreateSemaphore,
    ),
    Known(
        "System.Threading.Semaphore",
        "CreateSemaphoreCore",
        5,
        Model::CreateSemaphore,
    ),
    Known(
        "System.Threading.SemaphoreSlim",
        ".ctor",
        2,
        Model::CreateSlimSemaphore,
    ),
    Known(
        "System.Threading.SemaphoreSlim",
        "WaitCore",
        2,
        Model::TakeSemaphore(THIS),
    ),
    Known(
        "System.Threading.SemaphoreSlim",
        "Release",
        1,
        Model::ReleaseSemaphore(THIS),
    ),
    // The thread already tried to run the task itself
    Known(
        "System.Threading.Tasks.Task",
        "SpinThenBlockingWait",
        2,
        Model::Block(THIS),
    ),
    Known(
        "System.Threading.WaitHandle",
        "WaitOneNoCheck",
        4,
        Model::WaitHandle(THIS),
    ),
    Known(
        "System.Threading.WaitHandle",
        "WaitMultiple",
        3,
        Model::WaitHandles,
    ),
    Known(
        "System.Threading.WaitHandle",
        "SignalAndWait",
        3,
        Model::SignalAndWait,
    ),
    Known(
        "System.Threading.RegisteredWaitHandle",
        "PerformCallbackPortableCore",
        1,
        Model::RegisteredWait,
    ),
    // Counting the users of a handle doesn't order them, except with the end of the handle
    Known(
        "System.Runtime.InteropServices.SafeHandle",
        "DangerousAddRef",
        1,
        Model::Service,
    ),
    Known(
        "System.Runtime.InteropServices.SafeHandle",
        "DangerousRelease",
        0,
        Model::GiveToService(THIS),
    ),
    Known(
        "System.Runtime.InteropServices.SafeHandle",
        "Dispose",
        1,
        Model::Receive(THIS),
    ),
    // All the timers share a few locks
    Known(
        "System.Threading.TimerQueueTimer",
        "Change",
        2,
        Model::GiveToService(THIS),
    ),
    Known(
        "System.Threading.TimerQueueTimer",
        "Fire",
        1,
        Model::Service,
    ),
    Known(
        "System.Threading.TimerQueueTimer",
        "CallCallback",
        1,
        Model::RunCallback(THIS),
    ),
    Known(
        "System.Threading.TimerQueueTimer",
        "SignalNoCallbacksRunning",
        0,
        Model::NotifyEnd(THIS),
    ),
    // It doesn't wait for the callbacks
    Known(
        "System.Threading.TimerQueueTimer",
        "Dispose",
        0,
        Model::Service,
    ),
    Known(
        "System.Threading.TimerQueueTimer",
        "Dispose",
        1,
        Model::Stop(THIS),
    ),
    Known(
        "System.Threading.TimerQueueTimer",
        "DisposeAsync",
        0,
        Model::Stop(THIS),
    ),
    Known(
        "System.Threading.TimerQueue",
        "FireNextTimers",
        0,
        Model::Service,
    ),
    // The texts of .NET, such as the default message of each exception
    Known("System.SR", "InternalGetResourceString", 1, Model::Service),
    Known(
        "System.Resources.ResourceManager",
        "GetString",
        2,
        Model::Service,
    ),
    // The next user of an array can see what the previous one did with it, but knows nothing else about them
    Known(
        "System.Buffers.SharedArrayPool`1",
        "Rent",
        1,
        Model::TakeContent(Source::Result),
    ),
    Known(
        "System.Buffers.SharedArrayPool`1",
        "Return",
        2,
        Model::GiveContent(Source::Argument(1)),
    ),
    Known(
        "System.Threading.ThreadLocal`1",
        "get_Value",
        0,
        Model::UseThreadData,
    ),
    Known(
        "System.Threading.ThreadLocal`1",
        "CreateLinkedSlot",
        3,
        Model::Service,
    ),
];

/// Details of .NET that only exist on some systems, or in some versions.
const OPTIONAL: &[Known] = &[
    // .NET 10 calls `Monitor.Enter` at the start of a synchronized method, and this method at its end
    Known(
        "System.Threading.Monitor",
        "ExitIfLockTaken",
        2,
        Model::Release(THIS),
    ),
    // `Monitor` uses these methods since .NET 11, as well as other types
    Known("System.Threading.Lock", "Wait", 1, Model::Wait(THIS)),
    Known("System.Threading.Lock", "Wait", 2, Model::Wait(THIS)),
    // Waking a thread doesn't order it: it must take the lock
    Known("System.Threading.Lock", "Pulse", 0, Model::Pulse(THIS)),
    Known("System.Threading.Lock", "PulseAll", 0, Model::Pulse(THIS)),
    Known("System.Threading.Monitor", "Pulse", 1, Model::Pulse(THIS)),
    Known(
        "System.Threading.Monitor",
        "PulseAll",
        1,
        Model::Pulse(THIS),
    ),
    // On Unix, all the waits share a lock
    Known(
        "System.Threading.LowLevelLock",
        "Acquire",
        0,
        Model::Service,
    ),
    Known(
        "System.Threading.LowLevelLock",
        "TryAcquire",
        0,
        Model::Service,
    ),
    Known(
        "System.Threading.LowLevelLock",
        "Release",
        0,
        Model::Service,
    ),
    // This lock is not in the main library of .NET, which is the only one whose methods are all needed
    Known(
        "System.Threading.ReaderWriterLock",
        "AcquireReaderLock",
        1,
        Model::AcquireShared(THIS, Share::Read, Condition::Always),
    ),
    Known(
        "System.Threading.ReaderWriterLock",
        "ReleaseReaderLock",
        0,
        Model::ReleaseShared(THIS, Share::Read),
    ),
    Known(
        "System.Threading.ReaderWriterLock",
        "AcquireWriterLock",
        1,
        Model::AcquireShared(THIS, Share::Write, Condition::Always),
    ),
    Known(
        "System.Threading.ReaderWriterLock",
        "ReleaseWriterLock",
        0,
        Model::ReleaseShared(THIS, Share::Write),
    ),
    Known(
        "System.Threading.ReaderWriterLock",
        "UpgradeToWriterLock",
        1,
        Model::AcquireShared(THIS, Share::Write, Condition::Always),
    ),
    Known(
        "System.Threading.ReaderWriterLock",
        "DowngradeFromWriterLock",
        1,
        Model::ReleaseShared(THIS, Share::Write),
    ),
    // It can take the lock again for a reader or a writer. Having too much order is better than a false race
    Known(
        "System.Threading.ReaderWriterLock",
        "RestoreLock",
        1,
        Model::AcquireShared(THIS, Share::Write, Condition::Always),
    ),
    // A thread that waits lets the others run what is in its queue
    Known(
        "System.Threading.ThreadPoolWorkQueue",
        "TransferAllLocalWorkItemsToHighPriorityGlobalQueue",
        0,
        Model::Service,
    ),
    // The pool counts the tasks that its threads run while they wait for others
    Known(
        "System.Threading.PortableThreadPool",
        "NotifyWorkItemProgress",
        0,
        Model::Service,
    ),
    // What a thread needs to wait, which its work items share
    Known("System.Threading.Thread", "get_WaitInfo", 0, Model::Service),
    Known(
        "System.Threading.WaitSubsystem+ThreadWaitInfo",
        "get_CheckAndResetPendingInterrupt_NotLocked",
        0,
        Model::Service,
    ),
    // Who receives data comes after who sent it. These are the calls to the system on Unix
    Known(
        "System.Net.Sockets.SocketPal",
        "SysSend",
        6,
        Model::Send(THIS),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "SysSend",
        7,
        Model::Send(THIS),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "SysWrite",
        5,
        Model::Send(THIS),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "SendFile",
        5,
        Model::Send(THIS),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "SysReceive",
        4,
        Model::ReceiveData(THIS, Condition::Result),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "SysReceive",
        7,
        Model::ReceiveData(THIS, Condition::Result),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "SysReceiveMessageFrom",
        10,
        Model::ReceiveData(THIS, Condition::Result),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "SysRead",
        3,
        Model::ReceiveData(THIS, Condition::Result),
    ),
    // The same on Windows
    Known("System.Net.Sockets.SocketPal", "Send", 4, Model::Send(THIS)),
    Known(
        "System.Net.Sockets.SocketPal",
        "SendTo",
        5,
        Model::Send(THIS),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "Receive",
        4,
        Model::ReceiveData(THIS, Condition::Always),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "ReceiveFrom",
        6,
        Model::ReceiveData(THIS, Condition::Always),
    ),
    Known(
        "System.Net.Sockets.SocketPal",
        "ReceiveMessageFrom",
        8,
        Model::ReceiveData(Source::Argument(1), Condition::Always),
    ),
    // The asynchronous operations, on all the systems
    Known(
        "System.Net.Sockets.SocketAsyncEventArgs",
        "DoOperationSend",
        2,
        Model::Send(Source::Argument(1)),
    ),
    Known(
        "System.Net.Sockets.SocketAsyncEventArgs",
        "DoOperationSendTo",
        2,
        Model::Send(Source::Argument(1)),
    ),
    Known(
        "System.Net.Sockets.SocketAsyncEventArgs",
        "DoOperationSendPackets",
        3,
        Model::Send(Source::Argument(2)),
    ),
    Known(
        "System.Net.Sockets.SocketAsyncEventArgs",
        "FinishOperationSyncSuccess",
        2,
        Model::FinishSocketOperation,
    ),
    // The other end receives the end of the data
    Known(
        "System.Net.Sockets.SocketPal",
        "Shutdown",
        4,
        Model::Send(THIS),
    ),
    Known(
        "System.Net.Sockets.SafeSocketHandle",
        "CloseAsIs",
        1,
        Model::Send(THIS),
    ),
    // The sockets are followed by a few threads, and each of their work items can handle several connections
    Known(
        "System.Net.Sockets.SocketAsyncContext",
        "HandleEvents",
        1,
        Model::Run(THIS),
    ),
    Known(
        "System.Net.Sockets.SocketAsyncContext",
        "HandleSyncEventsSpeculatively",
        1,
        Model::Run(THIS),
    ),
    Known(
        "System.Net.Sockets.SocketAsyncEngine",
        "TryRegisterSocket",
        4,
        Model::Service,
    ),
    Known(
        "System.Net.Sockets.SocketAsyncEngine",
        "UnregisterSocket",
        1,
        Model::Service,
    ),
    Known(
        "System.Net.Sockets.SocketAsyncEngine",
        "System.Threading.IThreadPoolWorkItem.Execute",
        0,
        Model::Service,
    ),
    Known(
        "System.Threading.ThreadPoolTypedWorkItemQueue",
        "System.Threading.IThreadPoolWorkItem.Execute",
        0,
        Model::Service,
    ),
    Known(
        "System.Threading.PortableThreadPool+IOCompletionPoller+Event",
        "Invoke",
        0,
        Model::RunAlone,
    ),
    // The pipes have no identity that both ends know
    Known(
        "System.IO.Pipes.PipeStream",
        "WriteCore",
        1,
        Model::SendShared,
    ),
    Known(
        "System.IO.Pipes.PipeStream",
        "WriteAsyncCore",
        2,
        Model::SendShared,
    ),
    Known(
        "System.IO.Pipes.PipeStream",
        "Dispose",
        1,
        Model::SendShared,
    ),
    Known(
        "System.IO.Pipes.PipeStream",
        "ReadCore",
        1,
        Model::ReceiveShared,
    ),
    Known(
        "System.IO.Pipes.PipeStream+PipeValueTaskSource",
        "Complete",
        2,
        Model::ReceiveSharedFirst,
    ),
    // The files
    Known(
        "System.IO.RandomAccess",
        "WriteAtOffset",
        3,
        Model::WriteFile(THIS),
    ),
    Known(
        "System.IO.RandomAccess",
        "WriteGatherAtOffset",
        3,
        Model::WriteFile(THIS),
    ),
    Known(
        "System.IO.RandomAccess",
        "QueueAsyncWriteFile",
        5,
        Model::WriteFile(THIS),
    ),
    Known(
        "System.IO.RandomAccess",
        "WriteFileGatherAsync",
        5,
        Model::WriteFile(THIS),
    ),
    Known(
        "System.IO.RandomAccess",
        "ReadAtOffset",
        3,
        Model::ReadFile(THIS),
    ),
    Known(
        "System.IO.RandomAccess",
        "ReadScatterAtOffset",
        3,
        Model::ReadFile(THIS),
    ),
    Known(
        "Microsoft.Win32.SafeHandles.SafeFileHandle+OverlappedValueTaskSource",
        "Complete",
        2,
        Model::FinishFileOperation,
    ),
];

/// The number of different methods in the table. All of them must exist, otherwise this version is not supported.
pub(crate) const KNOWN_COUNT: usize = KNOWN.len();

/// Finds the meaning of a method, and its index in the table.
pub(crate) fn find(type_name: &str, name: &str, signature: &MethodSig) -> Option<(usize, Model)> {
    let mut all = KNOWN.iter().chain(OPTIONAL).enumerate();
    let (index, known) = all.find(|(_, known)| {
        known.0 == type_name && known.1 == name && known.2 == signature.parameters.len()
    })?;
    // Some overloads are internal, and receive the object in another way
    if known
        .3
        .source()
        .is_some_and(|source| !has_object(signature, source))
    {
        return None;
    }

    let last = signature.parameters.last();
    let model = match known.3 {
        // The overloads with a `TimeSpan` call those with a number
        Model::Wait(_) if !last.is_some_and(|last| last.is(I4)) => return None,
        Model::Join(..) | Model::RequestWriteLock(_) if !last.is_some_and(|last| last.is(I4)) => {
            return None;
        }
        // TryEnter(object, ref bool)
        Model::Acquire(source, Condition::Result)
            if last.is_some_and(|last| last.0 == [BYREF, BOOLEAN]) =>
        {
            Model::Acquire(source, Condition::Argument(1))
        }
        model => model,
    };
    Some((index, model))
}

/// Whether the argument used by an action is an object.
fn has_object(signature: &MethodSig, source: Source) -> bool {
    let index = match source {
        Source::Handles => {
            return signature
                .parameters
                .first()
                .is_some_and(TypeSig::is_generic_structure);
        }
        Source::Argument(index) | Source::Path(index) => index,
        Source::OperationPath | Source::OperationSocket => return true,
        Source::Result => return signature.result.is_object(),
        Source::StartHelper | Source::CurrentThread => return signature.has_this,
    };
    let index = usize::from(index);
    let index = if signature.has_this {
        match index.checked_sub(1) {
            Some(index) => index,
            None => return true,
        }
    } else {
        index
    };
    signature
        .parameters
        .get(index)
        .is_some_and(TypeSig::is_object)
}

pub(crate) const INTERLOCKED: &str = "System.Threading.Interlocked";

/// The methods that runtime async uses to wait for a task.
pub(crate) const ASYNC_HELPERS: &str = "System.Runtime.CompilerServices.AsyncHelpers";

/// Where a thread can wait to change the order of the threads.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) struct Waits {
    pub(crate) before: bool,
    pub(crate) after: bool,
}

impl Waits {
    pub(crate) const AROUND: Self = Self {
        before: true,
        after: true,
    };
    const BEFORE: Self = Self {
        before: true,
        after: false,
    };
    const AFTER: Self = Self {
        before: false,
        after: true,
    };
    const NEVER: Self = Self {
        before: false,
        after: false,
    };
}

/// Where to wait around a call to a method of .NET.
pub(crate) fn waits(type_name: &str, name: &str) -> Waits {
    if let Some(type_name) = type_name.strip_prefix("System.Runtime.CompilerServices.") {
        // What the compiler generates for `await`
        return match name {
            "SetResult" | "SetException" if type_name.contains("MethodBuilder") => Waits::BEFORE,
            "GetResult" if type_name.contains("Await") => Waits::AFTER,
            _ if type_name == "AsyncHelpers" => Waits::AFTER,
            _ => Waits::NEVER,
        };
    }
    // These properties always give the same object. They are often used to start a task
    let is_constant = matches!(
        name,
        "get_Factory" | "get_Default" | "get_None" | "get_CompletedTask"
    );
    if name == ".ctor" || is_constant {
        return Waits::NEVER;
    }

    match type_name {
        // A thread that waits before it starts another one gives time to those that it already started: they would follow
        // each other instead of running together
        "System.Threading.Thread" => match name {
            "Join" => Waits::AFTER,
            "MemoryBarrier" | "VolatileRead" | "VolatileWrite" => Waits::AROUND,
            _ => Waits::NEVER,
        },
        "System.Threading.ThreadPool" | "System.Threading.Tasks.TaskFactory" => Waits::NEVER,
        "System.Threading.Tasks.Task" if matches!(name, "Run" | "Start") => Waits::NEVER,
        _ if type_name.starts_with("System.Threading.")
            || type_name.starts_with("System.Collections.Concurrent.")
            || type_name.starts_with("System.Lazy`") =>
        {
            Waits::AROUND
        }
        _ => Waits::NEVER,
    }
}

/// The types whose methods take a lock.
pub(crate) fn is_lock_type(type_name: &str) -> bool {
    matches!(
        type_name.strip_prefix("System.Threading."),
        Some(
            "Monitor"
                | "Lock"
                | "WaitHandle"
                | "Mutex"
                | "Semaphore"
                | "SemaphoreSlim"
                | "ReaderWriterLockSlim"
        )
    )
}

/// The structures of .NET whose methods only read them. The code of these methods is not checked, so the code that calls
/// one reads the structure. The other structures can change, or order the threads, such as an enumerator or a `SpinLock`.
///
/// `ImmutableArray<T>` is not there: it only contains a reference, and is often a cache that any thread can fill.
pub(crate) fn is_read_only_structure(type_name: &str) -> bool {
    let Some(name) = type_name.strip_prefix("System.") else {
        return false;
    };
    matches!(
        name,
        "Nullable`1"
            | "DateTime"
            | "DateTimeOffset"
            | "DateOnly"
            | "TimeOnly"
            | "TimeSpan"
            | "Guid"
            | "Boolean"
            | "Char"
            | "SByte"
            | "Byte"
            | "Int16"
            | "UInt16"
            | "Int32"
            | "UInt32"
            | "Int64"
            | "UInt64"
            | "Int128"
            | "UInt128"
            | "IntPtr"
            | "UIntPtr"
            | "Half"
            | "Single"
            | "Double"
            | "Decimal"
            | "Index"
            | "Range"
            | "ArraySegment`1"
            | "Memory`1"
            | "ReadOnlyMemory`1"
            | "Collections.Generic.KeyValuePair`2"
            | "Numerics.BigInteger"
            | "Numerics.Complex"
            | "Text.Rune"
            | "Threading.CancellationToken"
    ) || name.starts_with("ValueTuple`")
}

/// The collections of this library never change, so a thread can share one without any order. What they contain is visible
/// to who finds them, but only if the detector follows the references inside them.
pub(crate) fn is_immutable_library(assembly: &str) -> bool {
    assembly == "System.Collections.Immutable"
}

/// The types that implement the atomic operations: their methods are replaced by the compiler.
pub(crate) fn is_atomic_type(type_name: &str) -> bool {
    matches!(type_name, INTERLOCKED | "System.Threading.Volatile")
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::il::signature::VOID;

    #[test]
    fn the_structures_that_change_are_not_read_only() {
        for name in [
            "System.Nullable`1",
            "System.DateTime",
            "System.ValueTuple`2",
        ] {
            assert!(is_read_only_structure(name), "{name}");
        }

        for name in [
            "System.Threading.SpinLock",
            "System.Collections.Generic.List`1+Enumerator",
            "System.HashCode",
            "Nullable`1",
            "Other.DateTime",
        ] {
            assert!(!is_read_only_structure(name), "{name}");
        }
    }

    #[test]
    fn the_threads_wait_around_the_synchronization() {
        const COMPILER: &str = "System.Runtime.CompilerServices.";
        for (type_name, name, expected) in [
            ("System.Threading.Monitor", "Enter", Waits::AROUND),
            ("System.Threading.Interlocked", "Increment", Waits::AROUND),
            ("System.Threading.Tasks.Task`1", "get_Result", Waits::AROUND),
            ("System.Threading.CancellationToken", ".ctor", Waits::NEVER),
            ("System.Threading.Tasks.Task", "get_Factory", Waits::NEVER),
            (
                "System.Collections.Concurrent.ConcurrentQueue`1",
                "Enqueue",
                Waits::AROUND,
            ),
            ("System.Lazy`1", "get_Value", Waits::AROUND),
            ("System.Threading.Thread", "Join", Waits::AFTER),
            ("System.Threading.Thread", "Start", Waits::NEVER),
            ("System.Threading.Tasks.Task", "Run", Waits::NEVER),
            ("System.Threading.Tasks.Task", "Wait", Waits::AROUND),
            ("System.Collections.Generic.List`1", "Add", Waits::NEVER),
            ("My.Threading.Monitor", "Enter", Waits::NEVER),
        ] {
            assert_eq!(waits(type_name, name), expected, "{type_name}.{name}");
        }
        for (type_name, name, expected) in [
            ("AsyncHelpers", "Await", Waits::AFTER),
            ("AsyncTaskMethodBuilder", "SetResult", Waits::BEFORE),
            ("AsyncTaskMethodBuilder", "Start", Waits::NEVER),
            (
                "ConfiguredTaskAwaitable+ConfiguredTaskAwaiter",
                "GetResult",
                Waits::AFTER,
            ),
            ("TaskAwaiter`1", "get_IsCompleted", Waits::NEVER),
            ("Unsafe", "As", Waits::NEVER),
        ] {
            let type_name = format!("{COMPILER}{type_name}");
            assert_eq!(waits(&type_name, name), expected, "{type_name}.{name}");
        }
    }

    #[test]
    fn the_overloads_are_distinguished() {
        // static bool TryEnter(object, int), then static void TryEnter(object, ref bool)
        let timeout = MethodSig::read(&[0, 2, BOOLEAN, 0x1C, I4]).unwrap();
        let by_ref = MethodSig::read(&[0, 2, VOID, 0x1C, BYREF, BOOLEAN]).unwrap();
        let condition = |signature| match find("System.Threading.Monitor", "TryEnter", signature) {
            Some((_, Model::Acquire(_, condition))) => condition,
            other => panic!("{other:?}"),
        };
        assert_eq!(condition(&timeout), Condition::Result);
        assert_eq!(condition(&by_ref), Condition::Argument(1));
        assert_eq!(find("System.Threading.Monitor", "Wait", &by_ref), None);
        // static bool Wait(ObjectHandleOnStack, int), where the first type is a structure
        let internal = MethodSig::read(&[0, 2, BOOLEAN, 0x11, 0x08, I4]).unwrap();
        assert_eq!(find("System.Threading.Monitor", "Wait", &internal), None);
        assert!(find("System.Threading.Monitor", "Wait", &timeout).is_some());
        assert_eq!(find("Other", "TryEnter", &timeout), None);
    }
}
