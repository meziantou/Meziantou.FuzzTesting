//! What the tokens of a module refer to.

use std::collections::{HashMap, HashSet};
use std::rc::Rc;

use super::Error;
use crate::clr::metadata::{
    FIELD_DEF, GENERIC_PARAMETER, MEMBER_REF, METHOD_DEF, METHOD_SPEC, Metadata,
    STANDALONE_SIGNATURE, TYPE_DEF, TYPE_SPEC, token_kind,
};
use crate::il::signature::{
    GenericInstance, MethodSig, NamedType, TypeSig, read_field, read_instantiation, read_locals,
};

/// A field is only written by the constructors.
const INIT_ONLY: u32 = 0x20;
/// A field belongs to the type, and not to its values.
const STATIC: u32 = 0x10;

/// The structures can contain others. None of .NET is that deep, so the search stops there.
const MAXIMUM_DEPTH: usize = 16;

/// How the accesses to a field are checked.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum FieldUse {
    Checked,
    /// Only the constructors write it
    ReadOnly,
    /// The compiler uses it for itself
    Generated,
    /// Each thread has its own
    ThreadStatic,
}

/// A field, as seen by an instruction.
#[derive(Debug)]
pub(crate) struct Field {
    pub(crate) name: String,
    /// The type that contains the field, when its static constructor can matter
    pub(crate) constructed_by: Option<String>,
    /// The type of the value, without the parameters of the generic type that contains it
    pub(crate) value: TypeSig,
    /// Whether the field belongs to a structure. `None` when its type is in another module
    pub(crate) in_value_type: Option<bool>,
    pub(crate) usage: FieldUse,
    /// The value is never a structure that only exists on the stack, as its type can't contain one
    pub(crate) is_in_heap: bool,
}

impl Field {
    /// Whether the accesses to this field are never a race.
    pub(crate) fn is_ignored(&self) -> bool {
        self.usage != FieldUse::Checked
    }
}

/// A method, as seen by the instruction that calls it.
#[derive(Debug)]
pub(crate) struct Callee {
    /// The full name of the type, or an empty string for an array
    pub(crate) type_name: String,
    /// The token of the type, with its arguments
    pub(crate) parent: u32,
    pub(crate) name: String,
    pub(crate) signature: MethodSig,
}

/// Whether a type only contains the cached delegates or the constants of the compiler.
fn is_generated(type_name: &str) -> bool {
    let name = type_name.rsplit(['+', '.']).next().unwrap_or(type_name);
    name.starts_with("<>") || name.starts_with("<PrivateImplementationDetails>")
}

/// Whether the compiler uses this name for a cached delegate, or for the state of an async method or of an iterator.
fn is_generated_field(name: &str) -> bool {
    // The delegate of a method used as a value, such as "<0>__IsValid". A captured variable has its name between < and >.
    let is_cached_method = name
        .strip_prefix('<')
        .and_then(|name| name.split_once(">__"))
        .is_some_and(|(number, _)| {
            !number.is_empty() && number.bytes().all(|digit| digit.is_ascii_digit())
        });
    is_cached_method || name.starts_with("<>") || name.starts_with("CS$<>")
}

/// All the tokens of this kind.
fn valid_tokens(metadata: &Metadata, kind: u32) -> impl Iterator<Item = u32> {
    (kind.saturating_add(1)..).take_while(|token| metadata.is_valid(*token))
}

