//! The methods that check that the detector works on a platform.
//!
//! The process that starts the program contains a type `RaceDetectorProbe`, whose methods do nothing. The detector
//! gives them a body, so their results prove that it is active, and that it can call its own code.

use super::{Error, ModuleRewriter, UNMANAGED_C};
use crate::clr::metadata::Member;
use crate::il::body::{Argument, Body, Edits, Instruction};
use crate::il::opcodes as op;
use crate::il::signature::{BYREF, I4, I8, NATIVE_INT, TypeSig, VOID};
use crate::probe;

pub(super) const TYPE_NAME: &str = "RaceDetectorProbe";

const MANAGED: u8 = 0x00;

impl ModuleRewriter {
    /// Gives a body to a method of the probe. Returns whether the method is known.
    pub(super) fn rewrite_probe(&mut self, token: u32, member: &Member) -> Result<bool, Error> {
        let return_value = Instruction::new(op::RET, Argument::None);
        let instructions = match member.name.as_str() {
            "Version" => vec![
                Instruction::new(op::LDC_I4, Argument::Int(probe::VERSION)),
                return_value,
            ],
            "CheckManaged" => self.check(MANAGED, false)?,
            "CheckUnmanaged" => self.check(UNMANAGED_C, false)?,
            "CheckAddress" => self.check(UNMANAGED_C, true)?,
            "StartInput" => self.start_input()?,
            _ => return Ok(false),
        };

        let body = Body::of(instructions);
        let output = body.write(&Edits::default(), 0, 0)?;
        self.info.set_il_body(self.module, token, &output.bytes)?;
        Ok(true)
    }

    /// `startInput(&input, input)`. The address of the argument tells where the frame of the method is.
    fn start_input(&mut self) -> Result<Vec<Instruction>, Error> {
        let mut signature = vec![MANAGED, 2, VOID];
        signature.extend([NATIVE_INT, I8]);
        let mut instructions = vec![
            Instruction::new(op::LDARGA_S, Argument::Byte(0)),
            Instruction::new(op::CONV_U, Argument::None),
            Instruction::new(op::LDARG_0, Argument::None),
        ];
        instructions.extend(self.call_address(probe::start_input_address(), signature)?);
        instructions.push(Instruction::new(op::RET, Argument::None));
        Ok(instructions)
    }

    /// `return check(ref value, expected, rounds)`, with one of the ways to call the detector.
    fn check(&mut self, convention: u8, as_address: bool) -> Result<Vec<Instruction>, Error> {
        let address = if as_address {
            TypeSig::primitive(NATIVE_INT)
        } else {
            TypeSig(vec![BYREF, I8])
        };
        let mut signature = vec![convention, 3, I4];
        signature.extend(address.0);
        signature.extend([I8, I4]);

        let mut instructions = vec![Instruction::new(op::LDARG_0, Argument::None)];
        if as_address {
            instructions.push(Instruction::new(op::CONV_U, Argument::None));
        }
        instructions.push(Instruction::new(op::LDARG_S, Argument::Byte(1)));
        instructions.push(Instruction::new(op::LDARG_S, Argument::Byte(2)));
        instructions.extend(self.call_address(probe::check_address(), signature)?);
        instructions.push(Instruction::new(op::RET, Argument::None));
        Ok(instructions)
    }
}
