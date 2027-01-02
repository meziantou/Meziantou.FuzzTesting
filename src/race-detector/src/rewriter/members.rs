//! What the tokens of a module refer to.

use std::collections::HashMap;
use std::rc::Rc;

use super::Error;
use crate::clr::metadata::{
    FIELD_DEF, MEMBER_REF, METHOD_DEF, METHOD_SPEC, Member, Metadata, TYPE_DEF, TYPE_SPEC,
    token_kind,
};
use crate::il::signature::{
    GenericInstance, MethodSig, Shape, TypeSig, read_field, read_instantiation,
};

/// A field is only written by the constructors.
const INIT_ONLY: u32 = 0x20;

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
    /// The accesses to this field are never a race
    pub(crate) is_ignored: bool,
}

/// A method, as seen by the instruction that calls it.
#[derive(Debug)]
pub(crate) struct Callee {
    /// The full name of the type, or an empty string for an array or a generic type
    pub(crate) type_name: String,
    pub(crate) name: String,
    pub(crate) signature: MethodSig,
}

/// Whether a type only contains the cached delegates or the constants of the compiler.
fn is_generated(type_name: &str) -> bool {
    let name = type_name.rsplit(['+', '.']).next().unwrap_or(type_name);
    name.starts_with("<>") || name.starts_with("<PrivateImplementationDetails>")
}

/// The members of a module, each read once.
#[derive(Debug)]
pub(crate) struct Members {
    metadata: Metadata,
    fields: HashMap<u32, Rc<Field>>,
    callees: HashMap<u32, Rc<Callee>>,
}

impl Members {
    pub(crate) fn new(metadata: Metadata) -> Self {
        Self {
            metadata,
            fields: HashMap::new(),
            callees: HashMap::new(),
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
            is_ignored: self.is_ignored(&member, definition),
            name: format!("{type_name}.{}", member.name),
            constructed_by: (!is_generated(&type_name)).then_some(type_name),
            value,
            in_value_type,
        })
    }

    fn is_ignored(&self, member: &Member, definition: Option<u32>) -> bool {
        // The compiler uses these names for cached delegates, and for the state of async methods and iterators
        if member.name.starts_with("<>") || member.name.starts_with("CS$<>") {
            return true;
        }

        definition.is_some_and(|token| {
            self.metadata
                .field(token)
                .is_ok_and(|field| field.attributes & INIT_ONLY != 0)
                || self
                    .metadata
                    .has_attribute(token, "System.ThreadStaticAttribute")
        })
    }

    /// What a value of this type is. `None` when the type is in another module.
    pub(crate) fn type_shape(&self, token: u32) -> Option<Shape> {
        if token_kind(token) == TYPE_SPEC {
            return Some(TypeSig(self.metadata.type_spec(token).ok()?).shape());
        }

        Some(if self.metadata.is_value_type(token)? {
            Shape::Value
        } else {
            Shape::Address
        })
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

        let mut signature = MethodSig::read(&member.signature)?;
        if !arguments.is_empty() {
            signature.result = signature.result.substitute(&[], &arguments)?;
            for parameter in &mut signature.parameters {
                *parameter = parameter.substitute(&[], &arguments)?;
            }
        }

        Ok(Callee {
            type_name: self.metadata.type_name(member.parent).unwrap_or_default(),
            name: member.name,
            signature,
        })
    }
}
