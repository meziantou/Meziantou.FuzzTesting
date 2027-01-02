//! `IMetaDataImport` and `IMetaDataEmit`: the metadata of a module.

use std::ffi::c_void;

use super::com::{ComRef, Guid, Hresult, UnknownVtable, copy_bytes, narrow, size_of_buffer, wide};

pub(crate) const IID_METADATA_IMPORT2: Guid = Guid(
    0xFCE5_EFA0,
    0x8BBA,
    0x4F8E,
    [0xA0, 0x36, 0x8F, 0x20, 0x22, 0xB0, 0x84, 0x66],
);
pub(crate) const IID_METADATA_EMIT: Guid = Guid(
    0xBA3F_EE4C,
    0xECB9,
    0x4E41,
    [0x83, 0xB7, 0x18, 0x3F, 0xA4, 0x1C, 0xD8, 0x59],
);

/// The kind of a token is its first byte.
pub(crate) const TYPE_REF: u32 = 0x0100_0000;
pub(crate) const TYPE_DEF: u32 = 0x0200_0000;
pub(crate) const FIELD_DEF: u32 = 0x0400_0000;
pub(crate) const METHOD_DEF: u32 = 0x0600_0000;
pub(crate) const GENERIC_PARAMETER: u32 = 0x2A00_0000;
pub(crate) const MEMBER_REF: u32 = 0x0A00_0000;
pub(crate) const STANDALONE_SIGNATURE: u32 = 0x1100_0000;
pub(crate) const TYPE_SPEC: u32 = 0x1B00_0000;
pub(crate) const METHOD_SPEC: u32 = 0x2B00_0000;
const TOKEN_KIND: u32 = 0xFF00_0000;

pub(crate) const fn token_kind(token: u32) -> u32 {
    token & TOKEN_KIND
}

/// `IMetaDataImport2`. The functions that are not used are only counted.
#[derive(Debug)]
#[repr(C)]
pub(crate) struct ImportVtable {
    unknown: UnknownVtable,
    skipped_3: [usize; 9],
    get_type_def_props: unsafe extern "system" fn(
        *mut c_void,
        u32,
        *mut u16,
        u32,
        *mut u32,
        *mut u32,
        *mut u32,
    ) -> Hresult,
    skipped_13: [usize; 1],
    get_type_ref_props:
        unsafe extern "system" fn(*mut c_void, u32, *mut u32, *mut u16, u32, *mut u32) -> Hresult,
    skipped_15: [usize; 12],
    find_method: unsafe extern "system" fn(
        *mut c_void,
        u32,
        *const u16,
        *const u8,
        u32,
        *mut u32,
    ) -> Hresult,
    find_field: unsafe extern "system" fn(
        *mut c_void,
        u32,
        *const u16,
        *const u8,
        u32,
        *mut u32,
    ) -> Hresult,
    skipped_29: [usize; 1],
    get_method_props: unsafe extern "system" fn(
        *mut c_void,
        u32,
        *mut u32,
        *mut u16,
        u32,
        *mut u32,
        *mut u32,
        *mut *const u8,
        *mut u32,
        *mut u32,
        *mut u32,
    ) -> Hresult,
    get_member_ref_props: unsafe extern "system" fn(
        *mut c_void,
        u32,
        *mut u32,
        *mut u16,
        u32,
        *mut u32,
        *mut *const u8,
        *mut u32,
    ) -> Hresult,
    skipped_32: [usize; 9],
    get_sig_from_token:
        unsafe extern "system" fn(*mut c_void, u32, *mut *const u8, *mut u32) -> Hresult,
    skipped_42: [usize; 2],
    get_type_spec_from_token:
        unsafe extern "system" fn(*mut c_void, u32, *mut *const u8, *mut u32) -> Hresult,
    skipped_45: [usize; 12],
    get_field_props: unsafe extern "system" fn(
        *mut c_void,
        u32,
        *mut u32,
        *mut u16,
        u32,
        *mut u32,
        *mut u32,
        *mut *const u8,
        *mut u32,
        *mut u32,
        *mut *const c_void,
        *mut u32,
    ) -> Hresult,
    skipped_58: [usize; 2],
    get_custom_attribute_by_name: unsafe extern "system" fn(
        *mut c_void,
        u32,
        *const u16,
        *mut *const c_void,
        *mut u32,
    ) -> Hresult,
    is_valid_token: unsafe extern "system" fn(*mut c_void, u32) -> i32,
    get_nested_class_props: unsafe extern "system" fn(*mut c_void, u32, *mut u32) -> Hresult,
    skipped_63: [usize; 3],
    get_generic_param_props: unsafe extern "system" fn(
        *mut c_void,
        u32,
        *mut u32,
        *mut u32,
        *mut u32,
        *mut u32,
        *mut u16,
        u32,
        *mut u32,
    ) -> Hresult,
    get_method_spec_props:
        unsafe extern "system" fn(*mut c_void, u32, *mut u32, *mut *const u8, *mut u32) -> Hresult,
}

