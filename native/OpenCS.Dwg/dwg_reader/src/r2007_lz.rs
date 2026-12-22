//! ODA5.4.1 section5.10 pp.53-57: R21 LZ stream, literal permutations,
//! backreference instruction layouts. Own bounded token-state implementation;
//! no compressor source/pseudocode function is copied. Tables describe format.
//! Real R2007 header + independent literal/overlap/malformed-input vectors.
use crate::{Error, ErrorKind, Result};

fn error(kind: ErrorKind, at: usize, context: &'static str) -> Error {
    Error::new(kind, at, context)
}
struct Source<'a> {
    bytes: &'a [u8],
    at: usize,
}
impl Source<'_> {
    fn byte(&mut self) -> Result<u8> {
        let v = *self
            .bytes
            .get(self.at)
            .ok_or_else(|| error(ErrorKind::UnexpectedEof, self.at, "R21 opcode operand"))?;
        self.at += 1;
        Ok(v)
    }
    fn short(&mut self) -> Result<usize> {
        Ok(usize::from(u16::from_le_bytes([
            self.byte()?,
            self.byte()?,
        ])))
    }
    fn literal_length(&mut self, opcode: u8) -> Result<usize> {
        if opcode > 15 {
            return Err(error(
                ErrorKind::InvalidEncoding,
                self.at,
                "R21 literal opcode",
            ));
        }
        let mut length = usize::from(opcode) + 8;
        if opcode == 15 {
            let n = usize::from(self.byte()?);
            length += n;
            if n == 255 {
                loop {
                    let n = self.short()?;
                    length = length.checked_add(n).ok_or_else(|| {
                        error(ErrorKind::LimitExceeded, self.at, "R21 literal count")
                    })?;
                    if n != 65535 {
                        break;
                    }
                }
            }
        }
        Ok(length)
    }
}

// (source byte offset, sub-block length), format table5.10.1. The2/3-byte
// sub-blocks reverse bytes;16-byte sub-blocks swap their8-byte halves.
// The table describes nested copy operations, not merely raw source spans.
const LITERALS: [&[(usize, usize)]; 33] = [
    &[],
    &[(0, 1)],
    &[(1, 1), (0, 1)],
    &[(2, 1), (1, 1), (0, 1)],
    &[(0, 4)],
    &[(4, 1), (0, 4)],
    &[(5, 1), (1, 4), (0, 1)],
    &[(5, 2), (1, 4), (0, 1)],
    &[(0, 8)],
    &[(8, 1), (0, 8)],
    &[(9, 1), (1, 8), (0, 1)],
    &[(9, 2), (1, 8), (0, 1)],
    &[(8, 4), (0, 8)],
    &[(12, 1), (8, 4), (0, 8)],
    &[(13, 1), (9, 4), (1, 8), (0, 1)],
    &[(13, 2), (9, 4), (1, 8), (0, 1)],
    &[(8, 8), (0, 8)],
    &[(9, 8), (8, 1), (0, 8)],
    &[(17, 1), (1, 16), (0, 1)],
    &[(16, 3), (0, 16)],
    &[(16, 4), (0, 16)],
    &[(20, 1), (16, 4), (0, 16)],
    &[(20, 2), (16, 4), (0, 16)],
    &[(20, 3), (16, 4), (0, 16)],
    &[(16, 8), (0, 16)],
    &[(17, 8), (16, 1), (0, 16)],
    &[(25, 1), (17, 8), (16, 1), (0, 16)],
    &[(25, 2), (17, 8), (16, 1), (0, 16)],
    &[(24, 4), (16, 8), (0, 16)],
    &[(28, 1), (24, 4), (16, 8), (0, 16)],
    &[(28, 2), (24, 4), (16, 8), (0, 16)],
    &[(30, 1), (26, 4), (18, 8), (2, 16), (0, 2)],
    &[(16, 16), (0, 16)],
];
fn literal(
    source: &mut Source<'_>,
    output: &mut Vec<u8>,
    length: usize,
    expected: usize,
) -> Result<()> {
    if length > expected.saturating_sub(output.len()) {
        return Err(error(
            ErrorKind::LimitExceeded,
            source.at,
            "R21 literal output size",
        ));
    }
    let end = source.at.checked_add(length).ok_or_else(|| {
        error(
            ErrorKind::LimitExceeded,
            source.at,
            "R21 literal input size",
        )
    })?;
    let bytes = source
        .bytes
        .get(source.at..end)
        .ok_or_else(|| error(ErrorKind::UnexpectedEof, source.at, "R21 literal input"))?;
    let mut offset = 0;
    while offset < length {
        let n = (length - offset).min(32);
        for &(start, count) in LITERALS[n] {
            let block = &bytes[offset + start..offset + start + count];
            match count {
                2 | 3 => output.extend(block.iter().rev().copied()),
                16 => {
                    output.extend_from_slice(&block[8..]);
                    output.extend_from_slice(&block[..8]);
                }
                _ => output.extend_from_slice(block),
            }
        }
        offset += n;
    }
    source.at = end;
    Ok(())
}
fn backreference(source: &mut Source<'_>, opcode: u8) -> Result<(usize, usize, u8)> {
    let family = opcode >> 4;
    let low = usize::from(opcode & 15);
    let (distance, length, control) = match family {
        0 | 1 => {
            let offset = usize::from(source.byte()?);
            let control = source.byte()?;
            let (length, mask) = if family == 0 {
                (low + 19 + usize::from((control >> 3) & 16), 0x78)
            } else {
                (low + 3, 0xf8)
            };
            (
                offset + (usize::from(control & mask) << 5) + 1,
                length,
                control,
            )
        }
        2 => {
            let mut distance = source.short()?;
            let low = usize::from(opcode & 7);
            if opcode & 8 == 0 {
                let control = source.byte()?;
                (distance, low + usize::from(control & 0xf8), control)
            } else {
                distance += 1;
                let extension = usize::from(source.byte()?);
                let control = source.byte()?;
                (
                    distance,
                    256 + low + (extension << 3) + (usize::from(control & 0xf8) << 8),
                    control,
                )
            }
        }
        _ => {
            let control = source.byte()?;
            (
                1 + low + (usize::from(control & 0xf8) << 1),
                usize::from(family),
                control,
            )
        }
    };
    Ok((distance, length, control))
}