/// Reads all the signatures of a module, to know which types of the other modules are structures. These modules may not be
/// loaded yet, and a wrong guess would make the method invalid.
fn find_value_types(metadata: &Metadata) -> HashMap<u32, bool> {
    let tokens = |kind| valid_tokens(metadata, kind);
    let of_method = |signature: &[u8]| -> Option<Vec<TypeSig>> {
        let mut signature = MethodSig::read(signature).ok()?;
        signature.parameters.push(signature.result);
        Some(signature.parameters)
    };
    let fields = tokens(FIELD_DEF)
        .filter_map(|token| read_field(&metadata.field(token).ok()?.signature).ok())
        .map(|field| vec![field]);
    let methods =
        tokens(METHOD_DEF).filter_map(|token| of_method(&metadata.method(token).ok()?.0.signature));
    let members = tokens(MEMBER_REF).filter_map(|token| {
        let signature = metadata.member_ref(token).ok()?.signature;
        read_field(&signature).map_or_else(|_| of_method(&signature), |field| Some(vec![field]))
    });
    let locals = tokens(STANDALONE_SIGNATURE)
        .filter_map(|token| read_locals(&metadata.standalone_signature(token).ok()?).ok());
    let types =
        tokens(TYPE_SPEC).filter_map(|token| Some(vec![TypeSig(metadata.type_spec(token).ok()?)]));

    fields
        .chain(methods)
        .chain(members)
        .chain(locals)
        .chain(types)
        .flatten()
        .filter_map(|signature| signature.named_types().ok())
        .flatten()
        .map(|named| (named.token, named.is_value_type))
        .collect()
}

/// The tokens of a method and of its type, which give a meaning to the type parameters.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Owners {
    pub(crate) method: u32,
    pub(crate) parent: u32,
}

/// The members of a module, each read once.
#[derive(Debug)]
pub(crate) struct Members {
    metadata: Metadata,
    fields: HashMap<u32, Rc<Field>>,
    callees: HashMap<u32, Rc<Callee>>,
    /// Whether each type of the other modules is a structure, once it was needed
    value_types: Option<HashMap<u32, bool>>,
    /// The type parameters whose values can't always be converted to an object, once it was needed
    stack_only: Option<HashSet<(u32, u32)>>,
    /// The types of the fields that the values of each type of this module have, once they were needed
    contents: Option<HashMap<u32, Vec<TypeSig>>>,
}

/// What must be known about a value to follow the references.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum ValueKind {
    Reference,
    /// It depends on a type parameter, and is only known when the program runs
    Generic,
    /// A structure that contains references, or that can contain some
    Structure,
    Other,
}

/// Whether a structure of .NET contains no reference. The other ones are only known when the program runs.
fn has_no_reference(type_name: &str) -> bool {
    matches!(
        type_name.strip_prefix("System."),
        Some(
            "DateTime"
                | "DateTimeOffset"
                | "DateOnly"
                | "TimeOnly"
                | "TimeSpan"
                | "Guid"
                | "Decimal"
                | "Int128"
                | "UInt128"
                | "Half"
                | "Index"
                | "Range"
                | "Text.Rune"
        )
    )
}

/// Whether a structure of .NET only contains values of its type arguments, and numbers.
fn only_contains_arguments(type_name: &str) -> bool {
    matches!(
        type_name,
        "System.Nullable`1" | "System.Collections.Generic.KeyValuePair`2"
    ) || type_name.starts_with("System.ValueTuple`")
}

impl Members {
    pub(crate) fn new(metadata: Metadata) -> Self {
        Self {
            metadata,
            fields: HashMap::new(),
            callees: HashMap::new(),
            value_types: None,
            stack_only: None,
            contents: None,
        }
    }

    pub(crate) fn field(&mut self, token: u32) -> Result<Rc<Field>, Error> {
        if let Some(field) = self.fields.get(&token) {
            return Ok(Rc::clone(field));
        }

        let field = Rc::new(self.read_field(token)?);
        self.fields.insert(token, Rc::clone(&field));
        Ok(field)
    }