/// `IMetaDataEmit`. The functions that are not used are only counted.
#[derive(Debug)]
#[repr(C)]
pub(crate) struct EmitVtable {
    unknown: UnknownVtable,
    skipped_3: [usize; 20],
    get_token_from_sig: unsafe extern "system" fn(*mut c_void, *const u8, u32, *mut u32) -> Hresult,
    skipped_24: [usize; 2],
    get_token_from_type_spec:
        unsafe extern "system" fn(*mut c_void, *const u8, u32, *mut u32) -> Hresult,
}

const _: () = {
    const SLOT: usize = size_of::<usize>();
    assert!(std::mem::offset_of!(ImportVtable, get_type_def_props) == 12 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_type_ref_props) == 14 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, find_method) == 27 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, find_field) == 28 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_method_props) == 30 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_member_ref_props) == 31 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_sig_from_token) == 41 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_type_spec_from_token) == 44 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_field_props) == 57 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_custom_attribute_by_name) == 60 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_nested_class_props) == 62 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_generic_param_props) == 66 * SLOT);
    assert!(std::mem::offset_of!(ImportVtable, get_method_spec_props) == 67 * SLOT);
    assert!(std::mem::offset_of!(EmitVtable, get_token_from_sig) == 23 * SLOT);
    assert!(std::mem::offset_of!(EmitVtable, get_token_from_type_spec) == 26 * SLOT);
};

/// A type, a field or a method, with its parent.
#[derive(Clone, Debug)]
pub(crate) struct Member {
    pub(crate) parent: u32,
    pub(crate) name: String,
    pub(crate) attributes: u32,
    pub(crate) signature: Vec<u8>,
}

/// A parameter of a generic type or method.
#[derive(Clone, Copy, Debug)]
pub(crate) struct GenericParameter {
    /// The token of the type or of the method
    pub(crate) owner: u32,
    pub(crate) index: u32,
    /// The value can be a structure that only exists on the stack, which can't be converted to an object
    pub(crate) allows_ref_struct: bool,
}

/// How a method is implemented.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Implementation {
    /// The method has a body made of IL
    pub(crate) has_il: bool,
    /// The runtime takes a lock around the method
    pub(crate) is_synchronized: bool,
}

/// The metadata of a module.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Metadata {
    import: ComRef<ImportVtable>,
    emit: ComRef<EmitVtable>,
}

type NameBuffer = [u16; 1024];

const NO_NAME: NameBuffer = [0; 1024];

impl Metadata {
    pub(crate) const fn new(import: ComRef<ImportVtable>, emit: ComRef<EmitVtable>) -> Self {
        Self { import, emit }
    }

    pub(crate) fn is_valid(&self, token: u32) -> bool {
        // SAFETY: the interface is valid.
        unsafe { (self.import.vtable().is_valid_token)(self.import.this(), token) != 0 }
    }

