//! The state of the detector: the history of the program, and what each thread is doing.

use std::cell::{Cell, RefCell};
use std::collections::hash_map::Entry;
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{LazyLock, Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::Duration;

use crate::channel::Channels;
use crate::core::clock::{Clock, Strand};
use crate::core::delays::{Decider, Identity, Place};
use crate::core::frames::Frames;
use crate::core::history::{Access, AccessKind, History, PastAccess};
use crate::core::inputs::{Inputs, Origin, Origins};
use crate::core::limit::{Limit, Memory};
use crate::core::moves::Moves;
use crate::core::order::{Order, Sync, SyncKind};
use crate::core::published::Published;
use crate::core::stacks::{Site, StackId, Stacks};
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

/// A value whose type is a type parameter.
#[derive(Clone, Copy, Debug)]
struct Observed {
    size: usize,
    is_reference: bool,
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
    /// Whether the value accessed can be a reference to an object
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
    accesses: u64,
    collections: u64,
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

#[derive(Debug, Default)]
pub(crate) struct Detector {
    pub(crate) counters: Counters,
    order: Order,
    history: History,
    published: Published,
    stacks: Stacks,
    methods: Vec<MethodInfo>,
    sites: Vec<SiteInfo>,
    /// The pairs of places that were reported
    reports: HashMap<(Site, Site, ReportKind), Report>,
    /// The inputs of the fuzzer
    inputs: Inputs,
    origins: Origins,
    threads: u32,
    moves: Moves,
    /// The locks of the synchronized methods that are running
    held: Vec<Held>,
    /// The collections of .NET that the checked code uses. The other ones belong to .NET
    used_collections: HashSet<usize>,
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

/// What was written about two places.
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
}

/// The warnings that were written.
#[derive(Clone, Copy, Debug, Default)]
struct Warned {
    memory: bool,
    stacks: bool,
}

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
                    history: &mut self.history,
                    published: &mut self.published,
                },
            )
        });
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

        self
    }

    /// Adds a method, and returns its index.
    pub(crate) fn add_method(&mut self, method: MethodInfo) -> u32 {
        self.methods.push(method);
        u32::try_from(self.methods.len())
            .unwrap_or(u32::MAX)
            .saturating_sub(1)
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
        let input = inputs.into_iter().max().flatten();
        let number = self.reports.len();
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
            Entry::Occupied(mut entry) => {
                let report = entry.get_mut();
                report.count = report.count.saturating_add(1);
                // The process can be killed at any time, so the count is not only written at the end
                if report.count.is_power_of_two() {
                    report.write_count();
                }
                if report.input < input {
                    report.input = input;
                    log::write(&Object::new("again").count("report", report.number).list(
                        "inputs",
                        inputs.map(|input| Object::default().optional_number("input", input)),
                    ));
                }
            }
        }
    }

    /// The input that an action of a strand belongs to. `known` is what was found for its previous action: the order that
    /// gave it can be forgotten since, to use less memory.
    fn input_of(&self, strand: Strand, known: Option<u64>) -> Option<u64> {
        self.inputs.last()?; // Most programs have no input
        self.order
            .clock(strand)
            .and_then(|clock| self.inputs.of(clock))
            .max(known)
    }

    fn acquire(&mut self, strand: Strand, sync: Sync, site: Site) {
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
        if !self.order.knows(strand, &knowledge) {
            self.published
                .add(object.address, object.length, &knowledge);
        }
    }

    /// The objects whose size was read, with the number of bytes after their address.
    pub(crate) fn published_objects(&self) -> Vec<(usize, usize)> {
        self.published.objects().collect()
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
        self.used_collections = self
            .used_collections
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
            GcMode::Follow => self.history.relocate(&moves),
            GcMode::Forget => self.history = History::default(),
        }
        if let Some(releases) = &mut self.releases {
            releases.clear();
        }
        self.counters.collections = self.counters.collections.saturating_add(1);
    }

    /// Writes what was done. This is the end of the log.
    pub(crate) fn finish(&self) {
        for report in self.reports.values().filter(|report| report.count > 1) {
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
            .number("rewritten", self.counters.rewritten)
            .number("skipped", self.counters.skipped)
            .number("accesses", self.counters.accesses)
            .number("collections", self.counters.collections)
            .number("strands", self.counters.strands)
            .count("blocks", self.history.block_count())
            .count("syncs", self.order.sync_count())
            .count("memory", memory::highest())
            .number("waits", WAITS.load(Ordering::Relaxed))
    }
}

