//! The state of the detector: the history of the program, and what each thread is doing.

use std::cell::{Cell, RefCell};
use std::collections::hash_map::Entry;
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, LazyLock, Mutex, MutexGuard, OnceLock, PoisonError};
use std::thread::{self, sleep};
use std::time::Duration;

use crate::channel::Channels;
use crate::core::clock::{Clock, Epoch, Strand};
use crate::core::delays::{Decider, Identity, Place};
use crate::core::filter::Filter;
use crate::core::frames::Frames;
use crate::core::hash::FastMap;
use crate::core::history::{Access, AccessKind, History, PastAccess};
use crate::core::inputs::{Inputs, Origin, Origins};
use crate::core::limit::{Limit, Memory};
use crate::core::locks::{Deadlock, Findings, LockId, Locks, Requester, Resource, Side};
use crate::core::moves::Moves;
use crate::core::order::{self, Order, SharedClock, Sync, SyncKind};
use crate::core::published::Published;
use crate::core::stacks::{Known, KnownStacks, Site, StackId, Stacks};
use crate::log::{self, Object};
use crate::memory;
use crate::platform::StackEnd;
use crate::settings::{self, GcMode};

/// The addresses below are never valid: they come from a field of a null pointer.
pub(crate) const FIRST_VALID_ADDRESS: usize = 0x1000;

/// The stacks can use one of this number of parts of the memory. They are never forgotten.
const STACKS_PART: usize = 4;

/// The memory used by a stack, with its entry in the table.
const STACK_SIZE: usize = 64;

/// How long the threads of a deadlock do nothing before it is reported, when it is not certain. They must be reported
/// within 5 seconds.
const CONFIRMATION: Duration = Duration::from_secs(2);

/// How the threads wait.
#[derive(Debug)]
struct Delays {
    seed: u64,
    /// Writes each delay
    trace: bool,
}

/// Without it, the threads never wait.
static DELAYS: OnceLock<Delays> = OnceLock::new();

/// The number of times that a thread waited.
static WAITS: AtomicU64 = AtomicU64::new(0);

/// A method with hooks.
#[derive(Debug)]
pub(crate) struct MethodInfo {
    pub(crate) name: String,
    pub(crate) module: String,
    pub(crate) token: u32,
}

/// The object of a reference.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Target {
    pub(crate) address: usize,
    /// The number of bytes from its address to its end
    pub(crate) length: usize,
}

/// What an access reads or writes.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Value {
    pub(crate) size: usize,
    /// It is a reference, or a structure that only contains one
    pub(crate) is_reference: bool,
}

/// A place in a method.
#[derive(Debug)]
pub(crate) struct SiteInfo {
    /// The index of the method
    pub(crate) method: u32,
    /// The offset in the original IL
    pub(crate) offset: u32,
    /// The field that is accessed
    pub(crate) field: Option<String>,
    /// Whether the value accessed can be a reference to an object. For a structure, it is only known after an access
    pub(crate) can_be_reference: bool,
    pub(crate) collection: CollectionSite,
}

/// What a place has to do with a collection of .NET.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) enum CollectionSite {
    #[default]
    None,
    /// The checked code calls a method of a collection
    Caller,
    /// The start of a method of a collection, which is not a part of the stacks in the reports
    Member,
}

#[derive(Debug, Default)]
pub(crate) struct Counters {
    pub(crate) rewritten: u64,
    pub(crate) skipped: u64,
    strands: u64,
}

/// The lock that a synchronized method holds. The runtime releases it, also when an exception leaves the method.
#[derive(Clone, Copy, Debug)]
struct Held {
    thread: u32,
    frame: usize,
    method: u32,
    lock: Sync,
    /// An exception is leaving the method
    is_leaving: bool,
}

/// What the threads use without waiting for the rest of the detector.
///
/// When several locks are needed, the detector is locked first, then the clock of a strand, then a part of the history.
#[derive(Debug, Default)]
struct Shared {
    history: History,
    /// The addresses in the published objects, and those used with atomic operations
    special: Filter,
    collections: AtomicU64,
    /// The number of inputs of the fuzzer that started
    inputs: AtomicU64,
    /// The number of times that the oldest accesses and orders were forgotten
    forgets: AtomicU64,
}

#[derive(Debug, Default)]
pub(crate) struct Detector {
    pub(crate) counters: Counters,
    order: Order,
    shared: Arc<Shared>,
    published: Published,
    stacks: Stacks,
    methods: Vec<MethodInfo>,
    /// The methods of `SemaphoreSlim`. Its count is a field that they read and write with an order, like a signal, even
    /// when the semaphore is used as a lock
    semaphore_methods: HashSet<u32>,
    sites: Vec<SiteInfo>,
    /// The pairs of places that were reported
    reports: HashMap<(Site, Site, ReportKind), Report>,
    /// The deadlocks that were reported, by the places where the threads wait
    deadlocks: HashMap<(DeadlockKind, Vec<Site>), Report>,
    /// The locks that the threads hold. Without it, the deadlocks are not reported
    locks: Option<Locks>,
    /// The inputs of the fuzzer
    inputs: Inputs,
    origins: Origins,
    threads: u32,
    moves: Moves,
    /// The locks of the synchronized methods that are running
    held: Vec<Held>,
    /// The collections of .NET that the checked code uses. The other ones belong to .NET
    used_collections: HashSet<usize>,
    /// The collections that a library created for itself
    ignored_collections: HashSet<usize>,
    /// The channels of each `SafeSocketHandle`. Some systems forget them before the last data is received
    sockets: HashMap<usize, Channels>,
    /// Who will run each object that was given to another thread, and how many times it ran
    given: HashMap<Sync, (Identity, u64)>,
    /// The number of each type that has something static
    types: HashMap<String, u32>,
    /// The last release of each object, when the orders are traced
    releases: Option<HashMap<Sync, (HashSet<Strand>, Site)>>,
    /// The limit of the memory. Without it, nothing is forgotten
    limit: Option<Limit>,
    /// What the user already knows
    warned: Warned,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
enum ReportKind {
    Race,
    /// A reference that was shared without any order
    Publication,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
enum DeadlockKind {
    /// The threads can block each other
    Possible,
    /// The threads block each other
    Actual,
}

/// What was written about some places.
#[derive(Clone, Copy, Debug)]
struct Report {
    number: usize,
    /// The number of times that it happened
    count: u64,
    /// The last input where it happened
    input: Option<u64>,
}

impl Report {
    /// Tells how many times it happened.
    fn write_count(&self) {
        log::write(
            &Object::new("count")
                .count("report", self.number)
                .number("count", self.count),
        );
    }

