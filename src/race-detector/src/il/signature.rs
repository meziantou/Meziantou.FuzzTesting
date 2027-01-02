//! The signatures of the metadata (ECMA-335, II.23.2).

use super::reader::{IlError, Reader, write_compressed};

pub(crate) const VOID: u8 = 0x01;
pub(crate) const BOOLEAN: u8 = 0x02;
const I1: u8 = 0x04;
pub(crate) const U1: u8 = 0x05;
pub(crate) const I2: u8 = 0x06;
pub(crate) const I4: u8 = 0x08;
pub(crate) const I8: u8 = 0x0A;
pub(crate) const R4: u8 = 0x0C;
pub(crate) const R8: u8 = 0x0D;
const STRING: u8 = 0x0E;
const PTR: u8 = 0x0F;
pub(crate) const BYREF: u8 = 0x10;
const VALUETYPE: u8 = 0x11;
const CLASS: u8 = 0x12;
const VAR: u8 = 0x13;
const ARRAY: u8 = 0x14;
const GENERICINST: u8 = 0x15;
const TYPEDBYREF: u8 = 0x16;
pub(crate) const NATIVE_INT: u8 = 0x18;
const NATIVE_UINT: u8 = 0x19;
const FNPTR: u8 = 0x1B;
pub(crate) const OBJECT: u8 = 0x1C;
const SZARRAY: u8 = 0x1D;
const MVAR: u8 = 0x1E;
const CMOD_REQD: u8 = 0x1F;
const CMOD_OPT: u8 = 0x20;
const SENTINEL: u8 = 0x41;
const PINNED: u8 = 0x45;

const FIELD: u8 = 0x06;
const LOCALS: u8 = 0x07;
const INSTANTIATION: u8 = 0x0A;
const GENERIC: u8 = 0x10;
const HAS_THIS: u8 = 0x20;
const EXPLICIT_THIS: u8 = 0x40;

/// The signature of a type, without the custom modifiers before it.
#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct TypeSig(pub(crate) Vec<u8>);

/// What a value of a type is, for the code that uses its fields.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Shape {
    /// An object, or the address of something
    Address,
    /// The value itself
    Value,
    /// It depends on a type parameter
    Unknown,
}

impl TypeSig {
    pub(crate) fn primitive(code: u8) -> Self {
        Self(vec![code])
    }

    pub(crate) fn is(&self, code: u8) -> bool {
        self.0 == [code]
    }

    /// Whether the value is a reference to an object.
    pub(crate) const fn is_object(&self) -> bool {
        matches!(
            self.0.as_slice(),
            [OBJECT | CLASS | STRING | SZARRAY | ARRAY, ..] | [GENERICINST, CLASS, ..]
        )
    }

    /// An integer or a floating-point number.
    pub(crate) fn is_number(&self) -> bool {
        matches!(*self.0, [I1..=R8 | NATIVE_INT | NATIVE_UINT])
    }

    /// A structure with type arguments, such as a span.
    pub(crate) fn is_generic_structure(&self) -> bool {
        matches!(*self.0, [GENERICINST, VALUETYPE, ..])
    }

    /// The token of a structure, with its type arguments. Gives `None` for the numbers and for everything else.
    pub(crate) fn structure(&self) -> Option<(u32, Vec<Self>)> {
        match self.0.as_slice() {
            [VALUETYPE, token @ ..] => {
                let token = Reader::new(token).compressed().ok()?;
                Some((decode_type_token(token).ok()?, Vec::new()))
            }
            [GENERICINST, VALUETYPE, ..] => {
                let instance = GenericInstance::read(&self.0).ok()??;
                Some((instance.definition, instance.arguments))
            }
            _ => None,
        }
    }

    /// The index of the type parameter that this type is, and whether it belongs to a method.
    pub(crate) fn type_parameter(&self) -> Option<(u32, bool)> {
        let (code, index) = self.0.split_first()?;
        if !matches!(*code, VAR | MVAR) {
            return None;
        }

        let index = Reader::new(index).compressed().ok()?;
        Some((index, *code == MVAR))
    }