    fn read_field(&self, token: u32) -> Result<Field, Error> {
        let (member, definition) = match token_kind(token) {
            FIELD_DEF => (self.metadata.field(token)?, Some(token)),
            MEMBER_REF => (self.metadata.member_ref(token)?, None),
            _ => return Err(Error::Unsupported("the token of a field")),
        };

        let mut value = read_field(&member.signature)?;
        let mut parent = member.parent;
        let mut in_value_type = self.metadata.is_value_type(parent);
        if token_kind(parent) == TYPE_SPEC
            && let Some(instance) = GenericInstance::read(&self.metadata.type_spec(parent)?)?
        {
            value = value.substitute(&instance.arguments, &[])?;
            in_value_type = Some(instance.is_value_type);
            parent = instance.definition;
        }

        let definition = definition.or_else(|| {
            (token_kind(parent) == TYPE_DEF)
                .then(|| self.metadata.find_field(parent, &member.name))
                .flatten()
        });
        let type_name = self.metadata.type_name(parent).unwrap_or_default();
        Ok(Field {
            is_in_heap: in_value_type == Some(false)
                || (token_kind(parent) == TYPE_DEF && !self.is_stack_only(parent)),
            usage: self.field_use(&member.name, definition),
            name: format!("{type_name}.{}", member.name),
            constructed_by: (!is_generated(&type_name)).then_some(type_name),
            value,
            in_value_type,
        })
    }

    fn field_use(&self, name: &str, definition: Option<u32>) -> FieldUse {
        let is_thread_static = definition.is_some_and(|token| {
            self.metadata
                .has_attribute(token, "System.ThreadStaticAttribute")
        });
        let is_read_only = definition.is_some_and(|token| {
            self.metadata
                .field(token)
                .is_ok_and(|field| field.attributes & INIT_ONLY != 0)
        });
        if is_thread_static {
            FieldUse::ThreadStatic
        } else if is_generated_field(name) {
            FieldUse::Generated
        } else if is_read_only {
            FieldUse::ReadOnly
        } else {
            FieldUse::Checked
        }
    }

    /// The full name of a type given by its token, without its arguments.
    pub(crate) fn type_name(&self, token: u32) -> Result<String, Error> {
        let definition = if token_kind(token) == TYPE_SPEC {
            GenericInstance::read(&self.metadata.type_spec(token)?)?
                .map_or(token, |instance| instance.definition)
        } else {
            token
        };
        Ok(self.metadata.type_name(definition).unwrap_or_default())
    }

    /// The signature of a type given by its token.
    pub(crate) fn type_signature(&mut self, token: u32) -> Result<TypeSig, Error> {
        if token_kind(token) == TYPE_SPEC {
            return Ok(TypeSig(self.metadata.type_spec(token)?));
        }

        let is_value_type = self.metadata.is_value_type(token).or_else(|| {
            let metadata = self.metadata;
            self.value_types
                .get_or_insert_with(|| find_value_types(&metadata))
                .get(&token)
                .copied()
        });
        let is_value_type =
            is_value_type.ok_or(Error::Unsupported("a type that no signature describes"))?;
        Ok(NamedType {
            token,
            is_value_type,
        }
        .signature()?)
    }

    /// Whether the values of a type of this module only exist on the stack.
    fn is_stack_only(&self, token: u32) -> bool {
        self.metadata.has_attribute(
            token,
            "System.Runtime.CompilerServices.IsByRefLikeAttribute",
        )
    }

    /// Whether a value of this type contains a reference, or can contain one.
    fn has_references(&mut self, value: &TypeSig, depth: usize) -> bool {
        if value.is_object() || value.type_parameter().is_some() || depth == 0 {
            return true;
        }
        let Some((token, arguments)) = value.structure() else {
            return false;
        };

        let depth = depth.saturating_sub(1);
        if token_kind(token) != TYPE_DEF {
            let name = self.metadata.type_name(token).unwrap_or_default();
            return if only_contains_arguments(&name) {
                arguments
                    .iter()
                    .any(|argument| self.has_references(argument, depth))
            } else {
                !has_no_reference(&name)
            };
        }

        let metadata = self.metadata;
        let contents = self.contents.get_or_insert_with(|| {
            let mut contents: HashMap<u32, Vec<TypeSig>> = HashMap::new();
            for field in valid_tokens(&metadata, FIELD_DEF)
                .filter_map(|token| metadata.field(token).ok())
                .filter(|field| field.attributes & STATIC == 0)
            {
                if let Ok(value) = read_field(&field.signature) {
                    contents.entry(field.parent).or_default().push(value);
                }
            }
            contents
        });
        let fields = contents.get(&token).cloned().unwrap_or_default();
        fields.into_iter().any(|field| {
            field
                .substitute(&arguments, &[])
                .map_or(true, |field| self.has_references(&field, depth))
        })
    }