    /// Counts it again, and writes the inputs that show it when they are new.
    fn repeat(&mut self, inputs: &[Option<u64>]) {
        self.count = self.count.saturating_add(1);
        // The process can be killed at any time, so the count is not only written at the end
        if self.count.is_power_of_two() {
            self.write_count();
        }
        let input = inputs.iter().copied().max().flatten();
        if self.input < input {
            self.input = input;
            log::write(
                &Object::new("again").count("report", self.number).list(
                    "inputs",
                    inputs
                        .iter()
                        .map(|input| Object::default().optional_number("input", *input)),
                ),
            );
        }
    }
}

/// The warnings that were written.
#[derive(Clone, Copy, Debug, Default)]
struct Warned {
    memory: bool,
    stacks: bool,
    locks: bool,
}

/// A thread compares the memory with its limit at least once for this number of accesses.
const MAXIMUM_UNLIMITED: u32 = 256;

static DETECTOR: LazyLock<Mutex<Detector>> = LazyLock::new(Mutex::default);

/// The state shared by all the threads.
///
/// The runtime must not be called while it is locked: a collection would wait for it.
pub(crate) fn lock() -> MutexGuard<'static, Detector> {
    DETECTOR.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Detector {
    pub(crate) fn trace_orders(&mut self) {
        self.releases = Some(HashMap::new());
    }

    /// Limits the memory used by the detector, in bytes.
    pub(crate) fn limit_memory(&mut self, maximum: usize) {
        self.limit = Some(Limit::new(maximum));
        self.stacks.limit(
            maximum
                .checked_div(STACKS_PART * STACK_SIZE)
                .unwrap_or(usize::MAX),
        );
    }

    /// Forgets the oldest accesses when the detector uses too much memory. A quiet run must mean something, so the user
    /// is told.
    fn within_limit(&mut self) -> &mut Self {
        let has_forgotten = self.limit.as_mut().is_some_and(|limit| {
            limit.apply(
                |_| memory::used(),
                &mut Memory {
                    order: &mut self.order,
                    history: &self.shared.history,
                    published: &mut self.published,
                    locks: self.locks.as_mut(),
                },
            )
        });
        if has_forgotten {
            self.shared.forgets.fetch_add(1, Ordering::Release);
        }
        if has_forgotten && !self.warned.memory {
            self.warned.memory = true;
            let message = format!(
                "the detector reached its memory limit and forgot the oldest accesses: races may be missed. {} sets the limit",
                settings::MEMORY
            );
            log::write(
                &Object::new("warning")
                    .string("resource", "memory")
                    .string("message", &message),
            );
        }
        if !self.warned.stacks && self.stacks.is_full() {
            self.warned.stacks = true;
            log::write(
                &Object::new("warning")
                    .string("resource", "stacks")
                    .string("message", "the program has too many different stacks: the next reports can have only the two innermost calls"),
            );
        }

        if !self.warned.locks && self.locks.as_ref().is_some_and(Locks::is_incomplete) {
            self.warned.locks = true;
            log::write(
                &Object::new("warning")
                    .string("resource", "locks")
                    .string("message", "the program takes too many locks inside each other: possible deadlocks may be missed"),
            );
        }

        self
    }

    /// Reports the deadlocks.
    pub(crate) fn follow_locks(&mut self) {
        self.locks = Some(Locks::default());
    }

    /// Adds a method, and returns its index.
    pub(crate) fn add_method(&mut self, method: MethodInfo) -> u32 {
        let index = u32::try_from(self.methods.len()).unwrap_or(u32::MAX);
        if method.name.starts_with("System.Threading.SemaphoreSlim.") {
            self.semaphore_methods.insert(index);
        }
        self.methods.push(method);
        index
    }

    /// The number that identifies a type, in all the modules.
    pub(crate) fn type_number(&mut self, name: &str) -> u32 {
        if let Some(number) = self.types.get(name) {
            return *number;
        }

        let number =
            u32::try_from(self.types.len().saturating_add(FIRST_VALID_ADDRESS)).unwrap_or(u32::MAX);
        self.types.insert(name.to_owned(), number);
        number
    }

    pub(crate) fn add_site(&mut self, site: SiteInfo) -> Site {
        self.sites.push(site);
        let index = u32::try_from(self.sites.len()).unwrap_or(u32::MAX);
        Site(index.saturating_sub(1))
    }

    /// Whether the field read at this place says which lock it is. The fields of a tuple, such as `Item1`, don't.
    fn names_lock(&self, site: Site) -> bool {
        self.site(site)
            .and_then(|site| site.field.as_deref())
            .is_some_and(|field| !field.starts_with("System.ValueTuple`"))
    }

    fn site(&self, site: Site) -> Option<&SiteInfo> {
        self.sites.get(usize::try_from(site.0).ok()?)
    }

    fn method_of(&self, site: Site) -> u32 {
        self.site(site).map_or(u32::MAX, |site| site.method)
    }

    fn method(&self, site: Site) -> Option<&MethodInfo> {
        self.methods
            .get(usize::try_from(self.site(site)?.method).ok()?)
    }

    fn describe_site(&self, site: Site) -> Object {
        let Some(info) = self.site(site) else {
            return Object::default();
        };
        let method = self.method(site);
        let object = Object::default();
        match method {
            Some(method) => object
                .string("method", &method.name)
                .string("module", &method.module)
                .number("token", method.token),
            None => object,
        }
        .number("offset", info.offset)
    }

    /// Identifies a place in all the executions. The number of a site depends on the order of the modules.
    fn place(&self, site: Site) -> Place {
        match (self.method(site), self.site(site)) {
            (Some(method), Some(site)) => place(&method.module, method.token, site.offset),
            _ => Place(0),
        }
    }

    fn describe_access(&self, access: &PastAccess) -> Object {
        let mut sites = self.stacks.sites(access.stack);
        let info = sites.first().and_then(|site| self.site(*site));
        let field = if info.is_some_and(|site| site.collection == CollectionSite::Member) {
            // The report starts at the code that called the collection
            let method = self.method(sites.remove(0));
            method.map(|method| method.name.as_str())
        } else {
            info.and_then(|site| site.field.as_deref())
        }
        .unwrap_or_default();
        let origin = self.origins.get(access.origin);
        Object::default()
            .string(
                "operation",
                match access.kind {
                    AccessKind::Read => "read",
                    AccessKind::Write => "write",
                    AccessKind::Update => "atomic update",
                },
            )
            .string("field", field)
            .number("thread", origin.thread)
            .optional_number("input", origin.input)
            .list(
                "stack",
                sites.into_iter().map(|site| self.describe_site(site)),
            )
    }

    fn innermost_site(&self, stack: StackId) -> Site {
        self.stacks
            .sites(stack)
            .into_iter()
            .find(|site| {
                self.site(*site)
                    .is_none_or(|site| site.collection != CollectionSite::Member)
            })
            .unwrap_or(Site(u32::MAX))
    }

    /// Writes a race, the first time that it is seen between these two places. Then, it is only counted, and the other
    /// inputs that show it are written.
    fn report(&mut self, past: &PastAccess, current: &PastAccess, is_reference: bool) {
        let first = self.innermost_site(past.stack);
        let second = self.innermost_site(current.stack);
        let is_publication =
            is_reference && self.site(first).is_some_and(|site| site.can_be_reference);
        let (kind, name) = if is_publication {
            (ReportKind::Publication, "publication")
        } else {
            (ReportKind::Race, "race")
        };
        let inputs = [past, current].map(|access| self.origins.get(access.origin).input);
        let input = inputs.iter().copied().max().flatten();
        let number = self.report_count();
        match self
            .reports
            .entry((first.min(second), first.max(second), kind))
        {
            Entry::Vacant(entry) => {
                entry.insert(Report {
                    number,
                    count: 1,
                    input,
                });
                log::write(
                    &Object::new(name)
                        .count("report", number)
                        .optional_number("seed", DELAYS.get().map(|delays| delays.seed))
                        .list(
                            "accesses",
                            [self.describe_access(past), self.describe_access(current)],
                        ),
                );
            }
            Entry::Occupied(mut entry) => entry.get_mut().repeat(&inputs),
        }
    }

    // The deadlocks

    fn describe_resource(
        &self,
        resource: Resource,
        stack: Option<StackId>,
        numbers: &mut Vec<LockId>,
    ) -> Object {
        let object = match resource {
            Resource::Lock(lock) => {
                let number = numbers.iter().position(|known| *known == lock);
                let number = number.unwrap_or_else(|| {
                    numbers.push(lock);
                    numbers.len().saturating_sub(1)
                });
                let name = self
                    .locks
                    .as_ref()
                    .and_then(|locks| locks.name(lock))
                    .and_then(|name| self.site(name)?.field.as_deref());
                Object::new("lock")
                    .count("number", number)
                    .string("name", name.unwrap_or_default())
            }
            Resource::Work(_) => Object::new("work"),
        };
        let sites = stack.map(|stack| self.stacks.sites(stack));
        object.list(
            "stack",
            sites
                .into_iter()
                .flatten()
                .map(|site| self.describe_site(site)),
        )
    }

    /// Writes a deadlock, the first time that it is seen at these places.
    fn report_deadlock(&mut self, kind: DeadlockKind, sides: &[Side]) {
        let places: Option<Vec<Site>> = sides
            .iter()
            .map(|side| Some(self.innermost_site(side.requested_at?)))
            .collect();
        let Some(mut places) = places else {
            return; // Only .NET could act on it
        };
        places.sort_unstable();
        let origins: Vec<Origin> = sides
            .iter()
            .map(|side| self.origins.get(side.origin))
            .collect();
        let inputs: Vec<Option<u64>> = origins.iter().map(|origin| origin.input).collect();
        if let Some(report) = self.deadlocks.get_mut(&(kind, places.clone())) {
            report.repeat(&inputs);
            return;
        }

        let number = self.report_count();
        let mut locks = Vec::new();
        let sides: Vec<Object> = sides
            .iter()
            .zip(&origins)
            .map(|(side, origin)| {
                Object::default()
                    .number("thread", origin.thread)
                    .optional_number("input", origin.input)
                    .list(
                        "holds",
                        [self.describe_resource(side.holds, side.taken_at, &mut locks)],
                    )
                    .list(
                        "requests",
                        [self.describe_resource(side.requests, side.requested_at, &mut locks)],
                    )
            })
            .collect();
        let name = match kind {
            DeadlockKind::Possible => "possible-deadlock",
            DeadlockKind::Actual => "deadlock",
        };
        log::write(
            &Object::new(name)
                .count("report", number)
                .optional_number("seed", DELAYS.get().map(|delays| delays.seed))
                .list("sides", sides),
        );
        self.deadlocks.insert(
            (kind, places),
            Report {
                number,
                count: 1,
                input: inputs.into_iter().max().flatten(),
            },
        );
    }

    fn report_cycles(&mut self, cycles: &[Vec<Side>]) {
        for cycle in cycles {
            self.report_deadlock(DeadlockKind::Possible, cycle);
        }
    }

    fn report_findings(&mut self, findings: Findings) {
        match findings.deadlock {
            Some(deadlock) if deadlock.is_certain => {
                self.report_deadlock(DeadlockKind::Actual, &deadlock.sides);
            }
            deadlock => {
                self.report_cycles(&findings.cycles);
                if let Some(deadlock) = deadlock {
                    confirm(deadlock);
                }
            }
        }
    }

    fn report_count(&self) -> usize {
        self.reports.len().saturating_add(self.deadlocks.len())
    }

    /// Whether the order that an object gives only comes from the schedule.
    fn is_lock(&self, sync: Sync, site: Site) -> bool {
        sync.kind.is_lock()
            || (sync.kind == SyncKind::Atomic
                && self.semaphore_methods.contains(&self.method_of(site)))
            || (matches!(sync.kind, SyncKind::WaitHandle | SyncKind::Signal)
                && self.locks.as_ref().is_some_and(|locks| locks.is_lock(sync)))
    }

    /// The lock that a thread takes or releases with this object.
    fn lock_of(&self, sync: Sync, is_taken: bool) -> Option<Sync> {
        let locks = self.locks.as_ref()?;
        let writers = Sync {
            kind: SyncKind::Writers,
            ..sync
        };
        match sync.kind {
            SyncKind::Lock | SyncKind::StaticLock => Some(sync),
            SyncKind::WaitHandle | SyncKind::Signal => locks.is_lock(sync).then_some(sync),
            // Everyone follows the writers, but only they follow the readers
            SyncKind::Readers if is_taken => locks.is_known(writers).then_some(writers),
            SyncKind::Writers if !is_taken => locks.is_known(writers).then_some(writers),
            SyncKind::Upgradeable => locks.is_known(writers).then_some(writers),
            _ => None,
        }
    }

    /// Makes what a strand did visible to whoever follows this object, in all the orders.
    fn pass(&mut self, strand: Strand, sync: Sync) {
        self.order.release(strand, sync);
        if let Some(locks) = &mut self.locks {
            locks.order.release(strand, sync);
        }
    }

    /// Puts a strand after what another one did so far, in all the orders.
    fn follow(&mut self, strand: Strand, previous: Strand) {
        self.order.follow(strand, previous);
        if let Some(locks) = &mut self.locks {
            locks.order.follow(strand, previous);
        }
    }

    /// The input that an action of a strand belongs to. `known` is what was found for its previous action: the order that
    /// gave it can be forgotten since, to use less memory.
    fn input_of(&self, strand: Strand, known: Option<u64>) -> Option<u64> {
        self.inputs.last()?; // Most programs have no input
        self.order
            .clock(strand)
            .and_then(|clock| self.inputs.of(&clock))
            .max(known)
    }

    fn acquire(&mut self, strand: Strand, sync: Sync, site: Site) {
        let is_lock = self.is_lock(sync, site);
        if let Some(locks) = &mut self.locks
            && !is_lock
        {
            locks.order.acquire(strand, sync);
        }
        if sync.kind == SyncKind::Signal {
            return; // The code of .NET that uses it already orders the accesses
        }

        let is_new = self.order.acquire(strand, sync);
        if let Some(releases) = &self.releases
            && is_new
            && let Some((releasers, release)) = releases.get(&sync)
        {
            log::write(
                &Object::new("order")
                    .string("sync", &format!("{:?}", sync.kind))
                    .count("strand", strand.0)
                    .list(
                        "from",
                        releasers
                            .iter()
                            .map(|releaser| Object::default().count("strand", releaser.0)),
                    )
                    .list(
                        "sites",
                        [self.describe_site(*release), self.describe_site(site)],
                    ),
            );
        }
    }

    fn release(&mut self, strand: Strand, sync: Sync, site: Site) {
        let is_lock = self.is_lock(sync, site);
        if let Some(locks) = &mut self.locks
            && !is_lock
        {
            locks.order.release(strand, sync);
        }
        if sync.kind == SyncKind::Signal {
            return;
        }

        if sync.kind == SyncKind::Atomic {
            self.shared.special.add(sync.address, 1);
        }
        self.order.release(strand, sync);
        if let Some(releases) = &mut self.releases {
            let release = releases
                .entry(sync)
                .or_insert_with(|| (HashSet::new(), site));
            release.0.insert(strand);
            release.1 = site;
        }
    }

    /// Makes an object visible to everyone, as it was when its reference was stored at this address.
    fn publish(
        &mut self,
        strand: Strand,
        address: usize,
        object: Target,
        unordered: &[PastAccess],
    ) {
        let mut knowledge = Clock::default();
        for write in unordered {
            if write.kind == AccessKind::Write {
                knowledge.join(&self.order.knowledge(write.epoch));
            }
        }
        let atomic = Sync {
            kind: SyncKind::Atomic,
            address,
        };
        // An object found in a published one was also visible when the first one was published
        let others = [self.order.released(atomic), self.published.clock(address)];
        for clock in others.into_iter().flatten() {
            knowledge.join(clock);
        }
        if !self.order.knows(strand, &knowledge)
            && self
                .published
                .add(object.address, object.length, &knowledge)
        {
            self.shared.special.add(object.address, object.length);
        }
    }

    /// Makes visible the objects of the references that a strand found from this address.
    fn find(&mut self, strand: Strand, address: usize, references: &[(usize, Target)]) {
        for (offset, object) in references {
            let address = address.saturating_add(*offset);
            let writes = self
                .shared
                .history
                .unordered_writes(&self.order, strand, address);
            self.publish(strand, address, *object, &writes);
        }
    }

    /// Remembers that a place uses a structure that only contains a reference.
    fn note_reference(&mut self, site: Site, value: Value) {
        if value.is_reference
            && let Some(site) = usize::try_from(site.0)
                .ok()
                .and_then(|site| self.sites.get_mut(site))
        {
            site.can_be_reference = true;
        }
    }

    /// The objects whose size was read, with the number of bytes after their address.
    pub(crate) fn published_objects(&self) -> Vec<(usize, usize)> {
        self.published.objects().collect()
    }

    /// Reports the races of an access with past ones.
    fn check(
        &mut self,
        unordered: &[PastAccess],
        current: &PastAccess,
        address: usize,
        value: Value,
    ) {
        for past in unordered {
            // The atomic operations of a number follow each other, even when they don't order their strands. So nothing can
            // be lost when the past write was followed by one of them
            let is_followed = current.kind == AccessKind::Update
                && self
                    .order
                    .released(Sync {
                        kind: SyncKind::Atomic,
                        address,
                    })
                    .is_some_and(|clock| clock.covers(past.epoch));
            if !is_followed && !self.published.covers(address, past.epoch) {
                self.report(past, current, value.is_reference);
            }
        }
    }

    /// Releases the locks of the synchronized methods that an exception is leaving.
    fn release_left_locks(&mut self, thread: u32, strand: Strand) {
        for held in &self.held {
            if held.thread == thread && held.is_leaving {
                self.order.release(strand, held.lock);
            }
        }
    }

    /// Starts a garbage collection of these ranges of memory.
    pub(crate) fn start_collection(&mut self, ranges: impl IntoIterator<Item = (usize, usize)>) {
        self.moves = Moves::default();
        for (start, length) in ranges {
            self.moves.collect(start, length);
        }
    }

    pub(crate) fn keep(&mut self, old: usize, new: usize, length: usize) {
        self.moves.keep(old, new, length);
    }

    pub(crate) fn finish_collection(&mut self, mode: GcMode) {
        let mut moves = std::mem::take(&mut self.moves);
        moves.prepare();
        // An order is always needed: losing it would give false races
        self.order.relocate(&moves);
        self.published.relocate(&moves);
        if let Some(locks) = &mut self.locks {
            locks.relocate(&moves);
        }
        self.used_collections = self
            .used_collections
            .iter()
            .filter_map(|collection| moves.locate(*collection))
            .collect();
        self.ignored_collections = self
            .ignored_collections
            .iter()
            .filter_map(|collection| moves.locate(*collection))
            .collect();
        self.sockets = self
            .sockets
            .iter()
            .filter_map(|(socket, channels)| Some((moves.locate(*socket)?, *channels)))
            .collect();
        self.given = self
            .given
            .iter()
            .filter_map(|(item, given)| Some((item.relocate(&moves)?, *given)))
            .collect();
        for held in &mut self.held {
            // The object exists as long as its method runs. Otherwise, the entry is only waiting to be removed
            held.lock = held.lock.relocate(&moves).unwrap_or(held.lock);
        }
        match mode {
            GcMode::Follow => self.shared.history.relocate(&moves),
            GcMode::Forget => self.shared.history.clear(),
        }
        self.shared.special.clear();
        for (address, length) in self.published.objects() {
            self.shared.special.add(address, length);
        }
        for address in self.order.atomics() {
            self.shared.special.add(address, 1);
        }
        self.shared.collections.fetch_add(1, Ordering::Relaxed);
        if let Some(releases) = &mut self.releases {
            releases.clear();
        }
    }

    /// Writes what was done. This is the end of the log.
    pub(crate) fn finish(&self) {
        let reports = self.reports.values().chain(self.deadlocks.values());
        for report in reports.filter(|report| report.count > 1) {
            report.write_count();
        }
        log::write(&self.summary());
    }

    fn summary(&self) -> Object {
        let count = |kind| {
            self.reports
                .keys()
                .filter(|(_, _, reported)| *reported == kind)
                .count()
        };
        Object::new("end")
            .count("races", count(ReportKind::Race))
            .count("publications", count(ReportKind::Publication))
            .count("deadlocks", self.deadlocks.len())
            .number("rewritten", self.counters.rewritten)
            .number("skipped", self.counters.skipped)
            .number("accesses", self.shared.history.access_count())
            .number(
                "collections",
                self.shared.collections.load(Ordering::Relaxed),
            )
            .number("strands", self.counters.strands)
            .count("blocks", self.shared.history.block_count())
            .count("syncs", self.order.sync_count())
            .count("locks", self.locks.as_ref().map_or(0, Locks::pair_count))
            .count("memory", memory::highest())
            .number("waits", WAITS.load(Ordering::Relaxed))
    }
}

/// A work item that runs on a thread.
#[derive(Clone, Debug)]
struct Running {
    /// The frame of the method that runs it
    frame: usize,
    strand: Strand,
    clock: SharedClock,
    /// Who makes its accesses, for this number of inputs
    origin: Option<(u64, u32)>,
    /// The one that continues after it, when a scheduler runs it
    scheduler: Option<Strand>,
    /// The last input whose start is known to be before it
    input: Option<u64>,
}

/// What a thread is doing. Everything is removed when its frame is gone, as in `Frames`.
#[derive(Debug)]
struct Thread {
    number: u32,
    shared: Arc<Shared>,
    /// The stacks and the places that this thread already used
    stacks: KnownStacks,
    sites: FastMap<Site, KnownSite>,
    /// Whether it can be in a synchronized method
    is_synchronized: bool,
    /// The number of accesses since the memory was compared with its limit
    unlimited: u32,
    stack: StackEnd,
    frames: Frames,
    /// The work items that run on this thread, each inside the previous one
    running: Vec<Running>,
    /// The frames of the services whose synchronization is ignored
    services: Vec<usize>,
    /// The frames of the schedulers that run a task
    schedulers: Vec<usize>,
    /// The orders of the variables that are on the stack. Each work item of the thread puts its own ones at the same place
    stack_orders: Vec<Sync>,
    /// The method that an exception is leaving
    unwinding: Option<u32>,
    /// The last method of a collection called by the checked code
    collection_call: Option<CollectionCall>,
    /// Whether it can be waiting for a lock or for the end of something
    is_waiting: bool,
    /// The last object that the checked code found in a field, and the number of collections at that time
    last_read: Option<(usize, Site, u64)>,
    /// What decides the delays of each work item. The first one is for the rest of the thread
    deciders: Vec<Deciding>,
}

/// What a thread knows of a place.
#[derive(Clone, Copy, Debug)]
struct KnownSite {
    method: u32,
    /// The detector knows that its value can be a reference
    is_noted: bool,
}

/// What decides the delays of a work item.
#[derive(Debug)]
struct Deciding {
    /// The frame of the method that runs it
    frame: usize,
    /// Who was told to run it. It is the same for all the runs
    given: Identity,
    decider: Decider,
}

/// A call to a method of a collection, which can call others.
#[derive(Clone, Copy, Debug)]
struct CollectionCall {
    caller: StackId,
    collection: usize,
    frame: usize,
    kind: AccessKind,
    site: Site,
}

thread_local! {
    /// The state is never freed: managed code can still run when the destructors of the thread are called.
    static CURRENT: Cell<Option<&'static RefCell<Thread>>> = const { Cell::new(None) };
}

impl Thread {
    fn new(detector: &mut Detector) -> Self {
        detector.threads = detector.threads.saturating_add(1);
        Self {
            number: detector.threads,
            shared: Arc::clone(&detector.shared),
            stacks: KnownStacks::default(),
            sites: FastMap::default(),
            is_synchronized: false,
            unlimited: 0,
            stack: StackEnd::current(),
            frames: Frames::default(),
            running: Vec::new(),
            services: Vec::new(),
            schedulers: Vec::new(),
            stack_orders: Vec::new(),
            unwinding: None,
            collection_call: None,
            is_waiting: false,
            last_read: None,
            deciders: DELAYS
                .get()
                .map(|delays| Deciding {
                    frame: usize::MAX,
                    given: Identity::root(delays.seed),
                    decider: Decider::new(Identity::root(delays.seed)),
                })
                .into_iter()
                .collect(),
        }
    }

