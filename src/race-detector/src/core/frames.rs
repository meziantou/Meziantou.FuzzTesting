//! The stack of a thread, as recorded by the methods themselves.
//!
//! A frame is identified by the address of one of its local variables. A callee always has a lower address than its
//! caller, on all the supported platforms. So an address higher than a frame proves that this frame is gone, even when
//! an exception skipped the end of the method.

use super::stacks::{Numbering, Site, StackId};

#[derive(Clone, Copy, Debug)]
struct Frame {
    address: usize,
    method: u32,
    caller: Option<StackId>,
    site: Site,
}

/// The frames of a thread, from the outermost one.
#[derive(Debug, Default)]
pub(crate) struct Frames {
    frames: Vec<Frame>,
}

impl Frames {
    /// Records that a method starts.
    pub(crate) fn enter(
        &mut self,
        stacks: &mut impl Numbering,
        address: usize,
        method: u32,
        site: Site,
    ) {
        self.discard_callees(address);
        self.frames.pop_if(|frame| frame.address == address);
        self.push(stacks, address, method, site);
    }

    /// Records that a method ends.
    pub(crate) fn leave(&mut self, address: usize) {
        self.discard_callees(address);
        self.frames.pop_if(|frame| frame.address == address);
    }

    /// Records that an exception leaves the innermost frame, if it is the one of this method.
    pub(crate) fn unwind(&mut self, method: u32) {
        self.frames.pop_if(|frame| frame.method == method);
    }

    /// Records where a method is, and returns the stack.
    pub(crate) fn visit(
        &mut self,
        stacks: &mut impl Numbering,
        address: usize,
        method: u32,
        site: Site,
    ) -> StackId {
        self.discard_callees(address);
        match self.frames.last_mut() {
            Some(frame) if frame.address == address => {
                frame.site = site;
                stacks.number(frame.caller, site)
            }
            // An async method that resumes: its start was recorded on another stack
            _ => self.push(stacks, address, method, site),
        }
    }

    /// Where the innermost method is, for a method that is called at this address without being a part of the stack.
    pub(crate) fn site_of_caller(&mut self, address: usize) -> Option<Site> {
        self.discard_callees(address);
        self.frames.last().map(|frame| frame.site)
    }

    /// The innermost method and its stack, for a method that is called at this address without being a part of the stack.
    pub(crate) fn caller_of(
        &mut self,
        stacks: &mut impl Numbering,
        address: usize,
    ) -> Option<(StackId, Site)> {
        self.discard_callees(address);
        let frame = self.frames.last()?;
        Some((stacks.number(frame.caller, frame.site), frame.site))
    }

    /// Forgets the frames called by the one at this address: they ended without saying so.
    pub(crate) fn discard_callees(&mut self, address: usize) {
        while self
            .frames
            .pop_if(|frame| frame.address < address)
            .is_some()
        {}
    }

    fn push(
        &mut self,
        stacks: &mut impl Numbering,
        address: usize,
        method: u32,
        site: Site,
    ) -> StackId {
        let caller = self
            .frames
            .last()
            .map(|frame| stacks.number(frame.caller, frame.site));
        self.frames.push(Frame {
            address,
            method,
            caller,
            site,
        });
        stacks.number(caller, site)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::core::stacks::Stacks;

    fn visit(frames: &mut Frames, stacks: &mut Stacks, address: usize, site: u32) -> Vec<u32> {
        // The tests use the hundreds of the site as the number of the method
        let id = frames.visit(stacks, address, site.checked_div(100).unwrap(), Site(site));
        stacks.sites(id).iter().map(|site| site.0).collect()
    }

    fn enter(frames: &mut Frames, stacks: &mut Stacks, address: usize, site: u32) {
        frames.enter(stacks, address, site.checked_div(100).unwrap(), Site(site));
    }

    #[test]
    fn the_caller_keeps_the_place_of_its_call() {
        let (mut frames, mut stacks) = (Frames::default(), Stacks::default());
        enter(&mut frames, &mut stacks, 900, 100);
        assert_eq!(visit(&mut frames, &mut stacks, 900, 105), [105]);
        enter(&mut frames, &mut stacks, 800, 200);
        assert_eq!(visit(&mut frames, &mut stacks, 800, 201), [201, 105]);
        frames.leave(800);
        assert_eq!(visit(&mut frames, &mut stacks, 900, 106), [106]);
    }

    #[test]
    fn a_frame_that_did_not_end_normally_is_removed() {
        let (mut frames, mut stacks) = (Frames::default(), Stacks::default());
        enter(&mut frames, &mut stacks, 900, 100);
        enter(&mut frames, &mut stacks, 800, 200);
        enter(&mut frames, &mut stacks, 700, 300);

        // The caller continues after an exception
        assert_eq!(visit(&mut frames, &mut stacks, 900, 101), [101]);

        // Another method takes the address of the one that is gone
        enter(&mut frames, &mut stacks, 800, 200);
        enter(&mut frames, &mut stacks, 800, 400);
        assert_eq!(visit(&mut frames, &mut stacks, 800, 401), [401, 101]);
    }

    #[test]
    fn an_exception_removes_the_frames_that_it_leaves() {
        let (mut frames, mut stacks) = (Frames::default(), Stacks::default());
        enter(&mut frames, &mut stacks, 900, 100);
        enter(&mut frames, &mut stacks, 800, 200);
        frames.unwind(300);
        frames.unwind(2);

        // Called at a lower address than the frame that is gone
        enter(&mut frames, &mut stacks, 700, 300);
        assert_eq!(visit(&mut frames, &mut stacks, 700, 301), [301, 100]);
    }

    #[test]
    fn a_method_that_resumes_on_another_stack_is_added() {
        let (mut frames, mut stacks) = (Frames::default(), Stacks::default());
        assert_eq!(visit(&mut frames, &mut stacks, 500, 107), [107]);
        assert_eq!(visit(&mut frames, &mut stacks, 500, 108), [108]);
    }

    #[test]
    fn recursion_gives_one_frame_per_call() {
        let (mut frames, mut stacks) = (Frames::default(), Stacks::default());
        for address in [900, 800, 700] {
            enter(&mut frames, &mut stacks, address, 100);
            visit(&mut frames, &mut stacks, address, 101);
        }
        assert_eq!(visit(&mut frames, &mut stacks, 700, 102), [102, 101, 101]);
    }
}