/// A work item that runs on a thread.
#[derive(Clone, Copy, Debug)]
struct Running {
    /// The frame of the method that runs it
    frame: usize,
    strand: Strand,
    /// The last input whose start is known to be before it
    input: Option<u64>,
}

/// What a thread is doing. Everything is removed when its frame is gone, as in `Frames`.
#[derive(Debug)]
struct Thread {
    number: u32,
    stack: StackEnd,
    frames: Frames,
    /// The work items that run on this thread, each inside the previous one
    running: Vec<Running>,
    /// The frames of the services whose synchronization is ignored
    services: Vec<usize>,
    /// The orders of the variables that are on the stack. Each work item of the thread puts its own ones at the same place
    stack_orders: Vec<Sync>,
    /// What is known about the value of the next access
    observed: Option<Observed>,
    /// The method that an exception is leaving
    unwinding: Option<u32>,
    /// The last method of a collection called by the checked code
    collection_call: Option<CollectionCall>,
    /// What decides the delays of each work item. The first one is for the rest of the thread
    deciders: Vec<Deciding>,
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
            stack: StackEnd::current(),
            frames: Frames::default(),
            running: Vec::new(),
            services: Vec::new(),
            stack_orders: Vec::new(),
            observed: None,
            unwinding: None,
            collection_call: None,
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
        if !detector.held.is_empty() {
            let number = self.number;
            detector
                .held
                .retain(|held| held.thread != number || held.frame >= frame);
        }
    }

    /// Ends a work item. The next ones of this thread are not ordered after it, unless they use the data of the thread.
    fn finish(&mut self, detector: &mut Detector, ended: &Running) {
        self.forget_stack_orders(detector, ended.frame);
        detector.order.release(ended.strand, self.data());
        detector.order.finish(ended.strand);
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

    /// Whether this synchronization orders the strand where it happens.
    fn follows(&self, kind: SyncKind) -> bool {
        kind.is_reader_writer() || !self.is_in_service()
    }

    /// What is known about the value of this access. Without a type parameter, it is a reference.
    fn take_observed(&mut self) -> Observed {
        self.observed.take().unwrap_or(Observed {
            size: size_of::<usize>(),
            is_reference: true,
        })
    }

    /// Checks an access. Returns the past accesses that are not ordered with it, even if they are not a race.
    fn access(
        &mut self,
        detector: &mut Detector,
        address: usize,
        value: Observed,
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
        value: Observed,
        kind: AccessKind,
        stack: StackId,
    ) -> Vec<PastAccess> {
        detector.counters.accesses = detector.counters.accesses.saturating_add(1);
        let strand = self.strand(detector);
        let access = Access {
            address,
            size: value.size,
            kind,
            stack,
            origin: self.origin(detector),
        };
        let unordered = detector.history.access(&detector.order, strand, &access);
        let current = access.at(detector.order.now(strand));
        detector.release_left_locks(self.number, strand);
        if kind == AccessKind::Write {
            // Who finds a reference must not see what comes after the write that stored it
            detector.order.tick(strand);
        }
        for past in &unordered {
            // The atomic operations of a number follow each other, even when they don't order their strands. So nothing can
            // be lost when the past write was followed by one of them
            let is_followed = kind == AccessKind::Update
                && detector
                    .order
                    .released(Sync {
                        kind: SyncKind::Atomic,
                        address,
                    })
                    .is_some_and(|clock| clock.covers(past.epoch));
            if !is_followed && !detector.published.covers(address, past.epoch) {
                detector.report(past, &current, value.is_reference);
            }
        }

        unordered
    }

    /// Who makes the accesses of the innermost work item.
    fn origin(&mut self, detector: &mut Detector) -> u32 {
        let known = self.running.last_mut().and_then(|running| {
            running.input = detector.input_of(running.strand, running.input);
            running.input
        });
        detector.origins.number(Origin {
            thread: self.number,
            // What nothing orders belongs to the input that is running
            input: known.or_else(|| detector.inputs.last()),
        })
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
            }
            is_alive
        });
    }

    fn start(&mut self, detector: &mut Detector, frame: usize) -> Strand {
        self.forget_stack_orders(detector, frame);
        detector.counters.strands = detector.counters.strands.saturating_add(1);
        let strand = detector.order.start();
        self.running.push(Running {
            frame,
            strand,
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
        action(detector.within_limit(), &mut thread);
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
        std::thread::sleep(duration);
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
    });
}

