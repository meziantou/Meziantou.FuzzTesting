//! Hash tables for small keys that don't come from a user.

use std::collections::HashMap;
use std::hash::{BuildHasherDefault, Hasher};

/// A table whose hash is much faster than the default one, which protects against chosen keys.
pub(crate) type FastMap<K, V> = HashMap<K, V, BuildHasherDefault<FastHasher>>;

/// Multiplies by an odd number without any regularity, like the hash of a pointer in many programs.
#[derive(Clone, Copy, Debug, Default)]
pub(crate) struct FastHasher(u64);

const MULTIPLIER: u64 = 0x9E37_79B9_7F4A_7C15;

impl Hasher for FastHasher {
    fn finish(&self) -> u64 {
        // The best bits are the highest ones, and the table also uses the lowest ones
        self.0.rotate_left(26)
    }

    fn write(&mut self, bytes: &[u8]) {
        for byte in bytes {
            self.write_u64(u64::from(*byte));
        }
    }

    fn write_u32(&mut self, value: u32) {
        self.write_u64(u64::from(value));
    }

    fn write_u64(&mut self, value: u64) {
        self.0 = (self.0.rotate_left(5) ^ value).wrapping_mul(MULTIPLIER);
    }

    fn write_usize(&mut self, value: usize) {
        self.write_u64(u64::try_from(value).unwrap_or(u64::MAX));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashSet;
    use std::hash::Hash;

    /// The number of different slots in a table of 4,096, for 1,024 keys. A random hash gives about 906.
    fn slots<K: Hash>(key: impl Fn(usize) -> K) -> usize {
        let slots: HashSet<u64> = (0..1024)
            .map(|index| {
                let mut hasher = FastHasher::default();
                key(index).hash(&mut hasher);
                hasher.finish() & 0xFFF
            })
            .collect();
        slots.len()
    }

    #[test]
    fn close_keys_have_distant_hashes() {
        let pages = slots(|index| index.strict_add(0x4_0000));
        assert!(pages > 900, "pages: {pages}");
        let stacks = slots(|index| (Some(index), 1_u32));
        assert!(stacks > 700, "stacks: {stacks}");
    }
}
