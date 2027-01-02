//! The locks that the threads hold, and the orders in which they take them.
//!
//! A deadlock is possible when each thread of a group holds a lock that the next one requests. It doesn't have to happen:
//! the requests are remembered, and compared with those of the other threads.

use std::collections::{HashMap, HashSet};

use super::clock::{Clock, Epoch, Strand};
use super::moves::Moves;
use super::order::{Order, Sync};
use super::stacks::{Site, StackId};

/// The number of requests remembered for the same two locks. The oldest ones are forgotten first.
const MAXIMUM_REQUESTS: usize = 8;

/// The number of pairs of locks that are remembered.
const MAXIMUM_PAIRS: usize = 1 << 17;

/// The number of locks in the longest cycle that is searched.
const MAXIMUM_CYCLE: usize = 8;

/// The number of requests that are compared with a new one.
const MAXIMUM_STEPS: usize = 10_000;

/// A lock. Its number never changes, even when its object moves.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub(crate) struct LockId(pub(crate) u64);

/// How an object that can be used in several ways behaves.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Usage {
    Lock,
    /// A semaphore that nobody released yet
    Unknown,
    /// A semaphore that a thread releases for another one
    Signal,
}

#[derive(Debug)]
struct Lock {
    usage: Usage,
    /// Another thread than its owner can release it
    is_semaphore: bool,
    /// Where the code read the lock from a field
    name: Option<Site>,
}

/// A lock that a thread holds.
#[derive(Clone, Copy, Debug)]
struct Held {
    lock: LockId,
    /// Where it was taken, when this is in the checked code
    stack: Option<StackId>,
    /// How many times the thread must release it
    count: u32,
}

/// Who requests something.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Requester {
    pub(crate) thread: u32,
    pub(crate) strand: Strand,
    pub(crate) origin: u32,
    /// The frame of the method that waits
    pub(crate) frame: usize,
    pub(crate) stack: Option<StackId>,
}

/// A request made while another lock was held.
#[derive(Clone, Debug)]
struct Request {
    epoch: Epoch,
    /// What the strand knew
    clock: Clock,
    /// All the locks that the thread held
    held: Vec<LockId>,
    taken_at: StackId,
    requested_at: StackId,
    origin: u32,
}

impl Request {
    /// Whether one of the two is always finished before the other one starts.
    fn is_ordered_with(&self, other: &Self) -> bool {
        self.clock.covers(other.epoch) || other.clock.covers(self.epoch)
    }
}

/// What a thread waits for.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) enum Resource {
    Lock(LockId),
    /// The end of a task or of a thread, identified by the address of its object
    Work(usize),
}

/// A thread that waits without a time limit.
#[derive(Clone, Copy, Debug)]
struct Wait {
    /// Distinguishes all the waits
    number: u64,
    resource: Resource,
    frame: usize,
    stack: Option<StackId>,
    origin: u32,
}

#[derive(Debug, Default)]
struct ThreadLocks {
    held: Vec<Held>,
    /// The monitors that the thread released until something happens, with the number of times that it holds them again
    suspended: Vec<Held>,
    /// A thread that waits for a task can run others
    waits: Vec<Wait>,
    /// What the thread runs, with the frames of the methods that run it
    running: Vec<(usize, usize)>,
}

/// What a thread does in a deadlock.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Side {
    pub(crate) origin: u32,
    pub(crate) holds: Resource,
    /// Where the lock was taken
    pub(crate) taken_at: Option<StackId>,
    pub(crate) requests: Resource,
    pub(crate) requested_at: Option<StackId>,
}

/// Threads that wait for each other.
#[derive(Clone, Debug)]
pub(crate) struct Deadlock {
    pub(crate) sides: Vec<Side>,
    waits: Vec<u64>,
    thread: u32,
    /// The end of a task is only seen a little later. So a deadlock that depends on it must be checked again
    pub(crate) is_certain: bool,
}

/// What a new request shows.
#[derive(Debug, Default)]
pub(crate) struct Findings {
    pub(crate) deadlock: Option<Deadlock>,
    pub(crate) cycles: Vec<Vec<Side>>,
}

/// A cycle that is searched from a request.
struct Search<'locks> {
    locks: &'locks Locks,
    target: LockId,
    path: Vec<(LockId, LockId, &'locks Request)>,
    steps: usize,
}

