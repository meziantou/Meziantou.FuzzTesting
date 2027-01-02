//! What the process that starts the program asks to the detector: whether it works, and the input that it runs.

use crate::detector;

/// The version of the detector, returned by the probe.
pub(crate) const VERSION: u32 = 1;

/// The address of the function called by the probe.
#[expect(
    clippy::as_conversions,
    reason = "there is no other way to get the address of a function"
)]
pub(crate) fn check_address() -> usize {
    (check as *const ()).expose_provenance()
}

/// The address of the function that tells that the fuzzer runs another input.
#[expect(
    clippy::as_conversions,
    reason = "there is no other way to get the address of a function"
)]
pub(crate) fn start_input_address() -> usize {
    (start_input as *const ()).expose_provenance()
}

extern "C" fn start_input(frame: usize, input: u64) {
    detector::start_input(frame, input);
}

/// Reads a value several times, and returns how many times it was not the expected one: the object moved, and the
/// address is not its own anymore.
///
/// # Safety
///
/// The address must be readable. That it is still the one of the value is what the function checks.
unsafe extern "C" fn check(value: *const i64, expected: i64, rounds: u32) -> u32 {
    let mut wrong = 0_u32;
    for _ in 0..rounds {
        // SAFETY: guaranteed by the caller.
        if unsafe { value.read_volatile() } != expected {
            wrong = wrong.saturating_add(1);
        }
        std::hint::spin_loop();
    }

    wrong
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_wrong_values_are_counted() {
        let value = 5;
        // SAFETY: the value lives until the end of the test.
        assert_eq!(unsafe { check(&raw const value, 5, 10) }, 0);
        // SAFETY: same as above.
        assert_eq!(unsafe { check(&raw const value, 6, 10) }, 10);
    }
}
