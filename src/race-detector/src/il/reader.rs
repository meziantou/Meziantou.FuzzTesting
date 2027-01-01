//! Reads little-endian numbers from a list of bytes.

/// Why a method can't be rewritten.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum IlError {
    /// The data ends too early
    Truncated,
    /// An opcode, a branch or a signature that is not valid, or not known
    Invalid,
    /// The result is larger than what the format allows
    TooLarge,
}

pub(crate) struct Reader<'a> {
    bytes: &'a [u8],
    position: usize,
}

impl<'a> Reader<'a> {
    pub(crate) const fn new(bytes: &'a [u8]) -> Self {
        Self { bytes, position: 0 }
    }

    pub(crate) const fn position(&self) -> usize {
        self.position
    }

    pub(crate) const fn is_at_end(&self) -> bool {
        self.position >= self.bytes.len()
    }

    pub(crate) const fn seek(&mut self, position: usize) {
        self.position = position;
    }

    pub(crate) fn take(&mut self, length: usize) -> Result<&'a [u8], IlError> {
        let end = self.position.saturating_add(length);
        let bytes = self
            .bytes
            .get(self.position..end)
            .ok_or(IlError::Truncated)?;
        self.position = end;
        Ok(bytes)
    }

    fn array<const N: usize>(&mut self) -> Result<[u8; N], IlError> {
        self.take(N)?.try_into().map_err(|_| IlError::Truncated)
    }

    pub(crate) fn peek(&self) -> Result<u8, IlError> {
        self.bytes
            .get(self.position)
            .copied()
            .ok_or(IlError::Truncated)
    }

    pub(crate) fn u8(&mut self) -> Result<u8, IlError> {
        self.array::<1>().map(u8::from_le_bytes)
    }

    pub(crate) fn u16(&mut self) -> Result<u16, IlError> {
        self.array().map(u16::from_le_bytes)
    }

    pub(crate) fn u32(&mut self) -> Result<u32, IlError> {
        self.array().map(u32::from_le_bytes)
    }

    pub(crate) fn u64(&mut self) -> Result<u64, IlError> {
        self.array().map(u64::from_le_bytes)
    }

    /// A number of a signature, in 1, 2 or 4 bytes (ECMA-335, II.23.2).
    pub(crate) fn compressed(&mut self) -> Result<u32, IlError> {
        let first = self.u8()?;
        if first & 0x80 == 0 {
            return Ok(u32::from(first));
        }

        if first & 0xC0 == 0x80 {
            return Ok(u32::from_be_bytes([0, 0, first & 0x3F, self.u8()?]));
        }

        let [second, third, fourth] = self.array()?;
        Ok(u32::from_be_bytes([first & 0x1F, second, third, fourth]))
    }
}

/// Writes a number of a signature, in 1, 2 or 4 bytes (ECMA-335, II.23.2).
pub(crate) fn write_compressed(output: &mut Vec<u8>, value: u32) -> Result<(), IlError> {
    let [first, second, third, fourth] = value.to_be_bytes();
    match value {
        0..=0x7F => output.push(fourth),
        0x80..=0x3FFF => output.extend([third | 0x80, fourth]),
        0x4000..=0x1FFF_FFFF => output.extend([first | 0xC0, second, third, fourth]),
        _ => return Err(IlError::TooLarge),
    }

    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn compressed_numbers_are_read_as_written() {
        // The examples of ECMA-335
        for (value, expected) in [
            (0x03, vec![0x03]),
            (0x7F, vec![0x7F]),
            (0x80, vec![0x80, 0x80]),
            (0x2E57, vec![0xAE, 0x57]),
            (0x3FFF, vec![0xBF, 0xFF]),
            (0x4000, vec![0xC0, 0x00, 0x40, 0x00]),
            (0x1FFF_FFFF, vec![0xDF, 0xFF, 0xFF, 0xFF]),
        ] {
            let mut bytes = Vec::new();
            write_compressed(&mut bytes, value).unwrap();
            assert_eq!(bytes, expected);
            assert_eq!(Reader::new(&bytes).compressed(), Ok(value));
        }

        assert_eq!(
            write_compressed(&mut Vec::new(), 0x2000_0000),
            Err(IlError::TooLarge)
        );
    }

    #[test]
    fn the_end_of_the_data_is_an_error() {
        assert_eq!(Reader::new(&[1, 2, 3]).u32(), Err(IlError::Truncated));
    }
}