    /// What decides the delays of the work item that contains a frame.
    fn decider(&mut self, frame: usize) -> Option<&mut Decider> {
        self.discard_deciders(frame);
        self.deciders.last_mut().map(|last| &mut last.decider)
    }

    fn discard_deciders(&mut self, frame: usize) {
        while self.deciders.pop_if(|last| last.frame < frame).is_some() {}
    }

    /// Decides the delays of an object that starts to run.
    fn start_deciding(&mut self, detector: &mut Detector, item: Sync, frame: usize) {
        self.discard_deciders(frame.saturating_add(1));
        let (Some(outer), Some(delays)) = (self.deciders.last(), DELAYS.get()) else {
            return; // The threads don't wait
        };
        let root = Identity::root(delays.seed);
        let (given, identity) = match detector.given.get_mut(&item) {
            // The thread pool runs a task, which runs itself
            Some((given, _)) if *given == outer.given => (*given, outer.decider.identity()),
            // The callback of a timer runs several times
            Some((given, runs)) => {
                *runs = runs.saturating_add(1);
                (*given, given.run(*runs))
            }
            None => (root, root),
        };
        self.deciders.push(Deciding {
            frame,
            given,
            decider: Decider::new(identity),
        });
    }

    /// Ends what a frame was running, when it returned to this one without saying so.
    fn settle(&mut self, detector: &mut Detector, frame: usize) {
        while let Some(ended) = self.running.pop_if(|running| running.frame < frame) {
            self.finish(detector, &ended);
        }
        while self.services.pop_if(|service| *service < frame).is_some() {}
        while self
            .schedulers
            .pop_if(|scheduler| *scheduler < frame)
            .is_some()
        {}
        let number = self.number;
        if !detector.held.is_empty() {
            detector.held.retain(|held| {
                let is_held = held.thread != number || held.frame >= frame;
                if !is_held && let Some(locks) = &mut detector.locks {
                    // An exception left the method, so the thread doesn't use the lock as a signal
                    locks.release(number, held.lock);
                }
                is_held
            });
        }
        self.note_synchronized(detector);
        if self.is_waiting
            && let Some(locks) = &mut detector.locks
        {
            locks.return_to(number, frame, false);
            self.is_waiting = locks.is_waiting(number);
        }
    }