    /// The name of a type of this module, the token of its base type, and its attributes.
    fn type_def(&self, token: u32) -> Result<(String, u32, u32), Hresult> {
        let mut name = NO_NAME;
        let (mut length, mut flags, mut base) = (0, 0, 0);
        // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the buffer.
        unsafe {
            (self.import.vtable().get_type_def_props)(
                self.import.this(),
                token,
                name.as_mut_ptr(),
                size_of_buffer(&name),
                &raw mut length,
                &raw mut flags,
                &raw mut base,
            )
        }
        .check()?;
        Ok((narrow(&name, length), base, flags))
    }

    /// The name of a type of another module, and the token of what contains it.
    fn type_ref(&self, token: u32) -> Result<(String, u32), Hresult> {
        let mut name = NO_NAME;
        let (mut length, mut scope) = (0, 0);
        // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the buffer.
        unsafe {
            (self.import.vtable().get_type_ref_props)(
                self.import.this(),
                token,
                &raw mut scope,
                name.as_mut_ptr(),
                size_of_buffer(&name),
                &raw mut length,
            )
        }
        .check()?;
        Ok((narrow(&name, length), scope))
    }

    /// The type that contains a nested type of this module.
    fn enclosing_type(&self, token: u32) -> Option<u32> {
        let mut enclosing = 0;
        // SAFETY: the arguments are valid for the duration of the call.
        unsafe {
            (self.import.vtable().get_nested_class_props)(
                self.import.this(),
                token,
                &raw mut enclosing,
            )
        }
        .check()
        .ok()?;
        (enclosing != token).then_some(enclosing)
    }

    /// The full name of a type, with `+` between a type and those nested in it.
    pub(crate) fn type_name(&self, token: u32) -> Result<String, Hresult> {
        let (name, parent) = match token_kind(token) {
            TYPE_DEF => (self.type_def(token)?.0, self.enclosing_type(token)),
            TYPE_REF => {
                let (name, scope) = self.type_ref(token)?;
                (name, (token_kind(scope) == TYPE_REF).then_some(scope))
            }
            _ => return Err(Hresult::FAIL),
        };
        match parent {
            Some(parent) => Ok(format!("{}+{name}", self.type_name(parent)?)),
            None => Ok(name),
        }
    }

    /// Whether a type is a structure. `None` when it is defined in another module.
    pub(crate) fn is_value_type(&self, token: u32) -> Option<bool> {
        if token_kind(token) != TYPE_DEF {
            return None;
        }

        let (name, base, _) = self.type_def(token).ok()?;
        let base = self.type_name(base).unwrap_or_default();
        Some((base == "System.ValueType" && name != "System.Enum") || base == "System.Enum")
    }

    /// Whether calling a method or a constructor of a type of this module runs its static constructor first.
    pub(crate) fn runs_constructor_on_call(&self, token: u32) -> bool {
        const BEFORE_FIELD_INIT: u32 = 0x0010_0000;

        self.type_def(token)
            .is_ok_and(|(_, _, flags)| flags & BEFORE_FIELD_INIT == 0)
            && self.find_method(token, ".cctor").is_some()
    }

    /// A method of this module.
    pub(crate) fn method(&self, token: u32) -> Result<(Member, Implementation), Hresult> {
        const IL_MASK: u32 = 0x3 | 0x4 | 0x1000; // Native code, unmanaged, or internal call
        const SYNCHRONIZED: u32 = 0x20;

        let mut name = NO_NAME;
        let (mut parent, mut length, mut attributes) = (0, 0, 0);
        let (mut signature, mut size) = (std::ptr::null(), 0);
        let (mut address, mut implementation) = (0, 0);
        // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the buffer.
        unsafe {
            (self.import.vtable().get_method_props)(
                self.import.this(),
                token,
                &raw mut parent,
                name.as_mut_ptr(),
                size_of_buffer(&name),
                &raw mut length,
                &raw mut attributes,
                &raw mut signature,
                &raw mut size,
                &raw mut address,
                &raw mut implementation,
            )
        }
        .check()?;
        let member = Member {
            parent,
            name: narrow(&name, length),
            attributes,
            // SAFETY: the runtime gave the address and the size of the signature.
            signature: unsafe { copy_bytes(signature, size) },
        };
        let implementation = Implementation {
            has_il: address != 0 && implementation & IL_MASK == 0,
            is_synchronized: implementation & SYNCHRONIZED != 0,
        };
        Ok((member, implementation))
    }

