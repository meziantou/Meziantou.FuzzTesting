//! Adds the hooks to the methods of a module, when it loads.

mod collections;
mod members;
mod method;
mod probe;
mod runtime;

use std::collections::{HashMap, HashSet};
use std::sync::{LazyLock, Mutex, PoisonError, RwLock};

use crate::clr::com::Hresult;
use crate::clr::info::{Id, Info};
use crate::clr::metadata::{METHOD_DEF, Member, Metadata};
use crate::detector;
use crate::hooks::Hook;
use crate::il::body::{Argument, Body, Instruction};
use crate::il::opcodes as op;
use crate::il::reader::IlError;
use crate::il::signature::{MethodSig, write_static_method};
use crate::log::{self, Object};
use crate::selection::{Patterns, Selection};
use crate::settings::{Mode, Settings, SyncMode};
use members::Members;
use method::{MethodRewriter, StaticConstructor, Target};

/// Why a method is not rewritten.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Error {
    /// The runtime refused
    Runtime(Hresult),
    /// The method is not valid, or too large
    Il(IlError),
    /// The detector doesn't know how to do it
    Unsupported(&'static str),
}

impl From<Hresult> for Error {
    fn from(error: Hresult) -> Self {
        Self::Runtime(error)
    }
}

impl From<IlError> for Error {
    fn from(error: IlError) -> Self {
        Self::Il(error)
    }
}

impl std::fmt::Display for Error {
    fn fmt(&self, formatter: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Runtime(error) => write!(formatter, "the runtime returned {error}"),
            Self::Il(error) => write!(formatter, "the method is not supported: {error:?}"),
            Self::Unsupported(what) => write!(formatter, "not supported: {what}"),
        }
    }
}

/// What a module is. Its synchronization is always followed.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Role {
    /// The code of the user, or of a library
    Program,
    /// A part of .NET, whose services are shared by the whole process
    Framework,
    /// The library that contains the basic types, with the known methods
    Core,
}

impl Role {
    fn of(assembly: &str) -> Self {
        const FRAMEWORK: [&str; 4] = [
            "System.",
            "Microsoft.",
            "Meziantou.FuzzTesting.Agent",
            "Meziantou.FuzzTesting.Runtime",
        ];
        if assembly == "System.Private.CoreLib" {
            Self::Core
        } else if FRAMEWORK.iter().any(|prefix| assembly.starts_with(prefix))
            || matches!(
                assembly,
                "System" | "mscorlib" | "netstandard" | "WindowsBase"
            )
        {
            Self::Framework
        } else {
            Self::Program
        }
    }
}

static SELECTION: LazyLock<Mutex<Selection>> = LazyLock::new(Mutex::default);

/// Chooses the assemblies to check, before the first module loads.
pub(crate) fn select(patterns: Patterns) {
    *SELECTION.lock().unwrap_or_else(PoisonError::into_inner) = Selection::new(patterns);
}

/// The methods with hooks that depend on their own frame: they must not be inlined.
#[derive(Debug, Default)]
struct HookedMethods {
    /// The index in the detector
    indexes: HashMap<(Id, u32), u32>,
    /// The original offset and the new one of each instruction, until the runtime knows them
    offsets: HashMap<(Id, u32), Vec<(u32, u32)>>,
}

static HOOKED: LazyLock<RwLock<HookedMethods>> = LazyLock::new(RwLock::default);

/// The index in the detector of a method that has its own frame, or `None` if it has no hook.
pub(crate) fn hooked_method(module: Id, token: u32) -> Option<u32> {
    let hooked = HOOKED.read().unwrap_or_else(PoisonError::into_inner);
    hooked.indexes.get(&(module, token)).copied()
}

/// The original offset and the new one of each instruction of a method, if the runtime doesn't know them yet.
pub(crate) fn take_offsets(module: Id, token: u32) -> Option<Vec<(u32, u32)>> {
    let mut hooked = HOOKED.write().unwrap_or_else(PoisonError::into_inner);
    hooked.offsets.remove(&(module, token))
}

/// The module that is rewritten.
struct ModuleRewriter {
    info: Info,
    module: Id,
    metadata: Metadata,
    members: Members,
    path: String,
    role: Role,
    /// Whether the accesses to the memory are checked
    is_checked: bool,
    /// Whether the references are followed even if the accesses are not checked
    follows_references: bool,
    sync: SyncMode,
    /// Whether the threads wait around the synchronization of the checked code
    waits: bool,
    /// The tokens of the signatures of the hooks
    signatures: HashMap<Vec<u8>, u32>,
    /// The type `System.Threading.Thread`, once it was seen
    thread_type: Option<u32>,
}

