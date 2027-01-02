//! The interfaces between the runtime and a profiler.
//!
//! The declarations come from `corprof.idl` and `cor.h` of `dotnet/runtime` (see `THIRD-PARTY-NOTICES.md`).

pub(crate) mod callback;
pub(crate) mod com;
pub(crate) mod info;
pub(crate) mod metadata;
pub(crate) mod object;
