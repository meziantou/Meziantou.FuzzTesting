//! What the process that starts the program asks, in environment variables.

use std::env;

/// The file that receives the reports. The process that starts the program reads it.
const LOG: &str = "MEZIANTOU_RACE_LOG";
const MODE: &str = "MEZIANTOU_RACE_MODE";
const SYNC: &str = "MEZIANTOU_RACE_SYNC";
const GC: &str = "MEZIANTOU_RACE_GC";
const TRACE: &str = "MEZIANTOU_RACE_TRACE";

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
    pub(crate) log: String,
    pub(crate) mode: Mode,
    pub(crate) sync: SyncMode,
    pub(crate) gc: GcMode,
    /// Writes each order that a strand learns
    pub(crate) trace: bool,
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
        Ok(Self {
            log: variable(LOG).ok_or_else(|| format!("{LOG} is not set"))?,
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
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_defaults_find_races() {
        let settings =
            Settings::parse(|name| (name == LOG).then(|| "race.log".to_owned())).unwrap();
        assert_eq!(settings.mode, Mode::Race);
        assert_eq!(settings.sync, SyncMode::Services);
        assert_eq!(settings.gc, GcMode::Follow);
        assert!(!settings.trace);
    }

    #[test]
    fn a_wrong_value_is_an_error() {
        assert!(Settings::parse(|_| None).unwrap_err().contains(LOG));
        let error = Settings::parse(|_| Some("other".to_owned())).unwrap_err();
        assert!(error.contains("unknown value 'other'"), "{error}");
    }
}