    /// What a value is, for the code of this method of this type. `is_in_heap` tells that the value is stored where a
    /// structure that only exists on the stack can't be.
    pub(crate) fn value_kind(
        &mut self,
        value: &TypeSig,
        owners: Owners,
        is_in_heap: bool,
    ) -> ValueKind {
        if value.is_object() {
            return ValueKind::Reference;
        }
        if let Some((token, _)) = value.structure() {
            // A structure of another module can be a span, which can't be converted to an object
            let can_be_boxed =
                is_in_heap || (token_kind(token) == TYPE_DEF && !self.is_stack_only(token));
            return if can_be_boxed && self.has_references(value, MAXIMUM_DEPTH) {
                ValueKind::Structure
            } else {
                ValueKind::Other
            };
        }

        let Some((index, is_of_method)) = value.type_parameter() else {
            return ValueKind::Other;
        };
        let metadata = self.metadata;
        let stack_only = self.stack_only.get_or_insert_with(|| {
            valid_tokens(&metadata, GENERIC_PARAMETER)
                .filter_map(|token| metadata.generic_parameter(token).ok())
                .filter(|parameter| parameter.allows_ref_struct)
                .map(|parameter| (parameter.owner, parameter.index))
                .collect()
        });
        let owner = if is_of_method {
            owners.method
        } else {
            owners.parent
        };
        if stack_only.contains(&(owner, index)) {
            ValueKind::Other
        } else {
            ValueKind::Generic
        }
    }

    pub(crate) fn callee(&mut self, token: u32) -> Result<Rc<Callee>, Error> {
        if let Some(callee) = self.callees.get(&token) {
            return Ok(Rc::clone(callee));
        }

        let callee = Rc::new(self.read_callee(token)?);
        self.callees.insert(token, Rc::clone(&callee));
        Ok(callee)
    }

    fn read_callee(&self, token: u32) -> Result<Callee, Error> {
        let (definition, arguments) = if token_kind(token) == METHOD_SPEC {
            let (definition, instantiation) = self.metadata.method_spec(token)?;
            (definition, read_instantiation(&instantiation)?)
        } else {
            (token, Vec::new())
        };
        let member = match token_kind(definition) {
            METHOD_DEF => self.metadata.method(definition)?.0,
            MEMBER_REF => self.metadata.member_ref(definition)?,
            _ => return Err(Error::Unsupported("the token of a method")),
        };

        let instance = if token_kind(member.parent) == TYPE_SPEC {
            GenericInstance::read(&self.metadata.type_spec(member.parent)?)?
        } else {
            None
        };
        let parent = instance
            .as_ref()
            .map_or(member.parent, |instance| instance.definition);
        let types = instance.map_or_else(Vec::new, |instance| instance.arguments);
        let mut signature = MethodSig::read(&member.signature)?;
        if !types.is_empty() || !arguments.is_empty() {
            signature.result = signature.result.substitute(&types, &arguments)?;
            for parameter in &mut signature.parameters {
                *parameter = parameter.substitute(&types, &arguments)?;
            }
        }

        Ok(Callee {
            type_name: self.metadata.type_name(parent).unwrap_or_default(),
            parent: member.parent,
            name: member.name,
            signature,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::is_generated_field;

    #[test]
    fn the_fields_of_the_compiler_are_known() {
        for name in [
            "<>9__8_0",
            "<>1__state",
            "CS$<>8__locals1",
            "<0>__IsValid",
            "<12>__Parse",
        ] {
            assert!(is_generated_field(name), "{name}");
        }

        for name in [
            "count",
            "_count",
            "<count>5__2",
            "<Name>k__BackingField",
            "<a1>__b",
        ] {
            assert!(!is_generated_field(name), "{name}");
        }
    }
}