/// The convention of C, which tells the runtime that the thread leaves managed code.
const UNMANAGED_C: u8 = 0x01;

/// Adds the hooks to all the methods of a module that need them.
pub(crate) fn rewrite_module(info: Info, module: Id, path: String, settings: &Settings) {
    let assembly = assembly_name(&path);
    let role = Role::of(assembly);
    let is_checked = {
        let mut selection = SELECTION.lock().unwrap_or_else(PoisonError::into_inner);
        if role == Role::Core {
            selection.find_runtime(&path);
        }
        selection.is_checked(&path, assembly)
    };
    if settings.mode == Mode::Probe && !is_checked {
        return;
    }
    if is_checked {
        log::write(&Object::new("checked").string("module", &path));
    }

    let metadata = match info.metadata(module) {
        Ok(metadata) => metadata,
        Err(error) => {
            log::write(
                &Object::new("error")
                    .string("message", &format!("can't read the metadata: {error}"))
                    .string("module", &path),
            );
            return;
        }
    };
    let follows_references = runtime::is_immutable_library(assembly);
    let mut rewriter = ModuleRewriter {
        info,
        module,
        metadata,
        members: Members::new(metadata),
        path,
        role,
        is_checked,
        follows_references,
        sync: settings.sync,
        waits: is_checked && settings.delay,
        signatures: HashMap::new(),
        thread_type: None,
    };
    rewriter.rewrite(settings.mode);
}

/// The name of the file, without its extension.
fn assembly_name(path: &str) -> &str {
    let file = path.rsplit(['/', '\\']).next().unwrap_or(path);
    file.strip_suffix(".dll")
        .or_else(|| file.strip_suffix(".exe"))
        .unwrap_or(file)
}

impl ModuleRewriter {
    fn rewrite(&mut self, mode: Mode) {
        let mut known = HashSet::new();
        for token in METHOD_DEF.saturating_add(1).. {
            if !self.metadata.is_valid(token) {
                break;
            }

            let Ok((member, implementation)) = self.metadata.method(token) else {
                continue;
            };
            let type_name = self.metadata.type_name(member.parent).unwrap_or_default();
            let result = if !implementation.has_il {
                Ok(false)
            } else if type_name == probe::TYPE_NAME {
                self.rewrite_probe(token, &member)
            } else if mode == Mode::Race {
                let is_synchronized = implementation.is_synchronized;
                self.rewrite_method(token, &member, is_synchronized, &type_name, &mut known)
            } else {
                Ok(false)
            };
            self.count(&result, token, &format!("{type_name}.{}", member.name));
        }

        if self.role == Role::Core && known.len() != runtime::KNOWN_COUNT {
            let message = format!(
                "this version of .NET is not supported: {} of {} known methods exist",
                known.len(),
                runtime::KNOWN_COUNT
            );
            log::write(&Object::new("error").string("message", &message));
        }
    }

    fn count(&self, result: &Result<bool, Error>, token: u32, name: &str) {
        match result {
            Ok(false) => {}
            Ok(true) => {
                let counters = &mut detector::lock().counters;
                counters.rewritten = counters.rewritten.saturating_add(1);
            }
            Err(error) => {
                {
                    let counters = &mut detector::lock().counters;
                    counters.skipped = counters.skipped.saturating_add(1);
                }
                log::write(
                    &Object::new("skipped")
                        .string("method", name)
                        .string("module", &self.path)
                        .number("token", token)
                        .string("reason", &error.to_string()),
                );
            }
        }
    }

