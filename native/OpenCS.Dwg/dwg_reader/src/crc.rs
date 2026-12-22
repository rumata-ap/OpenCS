//! ODA 5.4.1 §2.14.1 pp.15–16; reflected polynomial 0xA001.
//! Own bitwise calculation, without the specification's sample C/lookup table.
//! Verified by standard CRC-16/ARC vector and actual file/map/object checksums.

pub(crate) fn crc16(bytes: &[u8], seed: u16) -> u16 {
    let mut crc = seed;
    for byte in bytes {
        crc ^= u16::from(*byte);
        for _ in 0..8 {
            crc = (crc >> 1) ^ if crc & 1 != 0 { 0xa001 } else { 0 };
        }
    }
    crc
}

/// ODA §2.14.2 pp.16–18: standard reflected IEEE CRC-32.
pub(crate) fn crc32(bytes: &[u8]) -> u32 {
    let mut crc = !0u32;
    for byte in bytes {
        crc ^= u32::from(*byte);
        for _ in 0..8 {
            crc = (crc >> 1) ^ if crc & 1 != 0 { 0xedb88320 } else { 0 };
        }
    }
    !crc
}

/// ODA §4.2 p.25: Adler-style modulo-65521 sums with explicit seed.
/// Independent per-byte modular calculation, without the PDF pseudocode loop.
pub(crate) fn page_checksum(bytes: &[u8], seed: u32) -> u32 {
    let (mut a, mut b) = (seed & 0xffff, seed >> 16);
    for byte in bytes {
        a = (a + u32::from(*byte)) % 65521;
        b = (b + a) % 65521;
    }
    (b << 16) | a
}

#[cfg(test)]
mod tests {
    #[test]
    fn arc_check_value() {
        assert_eq!(super::crc16(b"123456789", 0), 0xbb3d);
    }
    #[test]
    fn ieee_and_adler_check_values() {
        assert_eq!(super::crc32(b"123456789"), 0xcbf43926);
        assert_eq!(super::page_checksum(b"Wikipedia", 1), 0x11e60398);
    }
}