/// Decode an R21 compressed payload to exactly expected_bytes, bounded before
/// allocation. Does not parse pages, apply RS, decrypt, or enable DWG2007 import.
pub fn decompress(bytes: &[u8], expected_bytes: usize, max_bytes: usize) -> Result<Vec<u8>> {
    if expected_bytes > max_bytes {
        return Err(error(
            ErrorKind::LimitExceeded,
            0,
            "R21 decompression budget",
        ));
    }
    let mut output = Vec::new();
    output
        .try_reserve_exact(expected_bytes)
        .map_err(|_| error(ErrorKind::LimitExceeded, 0, "R21 allocation"))?;
    let mut source = Source { bytes, at: 0 };
    let first = source.byte()?;
    let mut length = if first >> 4 == 2 {
        source.byte()?;
        source.byte()?;
        let count = usize::from(source.byte()? & 7);
        if count == 0 {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                source.at,
                "R21 zero-length initial prefix",
            ));
        }
        count
    } else {
        source.literal_length(first)?
    };
    loop {
        literal(&mut source, &mut output, length, expected_bytes)?;
        if source.at == bytes.len() {
            break;
        }
        let mut opcode = source.byte()?;
        loop {
            let (distance, count, control) = backreference(&mut source, opcode)?;
            if count == 0 || distance == 0 || distance > output.len() {
                return Err(error(
                    ErrorKind::InvalidEncoding,
                    source.at,
                    "R21 backreference distance/count",
                ));
            }
            if count > expected_bytes.saturating_sub(output.len()) {
                return Err(error(
                    ErrorKind::LimitExceeded,
                    source.at,
                    "R21 match output size",
                ));
            }
            for _ in 0..count {
                let byte = output[output.len() - distance];
                output.push(byte);
            }
            length = usize::from(control & 7);
            if length != 0 {
                break;
            }
            if source.at == bytes.len() {
                if output.len() != expected_bytes {
                    return Err(error(
                        ErrorKind::InvalidStructure,
                        source.at,
                        "R21 output length",
                    ));
                }
                return Ok(output);
            }
            opcode = source.byte()?;
            if opcode >> 4 == 0 {
                length = source.literal_length(opcode)?;
                break;
            }
            if opcode >> 4 == 15 {
                opcode &= 15;
            }
        }
    }
    if output.len() != expected_bytes {
        return Err(error(
            ErrorKind::InvalidStructure,
            source.at,
            "R21 output length",
        ));
    }
    Ok(output)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn literal_permutation_overlap_and_limits() {
        assert_eq!(
            decompress(&[0x20, 0, 0, 3, 1, 2, 3], 3, 3).unwrap(),
            [3, 2, 1]
        );
        let mut bytes = vec![0x0f, 9];
        bytes.extend(0..32);
        assert_eq!(
            decompress(&bytes, 32, 32).unwrap(),
            (24..32)
                .chain(16..24)
                .chain(8..16)
                .chain(0..8)
                .collect::<Vec<u8>>()
        );
        let bytes = [0x20, 0, 0, 2, 0, 0x70, 0x60, 3, 1, 0x24, 0x80];
        assert_eq!(
            decompress(&bytes, 11, 11).unwrap(),
            [0x70, 0, 0, 0, 0, 0, 0, 0, 0x80, 0x24, 1]
        );
        for (instruction, total) in [
            (&[0, 0, 0][..], 20),
            (&[0x10, 0, 0][..], 4),
            (&[0x28, 0, 0, 0, 0][..], 257),
        ] {
            let mut bytes = vec![0x20, 0, 0, 1, 65];
            bytes.extend_from_slice(instruction);
            assert_eq!(decompress(&bytes, total, total).unwrap(), vec![65; total]);
        }
        assert!(decompress(&[0], 100, 99).is_err());
        assert!(decompress(&[0x20, 0, 0, 1, 65, 0x40, 0xf8], 5, 5).is_err());
        assert!(decompress(&bytes[..10], 11, 11).is_err());
    }
    #[test]
    #[ignore = "requires pinned R2007 public Line fixture"]
    fn real_r2007_file_header_decompresses_to_documented_fields() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let file = std::fs::read(std::path::Path::new(&dir).join("Line-2007.dwg")).unwrap();
        let raw = crate::r2007_ecc::decode_interleaved(
            &file[0x80..0x80 + 765],
            3,
            crate::r2007_ecc::ReedSolomonKind::System,
            717,
        )
        .unwrap();
        let n = i32::from_le_bytes(raw[24..28].try_into().unwrap()) as usize;
        let header = decompress(&raw[32..32 + n], 0x110, 0x110).unwrap();
        assert_eq!(u64::from_le_bytes(header[..8].try_into().unwrap()), 0x70);
        assert_eq!(
            u64::from_le_bytes(header[8..16].try_into().unwrap()),
            file.len() as u64
        );
        assert_eq!(
            u64::from_le_bytes(header[0xe8..0xf0].try_into().unwrap()),
            0x60100
        );
    }
}