    /// Returns whether the method was changed.
    fn rewrite_method(
        &mut self,
        token: u32,
        member: &Member,
        is_synchronized: bool,
        type_name: &str,
        known: &mut HashSet<usize>,
    ) -> Result<bool, Error> {
        if type_name == "System.Threading.Thread" {
            self.thread_type = Some(member.parent);
        }
        if runtime::is_atomic_type(type_name) {
            return Ok(false);
        }

        let signature = MethodSig::read(&member.signature)?;
        let model = if self.role == Role::Program {
            None
        } else {
            runtime::find(type_name, &member.name, &signature).map(|(index, model)| {
                if index < runtime::KNOWN_COUNT {
                    known.insert(index);
                }
                model
            })
        };
        let collection = if self.role == Role::Program {
            None
        } else {
            collections::find(type_name, &member.name, member.attributes)
        };
        let body = Body::read(&self.info.il_body(self.module, token)?)?;
        let is_called_on_type = !signature.has_this || member.name == ".ctor";
        // The methods of .NET with a known meaning tell what they do, instead of what they access
        let is_known =
            self.role != Role::Program && (model.is_some() || collections::is_known(type_name));
        let is_checked = self.is_checked && !is_known;
        // A library can create the objects of the user in its static constructors. The ones of .NET are too many
        let follows_types = is_checked || self.role == Role::Program;
        let static_constructor = if !follows_types {
            StaticConstructor::Unrelated
        } else if member.name == ".cctor" {
            StaticConstructor::Itself
        } else if is_called_on_type && self.metadata.runs_constructor_on_call(member.parent) {
            StaticConstructor::Before
        } else {
            StaticConstructor::Unrelated
        };
        let target = Target {
            token,
            parent: member.parent,
            name: format!("{type_name}.{}", member.name),
            type_name: type_name.to_owned(),
            is_checked,
            follows_types,
            static_constructor,
            is_synchronized,
            signature,
            model,
            collection,
        };
        let Some(output) = MethodRewriter::new(self, &target, body)?.rewrite()? else {
            return Ok(false);
        };
        self.info.set_il_body(self.module, token, &output.bytes)?;
        if is_checked {
            let mut hooked = HOOKED.write().unwrap_or_else(PoisonError::into_inner);
            hooked.offsets.insert((self.module, token), output.offsets);
        }
        Ok(true)
    }

    /// Calls a hook, whose arguments are already on the stack.
    fn call(&mut self, hook: Hook) -> Result<[Instruction; 3], Error> {
        let mut signature = write_static_method(&hook.parameters())?;
        if hook.is_unmanaged()
            && let Some(convention) = signature.first_mut()
        {
            *convention = UNMANAGED_C;
        }
        self.call_address(hook.address(), signature)
    }

    fn call_address(
        &mut self,
        address: usize,
        signature: Vec<u8>,
    ) -> Result<[Instruction; 3], Error> {
        let token = if let Some(token) = self.signatures.get(&signature) {
            *token
        } else {
            let token = self.metadata.signature_token(&signature)?;
            self.signatures.insert(signature, token);
            token
        };
        let address = u64::try_from(address).map_err(|_| IlError::TooLarge)?;
        Ok([
            Instruction::new(op::LDC_I8, Argument::Long(address)),
            Instruction::new(op::CONV_I, Argument::None),
            Instruction::new(op::CALLI, Argument::Int(token)),
        ])
    }

    fn add_hooked_method(&self, token: u32, index: u32) {
        let mut hooked = HOOKED.write().unwrap_or_else(PoisonError::into_inner);
        hooked.indexes.insert((self.module, token), index);
    }

    /// Whether the services of the process are ignored, and their work items isolated.
    fn isolates_services(&self) -> bool {
        self.sync == SyncMode::Services
    }

    /// Whether the atomic operations on static fields are ignored: in .NET, these fields belong to services that the
    /// whole process shares.
    fn ignores_statics(&self) -> bool {
        self.isolates_services() && self.role != Role::Program
    }

    fn start_helper_field(&self) -> Result<u32, Error> {
        self.thread_type
            .and_then(|thread| self.metadata.find_field(thread, "_startHelper"))
            .ok_or(Error::Unsupported("Thread has no start helper"))
    }

    fn current_thread_method(&self) -> Result<u32, Error> {
        self.thread_type
            .and_then(|thread| self.metadata.find_method(thread, "get_CurrentThread"))
            .ok_or(Error::Unsupported("Thread has no current thread"))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_role_depends_on_the_name() {
        for (path, role) in [
            ("/dotnet/System.Private.CoreLib.dll", Role::Core),
            ("C:\\app\\System.Text.Json.dll", Role::Framework),
            ("/app/Meziantou.FuzzTesting.Agent.dll", Role::Framework),
            ("/app/Meziantou.FuzzTesting.Engine.dll", Role::Program),
            ("/app/Systematic.dll", Role::Program),
            ("/app/My.App.dll", Role::Program),
        ] {
            assert_eq!(Role::of(assembly_name(path)), role, "{path}");
        }
    }
}