    /// A field of this module.
    pub(crate) fn field(&self, token: u32) -> Result<Member, Hresult> {
        let mut name = NO_NAME;
        let (mut parent, mut length, mut attributes) = (0, 0, 0);
        let (mut signature, mut size) = (std::ptr::null(), 0);
        let (mut constant_type, mut constant, mut constant_size) = (0, std::ptr::null(), 0);
        // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the buffer.
        unsafe {
            (self.import.vtable().get_field_props)(
                self.import.this(),
                token,
                &raw mut parent,
                name.as_mut_ptr(),
                size_of_buffer(&name),
                &raw mut length,
                &raw mut attributes,
                &raw mut signature,
                &raw mut size,
                &raw mut constant_type,
                &raw mut constant,
                &raw mut constant_size,
            )
        }
        .check()?;
        Ok(Member {
            parent,
            name: narrow(&name, length),
            attributes,
            // SAFETY: the runtime gave the address and the size of the signature.
            signature: unsafe { copy_bytes(signature, size) },
        })
    }

    /// A field or a method of another module, or of a generic type.
    pub(crate) fn member_ref(&self, token: u32) -> Result<Member, Hresult> {
        let mut name = NO_NAME;
        let (mut parent, mut length) = (0, 0);
        let (mut signature, mut size) = (std::ptr::null(), 0);
        // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the buffer.
        unsafe {
            (self.import.vtable().get_member_ref_props)(
                self.import.this(),
                token,
                &raw mut parent,
                name.as_mut_ptr(),
                size_of_buffer(&name),
                &raw mut length,
                &raw mut signature,
                &raw mut size,
            )
        }
        .check()?;
        Ok(Member {
            parent,
            name: narrow(&name, length),
            attributes: 0,
            // SAFETY: the runtime gave the address and the size of the signature.
            signature: unsafe { copy_bytes(signature, size) },
        })
    }

    /// The generic method, and the signature of the values of its type parameters.
    pub(crate) fn method_spec(&self, token: u32) -> Result<(u32, Vec<u8>), Hresult> {
        let mut parent = 0;
        let (mut signature, mut size) = (std::ptr::null(), 0);
        // SAFETY: the arguments are valid for the duration of the call.
        unsafe {
            (self.import.vtable().get_method_spec_props)(
                self.import.this(),
                token,
                &raw mut parent,
                &raw mut signature,
                &raw mut size,
            )
        }
        .check()?;
        // SAFETY: the runtime gave the address and the size of the signature.
        Ok((parent, unsafe { copy_bytes(signature, size) }))
    }

    /// A parameter of a generic type or method.
    pub(crate) fn generic_parameter(&self, token: u32) -> Result<GenericParameter, Hresult> {
        const ALLOW_BY_REF_LIKE: u32 = 0x20;

        let (mut index, mut flags, mut owner, mut reserved, mut length) = (0, 0, 0, 0, 0);
        // SAFETY: the arguments are valid for the duration of the call, and no name is asked.
        unsafe {
            (self.import.vtable().get_generic_param_props)(
                self.import.this(),
                token,
                &raw mut index,
                &raw mut flags,
                &raw mut owner,
                &raw mut reserved,
                std::ptr::null_mut(),
                0,
                &raw mut length,
            )
        }
        .check()?;
        Ok(GenericParameter {
            owner,
            index,
            allows_ref_struct: flags & ALLOW_BY_REF_LIKE != 0,
        })
    }

