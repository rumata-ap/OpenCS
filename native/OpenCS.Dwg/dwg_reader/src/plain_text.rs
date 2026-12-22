//! Own CAD plain-text normalization from Autodesk's public formatting reference.
//! See README.md for sources and comparison with Mini FEM DXF decode_text.
//! Formatting is explicitly reported, unknown commands remain literal, malformed
//! Unicode/terminated commands/groups fail atomically. No font/layout claim.
use crate::{Error, ErrorKind, Result};
use std::collections::BTreeMap;

#[derive(Clone, Debug)]
pub struct TextLimits {
    pub max_input_bytes: usize,
    pub max_output_bytes: usize,
    pub max_commands: usize,
    pub max_command_bytes: usize,
    pub max_group_depth: usize,
}
impl Default for TextLimits {
    fn default() -> Self {
        Self {
            max_input_bytes: 1024 * 1024,
            max_output_bytes: 1024 * 1024,
            max_commands: 100_000,
            max_command_bytes: 4096,
            max_group_depth: 8,
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub enum Warning {
    FormattingOmitted(char),
    UnknownEscape(char),
    UnknownPercent(char),
    StackFlattened,
    ComplexStackPreserved,
}
#[derive(Clone, Debug, PartialEq)]
pub struct PlainText {
    pub text: String,
    pub warnings: BTreeMap<Warning, usize>,
}
fn error(kind: ErrorKind, at: usize, context: &'static str) -> Error {
    Error::new(kind, at, context)
}
struct Writer<'a> {
    result: PlainText,
    limits: &'a TextLimits,
    cr: bool,
}
impl Writer<'_> {
    fn warn(&mut self, warning: Warning) {
        *self.result.warnings.entry(warning).or_default() += 1;
    }
    fn push(&mut self, c: char, at: usize) -> Result<()> {
        if c == '\0' {
            return Err(error(ErrorKind::InvalidEncoding, at, "NUL in CAD text"));
        }
        if c == '\n' && self.cr {
            self.cr = false;
            return Ok(());
        }
        self.cr = c == '\r';
        let c = if self.cr { '\n' } else { c };
        if c.len_utf8()
            > self
                .limits
                .max_output_bytes
                .saturating_sub(self.result.text.len())
        {
            return Err(error(
                ErrorKind::LimitExceeded,
                at,
                "CAD plain text output bytes",
            ));
        }
        self.result
            .text
            .try_reserve(c.len_utf8())
            .map_err(|_| error(ErrorKind::LimitExceeded, at, "CAD plain text allocation"))?;
        self.result.text.push(c);
        Ok(())
    }
    fn literal(&mut self, text: &str, at: usize) -> Result<()> {
        for c in text.chars() {
            self.push(c, at)?;
        }
        Ok(())
    }
}
fn unit(text: &str, at: usize) -> Result<(u16, usize)> {
    let end = at
        .checked_add(7)
        .ok_or_else(|| error(ErrorKind::LimitExceeded, at, "Unicode escape size"))?;
    let escape = text.as_bytes().get(at..end).ok_or_else(|| {
        error(
            ErrorKind::InvalidEncoding,
            at,
            "truncated CAD Unicode escape",
        )
    })?;
    if &escape[..3] != b"\\U+" || !escape[3..].iter().all(u8::is_ascii_hexdigit) {
        return Err(error(
            ErrorKind::InvalidEncoding,
            at,
            "invalid CAD Unicode escape",
        ));
    }
    let digits = std::str::from_utf8(&escape[3..])
        .map_err(|_| error(ErrorKind::InvalidEncoding, at, "Unicode hex digits"))?;
    let value = u16::from_str_radix(digits, 16)
        .map_err(|_| error(ErrorKind::InvalidEncoding, at, "Unicode hex value"))?;
    Ok((value, end))
}
fn unicode(text: &str, at: usize) -> Result<(char, usize)> {
    let (first, end) = unit(text, at)?;
    let (code, end) = if (0xd800..=0xdbff).contains(&first) {
        let (second, end) = unit(text, end)?;
        if !(0xdc00..=0xdfff).contains(&second) {
            return Err(error(
                ErrorKind::InvalidEncoding,
                at,
                "unpaired high CAD surrogate",
            ));
        }
        (
            0x10000 + ((u32::from(first) - 0xd800) << 10) + (u32::from(second) - 0xdc00),
            end,
        )
    } else if (0xdc00..=0xdfff).contains(&first) {
        return Err(error(
            ErrorKind::InvalidEncoding,
            at,
            "unpaired low CAD surrogate",
        ));
    } else {
        (u32::from(first), end)
    };
    Ok((
        char::from_u32(code)
            .ok_or_else(|| error(ErrorKind::InvalidEncoding, at, "invalid CAD Unicode scalar"))?,
        end,
    ))
}
fn argument<'a>(
    text: &'a str,
    start: usize,
    at: usize,
    limits: &TextLimits,
) -> Result<(&'a str, usize)> {
    let rest = &text[start..];
    let stop = rest
        .as_bytes()
        .iter()
        .take(limits.max_command_bytes.saturating_add(1))
        .position(|v| *v == b';');
    let Some(length) = stop else {
        return Err(error(
            if rest.len() > limits.max_command_bytes {
                ErrorKind::LimitExceeded
            } else {
                ErrorKind::InvalidEncoding
            },
            at,
            "unterminated/oversize CAD command",
        ));
    };
    if length > limits.max_command_bytes {
        return Err(error(
            ErrorKind::LimitExceeded,
            at,
            "CAD command argument bytes",
        ));
    }
    let arg = &rest[..length];
    if arg.contains(['\r', '\n']) {
        return Err(error(
            ErrorKind::InvalidEncoding,
            at,
            "line break in CAD formatting argument",
        ));
    }
    Ok((arg, start + length + 1))
}
fn numeric(command: char, arg: &str, at: usize) -> Result<()> {
    let value = if command == 'H' {
        arg.strip_suffix('x').unwrap_or(arg)
    } else {
        arg
    };
    let n = value.parse::<f64>().map_err(|_| {
        error(
            ErrorKind::InvalidEncoding,
            at,
            "invalid CAD numeric format argument",
        )
    })?;
    if !n.is_finite() || (matches!(command, 'H' | 'W' | 'T') && n <= 0.) {
        return Err(error(
            ErrorKind::InvalidEncoding,
            at,
            "nonfinite/nonpositive CAD formatting argument",
        ));
    }
    if command == 'A' && !(0. ..=2.).contains(&n) || command == 'A' && n.fract() != 0. {
        return Err(error(
            ErrorKind::InvalidEncoding,
            at,
            "CAD inline alignment value",
        ));
    }
    if matches!(command, 'C' | 'c')
        && (n < 0. || n.fract() != 0. || n > if command == 'C' { 256. } else { 16_777_215. })
    {
        return Err(error(
            ErrorKind::InvalidEncoding,
            at,
            "CAD inline color value",
        ));
    }
    Ok(())
}

