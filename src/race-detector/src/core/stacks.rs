//! Stacks, stored once each.

use std::collections::HashMap;

/// A place in the code under test. The meaning of the number belongs to the caller.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub(crate) struct Site(pub(crate) u32);

/// A stack: a place, and the stack of its caller.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) struct StackId(usize);

/// All the stacks seen so far, as a tree that shares the callers.
#[derive(Debug, Default)]
pub(crate) struct Stacks {
    nodes: Vec<(Option<StackId>, Site)>,
    ids: HashMap<(Option<StackId>, Site), StackId>,
}

impl Stacks {
    pub(crate) fn add(&mut self, caller: Option<StackId>, site: Site) -> StackId {
        *self.ids.entry((caller, site)).or_insert_with(|| {
            let id = StackId(self.nodes.len());
            self.nodes.push((caller, site));
            id
        })
    }

    /// The places of a stack, from the innermost one.
    pub(crate) fn sites(&self, stack: StackId) -> Vec<Site> {
        let mut sites = Vec::new();
        let mut current = Some(stack);
        while let Some((caller, site)) = current.and_then(|id| self.nodes.get(id.0)) {
            sites.push(*site);
            current = *caller;
        }

        sites
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_same_stack_has_the_same_id() {
        let mut stacks = Stacks::default();
        let main = stacks.add(None, Site(1));
        let left = stacks.add(Some(main), Site(2));
        let right = stacks.add(Some(main), Site(3));

        assert_eq!(stacks.add(Some(main), Site(2)), left);
        assert_ne!(left, right);
        assert_eq!(stacks.sites(right), [Site(3), Site(1)]);
    }
}
