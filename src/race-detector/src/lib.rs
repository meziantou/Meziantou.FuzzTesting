//! Data race detector for .NET.
//!
//! The library is loaded by the runtime as a profiler. It adds calls to the methods of the program when their module
//! loads, and reports two accesses to the same memory that nothing orders.

mod channel;
mod clr;
mod core;
mod detector;
mod exports;
mod glob;
mod hooks;
mod il;
mod json;
mod log;
mod memory;
mod platform;
mod probe;
mod profiler;
mod rewriter;
mod selection;
mod settings;