    /// Whether the value is an object, or the address of something in the memory that .NET manages.
    pub(crate) fn is_managed(&self) -> bool {
        match self.0.as_slice() {
            [PINNED, value @ ..] => Self(value.to_vec()).is_managed(),
            _ => self.is_reference() || self.is_object(),
        }
    }

    pub(crate) fn is_reference(&self) -> bool {
        self.0.first() == Some(&BYREF)
    }

    pub(crate) const fn shape(&self) -> Shape {
        match self.0.as_slice() {
            [GENERICINST, CLASS, ..]
            | [
                STRING | PTR | BYREF | CLASS | ARRAY | NATIVE_INT | NATIVE_UINT | FNPTR | OBJECT
                | SZARRAY,
                ..,
            ] => Shape::Address,
            [VAR | MVAR, ..] | [] => Shape::Unknown,
            _ => Shape::Value,
        }
    }

    /// The size in bytes, when it doesn't depend on the runtime.
    pub(crate) fn size(&self) -> Option<i32> {
        match self.0.first()? {
            0x02 | 0x04 | 0x05 => Some(1),
            0x03 | 0x06 | 0x07 => Some(2),
            0x08 | 0x09 | 0x0C => Some(4),
            0x0A | 0x0B | 0x0D => Some(8),
            _ if self.shape() == Shape::Address => Some(8), // Only 64-bit processes are supported
            _ => None,
        }
    }

    /// Replaces the parameters of the type and of the method by their values.
    pub(crate) fn substitute(&self, types: &[Self], methods: &[Self]) -> Result<Self, IlError> {
        let mut output = Vec::new();
        let mut reader = Reader::new(&self.0);
        copy_type(&mut reader, &mut output, types, methods)?;
        Ok(Self(output))
    }
}

/// The signature of a method.
#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct MethodSig {
    /// Whether `this` is an argument that the signature doesn't list
    pub(crate) has_this: bool,
    pub(crate) result: TypeSig,
    pub(crate) parameters: Vec<TypeSig>,
}

impl MethodSig {
    pub(crate) fn read(bytes: &[u8]) -> Result<Self, IlError> {
        let mut reader = Reader::new(bytes);
        let convention = reader.u8()?;
        if convention & GENERIC != 0 {
            reader.compressed()?;
        }

        let count = reader.compressed()?;
        let result = read_type(&mut reader)?;
        let mut parameters = Vec::new();
        for _ in 0..count {
            if reader.peek()? == SENTINEL {
                reader.u8()?;
            }
            parameters.push(read_type(&mut reader)?);
        }

        Ok(Self {
            has_this: convention & HAS_THIS != 0 && convention & EXPLICIT_THIS == 0,
            result,
            parameters,
        })
    }

    pub(crate) fn returns_value(&self) -> bool {
        !self.result.is(VOID)
    }

    /// The number of arguments, with `this`.
    pub(crate) fn argument_count(&self) -> usize {
        self.parameters
            .len()
            .saturating_add(usize::from(self.has_this))
    }
}

/// Reads the type of a field.
pub(crate) fn read_field(bytes: &[u8]) -> Result<TypeSig, IlError> {
    let mut reader = Reader::new(bytes);
    if reader.u8()? != FIELD {
        return Err(IlError::Invalid);
    }

    read_type(&mut reader)
}

/// Reads the types of the local variables. The constraints of the variables, such as `pinned`, are kept in the type.
pub(crate) fn read_locals(bytes: &[u8]) -> Result<Vec<TypeSig>, IlError> {
    let mut reader = Reader::new(bytes);
    if reader.u8()? != LOCALS {
        return Err(IlError::Invalid);
    }

    let count = reader.compressed()?;
    (0..count)
        .map(|_| {
            let mut output = Vec::new();
            copy_type(&mut reader, &mut output, &[], &[])?;
            Ok(TypeSig(output))
        })
        .collect()
}

