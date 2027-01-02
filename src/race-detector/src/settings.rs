//! What the process that starts the program asks, in environment variables.

use std::env;

use crate::selection::Patterns;

/// The file that receives the reports, or the folder that receives a file for each process. The process that starts the
/// program reads it.
const LOG: &str = "MEZIANTOU_RACE_LOG";
const MODE: &str = "MEZIANTOU_RACE_MODE";
const SYNC: &str = "MEZIANTOU_RACE_SYNC";
const GC: &str = "MEZIANTOU_RACE_GC";
const TRACE: &str = "MEZIANTOU_RACE_TRACE";
/// The assemblies to check in addition to the user code, and those not to check: patterns separated by semicolons
const INCLUDE: &str = "MEZIANTOU_RACE_INCLUDE";
const EXCLUDE: &str = "MEZIANTOU_RACE_EXCLUDE";
/// Makes the threads wait for a short random time around the synchronization
const DELAY: &str = "MEZIANTOU_RACE_DELAY";
/// The number that decides the delays
const SEED: &str = "MEZIANTOU_RACE_SEED";
/// Whether the order of the locks is followed
const DEADLOCKS: &str = "MEZIANTOU_RACE_DEADLOCKS";
/// In megabytes
pub(crate) const MEMORY: &str = "MEZIANTOU_RACE_MEMORY";

const DEFAULT_MEMORY: usize = 1024;
const MEGABYTE: usize = 1 << 20;

/// What is rewritten.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Mode {
    /// Everything that is needed to find races
    Race,
    /// Only the probe: to check that the detector works on a platform
    Probe,
}

/// How the synchronization inside .NET orders the program.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum SyncMode {
    /// The services that the whole process shares don't order the code that uses them
    Services,
    /// All the atomic operations order the program. Only useful to measure what this hides
    All,
}

/// What happens to the history when the garbage collector moves objects.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum GcMode {
    Follow,
    /// Only useful to measure what this hides
    Forget,
}

#[derive(Clone, Debug)]
pub(crate) struct Settings {
    pub(crate) mode: Mode,
    pub(crate) sync: SyncMode,
    pub(crate) gc: GcMode,
    /// Writes each order that a strand learns
    pub(crate) trace: bool,
    /// The memory that the detector can use before it forgets old accesses, in bytes
    pub(crate) memory: usize,
    /// Which assemblies are checked
    pub(crate) patterns: Patterns,
    /// Whether the deadlocks are reported
    pub(crate) deadlocks: bool,
    /// Whether the threads wait around the synchronization
    pub(crate) delay: bool,
    /// What decides the delays. Without it, each execution has different ones
    pub(crate) seed: Option<u64>,
}

/// The path of the log. Without it, nothing can be reported.
pub(crate) fn log_path() -> Option<String> {
    env::var(LOG).ok()
}

impl Settings {
    /// Reads the variables. The error is a message for the user.
    pub(crate) fn read() -> Result<Self, String> {
        Self::parse(|name| env::var(name).ok())
    }

    fn parse(variable: impl Fn(&str) -> Option<String>) -> Result<Self, String> {
        let option = |name, values: &[&str]| {
            variable(name).map_or(Ok(0), |value| {
                values
                    .iter()
                    .position(|known| *known == value)
                    .ok_or_else(|| format!("{name}: unknown value '{value}'"))
            })
        };
        let patterns = |name| {
            variable(name)
                .unwrap_or_default()
                .split(';')
                .map(str::trim)
                .filter(|pattern| !pattern.is_empty())
                .map(str::to_owned)
                .collect()
        };
        Ok(Self {
            mode: match option(MODE, &["race", "probe"])? {
                0 => Mode::Race,
                _ => Mode::Probe,
            },
            sync: match option(SYNC, &["services", "all"])? {
                0 => SyncMode::Services,
                _ => SyncMode::All,
            },
            gc: match option(GC, &["follow", "forget"])? {
                0 => GcMode::Follow,
                _ => GcMode::Forget,
            },
            trace: option(TRACE, &["0", "1"])? == 1,
            memory: variable(MEMORY).map_or(Ok(DEFAULT_MEMORY * MEGABYTE), |value| {
                value
                    .parse()
                    .ok()
                    .filter(|megabytes| *megabytes > 0)
                    .and_then(|megabytes: usize| megabytes.checked_mul(MEGABYTE))
                    .ok_or_else(|| format!("{MEMORY}: '{value}' is not a number of megabytes"))
            })?,
            patterns: Patterns {
                include: patterns(INCLUDE),
                exclude: patterns(EXCLUDE),
            },
            deadlocks: option(DEADLOCKS, &["1", "0"])? == 0,
            delay: option(DELAY, &["0", "1"])? == 1,
            seed: variable(SEED)
                .map(|value| {
                    value
                        .parse()
                        .map_err(|_| format!("{SEED}: '{value}' is not a positive number"))
                })
                .transpose()?,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_defaults_find_races() {
        let settings = Settings::parse(|_| None).unwrap();
        assert_eq!(settings.mode, Mode::Race);
        assert_eq!(settings.sync, SyncMode::Services);
        assert_eq!(settings.gc, GcMode::Follow);
        assert!(!settings.trace);
        assert_eq!(settings.memory, 1024 * 1024 * 1024);
        assert_eq!(settings.patterns, Patterns::default());
        assert!(!settings.delay);
        assert_eq!(settings.seed, None);
    }

    #[test]
    fn the_seed_is_a_number() {
        let parse = |seed: &str| {
            Settings::parse(|name| match name {
                DELAY => Some("1".to_owned()),
                SEED => Some(seed.to_owned()),
                _ => None,
            })
        };
        let settings = parse("18446744073709551615").unwrap();
        assert!(settings.delay);
        assert_eq!(settings.seed, Some(u64::MAX));
        for wrong in ["", "-1", "a"] {
            assert!(parse(wrong).unwrap_err().starts_with(SEED), "{wrong}");
        }
    }

    #[test]
    fn the_patterns_are_separated_by_semicolons() {
        let settings = Settings::parse(|name| match name {
            INCLUDE => Some("Package.*; System.Text.Json;;".to_owned()),
            EXCLUDE => Some("*.Tests".to_owned()),
            _ => None,
        })
        .unwrap();
        assert_eq!(settings.patterns.include, ["Package.*", "System.Text.Json"]);
        assert_eq!(settings.patterns.exclude, ["*.Tests"]);
    }

    #[test]
    fn the_memory_is_a_number_of_megabytes() {
        let parse = |value: &str| {
            Settings::parse(|name| (name == MEMORY).then(|| value.to_owned()))
                .map(|settings| settings.memory)
        };
        assert_eq!(parse("3"), Ok(3 * 1024 * 1024));
        for value in ["0", "-1", "1.5", "1 GB", "", "99999999999999999"] {
            let error = parse(value).unwrap_err();
            assert!(error.contains("is not a number of megabytes"), "{error}");
        }
    }

    #[test]
    fn a_wrong_value_is_an_error() {
        let error = Settings::parse(|_| Some("other".to_owned())).unwrap_err();
        assert!(error.contains("unknown value 'other'"), "{error}");
    }
}