    fn note_synchronized(&mut self, detector: &Detector) {
        let number = self.number;
        self.is_synchronized = detector.held.iter().any(|held| held.thread == number);
    }

    /// Whether `settle` has nothing to do for this frame.
    fn is_settled(&self, frame: usize) -> bool {
        let is_alive = |last: Option<&usize>| last.is_none_or(|last| *last >= frame);
        !self.is_synchronized
            && !self.is_waiting
            && is_alive(self.running.last().map(|running| &running.frame))
            && is_alive(self.services.last())
            && is_alive(self.schedulers.last())
    }

    fn known_site(&mut self, site: Site) -> KnownSite {
        *self.sites.entry(site).or_insert_with(|| KnownSite {
            method: lock().method_of(site),
            is_noted: false,
        })
    }

    /// The detector knows that the value of this place can be a reference.
    fn note_site(&mut self, site: Site, value: Value) {
        if value.is_reference
            && let Some(known) = self.sites.get_mut(&site)
        {
            known.is_noted = true;
        }
    }

    /// Records where a method is, without the detector.
    fn visit(&mut self, frame: usize, site: Site) -> StackId {
        let method = self.known_site(site).method;
        let mut stacks = Known {
            stacks: &mut self.stacks,
            find: |caller, site| lock().stacks.add(caller, site),
        };
        self.frames.visit(&mut stacks, frame, method, site)
    }