/// Writes the signature of the local variables.
pub(crate) fn write_locals(types: &[TypeSig]) -> Result<Vec<u8>, IlError> {
    let mut output = vec![LOCALS];
    let count = u32::try_from(types.len()).map_err(|_| IlError::TooLarge)?;
    write_compressed(&mut output, count)?;
    for local in types {
        output.extend(&local.0);
    }

    Ok(output)
}

/// Writes the signature of a static method that returns nothing.
pub(crate) fn write_static_method(parameters: &[TypeSig]) -> Result<Vec<u8>, IlError> {
    let mut output = vec![0];
    let count = u32::try_from(parameters.len()).map_err(|_| IlError::TooLarge)?;
    write_compressed(&mut output, count)?;
    output.push(VOID);
    for parameter in parameters {
        output.extend(&parameter.0);
    }

    Ok(output)
}

/// Reads the values of the type parameters of a generic method.
pub(crate) fn read_instantiation(bytes: &[u8]) -> Result<Vec<TypeSig>, IlError> {
    let mut reader = Reader::new(bytes);
    if reader.u8()? != INSTANTIATION {
        return Err(IlError::Invalid);
    }

    let count = reader.compressed()?;
    (0..count).map(|_| read_type(&mut reader)).collect()
}

/// A generic type with the values of its parameters.
#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct GenericInstance {
    pub(crate) is_value_type: bool,
    /// The token of the generic type
    pub(crate) definition: u32,
    pub(crate) arguments: Vec<TypeSig>,
}

impl GenericInstance {
    /// Reads the signature of a `TypeSpec`. Gives `None` for the other types, such as arrays.
    pub(crate) fn read(bytes: &[u8]) -> Result<Option<Self>, IlError> {
        let mut reader = Reader::new(bytes);
        if reader.u8()? != GENERICINST {
            return Ok(None);
        }

        let is_value_type = reader.u8()? == VALUETYPE;
        let definition = decode_type_token(reader.compressed()?)?;
        let count = reader.compressed()?;
        let arguments = (0..count)
            .map(|_| read_type(&mut reader))
            .collect::<Result<_, _>>()?;
        Ok(Some(Self {
            is_value_type,
            definition,
            arguments,
        }))
    }
}

/// A type with a name, in a signature.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct NamedType {
    pub(crate) token: u32,
    pub(crate) is_value_type: bool,
}

impl NamedType {
    /// The signature of this type.
    pub(crate) fn signature(self) -> Result<TypeSig, IlError> {
        let table = match self.token >> 24 {
            0x02 => 0,
            0x01 => 1,
            0x1B => 2,
            _ => return Err(IlError::Invalid),
        };
        let mut output = vec![if self.is_value_type { VALUETYPE } else { CLASS }];
        write_compressed(&mut output, ((self.token & 0x00FF_FFFF) << 2) | table)?;
        Ok(TypeSig(output))
    }
}

impl TypeSig {
    /// The types that the signature names. Only there does a module say whether a type of another one is a structure.
    pub(crate) fn named_types(&self) -> Result<Vec<NamedType>, IlError> {
        let mut types = Vec::new();
        find_types(&mut Reader::new(&self.0), &mut types)?;
        Ok(types)
    }
}

fn find_types(reader: &mut Reader<'_>, types: &mut Vec<NamedType>) -> Result<(), IlError> {
    match reader.u8()? {
        PTR | BYREF | SZARRAY | PINNED => find_types(reader, types)?,
        CMOD_REQD | CMOD_OPT => {
            reader.compressed()?;
            find_types(reader, types)?;
        }
        ARRAY => {
            find_types(reader, types)?;
            reader.compressed()?;
            for _ in 0..2 {
                for _ in 0..reader.compressed()? {
                    reader.compressed()?;
                }
            }
        }
        VAR | MVAR => {
            reader.compressed()?;
        }
        code @ (VALUETYPE | CLASS) => types.push(NamedType {
            token: decode_type_token(reader.compressed()?)?,
            is_value_type: code == VALUETYPE,
        }),
        GENERICINST => {
            find_types(reader, types)?;
            for _ in 0..reader.compressed()? {
                find_types(reader, types)?;
            }
        }
        FNPTR => return Err(IlError::Invalid), // Nothing needs the types of the pointers to functions
        _ => {}
    }

    Ok(())
}

