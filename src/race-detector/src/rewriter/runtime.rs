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

/// What is added to a method of .NET.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Model {
    /// Takes the lock of an object
    Acquire(Source, Condition),
    /// Releases the lock of an object
    Release(Source),
    /// `Monitor.Wait`: releases the lock, then takes it again
    Wait(Source),
    /// Gives an object to who will run it
    Give(Source),
    /// Gives an object to a service that will run it
    GiveToService(Source),
    /// Gives the content of an object to a service, which will give it to someone else
    GiveContent(Source),
    /// Takes an object from a service, with its content
    TakeContent(Source),
    /// Uses what belongs to the current thread
    UseThreadData,
    /// Runs an object, whose strand is only ordered after those who gave it
    Run(Source),
    /// Runs the first method of a thread
    RunThread(Source),
    /// Waits for the end of a thread
    Join(Source, Condition),
    /// Only uses locks and caches that the whole process shares
    Service,
}

impl Model {
    const fn source(self) -> Option<Source> {
        Some(match self {
            Self::Acquire(source, _)
            | Self::Release(source)
            | Self::Wait(source)
            | Self::Give(source)
            | Self::GiveToService(source)
            | Self::GiveContent(source)
            | Self::TakeContent(source)
            | Self::Run(source)
            | Self::RunThread(source)
            | Self::Join(source, _) => source,
            Self::Service | Self::UseThreadData => return None,
        })
    }

    /// The synchronization made by the method is an implementation detail.
    pub(crate) const fn is_service(self) -> bool {
        matches!(
            self,
            Self::Acquire(..)
                | Self::Release(_)
                | Self::Wait(_)
                | Self::GiveToService(_)
                | Self::GiveContent(_)
                | Self::TakeContent(_)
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

/// The number of different methods in the table. All of them must exist, otherwise this version is not supported.
pub(crate) const KNOWN_COUNT: usize = KNOWN.len();

/// Finds the meaning of a method, and its index in the table.
pub(crate) fn find(type_name: &str, name: &str, signature: &MethodSig) -> Option<(usize, Model)> {
    let (index, known) = KNOWN.iter().enumerate().find(|(_, known)| {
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
        Model::Join(..) if !last.is_some_and(|last| last.is(I4)) => return None,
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
        Source::Argument(index) => index,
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

/// The types that implement the atomic operations: their methods are replaced by the compiler.
pub(crate) fn is_atomic_type(type_name: &str) -> bool {
    matches!(
        type_name,
        "System.Threading.Interlocked" | "System.Threading.Volatile"
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::il::signature::VOID;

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