    /// Checks an access without the detector, which is only needed for what is not usual. Returns the past accesses that
    /// it races with and the stack, or `None` when nothing was done.
    fn access_alone(
        &mut self,
        address: usize,
        value: Value,
        kind: AccessKind,
        frame: usize,
        site: Site,
    ) -> Option<Vec<PastAccess>> {
        if value.is_reference && !self.known_site(site).is_noted {
            return None;
        }
        let inputs = self.shared.inputs.load(Ordering::Acquire);
        let origin = self.running.last()?.origin?;
        if origin.0 != inputs || self.unlimited >= MAXIMUM_UNLIMITED {
            return None;
        }

        let stack = self.visit(frame, site);
        if address < FIRST_VALID_ADDRESS || self.stack.is_used(address) {
            return Some(Vec::new());
        }

        self.unlimited = self.unlimited.saturating_add(1);
        let access = Access {
            address,
            size: value.size,
            kind,
            stack,
            origin: origin.1,
        };
        let running = self.running.last()?;
        let forgets = self.shared.forgets.load(Ordering::Acquire);
        let mut clock = order::lock(&running.clock);
        let current = access.at(Epoch {
            strand: running.strand,
            time: clock.get(running.strand),
        });
        let unordered = self.shared.history.record(&clock, running.strand, &access);
        if kind == AccessKind::Write {
            // See `record`
            clock.tick(running.strand);
        }
        drop(clock);
        if !unordered.is_empty() {
            let mut detector = lock();
            // What made an access correct can be forgotten since it was found
            if self.shared.forgets.load(Ordering::Acquire) == forgets {
                detector.check(&unordered, &current, address, value);
            }
        }

        Some(unordered)
    }

    /// Ends a work item. The next ones of this thread are not ordered after it, unless they use the data of the thread.
    fn finish(&mut self, detector: &mut Detector, ended: &Running) {
        self.forget_stack_orders(detector, ended.frame);
        detector.pass(ended.strand, self.data());
        if let Some(scheduler) = ended.scheduler {
            detector.follow(scheduler, ended.strand);
        }
        detector.order.finish(ended.strand);
        if let Some(locks) = &mut detector.locks {
            locks.order.finish(ended.strand);
            locks.return_to(self.number, ended.frame, true);
        }
    }

    /// What the thread keeps for itself between its work items.
    fn data(&self) -> Sync {
        let number = usize::try_from(self.number).unwrap_or(0);
        Sync {
            kind: SyncKind::ThreadData,
            address: number.saturating_add(FIRST_VALID_ADDRESS),
        }
    }

    /// Whether the synchronization is ignored. A work item that a service runs is not a part of this service.
    fn is_in_service(&self) -> bool {
        self.services.last().is_some_and(|service| {
            self.running
                .last()
                .is_none_or(|running| *service < running.frame)
        })
    }

    /// The strand of the scheduler that is going to run a task itself, and not through the thread pool.
    fn scheduler(&mut self, detector: &mut Detector) -> Option<Strand> {
        let scheduler = *self.schedulers.last()?;
        let is_direct = self
            .running
            .last()
            .is_none_or(|running| scheduler < running.frame);
        is_direct.then(|| self.strand(detector))
    }

    /// Whether this synchronization orders the strand where it happens.
    fn follows(&self, kind: SyncKind) -> bool {
        kind.is_reader_writer() || !self.is_in_service()
    }

