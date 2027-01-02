//! Reads JSON files. Only what the detector needs is kept: the objects and the texts.

/// A file with more levels is refused, as each one uses the stack of a thread of the program.
const MAXIMUM_DEPTH: usize = 64;

#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) enum Json {
    Object(Vec<(String, Self)>),
    Text(String),
    /// A list, a number, a boolean or null
    Other,
}

impl Json {
    /// Returns `None` when the text is not valid.
    pub(crate) fn parse(text: &str) -> Option<Self> {
        let mut reader = Reader {
            rest: text.trim_start_matches('\u{feff}'),
        };
        let value = reader.value(0)?;
        reader.skip_spaces();
        reader.rest.is_empty().then_some(value)
    }

    /// The value of a property, or `None` if this is not an object that has it.
    pub(crate) fn get(&self, name: &str) -> Option<&Self> {
        self.properties()
            .iter()
            .find(|(property, _)| property == name)
            .map(|(_, value)| value)
    }

    /// The properties of an object. The other values have none.
    pub(crate) fn properties(&self) -> &[(String, Self)] {
        match self {
            Self::Object(properties) => properties,
            _ => &[],
        }
    }

    pub(crate) fn text(&self) -> Option<&str> {
        match self {
            Self::Text(text) => Some(text),
            _ => None,
        }
    }
}

struct Reader<'a> {
    rest: &'a str,
}

impl Reader<'_> {
    fn skip_spaces(&mut self) {
        self.rest = self.rest.trim_start_matches([' ', '\t', '\r', '\n']);
    }

    /// Reads this text, if it is the next one.
    fn take(&mut self, expected: &str) -> bool {
        self.skip_spaces();
        let rest = self.rest.strip_prefix(expected);
        self.rest = rest.unwrap_or(self.rest);
        rest.is_some()
    }

    fn character(&mut self) -> Option<char> {
        let mut characters = self.rest.chars();
        let character = characters.next()?;
        self.rest = characters.as_str();
        Some(character)
    }

    fn value(&mut self, depth: usize) -> Option<Json> {
        if depth > MAXIMUM_DEPTH {
            return None;
        }

        let depth = depth.saturating_add(1);
        if self.take("{") {
            let mut properties = Vec::new();
            self.items("}", |reader| {
                let name = reader.string()?;
                if !reader.take(":") {
                    return None;
                }
                properties.push((name, reader.value(depth)?));
                Some(())
            })?;
            return Some(Json::Object(properties));
        }
        if self.take("[") {
            self.items("]", |reader| reader.value(depth).map(|_| ()))?;
            return Some(Json::Other);
        }
        if self.rest.starts_with('"') {
            return self.string().map(Json::Text);
        }
        if ["true", "false", "null"].iter().any(|word| self.take(word)) {
            return Some(Json::Other);
        }

        // A wrong number is accepted: its value is not used
        let is_digit =
            |character: char| matches!(character, '0'..='9' | '-' | '+' | '.' | 'e' | 'E');
        let rest = self.rest.trim_start_matches(is_digit);
        let is_number = rest.len() < self.rest.len();
        self.rest = rest;
        is_number.then_some(Json::Other)
    }

    /// Reads what is between two commas, until the end.
    fn items(&mut self, end: &str, mut item: impl FnMut(&mut Self) -> Option<()>) -> Option<()> {
        if self.take(end) {
            return Some(());
        }

        loop {
            item(self)?;
            if self.take(end) {
                return Some(());
            }
            if !self.take(",") {
                return None;
            }
        }
    }

    fn string(&mut self) -> Option<String> {
        if !self.take("\"") {
            return None;
        }

        let mut result = String::new();
        loop {
            match self.character()? {
                '"' => return Some(result),
                '\\' => result.push(self.escaped()?),
                character if character < ' ' => return None,
                character => result.push(character),
            }
        }
    }

    fn escaped(&mut self) -> Option<char> {
        Some(match self.character()? {
            'b' => '\u{8}',
            'f' => '\u{c}',
            'n' => '\n',
            'r' => '\r',
            't' => '\t',
            'u' => {
                let first = self.unit()?;
                // Two units are needed for a character that doesn't fit in one
                let second = if (0xd800..0xdc00).contains(&first) && self.rest.starts_with("\\u") {
                    self.character();
                    self.character();
                    Some(self.unit()?)
                } else {
                    None
                };
                char::decode_utf16(std::iter::once(first).chain(second))
                    .next()
                    .and_then(Result::ok)
                    .unwrap_or(char::REPLACEMENT_CHARACTER)
            }
            character @ ('"' | '\\' | '/') => character,
            _ => return None,
        })
    }

    fn unit(&mut self) -> Option<u16> {
        let (digits, rest) = self.rest.split_at_checked(4)?;
        self.rest = rest;
        let is_valid = digits.chars().all(|digit| digit.is_ascii_hexdigit());
        u16::from_str_radix(digits, 16).ok().filter(|_| is_valid)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_objects_and_the_texts_are_kept() {
        let json = Json::parse(
            "\u{feff} { \"a\" : { \"b\": \"c\" , \"d\": [1, {\"x\": \"y\"}, []], \"e\": -1.5e3 },\r\n\t\"f\": null, \"g\": {} } ",
        )
        .unwrap();
        let a = json.get("a").unwrap();
        assert_eq!(a.get("b").unwrap().text(), Some("c"));
        assert_eq!(a.get("d"), Some(&Json::Other));
        assert_eq!(a.get("e"), Some(&Json::Other));
        assert_eq!(json.get("f"), Some(&Json::Other));
        assert_eq!(json.get("g").unwrap().properties(), []);
        assert_eq!(json.get("b"), None, "only the properties of the object");
    }

    #[test]
    fn the_escaped_characters_are_read() {
        assert_eq!(
            Json::parse(r#""\"\\\/\b\f\n\r\t\u00e9\ud83d\ude00\ud83d-""#),
            Some(Json::Text(
                "\"\\/\u{8}\u{c}\n\r\t\u{e9}\u{1f600}\u{fffd}-".to_owned()
            ))
        );
    }

    #[test]
    fn what_is_not_valid_is_refused() {
        for text in [
            "",
            "{",
            "[1",
            "{\"a\"}",
            "{\"a\":}",
            "{\"a\":1,}",
            "{a :1}",
            "[1 2]",
            "{} {}",
            "\"a",
            "\"\\x\"",
            "\"\\u12\"",
            "\"\\u+123\"",
            "\"\n\"",
            "nul",
        ] {
            assert_eq!(Json::parse(text), None, "{text}");
        }
        let deep = |depth: usize| format!("{}{}", "[".repeat(depth), "]".repeat(depth));
        assert!(Json::parse(&deep(MAXIMUM_DEPTH)).is_some());
        assert_eq!(Json::parse(&deep(100_000)), None);
    }
}
