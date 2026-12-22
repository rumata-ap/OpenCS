//! ODA 5.4.1 §2, p.6 (TV: BS length plus bytes), §3.2.5 p.20.
//! Original code-page bytes are retained; no guessed UTF-8/ANSI conversion.
use crate::bits::BitReader;
use crate::error::Error;
use crate::error::{ErrorKind, Result};
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct CadText {
    pub bytes: Vec<u8>,
    pub code_page: u16,
}
impl CadText {
    /// Internal normalized UTF-8 for already validated modern TU text.
    /// 65001 is a storage marker here, not an on-wire DWG code-page index.
    pub fn from_unicode(text: String) -> Self {
        Self {
            bytes: text.into_bytes(),
            code_page: 65001,
        }
    }
    pub fn as_ascii(&self) -> Option<&str> {
        if self.bytes.is_ascii() {
            std::str::from_utf8(&self.bytes).ok()
        } else {
            None
        }
    }
    /// Strict conversion: DWG 29 = Windows-1251, 30 = Windows-1252.
    /// Original bytes remain available. Undefined bytes/unsupported non-ASCII
    /// pages return errors; U+FFFD is never substituted for malformed input.
    pub fn to_utf8(&self) -> Result<String> {
        if self.code_page == 65001 {
            return String::from_utf8(self.bytes.clone()).map_err(|_| {
                Error::new(ErrorKind::InvalidEncoding, 0, "invalid normalized UTF-8")
            });
        }
        let mut out = String::new();
        out.try_reserve(
            self.bytes
                .len()
                .checked_mul(3)
                .ok_or_else(|| Error::new(ErrorKind::LimitExceeded, 0, "text capacity"))?,
        )
        .map_err(|_| Error::new(ErrorKind::LimitExceeded, 0, "decoded text allocation"))?;
        for (index, byte) in self.bytes.iter().copied().enumerate() {
            let code = if byte < 128 {
                u32::from(byte)
            } else {
                match self.code_page {
                    29 => crate::codepages::CP1251[usize::from(byte - 128)],
                    30 => crate::codepages::CP1252[usize::from(byte - 128)],
                    _ => {
                        return Err(Error::new(
                            ErrorKind::UnsupportedFeature,
                            index,
                            "unsupported DWG text code page",
                        ))
                    }
                }
            };
            let ch = char::from_u32(code).ok_or_else(|| {
                Error::new(
                    ErrorKind::InvalidEncoding,
                    index,
                    "undefined code-page byte",
                )
            })?;
            out.push(ch);
        }
        Ok(out)
    }
}
pub(crate) fn read_bytes(reader: &mut BitReader<'_>) -> Result<Vec<u8>> {
    let count = usize::from(reader.bit_short()?);
    if count > reader.remaining() / 8 {
        return Err(reader.error(ErrorKind::UnexpectedEof, "TV text length"));
    }
    let mut bytes = Vec::new();
    bytes
        .try_reserve_exact(count)
        .map_err(|_| reader.error(ErrorKind::LimitExceeded, "TV text allocation"))?;
    for _ in 0..count {
        bytes.push(reader.byte()?);
    }
    Ok(bytes)
}
pub(crate) fn read(reader: &mut BitReader<'_>, code_page: u16) -> Result<CadText> {
    let mut bytes = read_bytes(reader)?;
    // AC1015 public names include a terminal NUL in their TV length. Consume
    // that byte on the wire, retain logical code-page text without terminator.
    if bytes.last() == Some(&0) {
        bytes.pop();
    }
    Ok(CadText { bytes, code_page })
}
