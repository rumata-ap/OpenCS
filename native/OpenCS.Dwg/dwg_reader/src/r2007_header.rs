//! ODA5.4.1 sections5.2 pp.36-39,5.2.1.2-6 pp.47-48.
//! Own bounded R2007 file-header framing: RS integrity + compressed/decompressed
//! CRC64 + R21 LZ. This is metadata only, not a DWG2007 drawing reader.
use crate::r2000::slice;
use crate::r2007_crc::{normal, seed_two};
use crate::r2007_ecc::{decode_interleaved, ReedSolomonKind};
use crate::{detect_version, Error, ErrorKind, Limits, Result, Version};

#[derive(Clone, Debug, PartialEq)]
pub struct R2007FileHeader {
    pub file_size: u64,
    pub page_map_offset: u64,
    pub page_map_id: u64,
    pub page_map_compressed: u64,
    pub page_map_uncompressed: u64,
    pub page_map_factor: u64,
    pub page_map_seed: u64,
    pub page_map_crc_compressed: u64,
    pub page_map_crc_uncompressed: u64,
    pub section_map_id: u64,
    pub section_map_compressed: u64,
    pub section_map_uncompressed: u64,
    pub section_map_factor: u64,
    pub section_map_seed: u64,
    pub section_map_crc_compressed: u64,
    pub section_map_crc_uncompressed: u64,
    pub sections: u64,
    pub pages: u64,
    pub max_page_id: u64,
    pub crc_seed: u64,
}
fn u64_at(data: &[u8], at: usize) -> Result<u64> {
    Ok(u64::from_le_bytes(slice(data, at, 8)?.try_into().map_err(
        |_| Error::new(ErrorKind::UnexpectedEof, at, "R21 header integer"),
    )?))
}
fn decode(raw: &[u8], limits: &Limits) -> Result<Vec<u8>> {
    let length = u64_at(raw, 24)? as i64;
    let count = usize::try_from(length.unsigned_abs())
        .map_err(|_| Error::new(ErrorKind::LimitExceeded, 24, "R21 encoded header size"))?;
    let payload = slice(raw, 32, count)?;
    if normal(payload, seed_two(0, count)) != u64_at(raw, 16)? {
        return Err(Error::new(
            ErrorKind::InvalidChecksum,
            16,
            "R21 compressed header CRC64",
        ));
    }
    let mut header = if length < 0 {
        payload.to_vec()
    } else {
        crate::r2007_lz::decompress(payload, 0x110, limits.max_section_bytes)?
    };
    if header.len() != 0x110 {
        return Err(Error::new(
            ErrorKind::InvalidStructure,
            32,
            "R21 decoded header size",
        ));
    }
    let expected = u64_at(&header, 0x108)?;
    header[0x108..0x110].fill(0);
    let actual = normal(&header, seed_two(0, header.len()));
    header[0x108..0x110].copy_from_slice(&expected.to_le_bytes());
    if actual != expected {
        return Err(Error::new(
            ErrorKind::InvalidChecksum,
            0x108,
            "R21 decoded header CRC64",
        ));
    }
    Ok(header)
}

/// Inspect verified R2007 file-header metadata. The separate R2007 container and
/// modern primitive reader build on this; damaged RS blocks are rejected.
pub fn read_file_header(bytes: &[u8], limits: &Limits) -> Result<R2007FileHeader> {
    if bytes.len() > limits.max_file_bytes {
        return Err(Error::new(ErrorKind::LimitExceeded, 0, "R21 file size"));
    }
    if detect_version(bytes)? != Version::R2007 {
        return Err(Error::new(
            ErrorKind::UnsupportedVersion,
            0,
            "R21 file header requires AC1021",
        ));
    }
    let security = u32::from_le_bytes(
        slice(bytes, 0x18, 4)?
            .try_into()
            .map_err(|_| Error::new(ErrorKind::UnexpectedEof, 0x18, "R21 security field"))?,
    );
    if security & 3 != 0 {
        return Err(Error::new(
            ErrorKind::UnsupportedFeature,
            0x18,
            "R21 encrypted file",
        ));
    }
    slice(bytes, 0x80, 0x400)?;
    let raw = decode_interleaved(
        slice(bytes, 0x80, 765)?,
        3,
        ReedSolomonKind::System,
        limits.max_section_bytes,
    )?;
    let data = decode(&raw, limits)?;
    if u64_at(&data, 0)? != 0x70 || u64_at(&data, 0xe8)? != 0x60100 {
        return Err(Error::new(
            ErrorKind::InvalidStructure,
            0x80,
            "R21 header constants",
        ));
    }
    let header = R2007FileHeader {
        file_size: u64_at(&data, 8)?,
        page_map_offset: u64_at(&data, 0x38)?,
        page_map_id: u64_at(&data, 0x40)?,
        page_map_compressed: u64_at(&data, 0x50)?,
        page_map_uncompressed: u64_at(&data, 0x58)?,
        page_map_factor: u64_at(&data, 0x18)?,
        page_map_seed: u64_at(&data, 0x20)?,
        page_map_crc_compressed: u64_at(&data, 0x10)?,
        page_map_crc_uncompressed: u64_at(&data, 0x80)?,
        section_map_id: u64_at(&data, 0xc0)?,
        section_map_compressed: u64_at(&data, 0xb0)?,
        section_map_uncompressed: u64_at(&data, 0xc8)?,
        section_map_factor: u64_at(&data, 0xd8)?,
        section_map_seed: u64_at(&data, 0xe0)?,
        section_map_crc_compressed: u64_at(&data, 0xd0)?,
        section_map_crc_uncompressed: u64_at(&data, 0xa8)?,
        sections: u64_at(&data, 0xa0)?,
        pages: u64_at(&data, 0x60)?,
        max_page_id: u64_at(&data, 0x68)?,
        crc_seed: u64_at(&data, 0xf0)?,
    };
    if header.file_size != bytes.len() as u64 {
        return Err(Error::new(
            ErrorKind::InvalidStructure,
            0x80,
            "R21 declared file size",
        ));
    }
    if header.pages > limits.max_pages as u64
        || header.max_page_id > limits.max_pages as u64
        || header.sections > limits.max_sections as u64
        || header.page_map_uncompressed > limits.max_section_bytes as u64
        || header.section_map_uncompressed > limits.max_section_bytes as u64
    {
        return Err(Error::new(
            ErrorKind::LimitExceeded,
            0x80,
            "R21 header limits",
        ));
    }
    Ok(header)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    #[ignore = "requires pinned R2007 public Line fixture"]
    fn real_header_crc64_metadata_and_faults() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let bytes = std::fs::read(std::path::Path::new(&dir).join("Line-2007.dwg")).unwrap();
        let h = read_file_header(&bytes, &Limits::default()).unwrap();
        assert_eq!(h.file_size, 74880);
        assert_eq!(
            (h.pages, h.sections, h.page_map_id, h.section_map_id),
            (20, 14, 23, 19)
        );
        let mut raw =
            decode_interleaved(&bytes[0x80..0x80 + 765], 3, ReedSolomonKind::System, 717).unwrap();
        raw[40] ^= 1;
        assert_eq!(
            decode(&raw, &Limits::default()).unwrap_err().kind,
            ErrorKind::InvalidChecksum
        );
        let small = Limits {
            max_pages: 1,
            ..Limits::default()
        };
        assert_eq!(
            read_file_header(&bytes, &small).unwrap_err().kind,
            ErrorKind::LimitExceeded
        );
        for end in [0, 5, 127, 128, 1024] {
            assert!(read_file_header(&bytes[..end], &Limits::default()).is_err());
        }
    }
}