pub(crate) fn enter(frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let method = detector.method_of(site);
        thread
            .frames
            .enter(&mut detector.stacks, frame, method, site);
    });
}

pub(crate) fn leave(frame: usize) {
    with_thread(|_, thread| thread.frames.leave(frame));
}

pub(crate) fn visit(frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        let method = detector.method_of(site);
        thread
            .frames
            .visit(&mut detector.stacks, frame, method, site);
    });
}

pub(crate) fn access(address: usize, length: usize, kind: AccessKind, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        let value = Observed {
            size: length,
            is_reference: false,
        };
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
        if collection < FIRST_VALID_ADDRESS || thread.is_in_service() {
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
            let whole = Observed {
                size: size_of::<usize>(),
                is_reference: false,
            };
            thread.record(detector, collection, whole, kind, stack);
        }
    });
}

/// A reference was read. .NET guarantees that whoever finds a reference sees what was written to its object before the
/// reference was stored, even if the threads are not ordered.
pub(crate) fn read_reference(address: usize, object: Option<Target>, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        let value = thread.take_observed();
        let races = thread.access(detector, address, value, AccessKind::Read, frame, site);
        if value.is_reference
            && let Some(object) = object
        {
            let strand = thread.strand(detector);
            detector.publish(strand, address, object, &races);
        }
    });
}

pub(crate) fn write_reference(address: usize, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        let value = thread.take_observed();
        thread.access(detector, address, value, AccessKind::Write, frame, site);
    });
}

/// An atomic operation gave a reference. It is ordered after the other atomic operations, but the reference can also come
/// from an ordinary write.
pub(crate) fn obtain_reference(address: usize, object: Option<Target>, frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if thread.take_observed().is_reference
            && let Some(object) = object
        {
            let strand = thread.strand(detector);
            let writes = detector
                .history
                .unordered_writes(&detector.order, strand, address);
            detector.publish(strand, address, object, &writes);
        }
    });
}

pub(crate) fn observe_value(size: usize, is_reference: bool) {
    with_thread(|_, thread| thread.observed = Some(Observed { size, is_reference }));
}

/// Puts the current work item after the releases of the same object.
pub(crate) fn acquire(sync: Sync, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if sync.address >= FIRST_VALID_ADDRESS && thread.follows(sync.kind) {
            let strand = thread.strand(detector);
            detector.acquire(strand, sync, site);
        }
    });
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
            detector.order.release(outer.strand, thread.data());
        }
        let strand = thread.start(detector, frame);
        detector.acquire(strand, item, site);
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

/// A synchronized method starts: the runtime already took its lock.
pub(crate) fn enter_synchronized(lock: Sync, frame: usize, site: Site) {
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
