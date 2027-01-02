//! The logic of the detector: the order between threads, the history of the memory and the stacks.
//!
//! Nothing here knows about .NET, so it can be tested by replaying a list of events.

pub(crate) mod clock;
pub(crate) mod delays;
pub(crate) mod filter;
pub(crate) mod frames;
pub(crate) mod hash;
pub(crate) mod history;
pub(crate) mod inputs;
pub(crate) mod limit;
pub(crate) mod locks;
pub(crate) mod moves;
pub(crate) mod order;
pub(crate) mod published;
pub(crate) mod stacks;

#[cfg(test)]
mod replay;