    /// Checks an access. Returns the past accesses that are not ordered with it, even if they are not a race.
    fn access(
        &mut self,
        detector: &mut Detector,
        address: usize,
        value: Value,
        kind: AccessKind,
        frame: usize,
        site: Site,
    ) -> Vec<PastAccess> {
        self.settle(detector, frame);
        let method = detector.method_of(site);
        let stack = self.frames.visit(&mut detector.stacks, frame, method, site);
        if address < FIRST_VALID_ADDRESS || self.stack.is_used(address) {
            return Vec::new();
        }

        self.record(detector, address, value, kind, stack)
    }

    /// Checks an access made by the innermost work item.
    fn record(
        &mut self,
        detector: &mut Detector,
        address: usize,
        value: Value,
        kind: AccessKind,
        stack: StackId,
    ) -> Vec<PastAccess> {
        let strand = self.strand(detector);
        let access = Access {
            address,
            size: value.size,
            kind,
            stack,
            origin: self.origin(detector),
        };
        let unordered = detector
            .shared
            .history
            .access(&detector.order, strand, &access);
        let current = access.at(detector.order.now(strand));
        detector.release_left_locks(self.number, strand);
        if kind == AccessKind::Write {
            // Who finds a reference must not see what comes after the write that stored it
            detector.order.tick(strand);
        }
        detector.check(&unordered, &current, address, value);

        unordered
    }

    /// Who makes the accesses of the innermost work item.
    fn origin(&mut self, detector: &mut Detector) -> u32 {
        let known = self.running.last_mut().and_then(|running| {
            running.input = detector.input_of(running.strand, running.input);
            running.input
        });
        let origin = detector.origins.number(Origin {
            thread: self.number,
            // What nothing orders belongs to the input that is running
            input: known.or_else(|| detector.inputs.last()),
        });
        let inputs = self.shared.inputs.load(Ordering::Acquire);
        if let Some(running) = self.running.last_mut() {
            running.origin = Some((inputs, origin));
        }
        origin
    }

    /// Tells who will run an object.
    fn give(&mut self, detector: &mut Detector, item: Sync, frame: usize, site: Site) {
        let caller = self.frames.site_of_caller(frame);
        if caller.is_none() && detector.given.contains_key(&item) {
            return; // .NET only moves it between its own threads, which depends on the schedule
        }

        let caller = caller.map_or(Place(0), |caller| detector.place(caller));
        if let Some(decider) = self.decider(frame) {
            let identity = decider.give(caller, detector.place(site));
            detector.given.insert(item, (identity, 0));
        }
    }

    /// Who waits for something in a method of .NET, called at this address by the checked code.
    fn requester(&mut self, detector: &mut Detector, frame: usize) -> Requester {
        Requester {
            thread: self.number,
            strand: self.strand(detector),
            origin: self.origin(detector),
            frame,
            stack: self.stack_of_caller(detector, frame),
        }
    }

    fn stack_of_caller(&mut self, detector: &mut Detector, frame: usize) -> Option<StackId> {
        self.frames
            .caller_of(&mut detector.stacks, frame)
            .map(|(stack, _)| stack)
    }

    /// Requests a lock, or takes it without a request.
    fn request(&mut self, detector: &mut Detector, lock: Sync, is_limited: bool, frame: usize) {
        let collections = self.shared.collections.load(Ordering::Relaxed);
        let name = self
            .last_read
            .filter(|(object, _, time)| *object == lock.address && *time == collections)
            .map(|(_, site, _)| site)
            .filter(|site| detector.names_lock(*site));
        let requester = self.requester(detector, frame);
        let Some(locks) = &mut detector.locks else {
            return;
        };
        if let Some(name) = name {
            locks.set_name(lock, name);
        }
        let findings = locks.request(&requester, lock, is_limited);
        self.is_waiting |= !is_limited;
        detector.report_findings(findings);
    }

    fn strand(&mut self, detector: &mut Detector) -> Strand {
        if let Some(running) = self.running.last() {
            return running.strand;
        }

        // What the thread does outside of a work item
        self.start(detector, usize::MAX)
    }

    /// Forgets the orders of the variables of the methods that returned to this frame.
    fn forget_stack_orders(&mut self, detector: &mut Detector, frame: usize) {
        self.stack_orders.retain(|sync| {
            let is_alive = sync.address >= frame;
            if !is_alive {
                detector.order.forget(*sync);
                if let Some(locks) = &mut detector.locks {
                    locks.order.forget(*sync);
                }
            }
            is_alive
        });
    }

    fn start(&mut self, detector: &mut Detector, frame: usize) -> Strand {
        self.forget_stack_orders(detector, frame);
        detector.counters.strands = detector.counters.strands.saturating_add(1);
        let strand = detector.order.start();
        if let Some(locks) = &mut detector.locks {
            // Both orders start and finish the same strands, so they give them the same numbers
            locks.order.start();
        }
        self.running.push(Running {
            frame,
            strand,
            clock: detector.order.share(strand),
            origin: None,
            scheduler: None,
            input: None,
        });
        strand
    }
}

fn current_thread(detector: &mut Detector) -> &'static RefCell<Thread> {
    CURRENT.get().unwrap_or_else(|| {
        let thread = Box::leak(Box::new(RefCell::new(Thread::new(detector))));
        CURRENT.set(Some(thread));
        thread
    })
}

/// Runs an action with the state of the detector and of the current thread.
fn with_thread(action: impl FnOnce(&mut Detector, &mut Thread)) {
    let mut detector = lock();
    let thread = current_thread(&mut detector);
    // It can't be borrowed already: an action never calls managed code
    if let Ok(mut thread) = thread.try_borrow_mut() {
        if thread.shared.inputs.load(Ordering::Acquire) != 0 {
            // The action can order the strand after another input
            for running in &mut thread.running {
                running.origin = None;
            }
        }
        thread.unlimited = 0;
        action(detector.within_limit(), &mut thread);
    }
}

/// Runs an action that only needs the state of the current thread. Returns `None` when it needs more, or when something
/// ended since the last action of the thread.
fn with_settled<T>(frame: usize, action: impl FnOnce(&mut Thread) -> Option<T>) -> Option<T> {
    let mut thread = CURRENT.get()?.try_borrow_mut().ok()?;
    if thread.is_settled(frame) {
        action(&mut thread)
    } else {
        None
    }
}

/// Makes the threads wait for a short random time around their synchronization.
pub(crate) fn delay(seed: u64, trace: bool) {
    DELAYS.get_or_init(|| Delays { seed, trace });
}

/// The place of an instruction. The path of a module depends on where the program is installed.
pub(crate) fn place(module: &str, token: u32, offset: u32) -> Place {
    let file = module.rsplit(['/', '\\']).next().unwrap_or(module);
    Place::new(file, token, offset)
}

/// Waits at a place, or not. A collection can run at the same time, so this must not use what follows the objects.
pub(crate) fn wait(frame: usize, place: Place) {
    if let Some(duration) = decide(frame, place) {
        WAITS.fetch_add(1, Ordering::Relaxed);
        sleep(duration);
    }
}

fn decide(frame: usize, place: Place) -> Option<Duration> {
    let thread = CURRENT.get().unwrap_or_else(|| current_thread(&mut lock()));
    let mut thread = thread.try_borrow_mut().ok()?;
    let decider = thread.decider(frame)?;
    let duration = decider.decide(place)?;
    if DELAYS.get().is_some_and(|delays| delays.trace) {
        log::write(
            &Object::new("delay")
                .string("strand", &format!("{:016x}", decider.identity().number()))
                .string("place", &format!("{:016x}", place.0))
                .number(
                    "microseconds",
                    u64::try_from(duration.as_micros()).unwrap_or(0),
                ),
        );
    }
    Some(duration)
}

/// The fuzzer runs an input on this thread.
pub(crate) fn start_input(frame: usize, input: u64) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let strand = thread.strand(detector);
        // What was done before is not a part of this input, even when another thread finds it without any release
        detector.order.tick(strand);
        let now = detector.order.now(strand);
        detector.inputs.start(now, input);
        detector.shared.inputs.fetch_add(1, Ordering::Release);
    });
}