#[derive(Debug, Default)]
pub(crate) struct Locks {
    /// The order of the strands without the one that the locks give: two threads that use a lock one after the other can
    /// also do it in the other order
    pub(crate) order: Order,
    numbers: HashMap<Sync, LockId>,
    known: HashMap<LockId, Lock>,
    last_lock: u64,
    last_wait: u64,
    owners: HashMap<LockId, u32>,
    threads: HashMap<u32, ThreadLocks>,
    /// The requests, by the lock that was held, then by the one that was requested
    requests: HashMap<LockId, HashMap<LockId, Vec<Request>>>,
    pairs: usize,
    is_incomplete: bool,
}

impl Locks {
    /// Whether something was too big to be checked completely.
    pub(crate) const fn is_incomplete(&self) -> bool {
        self.is_incomplete
    }

    /// The number of pairs of locks that are remembered.
    pub(crate) const fn pair_count(&self) -> usize {
        self.pairs
    }

    fn number(&mut self, sync: Sync, usage: Usage) -> LockId {
        let id = *self.numbers.entry(sync).or_insert_with(|| {
            self.last_lock = self.last_lock.saturating_add(1);
            LockId(self.last_lock)
        });
        self.known.entry(id).or_insert(Lock {
            usage,
            is_semaphore: false,
            name: None,
        });
        id
    }

    /// Adds a semaphore that only one thread can take.
    pub(crate) fn add_semaphore(&mut self, sync: Sync) {
        let id = self.number(sync, Usage::Unknown);
        if let Some(lock) = self.known.get_mut(&id) {
            lock.is_semaphore = true;
        }
    }

    /// Adds a lock that is not always recognized by the methods that use it.
    pub(crate) fn add_lock(&mut self, sync: Sync) {
        self.number(sync, Usage::Lock);
    }

    /// Whether an object was added, or already used as a lock.
    pub(crate) fn is_known(&self, sync: Sync) -> bool {
        self.numbers.contains_key(&sync)
    }

    /// Whether an object keeps the threads apart, instead of waking them.
    pub(crate) fn is_lock(&self, sync: Sync) -> bool {
        self.numbers
            .get(&sync)
            .is_some_and(|lock| self.usage(*lock) != Usage::Signal)
    }

    fn usage(&self, lock: LockId) -> Usage {
        self.known
            .get(&lock)
            .map_or(Usage::Signal, |lock| lock.usage)
    }

    /// Where the code read a lock from a field.
    pub(crate) fn name(&self, lock: LockId) -> Option<Site> {
        self.known.get(&lock)?.name
    }

    pub(crate) fn set_name(&mut self, sync: Sync, name: Site) {
        let id = self.number(sync, Usage::Lock);
        if let Some(lock) = self.known.get_mut(&id) {
            lock.name.get_or_insert(name);
        }
    }

    /// A thread is going to take a lock. `is_limited` tells that it doesn't wait for ever.
    pub(crate) fn request(
        &mut self,
        requester: &Requester,
        sync: Sync,
        is_limited: bool,
    ) -> Findings {
        let lock = self.number(sync, Usage::Lock);
        let thread = self.threads.entry(requester.thread).or_default();
        // A semaphore can't be taken twice, but who takes it again waits for a signal
        if is_limited || thread.held.iter().any(|held| held.lock == lock) {
            return Findings::default();
        }

        let deadlock = self.wait(requester, Resource::Lock(lock));
        let cycles = self.add_requests(requester, lock);
        Findings { deadlock, cycles }
    }

    /// A thread took a lock.
    pub(crate) fn acquire(&mut self, thread: u32, sync: Sync, stack: Option<StackId>) {
        let lock = self.number(sync, Usage::Lock);
        self.owners.insert(lock, thread);
        let thread = self.threads.entry(thread).or_default();
        thread
            .waits
            .pop_if(|wait| wait.resource == Resource::Lock(lock));
        if let Some(held) = thread.held.iter_mut().find(|held| held.lock == lock) {
            held.count = held.count.saturating_add(1);
        } else {
            thread.held.push(Held {
                lock,
                stack,
                count: 1,
            });
        }
    }

    /// A thread is going to release a lock. This can show what a semaphore is, and the deadlocks where it is used.
    pub(crate) fn release(&mut self, thread: u32, sync: Sync) -> Vec<Vec<Side>> {
        let Some(lock) = self.numbers.get(&sync).copied() else {
            return Vec::new();
        };
        let held = &mut self.threads.entry(thread).or_default().held;
        let Some(index) = held.iter().position(|held| held.lock == lock) else {
            self.set_signal(lock);
            return Vec::new();
        };
        if let Some(held) = held.get_mut(index)
            && held.count > 1
        {
            held.count = held.count.saturating_sub(1);
            return Vec::new();
        }

        held.remove(index);
        // The release can be seen late, when another thread already has the lock
        if self.owners.get(&lock) == Some(&thread) {
            self.owners.remove(&lock);
        }
        match self.known.get_mut(&lock) {
            Some(known) if known.usage == Usage::Unknown => {
                known.usage = Usage::Lock;
                self.search_all(lock)
            }
            _ => Vec::new(),
        }
    }

