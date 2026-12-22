//! ODA Open Design Specification 5.4.1 §4.7 pp.32–34.
//! Own byte-grammar decoder for R2004-family LZ77; not a translated reader.
//! Literal/run/overlapping-window vectors and public section oracles test it.
use crate::error::{Error, ErrorKind, Result};

struct Input<'a> {
    bytes: &'a [u8],
    at: usize,
    maximum: usize,
}
impl Input<'_> {
    fn error(&self, kind: ErrorKind, message: &'static str) -> Error {
        Error::new(kind, self.at, message)
    }
    fn byte(&mut self) -> Result<u8> {
        let b = *self
            .bytes
            .get(self.at)
            .ok_or_else(|| self.error(ErrorKind::UnexpectedEof, "LZ byte"))?;
        self.at += 1;
        Ok(b)
    }
    fn extended(&mut self, initial: usize) -> Result<usize> {
        let mut count = initial;
        loop {
            let b = self.byte()?;
            count = count
                .checked_add(if b == 0 { 255 } else { usize::from(b) })
                .ok_or_else(|| {
                    self.error(ErrorKind::LimitExceeded, "LZ extended count overflow")
                })?;
            if count > self.maximum {
                return Err(self.error(ErrorKind::LimitExceeded, "LZ count exceeds output budget"));
            }
            if b != 0 {
                return Ok(count);
            }
        }
    }
    fn literal_count(&mut self) -> Result<usize> {
        let b = *self
            .bytes
            .get(self.at)
            .ok_or_else(|| self.error(ErrorKind::UnexpectedEof, "LZ literal opcode"))?;
        if b & 0xf0 != 0 {
            return Ok(0);
        }
        self.at += 1;
        if b == 0 {
            self.extended(15)?
                .checked_add(3)
                .ok_or_else(|| self.error(ErrorKind::LimitExceeded, "LZ literal count"))
        } else {
            Ok(usize::from(b) + 3)
        }
    }
    fn offset(&mut self) -> Result<(usize, usize)> {
        let lo = self.byte()?;
        let hi = self.byte()?;
        Ok((
            usize::from(lo >> 2) | (usize::from(hi) << 6),
            usize::from(lo & 3),
        ))
    }
}
fn reserve(out: &mut Vec<u8>, count: usize, input: &Input<'_>) -> Result<()> {
    if count > input.maximum.saturating_sub(out.len()) {
        return Err(input.error(ErrorKind::LimitExceeded, "LZ output budget"));
    }
    out.try_reserve(count)
        .map_err(|_| input.error(ErrorKind::LimitExceeded, "LZ output allocation"))
}
fn literals(out: &mut Vec<u8>, count: usize, input: &mut Input<'_>) -> Result<()> {
    let end = input
        .at
        .checked_add(count)
        .ok_or_else(|| input.error(ErrorKind::LimitExceeded, "LZ literal range"))?;
    let bytes = input
        .bytes
        .get(input.at..end)
        .ok_or_else(|| input.error(ErrorKind::UnexpectedEof, "LZ literal bytes"))?;
    reserve(out, count, input)?;
    out.extend_from_slice(bytes);
    input.at = end;
    Ok(())
}
pub(crate) fn decompress(bytes: &[u8], maximum: usize) -> Result<Vec<u8>> {
    let mut input = Input {
        bytes,
        at: 0,
        maximum,
    };
    let mut out = Vec::new();
    let initial = input.literal_count()?;
    literals(&mut out, initial, &mut input)?;
    loop {
        let opcode = input.byte()?;
        if opcode == 0x11 {
            let tail = &bytes[input.at..];
            if !tail.is_empty() && tail != [0, 0] {
                return Err(input.error(ErrorKind::InvalidEncoding, "bytes after LZ terminator"));
            }
            return Ok(out);
        }
        let (length, distance, trailing) = match opcode {
            0x10 => {
                let length = input
                    .extended(0)?
                    .checked_add(9)
                    .ok_or_else(|| input.error(ErrorKind::LimitExceeded, "LZ length"))?;
                let (offset, lit) = input.offset()?;
                (length, offset + 0x4000, lit)
            }
            0x12..=0x1f => {
                let (offset, lit) = input.offset()?;
                (usize::from(opcode & 15) + 2, offset + 0x4000, lit)
            }
            0x20 => {
                let length = input
                    .extended(0)?
                    .checked_add(0x21)
                    .ok_or_else(|| input.error(ErrorKind::LimitExceeded, "LZ length"))?;
                let (offset, lit) = input.offset()?;
                (length, offset + 1, lit)
            }
            0x21..=0x3f => {
                let (offset, lit) = input.offset()?;
                (usize::from(opcode) - 0x1e, offset + 1, lit)
            }
            0x40..=0xff => {
                let next = input.byte()?;
                let offset = (usize::from(next) << 2) | usize::from((opcode & 12) >> 2);
                (
                    usize::from(opcode >> 4) - 1,
                    offset + 1,
                    usize::from(opcode & 3),
                )
            }
            _ => return Err(input.error(ErrorKind::InvalidEncoding, "reserved LZ opcode")),
        };
        if distance == 0 || distance > out.len() {
            return Err(input.error(
                ErrorKind::InvalidEncoding,
                "LZ back-reference outside output",
            ));
        }
        reserve(&mut out, length, &input)?;
        for _ in 0..length {
            let b = out[out.len() - distance];
            out.push(b);
        }
        let count = if trailing == 0 {
            input.literal_count()?
        } else {
            trailing
        };
        literals(&mut out, count, &mut input)?;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn literals_overlap_and_budgets() {
        assert_eq!(
            decompress(&[1, b'a', b'b', b'c', b'd', 0x11, 0, 0], 32).unwrap(),
            b"abcd"
        );
        assert_eq!(
            decompress(&[1, b'a', b'b', b'c', b'd', 0x40, 0, 0x11, 0, 0], 32).unwrap(),
            b"abcdddd"
        );
        assert_eq!(
            decompress(
                &[1, b'a', b'b', b'c', b'd', 0x43, 0, b'x', b'y', b'z', 0x11],
                32
            )
            .unwrap(),
            b"abcddddxyz"
        );
        assert_eq!(
            decompress(&[1, b'a', b'b', b'c', b'd', 0x21, 1, 0, b'Z', 0x11], 32).unwrap(),
            b"abcddddZ"
        );
        assert!(decompress(&[1, b'a'], 32).is_err());
        assert!(decompress(&[0x40, 0, 0x11], 32).is_err());
        assert_eq!(
            decompress(&[1, b'a', b'b', b'c', b'd', 0x40, 0, 0x11], 6)
                .unwrap_err()
                .kind,
            ErrorKind::LimitExceeded
        );
    }
    #[test]
    fn extended_literal_and_distant_match() {
        let mut input = vec![0];
        input.extend_from_slice(&[0; 64]);
        input.push(46);
        let mut expected = vec![0u8; 16384];
        for (i, b) in expected.iter_mut().enumerate() {
            *b = (i % 251) as u8;
        }
        input.extend_from_slice(&expected);
        input.extend_from_slice(&[0x12, 0, 0, 0x11]);
        expected.extend_from_slice(&[0, 1, 2, 3]);
        assert_eq!(decompress(&input, 20000).unwrap(), expected);
    }
}
