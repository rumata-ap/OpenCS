//! ODA5.4.1 section5.12 pp.61-65: DWG R21 CRC64 flavors and seed mixing.
//! Own bitwise polynomial evaluation (no copied CRC table/function). Polynomial
//! constants are format facts. Input ordering reverses16-bit words in8/4-byte
//! groups. Verified on real compressed/decompressed header checksums.
pub fn seed_one(seed: u64, length: usize) -> u64 {
    let value = seed
        .wrapping_add(length as u64)
        .wrapping_mul(0x343fd)
        .wrapping_add(0x269ec3);
    !(value
        | value
            .wrapping_mul(0x343fd_u64 << 32)
            .wrapping_add(0x269ec3_u64 << 32))
}
/// Section5.11: the10 seed bits occupy positions59,53,...,5 of the
/// encoded64-bit word. Other bits are random padding and must be ignored.
pub fn decode_seed(encoded: u64) -> u16 {
    (0..10).fold(0_u16, |value, i| {
        value | ((((encoded >> (59 - 6 * i)) & 1) as u16) << i)
    })
}
pub fn seed_two(seed: u64, length: usize) -> u64 {
    let value = seed
        .wrapping_add(length as u64)
        .wrapping_mul(0x343fd)
        .wrapping_add(0x269ec3);
    !value
        .wrapping_mul((1_u64 << 32) + 0x343fd)
        .wrapping_add((length as u64).wrapping_add(0x269ec3))
}
pub(crate) fn ordered(data: &[u8], mut byte: impl FnMut(u8)) {
    let mut chunks = data.chunks_exact(8);
    for block in &mut chunks {
        for pair in block.chunks_exact(2).rev() {
            byte(pair[0]);
            byte(pair[1]);
        }
    }
    let rest = chunks.remainder();
    if rest.len() >= 4 {
        for i in [2, 3, 0, 1] {
            byte(rest[i]);
        }
        for b in &rest[4..] {
            byte(*b);
        }
    } else {
        for b in rest {
            byte(*b);
        }
    }
}
/// Section5.4.1: Adler-style checksum with DWG seed and word ordering.
pub fn page_checksum(seed: u64, data: &[u8]) -> u32 {
    let value = seed
        .wrapping_add(data.len() as u64)
        .wrapping_mul(0x343fd)
        .wrapping_add(0x269ec3);
    let mut a = (value & 0xffff) as u32;
    let mut b = ((value >> 16) & 0xffff) as u32;
    ordered(data, |byte| {
        a = (a + u32::from(byte)) % 65521;
        b = (b + a) % 65521;
    });
    (b << 16) | (a & 0xffff)
}
pub fn normal(data: &[u8], mut seed: u64) -> u64 {
    ordered(data, |b| {
        seed ^= u64::from(b) << 56;
        for _ in 0..8 {
            let high = seed >> 63 != 0;
            seed = seed.wrapping_shl(1);
            if high {
                seed ^= 0x42f0e1eba9ea3693;
            }
        }
    });
    !seed
}
pub fn mirrored(data: &[u8], mut seed: u64) -> u64 {
    ordered(data, |b| {
        seed ^= u64::from(b);
        for _ in 0..8 {
            let low = seed & 1 != 0;
            seed >>= 1;
            if low {
                seed ^= 0x95ac9329ac4bc9b5;
            }
        }
    });
    seed
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn one_byte_polynomials_match_documented_table_entries() {
        assert_eq!(!normal(&[1], 0), 0x42f0e1eba9ea3693);
        assert_eq!(mirrored(&[1], 0), 0x7ad870c830358979);
        assert_ne!(seed_one(0, 163), seed_two(0, 163));
        for i in 0..10 {
            assert_eq!(decode_seed(1_u64 << (59 - 6 * i)), 1 << i);
        }
        assert_eq!(decode_seed(0x05da440015319688), 0);
    }
}