    /// Another thread than the one that took a semaphore releases it.
    fn set_signal(&mut self, lock: LockId) {
        let Some(known) = self.known.get_mut(&lock) else {
            return;
        };
        // Without an owner, it was taken in a way that is not followed, such as `WaitAsync`: this says nothing about the
        // threads that wait for it. For the other locks, it is an error of the program
        let is_signal = known.is_semaphore && self.owners.contains_key(&lock);
        if known.usage == Usage::Lock && !is_signal {
            return;
        }

        known.usage = Usage::Signal;
        if let Some(owner) = self.owners.remove(&lock)
            && let Some(owner) = self.threads.get_mut(&owner)
        {
            owner.held.retain(|held| held.lock != lock);
        }
    }

    /// A thread releases a monitor until something happens, and then requests it again.
    pub(crate) fn suspend(&mut self, requester: &Requester, sync: Sync) -> Vec<Vec<Side>> {
        let lock = self.number(sync, Usage::Lock);
        let thread = self.threads.entry(requester.thread).or_default();
        let Some(index) = thread.held.iter().position(|held| held.lock == lock) else {
            return Vec::new();
        };
        let held = thread.held.remove(index);
        thread.suspended.push(held);
        self.owners.remove(&lock);
        self.add_requests(requester, lock)
    }

    /// The thread has the monitor again.
    pub(crate) fn resume(&mut self, thread: u32, sync: Sync) {
        let lock = self.number(sync, Usage::Lock);
        let locks = self.threads.entry(thread).or_default();
        if let Some(index) = locks.suspended.iter().rposition(|held| held.lock == lock) {
            let held = locks.suspended.remove(index);
            // An exception can have hidden the end of an older one
            locks.suspended.retain(|held| held.lock != lock);
            locks.held.push(held);
            self.owners.insert(lock, thread);
        }
    }

    // What the threads wait for

    /// A thread starts to run something that others can wait for.
    pub(crate) fn run(&mut self, thread: u32, work: usize, frame: usize) {
        self.threads
            .entry(thread)
            .or_default()
            .running
            .push((work, frame));
    }

    /// A thread waits for the end of a task or of another thread.
    pub(crate) fn wait_for_work(&mut self, requester: &Requester, work: usize) -> Option<Deadlock> {
        self.wait(requester, Resource::Work(work))
    }

    fn wait(&mut self, requester: &Requester, resource: Resource) -> Option<Deadlock> {
        self.last_wait = self.last_wait.saturating_add(1);
        let thread = self.threads.entry(requester.thread).or_default();
        thread.waits.retain(|wait| wait.frame > requester.frame);
        thread.waits.push(Wait {
            number: self.last_wait,
            resource,
            frame: requester.frame,
            stack: requester.stack,
            origin: requester.origin,
        });
        self.find_deadlock(requester.thread)
    }

    /// Forgets what a thread waited for and ran in the methods called by this one, or also in this one.
    pub(crate) fn return_to(&mut self, thread: u32, frame: usize, is_included: bool) {
        let is_alive = |other: usize| other > frame || (other == frame && !is_included);
        if let Some(thread) = self.threads.get_mut(&thread) {
            thread.waits.retain(|wait| is_alive(wait.frame));
            thread.running.retain(|(_, frame)| is_alive(*frame));
        }
    }

    /// Whether a thread waits for something.
    pub(crate) fn is_waiting(&self, thread: u32) -> bool {
        self.threads
            .get(&thread)
            .is_some_and(|thread| !thread.waits.is_empty())
    }

    /// Who can end a wait, when it is certain that nobody else can.
    fn owner(&self, resource: Resource) -> Option<u32> {
        match resource {
            Resource::Lock(lock) if self.usage(lock) == Usage::Lock => {
                self.owners.get(&lock).copied()
            }
            Resource::Lock(_) => None,
            Resource::Work(work) => self
                .threads
                .iter()
                .find(|(_, thread)| thread.running.iter().any(|(item, _)| *item == work))
                .map(|(number, _)| *number),
        }
    }