    pub(crate) fn type_spec(&self, token: u32) -> Result<Vec<u8>, Hresult> {
        let (mut signature, mut size) = (std::ptr::null(), 0);
        // SAFETY: the arguments are valid for the duration of the call.
        unsafe {
            (self.import.vtable().get_type_spec_from_token)(
                self.import.this(),
                token,
                &raw mut signature,
                &raw mut size,
            )
        }
        .check()?;
        // SAFETY: the runtime gave the address and the size of the signature.
        Ok(unsafe { copy_bytes(signature, size) })
    }

    /// The signature of the local variables of a method, or of an indirect call.
    pub(crate) fn standalone_signature(&self, token: u32) -> Result<Vec<u8>, Hresult> {
        let (mut signature, mut size) = (std::ptr::null(), 0);
        // SAFETY: the arguments are valid for the duration of the call.
        unsafe {
            (self.import.vtable().get_sig_from_token)(
                self.import.this(),
                token,
                &raw mut signature,
                &raw mut size,
            )
        }
        .check()?;
        // SAFETY: the runtime gave the address and the size of the signature.
        Ok(unsafe { copy_bytes(signature, size) })
    }

    /// Finds a field of a type of this module.
    pub(crate) fn find_field(&self, parent: u32, name: &str) -> Option<u32> {
        let name = wide(name);
        let mut field = 0;
        // SAFETY: the name ends with a zero, and no signature is needed to find a field.
        unsafe {
            (self.import.vtable().find_field)(
                self.import.this(),
                parent,
                name.as_ptr(),
                std::ptr::null(),
                0,
                &raw mut field,
            )
        }
        .check()
        .ok()
        .map(|()| field)
    }

    /// Finds the first method with this name of a type of this module.
    pub(crate) fn find_method(&self, parent: u32, name: &str) -> Option<u32> {
        let name = wide(name);
        let mut method = 0;
        // SAFETY: the name ends with a zero, and no signature is needed to find a method.
        unsafe {
            (self.import.vtable().find_method)(
                self.import.this(),
                parent,
                name.as_ptr(),
                std::ptr::null(),
                0,
                &raw mut method,
            )
        }
        .check()
        .ok()
        .map(|()| method)
    }

    /// Whether something has an attribute.
    pub(crate) fn has_attribute(&self, token: u32, name: &str) -> bool {
        let name = wide(name);
        let (mut data, mut size) = (std::ptr::null(), 0);
        // SAFETY: the name ends with a zero, and the other arguments are valid for the duration of the call.
        let result = unsafe {
            (self.import.vtable().get_custom_attribute_by_name)(
                self.import.this(),
                token,
                name.as_ptr(),
                &raw mut data,
                &raw mut size,
            )
        };
        result == Hresult::OK // The result is S_FALSE when there is none
    }

    /// Gives a token to the signature of an indirect call, or of local variables.
    pub(crate) fn signature_token(&self, signature: &[u8]) -> Result<u32, Hresult> {
        let mut token = 0;
        // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the signature.
        unsafe {
            (self.emit.vtable().get_token_from_sig)(
                self.emit.this(),
                signature.as_ptr(),
                size_of_buffer(signature),
                &raw mut token,
            )
        }
        .check()?;
        Ok(token)
    }

    /// Gives a token to a type that is only known by its signature.
    pub(crate) fn type_token(&self, signature: &[u8]) -> Result<u32, Hresult> {
        let mut token = 0;
        // SAFETY: the arguments are valid for the duration of the call, and the size is the one of the signature.
        unsafe {
            (self.emit.vtable().get_token_from_type_spec)(
                self.emit.this(),
                signature.as_ptr(),
                size_of_buffer(signature),
                &raw mut token,
            )
        }
        .check()?;
        Ok(token)
    }
}
