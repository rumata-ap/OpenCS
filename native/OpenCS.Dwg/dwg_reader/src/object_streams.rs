//! ODA 5.4.1 TU p.6, section20.1 pp.100-101: modern object string stream.
//! Sizes are bits (the prose's "16 bytes" is a units typo). No fallback seeking.
//! Verified on modern LAYER names against the independently published DXF.
use crate::bits::BitReader;
use crate::{ErrorKind, Result};

pub(crate) fn split<'a>(reader: &BitReader<'a>, end: usize) -> Result<(usize, BitReader<'a>)> {
    let flag = end
        .checked_sub(1)
        .ok_or_else(|| reader.error(ErrorKind::InvalidStructure, "empty string flag"))?;
    let mut tail = reader.clone();
    tail.seek(flag)?;
    if !tail.bit()? {
        let mut strings = reader.clone();
        strings.seek(flag)?;
        strings.restrict(flag)?;
        return Ok((flag, strings));
    }
    let mut size_at = flag
        .checked_sub(16)
        .ok_or_else(|| reader.error(ErrorKind::InvalidStructure, "string size field"))?;
    tail.seek(size_at)?;
    let low = tail.u16_le()?;
    let mut size = usize::from(low & 0x7fff);
    if low & 0x8000 != 0 {
        size_at = size_at
            .checked_sub(16)
            .ok_or_else(|| reader.error(ErrorKind::InvalidStructure, "string high size field"))?;
        tail.seek(size_at)?;
        size |= usize::from(tail.u16_le()?) << 15;
    }
    let start = size_at
        .checked_sub(size)
        .ok_or_else(|| reader.error(ErrorKind::InvalidStructure, "string stream exceeds object"))?;
    if start < reader.position() {
        return Err(reader.error(
            ErrorKind::InvalidStructure,
            "string stream overlaps object prefix",
        ));
    }
    let mut strings = reader.clone();
    strings.restrict(size_at)?;
    strings.seek(start)?;
    Ok((start, strings))
}

pub(crate) fn unicode(reader: &mut BitReader<'_>) -> Result<String> {
    let count = usize::from(reader.bit_short()?);
    if count > reader.remaining() / 16 {
        return Err(reader.error(ErrorKind::UnexpectedEof, "Unicode string length"));
    }
    let mut units = Vec::new();
    units
        .try_reserve_exact(count)
        .map_err(|_| reader.error(ErrorKind::LimitExceeded, "Unicode units allocation"))?;
    for _ in 0..count {
        units.push(reader.u16_le()?);
    }
    if units.last() == Some(&0) {
        units.pop();
    }
    String::from_utf16(&units)
        .map_err(|_| reader.error(ErrorKind::InvalidEncoding, "invalid UTF-16 string"))
}

#[cfg(test)]
mod tests {
    use super::*;
    fn encoded(units: &[u16]) -> Vec<u8> {
        let mut bits = vec![false, false];
        for b in (units.len() as u16)
            .to_le_bytes()
            .into_iter()
            .chain(units.iter().flat_map(|v| v.to_le_bytes()))
        {
            for i in (0..8).rev() {
                bits.push(b >> i & 1 != 0);
            }
        }
        let mut out = vec![0; bits.len().div_ceil(8)];
        for (i, b) in bits.into_iter().enumerate() {
            if b {
                out[i / 8] |= 1 << (7 - i % 8);
            }
        }
        out
    }
    #[test]
    fn strict_unicode_surrogates_and_bounded_lengths() {
        for text in ["Стены_Ёж", "Блок1", "A😀Z", ""] {
            let data = encoded(&text.encode_utf16().collect::<Vec<_>>());
            assert_eq!(unicode(&mut BitReader::new(&data).unwrap()).unwrap(), text);
        }
        for units in [vec![0xd800], vec![0xdc00], vec![0xd800, 65]] {
            let data = encoded(&units);
            assert_eq!(
                unicode(&mut BitReader::new(&data).unwrap())
                    .unwrap_err()
                    .kind,
                ErrorKind::InvalidEncoding
            );
        }
        let data = encoded(&[65]);
        assert_eq!(
            unicode(&mut BitReader::new(&data[..2]).unwrap())
                .unwrap_err()
                .kind,
            ErrorKind::UnexpectedEof
        );
        for end in [0, 1, 8, 16, 24, 100] {
            let data = [0xff; 4];
            assert!(split(&BitReader::new(&data).unwrap(), end).is_err());
        }
    }
}