    /// Finds the threads that wait for each other, from one of them.
    fn find_deadlock(&self, first: u32) -> Option<Deadlock> {
        let mut steps: Vec<(u32, &Wait)> = Vec::new();
        let mut current = first;
        while !steps.iter().any(|(thread, _)| *thread == current) {
            let wait = self.threads.get(&current)?.waits.last()?;
            steps.push((current, wait));
            current = self.owner(wait.resource)?;
        }
        if current != first || steps.len() < 2 {
            return None;
        }

        // Each thread holds what the previous one waits for
        let previous = steps.iter().cycle().skip(steps.len().saturating_sub(1));
        let sides = steps
            .iter()
            .zip(previous)
            .map(|((thread, wait), (_, previous))| Side {
                origin: wait.origin,
                holds: previous.resource,
                taken_at: self.taken_at(*thread, previous.resource),
                requests: wait.resource,
                requested_at: wait.stack,
            })
            .collect();
        Some(Deadlock {
            sides,
            waits: steps.iter().map(|(_, wait)| wait.number).collect(),
            thread: first,
            is_certain: steps
                .iter()
                .all(|(_, wait)| matches!(wait.resource, Resource::Lock(_))),
        })
    }

    fn taken_at(&self, thread: u32, resource: Resource) -> Option<StackId> {
        let held = &self.threads.get(&thread)?.held;
        held.iter()
            .find(|held| Resource::Lock(held.lock) == resource)?
            .stack
    }

    /// Whether no thread of a deadlock did anything since it was found.
    pub(crate) fn is_still_blocked(&self, deadlock: &Deadlock) -> bool {
        self.find_deadlock(deadlock.thread)
            .is_some_and(|current| current.waits == deadlock.waits)
    }

    // The orders of the locks

    /// Remembers the order between the locks that a thread holds and the one that it requests. Returns the cycles.
    fn add_requests(&mut self, requester: &Requester, lock: LockId) -> Vec<Vec<Side>> {
        let (Some(stack), Some(thread)) = (requester.stack, self.threads.get(&requester.thread))
        else {
            return Vec::new();
        };
        let taken: Vec<(LockId, StackId)> = thread
            .held
            .iter()
            .filter_map(|held| Some((held.lock, held.stack?)))
            .collect();
        if taken.is_empty() {
            return Vec::new();
        }

        let mut held: Vec<LockId> = thread.held.iter().map(|held| held.lock).collect();
        held.sort_unstable();
        let mut cycles = Vec::new();
        for (from, taken_at) in taken {
            let request = Request {
                epoch: self.order.now(requester.strand),
                clock: self
                    .order
                    .clock(requester.strand)
                    .map_or_else(Clock::default, |clock| clock.clone()),
                held: held.clone(),
                taken_at,
                requested_at: stack,
                origin: requester.origin,
            };
            self.remember(from, lock, request.clone());
            cycles.extend(self.search(from, lock, &request));
        }

        cycles
    }

    fn remember(&mut self, from: LockId, to: LockId, request: Request) {
        let is_full = self.pairs >= MAXIMUM_PAIRS;
        let requests = self.requests.entry(from).or_default();
        if !requests.contains_key(&to) {
            if is_full {
                self.is_incomplete = true;
                return;
            }
            self.pairs = self.pairs.saturating_add(1);
        }

        let requests = requests.entry(to).or_default();
        // What comes after the new request also comes after the previous ones of the same strand
        requests.retain(|old| {
            old.epoch.strand != request.epoch.strand
                || old.held != request.held
                || old.requested_at != request.requested_at
        });
        if requests.len() >= MAXIMUM_REQUESTS {
            requests.remove(0);
        }
        requests.push(request);
    }

    /// Finds a cycle that contains a request.
    fn search(&mut self, from: LockId, to: LockId, request: &Request) -> Option<Vec<Side>> {
        if self.usage(from) != Usage::Lock || self.usage(to) != Usage::Lock {
            return None;
        }

        let mut search = Search {
            locks: self,
            target: from,
            path: vec![(from, to, request)],
            steps: 0,
        };
        let is_found = search.visit(to);
        let is_incomplete = search.steps > MAXIMUM_STEPS;
        let sides = is_found.then(|| {
            search
                .path
                .iter()
                .map(|(from, to, request)| Side {
                    origin: request.origin,
                    holds: Resource::Lock(*from),
                    taken_at: Some(request.taken_at),
                    requests: Resource::Lock(*to),
                    requested_at: Some(request.requested_at),
                })
                .collect()
        });
        self.is_incomplete |= is_incomplete;
        sides
    }