pub fn normalize(text: &str, limits: &TextLimits) -> Result<PlainText> {
    if text.len() > limits.max_input_bytes {
        return Err(error(ErrorKind::LimitExceeded, 0, "CAD text input bytes"));
    }
    let mut writer = Writer {
        result: PlainText {
            text: String::new(),
            warnings: BTreeMap::new(),
        },
        limits,
        cr: false,
    };
    let mut depth = 0usize;
    let mut commands = 0usize;
    let mut i = 0;
    while i < text.len() {
        let at = i;
        let c = text[i..]
            .chars()
            .next()
            .ok_or_else(|| error(ErrorKind::InvalidEncoding, i, "CAD UTF8 boundary"))?;
        i += c.len_utf8();
        if c == '{' {
            depth += 1;
            if depth > limits.max_group_depth {
                return Err(error(
                    ErrorKind::LimitExceeded,
                    at,
                    "CAD text group nesting",
                ));
            }
            continue;
        }
        if c == '}' {
            if depth == 0 {
                return Err(error(
                    ErrorKind::InvalidEncoding,
                    at,
                    "unmatched CAD text closing brace",
                ));
            }
            depth -= 1;
            continue;
        }
        if c == '\\' || c == '%' && text.as_bytes().get(i) == Some(&b'%') {
            commands += 1;
            if commands > limits.max_commands {
                return Err(error(
                    ErrorKind::LimitExceeded,
                    at,
                    "CAD text command count",
                ));
            }
        } else {
            writer.push(c, at)?;
            continue;
        }
        if c == '%' {
            i += 1;
            let Some(code) = text[i..].chars().next() else {
                return Err(error(
                    ErrorKind::InvalidEncoding,
                    at,
                    "truncated percent control",
                ));
            };
            i += code.len_utf8();
            match code.to_ascii_lowercase() {
                'd' => writer.push('°', at)?,
                'p' => writer.push('±', at)?,
                'c' => writer.push('∅', at)?,
                '%' => writer.push('%', at)?,
                'u' | 'o' => writer.warn(Warning::FormattingOmitted(code)),
                '0'..='9' => {
                    let end = i.checked_add(2).ok_or_else(|| {
                        error(ErrorKind::LimitExceeded, at, "numeric CAD percent size")
                    })?;
                    let digits = text.as_bytes().get(i - 1..end).ok_or_else(|| {
                        error(
                            ErrorKind::InvalidEncoding,
                            at,
                            "short numeric percent control",
                        )
                    })?;
                    if !digits.iter().all(u8::is_ascii_digit) {
                        return Err(error(
                            ErrorKind::InvalidEncoding,
                            at,
                            "invalid numeric percent control",
                        ));
                    }
                    let value = std::str::from_utf8(digits)
                        .unwrap()
                        .parse::<u32>()
                        .map_err(|_| {
                            error(ErrorKind::InvalidEncoding, at, "numeric percent value")
                        })?;
                    writer.push(
                        char::from_u32(value).ok_or_else(|| {
                            error(ErrorKind::InvalidEncoding, at, "numeric percent scalar")
                        })?,
                        at,
                    )?;
                    i = end;
                }
                _ => {
                    writer.literal(&text[at..i], at)?;
                    writer.warn(Warning::UnknownPercent(code));
                }
            }
            continue;
        }
        let Some(code) = text[i..].chars().next() else {
            return Err(error(
                ErrorKind::InvalidEncoding,
                at,
                "trailing CAD backslash",
            ));
        };
        i += code.len_utf8();
        match code {
            'U' => {
                let (ch, end) = unicode(text, at)?;
                writer.push(ch, at)?;
                i = end;
            }
            'P' => writer.push('\n', at)?,
            '~' => writer.push(' ', at)?, // Same plain-space policy as existing DXF decode_text.
            '\\' | '{' | '}' => writer.push(code, at)?,
            'L' | 'l' | 'O' | 'o' | 'K' | 'k' => writer.warn(Warning::FormattingOmitted(code)),
            'f' | 'F' | 'H' | 'W' | 'T' | 'Q' | 'A' | 'C' | 'c' => {
                let (arg, end) = argument(text, i, at, limits)?;
                if arg.is_empty() || arg.contains(['{', '}']) {
                    return Err(error(
                        ErrorKind::InvalidEncoding,
                        at,
                        "empty/malformed CAD format argument",
                    ));
                }
                if !matches!(code, 'f' | 'F') {
                    numeric(code, arg, at)?;
                }
                writer.warn(Warning::FormattingOmitted(code));
                i = end;
            }
            'S' => {
                let (arg, end) = argument(text, i, at, limits)?;
                if arg.contains(['\\', '{', '}']) {
                    writer.literal(&text[at..end], at)?;
                    writer.warn(Warning::ComplexStackPreserved);
                } else if let Some(split) = arg.find(['/', '#', '^']) {
                    let (top, rest) = arg.split_at(split);
                    let bottom = &rest[1..];
                    if top.is_empty() || bottom.is_empty() {
                        return Err(error(
                            ErrorKind::InvalidEncoding,
                            at,
                            "empty CAD stack numerator/denominator",
                        ));
                    }
                    writer.literal(top, at)?;
                    writer.literal(" / ", at)?;
                    writer.literal(bottom, at)?;
                    writer.warn(Warning::StackFlattened);
                } else {
                    return Err(error(
                        ErrorKind::InvalidEncoding,
                        at,
                        "CAD stack has no separator",
                    ));
                }
                i = end;
            }
            _ => {
                writer.literal(&text[at..i], at)?;
                writer.warn(Warning::UnknownEscape(code));
            }
        }
    }
    if depth != 0 {
        return Err(error(
            ErrorKind::InvalidEncoding,
            text.len(),
            "unclosed CAD text group",
        ));
    }
    Ok(writer.result)
}

