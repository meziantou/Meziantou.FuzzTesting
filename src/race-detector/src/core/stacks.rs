//! Stacks, stored once each.

use std::collections::HashMap;

use super::hash::FastMap;

/// A place in the code under test. The meaning of the number belongs to the caller.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub(crate) struct Site(pub(crate) u32);

/// A stack: a place, and the stack of its caller.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) struct StackId(u32);

/// Gives the number of each stack.
pub(crate) trait Numbering {
    fn number(&mut self, caller: Option<StackId>, site: Site) -> StackId;
}

/// After this number of stacks, a thread forgets those that it knows.
const MAXIMUM_KNOWN: usize = 1 << 14;

/// The stacks that a thread already used. It asks the others to `find`.
#[derive(Debug)]
pub(crate) struct Known<'thread, F> {
    pub(crate) stacks: &'thread mut KnownStacks,
    pub(crate) find: F,
}

pub(crate) type KnownStacks = FastMap<(Option<StackId>, Site), StackId>;

impl<F: FnMut(Option<StackId>, Site) -> StackId> Numbering for Known<'_, F> {
    fn number(&mut self, caller: Option<StackId>, site: Site) -> StackId {
        if let Some(id) = self.stacks.get(&(caller, site)) {
            return *id;
        }

        let id = (self.find)(caller, site);
        if self.stacks.len() >= MAXIMUM_KNOWN {
            self.stacks.clear();
        }
        self.stacks.insert((caller, site), id);
        id
    }
}

/// All the stacks seen so far, as a tree that shares the callers.
#[derive(Debug, Default)]
pub(crate) struct Stacks {
    nodes: Vec<(Option<StackId>, Site)>,
    ids: HashMap<(Option<StackId>, Site), StackId>,
    /// After this number of stacks, the new ones only have their two innermost places
    limit: Option<usize>,
}

impl Numbering for Stacks {
    fn number(&mut self, caller: Option<StackId>, site: Site) -> StackId {
        self.add(caller, site)
    }
}

impl Stacks {
    pub(crate) const fn limit(&mut self, count: usize) {
        self.limit = Some(count);
    }

    /// Whether the new stacks are not complete.
    pub(crate) fn is_full(&self) -> bool {
        self.limit.is_some_and(|limit| self.nodes.len() >= limit)
    }

    pub(crate) fn add(&mut self, caller: Option<StackId>, site: Site) -> StackId {
        if let Some(id) = self.ids.get(&(caller, site)) {
            return *id;
        }

        // The number of pairs of places is limited by the size of the program, and not by what it does
        let caller = if self.is_full() {
            caller
                .and_then(|caller| self.node(caller))
                .map(|(_, caller)| self.intern(None, caller))
        } else {
            caller
        };
        self.intern(caller, site)
    }

    fn intern(&mut self, caller: Option<StackId>, site: Site) -> StackId {
        *self.ids.entry((caller, site)).or_insert_with(|| {
            let id = StackId(u32::try_from(self.nodes.len()).unwrap_or(u32::MAX));
            self.nodes.push((caller, site));
            id
        })
    }

    fn node(&self, stack: StackId) -> Option<(Option<StackId>, Site)> {
        self.nodes.get(usize::try_from(stack.0).ok()?).copied()
    }

    /// The places of a stack, from the innermost one.
    pub(crate) fn sites(&self, stack: StackId) -> Vec<Site> {
        let mut sites = Vec::new();
        let mut current = Some(stack);
        while let Some((caller, site)) = current.and_then(|id| self.node(id)) {
            sites.push(site);
            current = caller;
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

    #[test]
    fn a_known_stack_is_only_searched_once() {
        let mut stacks = Stacks::default();
        let mut known = KnownStacks::default();
        let mut searches = 0_usize;
        let mut number = |caller, site| {
            let mut numbering = Known {
                stacks: &mut known,
                find: |caller, site| {
                    searches = searches.strict_add(1);
                    stacks.add(caller, site)
                },
            };
            numbering.number(caller, site)
        };
        let main = number(None, Site(1));
        let left = number(Some(main), Site(2));
        assert_eq!(number(Some(main), Site(2)), left);
        assert_ne!(number(None, Site(2)), left);
        assert_eq!(searches, 3);
    }

    #[test]
    fn a_new_stack_over_the_limit_keeps_its_two_innermost_places() {
        let mut stacks = Stacks::default();
        stacks.limit(3);
        let main = stacks.add(None, Site(1));
        let middle = stacks.add(Some(main), Site(2));
        let known = stacks.add(Some(middle), Site(3));
        assert!(stacks.is_full());

        assert_eq!(stacks.add(Some(middle), Site(3)), known);
        assert_eq!(stacks.sites(known), [Site(3), Site(2), Site(1)]);
        let new = stacks.add(Some(middle), Site(4));
        assert_eq!(stacks.sites(new), [Site(4), Site(2)]);
        let deeper = stacks.add(Some(new), Site(5));
        assert_eq!(stacks.sites(deeper), [Site(5), Site(4)]);

        let count = stacks.nodes.len();
        for _ in 0..3 {
            let new = stacks.add(Some(middle), Site(4));
            stacks.add(Some(new), Site(5));
        }
        assert_eq!(stacks.nodes.len(), count, "the same calls use no memory");
    }
}
