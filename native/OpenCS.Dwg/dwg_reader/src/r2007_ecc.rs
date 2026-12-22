//! ODA5.4.1 section5.13 pp.65-66: RS(255,239)/RS(255,251), interleaving.
//! Own finite-field polynomial arithmetic and syndrome verification, no tables
//! or external encoder/decoder implementation. No damaged-byte correction.
//! Public R2007 header confirms three system blocks and roots alpha^1..alpha^16
//! with low-index coefficients first. This component does not enable DWG2007.
use crate::{Error, ErrorKind, Result};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ReedSolomonKind {
    System,
    Data,
}
impl ReedSolomonKind {
    fn parameters(self) -> (usize, u16) {
        match self {
            Self::System => (239, 0x169),
            Self::Data => (251, 0x11d),
        }
    }
}
fn product(mut a: u8, mut b: u8, polynomial: u16) -> u8 {
    let mut sum = 0;
    for _ in 0..8 {
        if b & 1 != 0 {
            sum ^= a;
        }
        b >>= 1;
        let carry = a & 0x80 != 0;
        a = a.wrapping_shl(1);
        if carry {
            a ^= polynomial as u8;
        }
    }
    sum
}

/// Deinterleave exact 255-byte codewords and verify all parity syndromes.
/// Any damaged codeword is rejected; error correction is deliberately absent.
/// Input is only the RS region, excluding page filler/check-data bytes.
pub fn decode_interleaved(
    encoded: &[u8],
    blocks: usize,
    kind: ReedSolomonKind,
    max_decoded_bytes: usize,
) -> Result<Vec<u8>> {
    decode(encoded, blocks, kind, max_decoded_bytes, true)
}
/// Section5.13.1: all data blocks precede all parity blocks.
pub fn decode_non_interleaved(
    encoded: &[u8],
    blocks: usize,
    kind: ReedSolomonKind,
    max_decoded_bytes: usize,
) -> Result<Vec<u8>> {
    decode(encoded, blocks, kind, max_decoded_bytes, false)
}
fn decode(
    encoded: &[u8],
    blocks: usize,
    kind: ReedSolomonKind,
    max_decoded_bytes: usize,
    interleaved: bool,
) -> Result<Vec<u8>> {
    let (data_count, polynomial) = kind.parameters();
    let encoded_count = blocks
        .checked_mul(255)
        .ok_or_else(|| Error::new(ErrorKind::LimitExceeded, 0, "RS encoded length"))?;
    let decoded_count = blocks
        .checked_mul(data_count)
        .ok_or_else(|| Error::new(ErrorKind::LimitExceeded, 0, "RS decoded length"))?;
    if blocks == 0 || encoded.len() != encoded_count {
        return Err(Error::new(
            ErrorKind::InvalidStructure,
            0,
            "RS exact block count",
        ));
    }
    if decoded_count > max_decoded_bytes {
        return Err(Error::new(ErrorKind::LimitExceeded, 0, "RS output budget"));
    }
    let index = |block: usize, coefficient: usize| {
        if interleaved {
            coefficient * blocks + block
        } else if coefficient < data_count {
            block * data_count + coefficient
        } else {
            decoded_count + block * (255 - data_count) + coefficient - data_count
        }
    };
    let mut output = Vec::new();
    output
        .try_reserve_exact(decoded_count)
        .map_err(|_| Error::new(ErrorKind::LimitExceeded, 0, "RS output allocation"))?;
    for block in 0..blocks {
        let mut root = 2;
        for _ in 0..255 - data_count {
            let mut value = 0;
            for coefficient in (0..255).rev() {
                value = product(value, root, polynomial) ^ encoded[index(block, coefficient)];
            }
            if value != 0 {
                return Err(Error::new(
                    ErrorKind::InvalidChecksum,
                    block,
                    "RS codeword syndrome",
                ));
            }
            root = product(root, 2, polynomial);
        }
        for coefficient in 0..data_count {
            output.push(encoded[index(block, coefficient)]);
        }
    }
    Ok(output)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn fields_are_primitive_and_lengths_are_bounded() {
        for polynomial in [0x169, 0x11d] {
            let mut seen = [false; 256];
            let mut a = 1;
            for _ in 0..255 {
                assert!(!seen[usize::from(a)]);
                seen[usize::from(a)] = true;
                a = product(a, 2, polynomial);
            }
            assert_eq!(a, 1);
            assert!(!seen[0]);
        }
        assert!(decode_interleaved(&[], 0, ReedSolomonKind::System, 1024).is_err());
        assert!(decode_interleaved(&[], usize::MAX, ReedSolomonKind::Data, usize::MAX).is_err());
        assert_eq!(
            decode_interleaved(&[0; 255], 1, ReedSolomonKind::Data, 250)
                .unwrap_err()
                .kind,
            ErrorKind::LimitExceeded
        );
        assert_eq!(
            decode_interleaved(&[0; 255], 1, ReedSolomonKind::Data, 251).unwrap(),
            vec![0; 251]
        );
    }
    #[test]
    #[ignore = "requires pinned R2007 public Line fixture"]
    fn real_r2007_header_parity_and_corruption_are_checked() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let file = std::fs::read(std::path::Path::new(&dir).join("Line-2007.dwg")).unwrap();
        let encoded = &file[0x80..0x80 + 3 * 255];
        let data = decode_interleaved(encoded, 3, ReedSolomonKind::System, 717).unwrap();
        assert_eq!(data.len(), 717);
        assert_eq!(
            &data[..8],
            &[0x56, 0x89, 0xf2, 0x38, 0x2b, 0x0c, 0x73, 0xc0]
        );
        assert_eq!(i32::from_le_bytes(data[24..28].try_into().unwrap()), 163);
        for at in [0, 1, 3, 64, 238 * 3, 764] {
            let mut bad = encoded.to_vec();
            bad[at] ^= 1;
            assert_eq!(
                decode_interleaved(&bad, 3, ReedSolomonKind::System, 717)
                    .unwrap_err()
                    .kind,
                ErrorKind::InvalidChecksum
            );
        }
        assert!(decode_interleaved(&encoded[..764], 3, ReedSolomonKind::System, 717).is_err());
        assert!(crate::read(&file, &crate::Limits::default()).is_err());
        assert!(crate::open_modern_container(&file, &crate::Limits::default()).is_err());
    }
}