#[cfg(test)]
mod tests {
    use super::*;
    fn plain(s: &str) -> String {
        normalize(s, &TextLimits::default()).unwrap().text
    }
    #[test]
    fn unicode_cyrillic_surrogates_and_literal_escapes() {
        assert_eq!(
            plain(r"\U+0421\U+0442\U+0435\U+043D\U+044B \U+D83D\U+DE00"),
            "Стены 😀"
        );
        assert_eq!(plain(r"\{A\} \\U+0041"), r"{A} \U+0041");
        assert_eq!(plain("A\r\nB\rC\nD\\PE"), "A\nB\nC\nD\nE");
        assert_eq!(plain(r"\U+000D\U+000A"), "\n");
    }
    #[test]
    fn symbols_groups_font_width_and_stack_are_explicit() {
        let v = normalize(
            r"{\fGOST Common|b0|i0|c204|p34;\W.9;%%c12}\P%%p2%%d %%% \S1#2;",
            &TextLimits::default(),
        )
        .unwrap();
        assert_eq!(v.text, "∅12\n±2° % 1 / 2");
        assert_eq!(v.warnings[&Warning::FormattingOmitted('f')], 1);
        assert_eq!(v.warnings[&Warning::FormattingOmitted('W')], 1);
        assert_eq!(v.warnings[&Warning::StackFlattened], 1);
        assert_eq!(plain("%%065 %%255"), "A ÿ");
    }
    #[test]
    fn unknown_commands_are_preserved_and_never_eat_following_text() {
        let v = normalize(r"before\Zkeep this;after %%xmore", &TextLimits::default()).unwrap();
        assert_eq!(v.text, r"before\Zkeep this;after %%xmore");
        assert_eq!(v.warnings[&Warning::UnknownEscape('Z')], 1);
        assert_eq!(v.warnings[&Warning::UnknownPercent('x')], 1);
    }
    #[test]
    fn malformed_input_fails_without_replacement_or_partial_result() {
        for s in [
            r"\U+ZZZZ",
            r"\U+041",
            r"\U+D800",
            r"\U+DC00",
            r"\U+D800\U+0041",
            r"\U+0000",
            r"\Wnan;",
            r"\W0;",
            r"\A3;",
            r"\fArial",
            r"\",
            r"{abc",
            r"abc}",
            r"\S1;",
            r"%%12",
            r"%%000",
        ] {
            assert!(
                normalize(s, &TextLimits::default()).is_err(),
                "accepted {s}"
            );
        }
    }
    #[test]
    fn every_resource_limit_is_checked() {
        let mut l = TextLimits::default();
        l.max_input_bytes = 1;
        assert!(normalize("AB", &l).is_err());
        let mut l = TextLimits::default();
        l.max_output_bytes = 1;
        assert!(normalize(r"\U+042F", &l).is_err());
        let mut l = TextLimits::default();
        l.max_commands = 1;
        assert!(normalize(r"\P\P", &l).is_err());
        let mut l = TextLimits::default();
        l.max_command_bytes = 3;
        assert!(normalize(r"\fArial;", &l).is_err());
        let mut l = TextLimits::default();
        l.max_group_depth = 1;
        assert!(normalize("{{x}}", &l).is_err());
    }
}