    /// Finds the cycles that contain a lock.
    fn search_all(&mut self, lock: LockId) -> Vec<Vec<Side>> {
        let requests: Vec<(LockId, Request)> = self
            .requests
            .get(&lock)
            .into_iter()
            .flatten()
            .flat_map(|(to, requests)| requests.iter().map(|request| (*to, request.clone())))
            .collect();
        requests
            .iter()
            .filter_map(|(to, request)| self.search(lock, *to, request))
            .collect()
    }

    /// Whether the same lock keeps two requests apart.
    fn is_guarded(&self, left: &Request, right: &Request) -> bool {
        left.held
            .iter()
            .any(|lock| right.held.contains(lock) && self.usage(*lock) != Usage::Signal)
    }

    /// Forgets all the requests, the orders that are only needed to compare them, and the locks that no thread uses now.
    pub(crate) fn forget(&mut self) {
        self.requests = HashMap::new();
        self.pairs = 0;
        self.order.forget_all();

        let mut used = HashSet::new();
        for thread in self.threads.values() {
            used.extend(
                thread
                    .held
                    .iter()
                    .chain(&thread.suspended)
                    .map(|held| held.lock),
            );
            used.extend(thread.waits.iter().filter_map(|wait| match wait.resource {
                Resource::Lock(lock) => Some(lock),
                Resource::Work(_) => None,
            }));
        }
        // Only the creation of the other ones tells that they are locks
        self.numbers = std::mem::take(&mut self.numbers)
            .into_iter()
            .filter(|(sync, lock)| !sync.kind.is_lock() || used.contains(lock))
            .collect();
        let remembered: HashSet<LockId> = self.numbers.values().copied().collect();
        self.known = std::mem::take(&mut self.known)
            .into_iter()
            .filter(|(lock, _)| remembered.contains(lock))
            .collect();
    }

    /// Follows the objects that moved, and forgets those that don't exist anymore.
    pub(crate) fn relocate(&mut self, moves: &Moves) {
        self.order.relocate(moves);
        self.numbers = std::mem::take(&mut self.numbers)
            .into_iter()
            .filter_map(|(sync, lock)| Some((sync.relocate(moves)?, lock)))
            .collect();
        if self.numbers.len() < self.known.len() {
            let alive: HashSet<LockId> = self.numbers.values().copied().collect();
            self.known.retain(|lock, _| alive.contains(lock));
            self.owners.retain(|lock, _| alive.contains(lock));
            self.requests.retain(|lock, requests| {
                requests.retain(|lock, _| alive.contains(lock));
                alive.contains(lock) && !requests.is_empty()
            });
            self.pairs = self.requests.values().map(HashMap::len).sum();
        }
        for thread in self.threads.values_mut() {
            thread.running = std::mem::take(&mut thread.running)
                .into_iter()
                .filter_map(|(work, frame)| Some((moves.locate(work)?, frame)))
                .collect();
            for wait in &mut thread.waits {
                if let Resource::Work(work) = &mut wait.resource {
                    // The thread that waits keeps the object alive
                    *work = moves.locate(*work).unwrap_or(*work);
                }
            }
        }
    }
}

