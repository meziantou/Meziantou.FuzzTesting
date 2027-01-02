//! The reports, one JSON object per line.
//!
//! Each line is written at once, so the lines already written are kept when the process is killed.

use std::fmt::Write as _;
use std::fs::{File, OpenOptions};
use std::io::Write as _;
use std::path::Path;
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::{SystemTime, UNIX_EPOCH};

static LOG: OnceLock<Mutex<File>> = OnceLock::new();

/// Opens the file. Each process has its own one when the path is a folder.
pub(crate) fn open(path: &str) -> std::io::Result<()> {
    let path = Path::new(path);
    let file = if path.is_dir() {
        // The number of a process can be used again
        let time = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map_or(0, |time| time.as_nanos());
        &path.join(format!("{time:020}-{}.jsonl", std::process::id()))
    } else {
        path
    };
    let file = OpenOptions::new().create(true).append(true).open(file)?;
    LOG.get_or_init(|| Mutex::new(file));
    Ok(())
}

/// Writes a line. An error can't be reported anywhere, so the process that reads the file must check that it is
/// complete.
pub(crate) fn write(object: &Object) {
    if let Some(log) = LOG.get() {
        let line = format!("{}\n", object.text());
        let mut file = log.lock().unwrap_or_else(PoisonError::into_inner);
        file.write_all(line.as_bytes()).ok();
    }
}

/// A JSON object.
#[derive(Clone, Debug, Default)]
pub(crate) struct Object(String);

impl Object {
    pub(crate) fn new(kind: &str) -> Self {
        Self::default().string("kind", kind)
    }

    fn name(mut self, name: &str) -> Self {
        if !self.0.is_empty() {
            self.0.push(',');
        }

        push_string(&mut self.0, name);
        self.0.push(':');
        self
    }

    pub(crate) fn string(self, name: &str, value: &str) -> Self {
        let mut result = self.name(name);
        push_string(&mut result.0, value);
        result
    }

    pub(crate) fn number(self, name: &str, value: impl Into<u64>) -> Self {
        let mut result = self.name(name);
        write!(result.0, "{}", value.into()).ok();
        result
    }

    /// Adds nothing without a value.
    pub(crate) fn optional_number(self, name: &str, value: Option<u64>) -> Self {
        match value {
            Some(value) => self.number(name, value),
            None => self,
        }
    }

    pub(crate) fn count(self, name: &str, value: usize) -> Self {
        self.number(name, u64::try_from(value).unwrap_or(u64::MAX))
    }

    pub(crate) fn list(self, name: &str, values: impl IntoIterator<Item = Self>) -> Self {
        let mut result = self.name(name);
        let values: Vec<String> = values.into_iter().map(|value| value.text()).collect();
        write!(result.0, "[{}]", values.join(",")).ok();
        result
    }

    fn text(&self) -> String {
        format!("{{{}}}", self.0)
    }
}

fn push_string(output: &mut String, value: &str) {
    output.push('"');
    for character in value.chars() {
        match character {
            '"' => output.push_str("\\\""),
            '\\' => output.push_str("\\\\"),
            '\0'..='\x1F' => {
                write!(output, "\\u{:04x}", u32::from(character)).ok();
            }
            _ => output.push(character),
        }
    }
    output.push('"');
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn strings_are_escaped() {
        let object = Object::new("race")
            .string("path", "C:\\a \"b\"\n")
            .number("offset", 7_u32)
            .list(
                "stack",
                [
                    Object::default().count("x", 1),
                    Object::default().optional_number("y", None),
                    Object::default().optional_number("z", Some(2)),
                ],
            );
        assert_eq!(
            object.text(),
            r#"{"kind":"race","path":"C:\\a \"b\"\u000a","offset":7,"stack":[{"x":1},{},{"z":2}]}"#
        );
    }
}
