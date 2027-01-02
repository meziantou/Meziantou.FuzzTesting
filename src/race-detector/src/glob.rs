//! Patterns on the names of the assemblies.

/// Whether a name matches a pattern with `*` (any sequence) and `?` (any character), whatever the case.
///
/// These are the rules of `--include` and `--exclude` for the instrumentation.
pub(crate) fn is_match(name: &str, pattern: &str) -> bool {
    let name: Vec<char> = name.chars().collect();
    let pattern: Vec<char> = pattern.chars().collect();
    let (mut index, mut position) = (0_usize, 0_usize);
    // After the last `*`: its next position in the pattern, and the first character that it doesn't cover yet
    let mut star: Option<(usize, usize)> = None;
    while let Some(character) = name.get(index) {
        match pattern.get(position) {
            // The wildcard first: the name can also contain '*', when it is itself a pattern
            Some('*') => {
                position = position.saturating_add(1);
                star = Some((position, index));
            }
            Some(expected) if *expected == '?' || is_same(*expected, *character) => {
                position = position.saturating_add(1);
                index = index.saturating_add(1);
            }
            _ => {
                let Some((after, covered)) = star else {
                    return false;
                };
                let covered = covered.saturating_add(1);
                star = Some((after, covered));
                position = after;
                index = covered;
            }
        }
    }

    pattern
        .iter()
        .skip(position)
        .all(|character| *character == '*')
}

fn is_same(left: char, right: char) -> bool {
    left == right || left.to_uppercase().eq(right.to_uppercase())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_whole_name_must_match() {
        for (name, pattern, expected) in [
            ("System.Text.Json", "System.Text.Json", true),
            ("System.Text.Json", "system.text.JSON", true),
            ("System.Text.Json", "System.*", true),
            ("System.Text.Json", "*.Json", true),
            ("System.Text.Json", "S*T*n", true),
            ("System.Text.Json", "*", true),
            ("System.Text.Json", "System", false),
            ("System.Text.Json", "Text", false),
            ("System.Text.Json", "", false),
            ("System", "System.*", false),
            ("App1", "App?", true),
            ("App", "App?", false),
            ("App12", "App?", false),
            ("aaab", "*ab", true),
            ("aab", "*ab", true),
            ("aaab", "*aab*b", false),
            ("", "", true),
            ("", "**", true),
            ("", "?", false),
            ("System.*", "System.*", true),
            ("*", "System.*", false),
            ("\u{e9}t\u{e9}", "\u{c9}T?", true),
        ] {
            assert_eq!(is_match(name, pattern), expected, "{name} {pattern}");
        }
    }
}