impl Search<'_> {
    /// Continues the path after this lock. Returns whether it is a cycle.
    fn visit(&mut self, lock: LockId) -> bool {
        let (locks, target) = (self.locks, self.target);
        let Some(next) = locks.requests.get(&lock) else {
            return false;
        };
        // The shortest cycle is the easiest one to understand
        let last = next.get_key_value(&target);
        let others = next.iter().filter(|(to, _)| **to != target);
        for (to, requests) in last.into_iter().chain(others) {
            if locks.usage(*to) != Usage::Lock
                || self.path.iter().any(|(_, requested, _)| requested == to)
            {
                continue;
            }
            for request in requests.iter().rev() {
                self.steps = self.steps.saturating_add(1);
                if self.steps > MAXIMUM_STEPS {
                    return false;
                }
                let is_apart = self.path.iter().any(|(_, _, other)| {
                    other.is_ordered_with(request) || locks.is_guarded(other, request)
                });
                if is_apart {
                    continue;
                }

                self.path.push((lock, *to, request));
                if *to == target || (self.path.len() < MAXIMUM_CYCLE && self.visit(*to)) {
                    return true;
                }
                self.path.pop();
            }
        }

        false
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::core::order::SyncKind;
    use crate::core::stacks::Stacks;

    const A: usize = 0x10_000;
    const B: usize = 0x20_000;
    const C: usize = 0x30_000;
    const G: usize = 0x40_000;

    fn lock(address: usize) -> Sync {
        Sync {
            kind: SyncKind::Lock,
            address,
        }
    }

    fn semaphore(address: usize) -> Sync {
        Sync {
            kind: SyncKind::Signal,
            address,
        }
    }

    /// Runs threads that have one strand each.
    #[derive(Default)]
    struct Program {
        locks: Locks,
        stacks: Stacks,
        strands: Vec<Strand>,
        places: u32,
        cycles: Vec<Vec<Side>>,
        deadlocks: Vec<Deadlock>,
    }

    impl Program {
        fn start(&mut self) -> u32 {
            self.strands.push(self.locks.order.start());
            u32::try_from(self.strands.len()).unwrap().saturating_sub(1)
        }

        fn requester(&mut self, thread: u32) -> Requester {
            self.places = self.places.saturating_add(1);
            Requester {
                thread,
                strand: self.strands[usize::try_from(thread).unwrap()],
                origin: thread,
                frame: 100,
                stack: Some(self.stacks.add(None, Site(self.places))),
            }
        }

        fn request(&mut self, thread: u32, sync: Sync) -> Option<StackId> {
            let requester = self.requester(thread);
            let findings = self.locks.request(&requester, sync, false);
            self.cycles.extend(findings.cycles);
            self.deadlocks.extend(findings.deadlock);
            requester.stack
        }

        fn take(&mut self, thread: u32, sync: Sync) {
            let stack = self.request(thread, sync);
            self.locks.acquire(thread, sync, stack);
        }

        fn release(&mut self, thread: u32, sync: Sync) {
            let cycles = self.locks.release(thread, sync);
            self.cycles.extend(cycles);
        }

        /// Takes locks one inside the other, and releases them.
        fn nest(&mut self, thread: u32, syncs: &[Sync]) {
            for sync in syncs {
                self.take(thread, *sync);
            }
            for sync in syncs.iter().rev() {
                self.release(thread, *sync);
            }
        }

        /// The first thread is before the second one.
        fn order(&mut self, before: u32, after: u32) {
            let handoff = Sync {
                kind: SyncKind::Handoff,
                address: 0x90_000,
            };
            let strand = |thread| self.strands[usize::try_from(thread).unwrap()];
            self.locks.order.release(strand(before), handoff);
            self.locks.order.acquire(strand(after), handoff);
        }
    }

    #[test]
    fn two_threads_with_opposite_orders_can_block_each_other() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(A), lock(B)]);
        assert_eq!(program.cycles.len(), 0);
        program.nest(second, &[lock(B), lock(A)]);

        assert_eq!(program.cycles.len(), 1);
        let cycle = &program.cycles[0];
        assert_eq!(cycle.len(), 2);
        assert_eq!(cycle[0].holds, cycle[1].requests);
        assert_eq!(cycle[1].holds, cycle[0].requests);
        assert_ne!(cycle[0].origin, cycle[1].origin);
        assert_eq!(program.deadlocks.len(), 0);
    }

    #[test]
    fn the_same_order_is_silent() {
        let mut program = Program::default();
        for _ in 0..3 {
            let thread = program.start();
            program.nest(thread, &[lock(A), lock(B), lock(C)]);
            program.nest(thread, &[lock(A), lock(C)]);
        }
        assert_eq!(program.cycles.len(), 0);
    }

    #[test]
    fn three_threads_can_block_each_other() {
        let mut program = Program::default();
        for pair in [[A, B], [B, C], [C, A]] {
            assert_eq!(program.cycles.len(), 0);
            let thread = program.start();
            program.nest(thread, &pair.map(lock));
        }
        assert_eq!(program.cycles.len(), 1);
        assert_eq!(program.cycles[0].len(), 3);
    }

    #[test]
    fn a_thread_cannot_block_itself() {
        let mut program = Program::default();
        let thread = program.start();
        program.nest(thread, &[lock(A), lock(B)]);
        program.nest(thread, &[lock(B), lock(A)]);
        assert_eq!(program.cycles.len(), 0);
    }

    #[test]
    fn two_strands_of_the_same_cycle_must_be_different() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(A), lock(B)]);
        program.nest(first, &[lock(B), lock(C)]);
        program.nest(second, &[lock(C), lock(A)]);
        assert_eq!(program.cycles.len(), 0);
    }

    #[test]
    fn a_third_lock_keeps_the_threads_apart() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(G), lock(A), lock(B)]);
        program.nest(second, &[lock(G), lock(B), lock(A)]);
        assert_eq!(program.cycles.len(), 0);

        // Without this lock, it is possible
        program.nest(second, &[lock(B), lock(A)]);
        assert_eq!(program.cycles.len(), 1);
    }

    #[test]
    fn a_limited_request_is_not_a_part_of_a_cycle() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(A), lock(B)]);
        program.take(second, lock(B));
        let requester = program.requester(second);
        let findings = program.locks.request(&requester, lock(A), true);
        assert_eq!(findings.cycles.len(), 0);

        // But the lock is held, so the next request counts
        program.locks.acquire(second, lock(A), requester.stack);
        program.take(second, lock(C));
        program.nest(first, &[lock(C), lock(A)]);
        assert_eq!(program.cycles.len(), 1);
    }

    #[test]
    fn a_lock_taken_twice_is_released_twice() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(A), lock(B)]);
        program.nest(second, &[lock(B), lock(B)]);
        program.take(second, lock(A));
        assert_eq!(program.cycles.len(), 0);
        program.release(second, lock(A));

        program.take(second, lock(B));
        program.take(second, lock(B));
        program.release(second, lock(B));
        program.take(second, lock(A));
        assert_eq!(program.cycles.len(), 1);
    }

    #[test]
    fn what_never_runs_together_is_silent() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(A), lock(B)]);
        program.order(first, second);
        program.nest(second, &[lock(B), lock(A)]);
        assert_eq!(program.cycles.len(), 0);

        // The same requests later, which nothing orders
        program.nest(first, &[lock(A), lock(B)]);
        assert_eq!(program.cycles.len(), 1);
    }

    #[test]
    fn the_order_of_old_requests_is_remembered() {
        let mut program = Program::default();
        let threads = [program.start(), program.start(), program.start()];
        program.nest(threads[0], &[lock(A), lock(B)]);
        program.order(threads[0], threads[1]);
        program.nest(threads[1], &[lock(B), lock(C)]);
        program.nest(threads[2], &[lock(C), lock(A)]);
        assert_eq!(program.cycles.len(), 0);
    }

    #[test]
    fn a_monitor_is_requested_again_after_a_wait() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(A), lock(B)]);
        program.take(second, lock(A));
        program.take(second, lock(B));
        assert_eq!(program.cycles.len(), 0);
        let requester = program.requester(second);
        let cycles = program.locks.suspend(&requester, lock(A));
        assert_eq!(cycles.len(), 1);

        // It is not held during the wait
        program.nest(first, &[lock(A)]);
        program.locks.resume(second, lock(A));
        program.request(first, lock(A));
        program.request(second, lock(C));
        assert_eq!(program.deadlocks.len(), 0);
    }

    #[test]
    fn a_semaphore_is_a_lock_when_its_owner_releases_it() {
        let mut program = Program::default();
        program.locks.add_semaphore(semaphore(A));
        let (first, second) = (program.start(), program.start());
        program.take(first, semaphore(A));
        program.take(first, lock(B));
        program.release(first, lock(B));
        program.take(second, lock(B));
        program.request(second, semaphore(A));
        assert_eq!(program.cycles.len(), 0);
        program.release(first, semaphore(A));
        assert_eq!(program.cycles.len(), 1);
    }

    #[test]
    fn a_semaphore_released_by_another_thread_is_a_signal() {
        let mut program = Program::default();
        program.locks.add_semaphore(semaphore(A));
        let (first, second) = (program.start(), program.start());
        program.take(first, semaphore(A));
        program.take(first, lock(B));
        program.release(second, semaphore(A));
        program.release(first, lock(B));
        program.nest(first, &[semaphore(A), lock(B)]);
        program.nest(second, &[lock(B), semaphore(A)]);
        assert_eq!(program.cycles.len(), 0);
    }

    #[test]
    fn a_semaphore_used_as_a_lock_can_become_a_signal() {
        let mut program = Program::default();
        program.locks.add_semaphore(semaphore(A));
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[semaphore(A)]);

        // The code continues on another thread after an `await`
        program.take(first, semaphore(A));
        program.release(second, semaphore(A));
        program.nest(first, &[lock(B)]);
        program.nest(second, &[lock(B), semaphore(A)]);
        assert_eq!(program.cycles.len(), 0);
    }

    #[test]
    fn a_semaphore_taken_in_an_unknown_way_is_still_a_lock() {
        let mut program = Program::default();
        program.locks.add_semaphore(semaphore(A));
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[semaphore(A)]);
        program.release(second, semaphore(A));
        program.nest(first, &[semaphore(A), lock(B)]);
        program.nest(second, &[lock(B), semaphore(A)]);
        assert_eq!(program.cycles.len(), 1);
    }

    #[test]
    fn a_late_release_keeps_the_new_owner() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.take(first, lock(A));
        program.take(second, lock(A));
        program.release(first, lock(A));

        program.take(first, lock(B));
        program.request(second, lock(B));
        program.request(first, lock(A));
        assert_eq!(program.deadlocks.len(), 1);
    }

    #[test]
    fn the_orders_survive_a_collection() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(A), lock(B)]);
        program.nest(first, &[lock(A), lock(C)]);

        // A and B are exchanged, and C is freed
        let mut moves = Moves::default();
        moves.collect(A, 0x30_000);
        moves.keep(A, B, 0x1000);
        moves.keep(B, A, 0x1000);
        moves.prepare();
        program.locks.relocate(&moves);

        assert_eq!(program.locks.pair_count(), 1);
        program.nest(second, &[lock(B), lock(A)]);
        program.nest(second, &[lock(C), lock(B)]);
        assert_eq!(program.cycles.len(), 0);
        program.nest(second, &[lock(A), lock(B)]);
        assert_eq!(program.cycles.len(), 1);
    }

    #[test]
    fn nothing_is_reported_from_what_is_forgotten() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.nest(first, &[lock(A), lock(B)]);
        program.locks.forget();
        program.nest(second, &[lock(B), lock(A)]);
        assert_eq!(program.cycles.len(), 0);
        program.nest(first, &[lock(A), lock(B)]);
        assert_eq!(program.cycles.len(), 1);
    }

    #[test]
    fn only_the_locks_in_use_are_remembered() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.locks.add_semaphore(semaphore(C));
        for address in 1..100 {
            program.nest(first, &[lock(0x50_000 + address)]);
        }
        program.take(first, lock(A));
        program.take(second, lock(B));
        program.locks.forget();

        assert_eq!(program.locks.numbers.len(), 3);
        assert_eq!(program.locks.known.len(), 3);
        assert!(program.locks.is_known(semaphore(C)));
        program.request(first, lock(B));
        program.request(second, lock(A));
        assert_eq!(program.deadlocks.len(), 1);
    }

    #[test]
    fn two_threads_block_each_other() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.take(first, lock(A));
        program.take(second, lock(B));
        program.request(first, lock(B));
        assert_eq!(program.deadlocks.len(), 0);
        program.request(second, lock(A));

        assert_eq!(program.deadlocks.len(), 1);
        let deadlock = &program.deadlocks[0];
        assert!(deadlock.is_certain);
        assert_eq!(deadlock.sides.len(), 2);
        assert!(deadlock.sides.iter().all(|side| side.taken_at.is_some()));
        assert_eq!(deadlock.sides[0].holds, deadlock.sides[1].requests);
        assert!(program.locks.is_still_blocked(deadlock));
    }

    #[test]
    fn a_thread_that_waits_for_a_free_lock_is_not_blocked() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.take(first, lock(A));
        program.take(second, lock(B));
        program.request(first, lock(B));
        program.release(second, lock(B));
        program.request(second, lock(A));
        assert_eq!(program.deadlocks.len(), 0);
    }

    #[test]
    fn a_thread_waits_for_a_task_that_needs_its_lock() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.take(first, lock(A));
        let requester = program.requester(first);
        assert!(program.locks.wait_for_work(&requester, C).is_none());
        program.locks.run(second, C, 500);
        program.request(second, lock(A));

        let deadlock = program.deadlocks.pop().unwrap();
        assert!(!deadlock.is_certain);
        assert!(program.locks.is_still_blocked(&deadlock));

        // The first thread was only slow to see that the task is finished
        program.locks.return_to(first, 100, true);
        assert!(!program.locks.is_still_blocked(&deadlock));
        assert!(!program.locks.is_waiting(first));
    }

    #[test]
    fn a_wait_ends_with_its_method() {
        let mut program = Program::default();
        let (first, second) = (program.start(), program.start());
        program.locks.run(first, C, 500);
        program.take(second, lock(A));
        program.request(first, lock(A)); // At 100
        program.locks.return_to(first, 100, false);
        assert!(program.locks.is_waiting(first));
        program.locks.return_to(first, 200, false);
        assert!(!program.locks.is_waiting(first));

        // But what runs in an outer method continues
        program.request(first, lock(A));
        let requester = program.requester(second);
        assert!(program.locks.wait_for_work(&requester, C).is_some());
        program.locks.return_to(first, 500, true);
        assert!(program.locks.wait_for_work(&requester, C).is_none());
    }
}
