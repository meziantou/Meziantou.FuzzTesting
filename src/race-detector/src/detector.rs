//! The state of the detector: the history of the program, and what each thread is doing.

use std::cell::{Cell, RefCell};
use std::collections::{HashMap, HashSet};
use std::sync::{LazyLock, Mutex, MutexGuard, PoisonError};

use crate::core::clock::Strand;
use crate::core::frames::Frames;
use crate::core::history::{Access, AccessKind, History, PastAccess};
use crate::core::moves::Moves;
use crate::core::order::{Order, Sync, SyncKind};
use crate::core::published::Published;
use crate::core::stacks::{Site, StackId, Stacks};
use crate::log::{self, Object};
use crate::platform::StackEnd;
use crate::settings::GcMode;

/// The addresses below are never valid: they come from a field of a null pointer.
const FIRST_VALID_ADDRESS: usize = 0x1000;

/// A method with hooks.
#[derive(Debug)]
pub(crate) struct MethodInfo {
    pub(crate) name: String,
    pub(crate) module: String,
    pub(crate) token: u32,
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
    reported: HashSet<(Site, Site)>,
    threads: u32,
    moves: Moves,
    /// The locks of the synchronized methods that are running
    held: Vec<Held>,
    /// The number of each type that has something static
    types: HashMap<String, u32>,
    /// The last release of each object, when the orders are traced
    releases: Option<HashMap<Sync, Site>>,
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

    fn describe_site(&self, site: Site) -> Object {
        let Some(info) = self.site(site) else {
            return Object::default();
        };
        let method = usize::try_from(info.method)
            .ok()
            .and_then(|index| self.methods.get(index));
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

    fn describe_access(&self, access: &PastAccess) -> Object {
        let sites = self.stacks.sites(access.stack);
        let field = sites
            .first()
            .and_then(|site| self.site(*site))
            .and_then(|site| site.field.as_deref())
            .unwrap_or_default();
        Object::default()
            .string(
                "operation",
                match access.kind {
                    AccessKind::Read => "read",
                    AccessKind::Write => "write",
                },
            )
            .string("field", field)
            .number("thread", access.origin)
            .list(
                "stack",
                sites.into_iter().map(|site| self.describe_site(site)),
            )
    }

    fn innermost_site(&self, stack: StackId) -> Site {
        self.stacks
            .sites(stack)
            .first()
            .copied()
            .unwrap_or(Site(u32::MAX))
    }

    /// Writes a race, the first time that it is seen between these two places.
    fn report(&mut self, past: &PastAccess, current: &PastAccess) {
        let first = self.innermost_site(past.stack);
        let second = self.innermost_site(current.stack);
        if self.reported.insert((first.min(second), first.max(second))) {
            log::write(&Object::new("race").list(
                "accesses",
                [self.describe_access(past), self.describe_access(current)],
            ));
        }
    }

    fn acquire(&mut self, strand: Strand, sync: Sync, site: Site) {
        let is_new = self.order.acquire(strand, sync);
        if let Some(releases) = &self.releases
            && is_new
            && let Some(release) = releases.get(&sync)
        {
            log::write(
                &Object::new("order")
                    .string("sync", &format!("{:?}", sync.kind))
                    .count("strand", strand.0)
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
            releases.insert(sync, site);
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

    /// What was done, for the last line of the log.
    pub(crate) fn summary(&self) -> Object {
        Object::new("end")
            .count("races", self.reported.len())
            .number("rewritten", self.counters.rewritten)
            .number("skipped", self.counters.skipped)
            .number("accesses", self.counters.accesses)
            .number("collections", self.counters.collections)
            .number("strands", self.counters.strands)
            .count("blocks", self.history.block_count())
            .count("syncs", self.order.sync_count())
    }
}

/// A work item that runs on a thread.
#[derive(Clone, Copy, Debug)]
struct Running {
    /// The frame of the method that runs it
    frame: usize,
    strand: Strand,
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
    /// The method that an exception is leaving
    unwinding: Option<u32>,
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
            unwinding: None,
        }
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
    fn finish(&self, detector: &mut Detector, ended: &Running) {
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

    fn strand(&mut self, detector: &mut Detector) -> Strand {
        if let Some(running) = self.running.last() {
            return running.strand;
        }

        // What the thread does outside of a work item
        self.start(detector, usize::MAX)
    }

    fn start(&mut self, detector: &mut Detector, frame: usize) -> Strand {
        detector.counters.strands = detector.counters.strands.saturating_add(1);
        let strand = detector.order.start();
        self.running.push(Running { frame, strand });
        strand
    }
}

/// Runs an action with the state of the detector and of the current thread.
fn with_thread(action: impl FnOnce(&mut Detector, &mut Thread)) {
    let mut detector = lock();
    let thread = CURRENT.get().unwrap_or_else(|| {
        let thread = Box::leak(Box::new(RefCell::new(Thread::new(&mut detector))));
        CURRENT.set(Some(thread));
        thread
    });
    // It can't be borrowed already: an action never calls managed code
    if let Ok(mut thread) = thread.try_borrow_mut() {
        action(&mut detector, &mut thread);
    }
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
        thread.settle(detector, frame);
        let method = detector.method_of(site);
        let stack = thread
            .frames
            .visit(&mut detector.stacks, frame, method, site);
        if address < FIRST_VALID_ADDRESS || thread.stack.is_used(address) {
            return;
        }

        detector.counters.accesses = detector.counters.accesses.saturating_add(1);
        let strand = thread.strand(detector);
        let access = Access {
            address,
            size: length,
            kind,
            stack,
            origin: thread.number,
        };
        let mut races = detector.history.access(&detector.order, strand, &access);
        races.retain(|past| !detector.published.covers(address, past.epoch));
        detector.release_left_locks(thread.number, strand);
        if !races.is_empty() {
            let current = access.at(detector.order.now(strand));
            for past in races {
                detector.report(&past, &current);
            }
        }
    });
}

/// Puts the current work item after the releases of the same object.
pub(crate) fn acquire(sync: Sync, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if sync.address >= FIRST_VALID_ADDRESS && thread.services.is_empty() {
            let strand = thread.strand(detector);
            detector.acquire(strand, sync, site);
        }
    });
}

/// Takes an object that someone released with its content.
pub(crate) fn acquire_content(object: Sync, length: usize, frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if let Some(clock) = detector.order.released(object) {
            detector.published.add(object.address, length, clock);
        }
    });
}

pub(crate) fn release(sync: Sync, frame: usize, site: Site) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if sync.address >= FIRST_VALID_ADDRESS && thread.services.is_empty() {
            let strand = thread.strand(detector);
            detector.release(strand, sync, site);
        }
    });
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
    });
}

pub(crate) fn end_work(frame: usize) {
    with_thread(|detector, thread| {
        thread.settle(detector, frame);
        if let Some(ended) = thread.running.pop_if(|running| running.frame == frame) {
            thread.finish(detector, &ended);
        }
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