pub(crate) fn enter(frame: usize, site: Site) {
    let is_done = with_settled(frame, |thread| {
        let method = thread.known_site(site).method;
        let mut stacks = Known {
            stacks: &mut thread.stacks,
            find: |caller, site| lock().stacks.add(caller, site),
        };
        thread.frames.enter(&mut stacks, frame, method, site);
        Some(())
    });
    if is_done.is_some() {
        return;
    }

    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let method = detector.method_of(site);
        thread
            .frames
            .enter(&mut detector.stacks, frame, method, site);
    });
}

pub(crate) fn leave(frame: usize) {
    if let Some(thread) = CURRENT.get()
        && let Ok(mut thread) = thread.try_borrow_mut()
    {
        thread.frames.leave(frame);
    }
}

pub(crate) fn visit(frame: usize, site: Site) {
    if with_settled(frame, |thread| Some(thread.visit(frame, site))).is_some() {
        return;
    }

    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let method = detector.method_of(site);
        thread
            .frames
            .visit(&mut detector.stacks, frame, method, site);
    });
}

pub(crate) fn access(address: usize, length: usize, kind: AccessKind, frame: usize, site: Site) {
    let value = Value {
        size: length,
        is_reference: false,
    };
    let races = with_settled(frame, |thread| {
        thread.access_alone(address, value, kind, frame, site)
    });
    if races.is_some() {
        return;
    }

    with_thread(|detector, thread| {
        thread.access(detector, address, value, kind, frame, site);
    });
}

/// A method of a collection starts. Without a kind, the collection is only created.
pub(crate) fn use_collection(
    collection: usize,
    kind: Option<AccessKind>,
    frame: usize,
    site: Site,
) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if collection < FIRST_VALID_ADDRESS
            || thread.is_in_service()
            || detector.ignored_collections.contains(&collection)
        {
            return;
        }

        let Some((caller, call)) = thread.frames.caller_of(&mut detector.stacks, frame) else {
            return; // Only .NET is responsible
        };
        let is_called = detector
            .site(call)
            .is_some_and(|call| call.collection == CollectionSite::Caller);
        if is_called {
            detector.used_collections.insert(collection);
        }
        if let Some(kind) = kind
            && (is_called || detector.used_collections.contains(&collection))
        {
            // The reports give the method that the checked code called, and not the ones that it uses
            let call = match thread.collection_call {
                Some(call)
                    if call.caller == caller
                        && call.collection == collection
                        && frame < call.frame
                        && (call.kind == kind || call.kind == AccessKind::Write) =>
                {
                    call
                }
                _ => CollectionCall {
                    caller,
                    collection,
                    frame,
                    kind,
                    site,
                },
            };
            thread.collection_call = Some(call);
            let stack = detector.stacks.add(Some(caller), call.site);
            let whole = Value {
                size: size_of::<usize>(),
                is_reference: false,
            };
            thread.record(detector, collection, whole, kind, stack);
        }
    });
}

/// A reference was read, or a structure that contains some. .NET guarantees that whoever finds a reference sees what was
/// written to its object before the reference was stored, even if the threads are not ordered.
pub(crate) fn read_reference(
    address: usize,
    value: Value,
    references: &[(usize, Target)],
    frame: usize,
    site: Site,
) {
    let races = with_settled(frame, |thread| {
        if !value.is_reference && !references.is_empty() {
            return None;
        }

        let races = thread.access_alone(address, value, AccessKind::Read, frame, site)?;
        if races.is_empty() && !thread.shared.special.can_contain(address) {
            // Nothing says that the object is visible to more strands than its reference
            if let Some((_, object)) = references.last() {
                let collections = thread.shared.collections.load(Ordering::Relaxed);
                thread.last_read = Some((object.address, site, collections));
            }
            return Some(None);
        }
        Some(Some(races))
    });
    if races == Some(None) {
        return;
    }

    with_thread(|detector, thread| {
        let races = races.flatten().unwrap_or_else(|| {
            detector.note_reference(site, value);
            thread.note_site(site, value);
            thread.access(detector, address, value, AccessKind::Read, frame, site)
        });
        let strand = thread.strand(detector);
        if value.is_reference {
            for (_, object) in references {
                thread.last_read = Some((
                    object.address,
                    site,
                    thread.shared.collections.load(Ordering::Relaxed),
                ));
                detector.publish(strand, address, *object, &races);
            }
        } else {
            detector.find(strand, address, references);
        }
    });
}

pub(crate) fn write_reference(address: usize, value: Value, frame: usize, site: Site) {
    let races = with_settled(frame, |thread| {
        thread.access_alone(address, value, AccessKind::Write, frame, site)
    });
    if races.is_some() {
        return;
    }

    with_thread(|detector, thread| {
        detector.note_reference(site, value);
        thread.note_site(site, value);
        thread.access(detector, address, value, AccessKind::Write, frame, site);
    });
}

/// References were read without an access to check. An atomic operation is ordered after the other ones, but what it gives
/// can also come from an ordinary write.
pub(crate) fn obtain_references(address: usize, references: &[(usize, Target)], frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if !references.is_empty() {
            let strand = thread.strand(detector);
            detector.find(strand, address, references);
        }
    });
}

/// Puts the current work item after the releases of the same object.
pub(crate) fn acquire(sync: Sync, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if sync.address >= FIRST_VALID_ADDRESS && thread.follows(sync.kind) {
            let strand = thread.strand(detector);
            detector.acquire(strand, sync, site);
            if let Some(lock) = detector.lock_of(sync, true) {
                let stack = thread.stack_of_caller(detector, frame);
                if let Some(locks) = &mut detector.locks {
                    locks.acquire(thread.number, lock, stack);
                }
            }
        }
    });
}

/// The checked code found an object in a field.
pub(crate) fn name_object(object: usize, site: Site) {
    if let Some(thread) = CURRENT.get()
        && let Ok(mut thread) = thread.try_borrow_mut()
    {
        let collections = thread.shared.collections.load(Ordering::Relaxed);
        thread.last_read = Some((object, site, collections));
    }
}

/// A thread is going to wait for a lock.
pub(crate) fn request_lock(lock: Sync, is_limited: bool, frame: usize, _site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let is_lock = matches!(
            lock.kind,
            SyncKind::Lock | SyncKind::StaticLock | SyncKind::Writers
        ) || detector.lock_of(lock, true).is_some();
        if is_lock && lock.address >= FIRST_VALID_ADDRESS && thread.follows(lock.kind) {
            thread.request(detector, lock, is_limited, frame);
        }
    });
}

/// A thread releases a monitor until another one wakes it.
pub(crate) fn suspend(monitor: Sync, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if monitor.address >= FIRST_VALID_ADDRESS && thread.follows(monitor.kind) {
            let requester = thread.requester(detector, frame);
            detector.release(requester.strand, monitor, site);
            if let Some(locks) = &mut detector.locks {
                let cycles = locks.suspend(&requester, monitor);
                detector.report_cycles(&cycles);
            }
        }
    });
}