/// Converts a `TypeDefOrRef` of a signature to a token (ECMA-335, II.23.2.8).
const fn decode_type_token(coded: u32) -> Result<u32, IlError> {
    let table = match coded & 3 {
        0 => 0x0200_0000,
        1 => 0x0100_0000,
        2 => 0x1B00_0000,
        _ => return Err(IlError::Invalid),
    };
    Ok(table | (coded >> 2))
}

/// Reads a type, without the custom modifiers before it.
fn read_type(reader: &mut Reader<'_>) -> Result<TypeSig, IlError> {
    while matches!(reader.peek()?, CMOD_REQD | CMOD_OPT) {
        reader.u8()?;
        reader.compressed()?;
    }

    let mut output = Vec::new();
    copy_type(reader, &mut output, &[], &[])?;
    Ok(TypeSig(output))
}

fn copy_number(reader: &mut Reader<'_>, output: &mut Vec<u8>) -> Result<u32, IlError> {
    let value = reader.compressed()?;
    write_compressed(output, value)?;
    Ok(value)
}

/// Copies a type, and replaces the type parameters when their values are given.
fn copy_type(
    reader: &mut Reader<'_>,
    output: &mut Vec<u8>,
    types: &[TypeSig],
    methods: &[TypeSig],
) -> Result<(), IlError> {
    let code = reader.u8()?;
    match code {
        VAR | MVAR => {
            let index = reader.compressed()?;
            let values = if code == VAR { types } else { methods };
            let value = usize::try_from(index)
                .ok()
                .and_then(|index| values.get(index));
            if let Some(value) = value {
                output.extend(&value.0);
            } else {
                output.push(code);
                write_compressed(output, index)?;
            }
        }
        VOID..=STRING | TYPEDBYREF | NATIVE_INT | NATIVE_UINT | OBJECT => output.push(code),
        PTR | BYREF | SZARRAY | PINNED => {
            output.push(code);
            copy_type(reader, output, types, methods)?;
        }
        CMOD_REQD | CMOD_OPT => {
            output.push(code);
            copy_number(reader, output)?;
            copy_type(reader, output, types, methods)?;
        }
        VALUETYPE | CLASS => {
            output.push(code);
            copy_number(reader, output)?;
        }
        ARRAY => {
            output.push(code);
            copy_type(reader, output, types, methods)?;
            copy_number(reader, output)?;
            for _ in 0..2 {
                for _ in 0..copy_number(reader, output)? {
                    copy_number(reader, output)?;
                }
            }
        }
        GENERICINST => {
            output.extend([code, reader.u8()?]);
            copy_number(reader, output)?;
            for _ in 0..copy_number(reader, output)? {
                copy_type(reader, output, types, methods)?;
            }
        }
        FNPTR => {
            output.push(code);
            let convention = reader.u8()?;
            output.push(convention);
            if convention & GENERIC != 0 {
                copy_number(reader, output)?;
            }
            let count = copy_number(reader, output)?;
            copy_type(reader, output, types, methods)?;
            for _ in 0..count {
                if reader.peek()? == SENTINEL {
                    output.push(reader.u8()?);
                }
                copy_type(reader, output, types, methods)?;
            }
        }
        _ => return Err(IlError::Invalid),
    }

    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_field_loses_its_modifiers() {
        // modreq(IsVolatile) int32
        assert_eq!(
            read_field(&[FIELD, CMOD_REQD, 0x21, I4]),
            Ok(TypeSig::primitive(I4))
        );
        assert_eq!(read_field(&[LOCALS, I4]), Err(IlError::Invalid));
    }

    #[test]
    fn type_parameters_are_replaced() {
        // Dictionary<!0, !!1[]>
        let generic = TypeSig(vec![GENERICINST, CLASS, 0x49, 2, VAR, 0, SZARRAY, MVAR, 1]);
        let result = generic
            .substitute(
                &[TypeSig::primitive(I4)],
                &[TypeSig::primitive(0x0D), TypeSig::primitive(STRING)],
            )
            .unwrap();
        assert_eq!(result.0, [GENERICINST, CLASS, 0x49, 2, I4, SZARRAY, STRING]);
        assert_eq!(
            generic.substitute(&[], &[]).unwrap(),
            generic,
            "unknown parameters are kept"
        );
    }

    #[test]
    fn a_structure_has_a_token_and_arguments() {
        assert_eq!(
            TypeSig(vec![VALUETYPE, 0x49]).structure(),
            Some((0x0100_0012, vec![]))
        );
        assert_eq!(
            TypeSig(vec![GENERICINST, VALUETYPE, 0x49, 1, STRING]).structure(),
            Some((0x0100_0012, vec![TypeSig::primitive(STRING)]))
        );
        for other in [
            vec![I4],
            vec![CLASS, 0x49],
            vec![GENERICINST, CLASS, 0x49, 1, I4],
        ] {
            assert_eq!(TypeSig(other).structure(), None);
        }
    }

    #[test]
    fn a_method_signature_is_read() {
        // instance !!0& (modopt(x) int32, object[,])
        let bytes = [
            HAS_THIS | GENERIC,
            1,
            2,
            BYREF,
            MVAR,
            0,
            CMOD_OPT,
            0x21,
            I4,
            ARRAY,
            OBJECT,
            2,
            0,
            0,
        ];
        let signature = MethodSig::read(&bytes).unwrap();
        assert!(signature.has_this);
        assert_eq!(signature.argument_count(), 3);
        assert_eq!(signature.result.shape(), Shape::Address);
        assert_eq!(signature.parameters[0].size(), Some(4));
        assert_eq!(signature.parameters[1].0, [ARRAY, OBJECT, 2, 0, 0]);
    }

    #[test]
    fn locals_are_written_as_read() {
        let bytes = [LOCALS, 3, I4, PINNED, BYREF, U1, VALUETYPE, 0x80, 0x81];
        let locals = read_locals(&bytes).unwrap();
        assert_eq!(locals.len(), 3);
        assert_eq!(write_locals(&locals).unwrap(), bytes);
    }

    #[test]
    fn a_generic_instance_gives_its_arguments() {
        let instance = GenericInstance::read(&[GENERICINST, VALUETYPE, 0x49, 1, STRING])
            .unwrap()
            .unwrap();
        assert!(instance.is_value_type);
        assert_eq!(instance.definition, 0x0100_0012);
        assert_eq!(instance.arguments, [TypeSig::primitive(STRING)]);
        assert_eq!(GenericInstance::read(&[SZARRAY, I4]), Ok(None));
    }

    #[test]
    fn the_named_types_are_found_and_written_back() {
        // Dictionary<Guid, Uri[]>, where the tokens are references
        let signature = TypeSig(vec![
            GENERICINST,
            CLASS,
            0x49,
            2,
            VALUETYPE,
            0x4D,
            SZARRAY,
            CLASS,
            0x51,
        ]);
        let types = signature.named_types().unwrap();
        let found: Vec<_> = types
            .iter()
            .map(|named| (named.token, named.is_value_type))
            .collect();
        assert_eq!(
            found,
            [
                (0x0100_0012, false),
                (0x0100_0013, true),
                (0x0100_0014, false)
            ]
        );
        assert_eq!(types[1].signature().unwrap().0, [VALUETYPE, 0x4D]);
    }
}