/// The thread has the monitor again.
pub(crate) fn resume(monitor: Sync, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if monitor.address >= FIRST_VALID_ADDRESS && thread.follows(monitor.kind) {
            let strand = thread.strand(detector);
            detector.acquire(strand, monitor, site);
            if let Some(locks) = &mut detector.locks {
                locks.resume(thread.number, monitor);
            }
        }
    });
}

pub(crate) fn add_mutex(mutex: Sync, is_owned: bool, frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let stack = thread.stack_of_caller(detector, frame);
        if let Some(locks) = &mut detector.locks {
            locks.add_lock(mutex);
            if is_owned {
                locks.acquire(thread.number, mutex, stack);
            }
        }
    });
}

/// A semaphore that several threads can take is not a lock.
pub(crate) fn add_semaphore(semaphore: Sync, count: u32) {
    if count == 1
        && let Some(locks) = &mut lock().locks
    {
        locks.add_semaphore(semaphore);
    }
}

/// The current thread starts, and others can wait for its end.
pub(crate) fn run_thread(object: usize, frame: usize) {
    with_thread(|detector, thread| {
        if let Some(locks) = &mut detector.locks {
            locks.run(thread.number, object, frame);
        }
    });
}

/// The thread waits for the end of a task or of a thread.
pub(crate) fn block(work: usize, frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let requester = thread.requester(detector, frame);
        if let Some(locks) = &mut detector.locks {
            thread.is_waiting = true;
            if let Some(deadlock) = locks.wait_for_work(&requester, work) {
                confirm(deadlock);
            }
        }
    });
}

pub(crate) fn unblock(frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if let Some(locks) = &mut detector.locks {
            locks.return_to(thread.number, frame, true);
        }
    });
}

/// Reports a deadlock if its threads still do nothing after a while.
fn confirm(deadlock: Deadlock) {
    // Without a new thread, the deadlock is only missed
    thread::Builder::new()
        .name("race detector".to_owned())
        .spawn(move || {
            sleep(CONFIRMATION);
            let mut detector = lock();
            let is_blocked = detector
                .locks
                .as_ref()
                .is_some_and(|locks| locks.is_still_blocked(&deadlock));
            if is_blocked {
                detector.report_deadlock(DeadlockKind::Actual, &deadlock.sides);
            }
        })
        .ok();
}

/// Takes an object that someone released with its content.
pub(crate) fn acquire_content(object: Target, frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let sync = Sync {
            kind: SyncKind::Content,
            address: object.address,
        };
        if let Some(clock) = detector.order.released(sync) {
            detector.published.add(object.address, object.length, clock);
        }
    });
}

pub(crate) fn release(sync: Sync, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if matches!(sync.kind, SyncKind::Handoff | SyncKind::Callbacks) {
            thread.give(detector, sync, frame, site);
        }
        if sync.address >= FIRST_VALID_ADDRESS && thread.follows(sync.kind) {
            let strand = thread.strand(detector);
            if let Some(lock) = detector.lock_of(sync, false)
                && let Some(locks) = &mut detector.locks
            {
                let cycles = locks.release(thread.number, lock);
                detector.report_cycles(&cycles);
            }
            detector.release(strand, sync, site);
            if sync.kind == SyncKind::Atomic
                && thread.stack.is_used(sync.address)
                && !thread.stack_orders.contains(&sync)
            {
                thread.stack_orders.push(sync);
            }
        }
    });
}

/// The channels of a socket, which are asked to the system only once. `handle` is the number of the socket for the system.
pub(crate) fn socket_channels(socket: usize, handle: usize) -> Channels {
    if let Some(channels) = lock().sockets.get(&socket) {
        return *channels;
    }

    let Some(channels) = Channels::of_socket(handle) else {
        return Channels::SHARED;
    };
    lock().sockets.insert(socket, channels);
    channels
}

/// Starts a work item, which is only ordered after those who gave it.
pub(crate) fn start_work(item: Sync, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        thread.frames.discard_callees(frame);
        if let Some(outer) = thread.running.last() {
            detector.pass(outer.strand, thread.data());
        }
        let scheduler = thread.scheduler(detector);
        let strand = thread.start(detector, frame);
        if let Some(scheduler) = scheduler {
            detector.follow(strand, scheduler);
            if let Some(running) = thread.running.last_mut() {
                running.scheduler = Some(scheduler);
            }
        }
        detector.acquire(strand, item, site);
        if item.kind == SyncKind::Handoff
            && let Some(locks) = &mut detector.locks
        {
            locks.run(thread.number, item.address, frame);
        }
        thread.start_deciding(detector, item, frame);
    });
}

pub(crate) fn end_work(frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if let Some(ended) = thread.running.pop_if(|running| running.frame == frame) {
            thread.finish(detector, &ended);
        }
        thread.discard_deciders(frame.saturating_add(1));
    });
}

/// Puts the current work item after the previous ones of the same thread, as it uses what they left there.
pub(crate) fn use_thread_data(frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let strand = thread.strand(detector);
        detector.acquire(strand, thread.data(), site);
    });
}

/// Ignores the synchronization until the end of a method.
pub(crate) fn enter_service(frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        thread.services.push(frame);
    });
}

pub(crate) fn leave_service(frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        thread.services.pop_if(|service| *service == frame);
    });
}

/// A scheduler runs a task itself until the end of a method. What it does before and after is ordered with the task.
pub(crate) fn enter_scheduler(frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        thread.schedulers.push(frame);
    });
}

pub(crate) fn leave_scheduler(frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        thread.schedulers.pop_if(|scheduler| *scheduler == frame);
    });
}

/// A library created a collection that the program never gets.
pub(crate) fn ignore_collection(collection: usize) {
    with_thread(|detector, _| {
        detector.ignored_collections.insert(collection);
    });
}

/// A synchronized method starts: the runtime already took its lock.
pub(crate) fn enter_synchronized(lock: Sync, frame: usize, site: Site) {
    request_lock(lock, false, frame, site);
    acquire(lock, frame, site);
    with_thread(|detector, thread| {
        let method = detector.method_of(site);
        detector.held.push(Held {
            thread: thread.number,
            frame,
            method,
            lock,
            is_leaving: false,
        });
        thread.is_synchronized = true;
    });
}

/// A synchronized method ends: the runtime is going to release its lock.
pub(crate) fn leave_synchronized(lock: Sync, frame: usize, site: Site) {
    release(lock, frame, site);
    with_thread(|detector, thread| {
        let number = thread.number;
        detector
            .held
            .retain(|held| held.thread != number || held.frame != frame);
        thread.note_synchronized(detector);
    });
}

/// An exception starts to leave a method. `None` is a method without hooks.
pub(crate) fn start_unwinding(method: Option<u32>) {
    with_thread(|detector, thread| {
        thread.unwinding = method;
        let held = detector
            .held
            .iter_mut()
            .rev()
            .find(|held| held.thread == thread.number && Some(held.method) == method);
        if let Some(held) = held {
            // The handlers of the method run before the lock is released, and can access the memory: each of their
            // accesses releases it again. The method can also catch the exception, and then release it normally.
            held.is_leaving = true;
            let strand = thread.strand(detector);
            detector.release_left_locks(thread.number, strand);
        }
    });
}

pub(crate) fn finish_unwinding() {
    with_thread(|_, thread| {
        if let Some(method) = thread.unwinding.take() {
            thread.frames.unwind(method);
        }
    });
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_place_does_not_depend_on_the_folder_of_the_program() {
        let expected = place("/app/App.dll", 1, 2);
        assert_eq!(place("C:\\other\\App.dll", 1, 2), expected);
        assert_eq!(place("App.dll", 1, 2), expected);
        assert_ne!(place("/app/Library.dll", 1, 2), expected);
    }
}
