//! ODA 5.4.1 §§4.1–4.6 pp.22–31 and §§6–8 pp.67–69.
//! Own R2004-family header/page/section container, separate from geometry.
//! AC1021/R2007 has a distinct container and is explicitly not decoded here.
use crate::crc::{crc32, page_checksum};
use crate::error::{Error, ErrorKind, Limits, Result};
use crate::r2000::slice;
use crate::{detect_version, Version};
use std::collections::BTreeMap;

fn error(kind: ErrorKind, at: usize, context: &'static str) -> Error {
    Error::new(kind, at, context)
}
fn u32_at(bytes: &[u8], at: usize) -> Result<u32> {
    let b = slice(bytes, at, 4)?;
    Ok(u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
}
fn u64_at(bytes: &[u8], at: usize) -> Result<u64> {
    let b = slice(bytes, at, 8)?;
    Ok(u64::from_le_bytes([
        b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7],
    ]))
}
fn address(value: u64, at: usize) -> Result<usize> {
    usize::try_from(value).map_err(|_| {
        error(
            ErrorKind::LimitExceeded,
            at,
            "address exceeds target pointer size",
        )
    })
}

#[derive(Clone, Debug)]
pub struct ModernPageRef {
    pub number: i32,
    pub stored_bytes: usize,
    pub logical_offset: usize,
}
#[derive(Clone, Debug)]
pub struct ModernSection {
    pub name: String,
    pub size: usize,
    pub page_size: usize,
    pub compressed: bool,
    pub encryption: u32,
    pub id: u32,
    pub pages: Vec<ModernPageRef>,
}
#[derive(Clone, Copy, Debug)]
struct PhysicalPage {
    offset: usize,
    size: usize,
}
#[derive(Debug)]
pub struct ModernContainer<'a> {
    bytes: &'a [u8],
    pub version: Version,
    pub sections: Vec<ModernSection>,
    pages: BTreeMap<i32, PhysicalPage>,
    limits: Limits,
}

fn allocate(count: usize, at: usize) -> Result<Vec<u8>> {
    let mut data = Vec::new();
    data.try_reserve_exact(count)
        .map_err(|_| error(ErrorKind::LimitExceeded, at, "section allocation"))?;
    data.resize(count, 0);
    Ok(data)
}

fn system_page(bytes: &[u8], at: usize, expected_type: u32, limits: &Limits) -> Result<Vec<u8>> {
    let raw = slice(bytes, at, 20)?;
    if u32_at(raw, 0)? != expected_type {
        return Err(error(ErrorKind::InvalidStructure, at, "system page type"));
    }
    let size = u32_at(raw, 4)? as usize;
    let stored = u32_at(raw, 8)? as usize;
    let compression = u32_at(raw, 12)?;
    if size > limits.max_section_bytes {
        return Err(error(
            ErrorKind::LimitExceeded,
            at,
            "system page decompression budget",
        ));
    }
    let payload = slice(bytes, at + 20, stored)?;
    let mut header = [0u8; 20];
    header.copy_from_slice(raw);
    header[16..20].fill(0);
    let checksum = page_checksum(payload, page_checksum(&header, 0));
    if checksum != u32_at(raw, 16)? {
        return Err(error(
            ErrorKind::InvalidChecksum,
            at,
            "system page checksum",
        ));
    }
    let data = match compression {
        2 => crate::r2004_lz::decompress(payload, size).map_err(|mut e| {
            e.offset = e.offset.saturating_add(at + 20);
            e
        })?,
        1 => {
            if stored != size {
                return Err(error(
                    ErrorKind::InvalidStructure,
                    at,
                    "uncompressed system page size",
                ));
            }
            payload.to_vec()
        }
        _ => {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                at,
                "system page compression",
            ))
        }
    };
    if data.len() != size {
        return Err(error(
            ErrorKind::InvalidStructure,
            at,
            "system page decompressed size",
        ));
    }
    Ok(data)
}

/// Open the container only. This does not claim entity or unit support for these
/// versions. `read` remains separately gated to supported geometry versions.
pub fn open_modern_container<'a>(bytes: &'a [u8], limits: &Limits) -> Result<ModernContainer<'a>> {
    if bytes.len() > limits.max_file_bytes {
        return Err(error(ErrorKind::LimitExceeded, 0, "input file size"));
    }
    let version = detect_version(bytes)?;
    if !matches!(
        version,
        Version::R2004 | Version::R2010 | Version::R2013 | Version::R2018
    ) {
        return Err(error(
            ErrorKind::UnsupportedVersion,
            0,
            "container requires R2004/R2010/R2013/R2018",
        ));
    }
    if u32_at(bytes, 0x18)? & 3 != 0 {
        return Err(error(
            ErrorKind::UnsupportedFeature,
            0x18,
            "password-encrypted DWG sections",
        ));
    }
    let encrypted = slice(bytes, 0x80, 108)?;
    let mut header = [0u8; 108];
    let mut state = 1u32;
    for (dst, src) in header.iter_mut().zip(encrypted) {
        state = state.wrapping_mul(214013).wrapping_add(2531011);
        *dst = *src ^ ((state >> 16) as u8);
    }
    if &header[..12] != b"AcFssFcAJMB\0" || u32_at(&header, 0x10)? != 108 {
        return Err(error(
            ErrorKind::InvalidStructure,
            0x80,
            "R2004-family header identity",
        ));
    }
    let stored_crc = u32_at(&header, 0x68)?;
    header[0x68..].fill(0);
    if crc32(&header) != stored_crc {
        return Err(error(
            ErrorKind::InvalidChecksum,
            0x80,
            "R2004-family file header CRC",
        ));
    }
    let map_at = address(
        u64_at(&header, 0x54)?.checked_add(0x100).ok_or_else(|| {
            error(
                ErrorKind::InvalidStructure,
                0xd4,
                "page-map address overflow",
            )
        })?,
        0xd4,
    )?;
    let map_id = u32_at(&header, 0x50)? as i32;
    let sections_id = u32_at(&header, 0x5c)? as i32;
    let page_data = system_page(bytes, map_at, 0x41630e3b, limits)?;
    let mut pages = BTreeMap::new();
    let mut pos = 0usize;
    let mut physical = 0x100usize;
    let mut entries = 0usize;
    while pos < page_data.len() {
        if entries >= limits.max_pages {
            return Err(error(
                ErrorKind::LimitExceeded,
                map_at,
                "physical page count",
            ));
        }
        entries += 1;
        let number = u32_at(&page_data, pos)? as i32;
        let size = u32_at(&page_data, pos + 4)? as usize;
        pos += 8;
        if number == 0 {
            return Err(error(
                ErrorKind::InvalidStructure,
                map_at,
                "zero page number",
            ));
        }
        // A public AC1018 file reserves a larger final page-map allocation
        // than is physically written before the second header/EOF. The map
        // header+payload were fully bounded/checksummed above; padding is not
        // payload. Other physical page extents remain bounded in the input.
        if number == map_id && physical == map_at {
            slice(bytes, physical, 20)?;
        } else {
            slice(bytes, physical, size)?;
        }
        if number < 0 {
            slice(&page_data, pos, 16)?;
            pos += 16;
        } else {
            if size < 20
                || pages
                    .insert(
                        number,
                        PhysicalPage {
                            offset: physical,
                            size,
                        },
                    )
                    .is_some()
            {
                return Err(error(
                    ErrorKind::InvalidStructure,
                    physical,
                    "duplicate or undersized physical page",
                ));
            }
        }
        physical = physical.checked_add(size).ok_or_else(|| {
            error(
                ErrorKind::InvalidStructure,
                map_at,
                "physical page extent overflow",
            )
        })?;
    }
    if pages.get(&map_id).is_none_or(|p| p.offset != map_at) {
        return Err(error(
            ErrorKind::InvalidStructure,
            map_at,
            "page-map self reference",
        ));
    }
    let section_page = pages.get(&sections_id).ok_or_else(|| {
        error(
            ErrorKind::InvalidStructure,
            map_at,
            "section map page missing",
        )
    })?;
    let section_data = system_page(bytes, section_page.offset, 0x4163003b, limits)?;
    let count = u32_at(&section_data, 0)? as usize;
    if count > limits.max_sections {
        return Err(error(
            ErrorKind::LimitExceeded,
            section_page.offset,
            "section description count",
        ));
    }
    slice(&section_data, 0, 20)?;
    let mut pos = 20usize;
    let mut sections = Vec::new();
    let mut logical_total = 0usize;
    let mut page_refs = 0usize;
    for _ in 0..count {
        let desc = slice(&section_data, pos, 96)?;
        pos += 96;
        let size = address(u64_at(desc, 0)?, section_page.offset)?;
        let page_count = u32_at(desc, 8)? as usize;
        let page_size = u32_at(desc, 12)? as usize;
        logical_total = logical_total.checked_add(size).ok_or_else(|| {
            error(
                ErrorKind::LimitExceeded,
                section_page.offset,
                "logical section total overflow",
            )
        })?;
        page_refs = page_refs.checked_add(page_count).ok_or_else(|| {
            error(
                ErrorKind::LimitExceeded,
                section_page.offset,
                "page reference count overflow",
            )
        })?;
        if size > limits.max_section_bytes
            || logical_total > limits.max_total_section_bytes
            || page_refs > limits.max_pages
            || page_size > limits.max_section_bytes
        {
            return Err(error(
                ErrorKind::LimitExceeded,
                section_page.offset,
                "section/page allocation budget",
            ));
        }
        if page_size == 0 && size != 0 {
            return Err(error(
                ErrorKind::InvalidStructure,
                section_page.offset,
                "zero section page size",
            ));
        }
        let compression = u32_at(desc, 20)?;
        if compression != 1 && compression != 2 {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                section_page.offset,
                "data section compression",
            ));
        }
        let name_bytes = &desc[32..96];
        let end = name_bytes.iter().position(|b| *b == 0).unwrap_or(64);
        let name = std::str::from_utf8(&name_bytes[..end])
            .map_err(|_| {
                error(
                    ErrorKind::InvalidEncoding,
                    section_page.offset,
                    "section name encoding",
                )
            })?
            .to_owned();
        if sections.iter().any(|s: &ModernSection| s.name == name) {
            return Err(error(
                ErrorKind::InvalidStructure,
                section_page.offset,
                "duplicate section name",
            ));
        }
        let required = page_count.checked_mul(16).ok_or_else(|| {
            error(
                ErrorKind::LimitExceeded,
                section_page.offset,
                "section page array",
            )
        })?;
        slice(&section_data, pos, required)?;
        let mut refs = Vec::new();
        refs.try_reserve_exact(page_count).map_err(|_| {
            error(
                ErrorKind::LimitExceeded,
                section_page.offset,
                "page reference allocation",
            )
        })?;
        let mut end_of_previous = 0usize;
        for _ in 0..page_count {
            let raw = slice(&section_data, pos, 16)?;
            pos += 16;
            let number = u32_at(raw, 0)? as i32;
            let stored_bytes = u32_at(raw, 4)? as usize;
            let offset = address(u64_at(raw, 8)?, section_page.offset)?;
            if page_size == 0
                || offset % page_size != 0
                || offset < end_of_previous
                || offset >= size
                || !pages.contains_key(&number)
            {
                return Err(error(
                    ErrorKind::InvalidStructure,
                    section_page.offset,
                    "section page order/address/reference",
                ));
            }
            end_of_previous = offset.checked_add(page_size).ok_or_else(|| {
                error(
                    ErrorKind::InvalidStructure,
                    section_page.offset,
                    "logical page end overflow",
                )
            })?;
            refs.push(ModernPageRef {
                number,
                stored_bytes,
                logical_offset: offset,
            });
        }
        sections.push(ModernSection {
            name,
            size,
            page_size,
            compressed: compression == 2,
            encryption: u32_at(desc, 28)?,
            id: u32_at(desc, 24)?,
            pages: refs,
        });
    }
    if pos != section_data.len() {
        return Err(error(
            ErrorKind::InvalidStructure,
            section_page.offset,
            "section map trailing bytes",
        ));
    }
    Ok(ModernContainer {
        bytes,
        version,
        sections,
        pages,
        limits: limits.clone(),
    })
}

impl ModernContainer<'_> {
    pub fn section(&self, name: &str) -> Result<Vec<u8>> {
        let section = self
            .sections
            .iter()
            .find(|s| s.name == name)
            .ok_or_else(|| error(ErrorKind::InvalidStructure, 0, "section name missing"))?;
        if section.encryption == 1 {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                0,
                "encrypted data section",
            ));
        }
        let mut out = allocate(section.size, 0)?;
        for page_ref in &section.pages {
            let page = self
                .pages
                .get(&page_ref.number)
                .ok_or_else(|| error(ErrorKind::InvalidStructure, 0, "physical page missing"))?;
            let raw = slice(self.bytes, page.offset, 32)?;
            let mask = 0x4164536bu32 ^ (page.offset as u32);
            let mut header = [0u8; 32];
            for (i, word) in header.chunks_exact_mut(4).enumerate() {
                word.copy_from_slice(&(u32_at(raw, i * 4)? ^ mask).to_le_bytes());
            }
            let stored = u32_at(&header, 8)? as usize;
            let extent = u32_at(&header, 12)? as usize;
            let offset = address(u64_at(&header, 16)?, page.offset)?;
            if u32_at(&header, 0)? != 0x4163043b
                || u32_at(&header, 4)? != section.id
                || stored != page_ref.stored_bytes
                || offset != page_ref.logical_offset
                || stored > page.size.saturating_sub(32)
                || extent < 32 + stored
                || extent > page.size
            {
                return Err(error(
                    ErrorKind::InvalidStructure,
                    page.offset,
                    "data page header/map disagreement",
                ));
            }
            let payload = slice(self.bytes, page.offset + 32, stored)?;
            let data_checksum = u32_at(&header, 28)?;
            if page_checksum(payload, 0) != data_checksum {
                return Err(error(
                    ErrorKind::InvalidChecksum,
                    page.offset,
                    "data page payload checksum",
                ));
            }
            let expected = u32_at(&header, 24)?;
            header[24..28].fill(0);
            if page_checksum(&header, data_checksum) != expected {
                return Err(error(
                    ErrorKind::InvalidChecksum,
                    page.offset,
                    "data page header checksum",
                ));
            }
            let logical = (section.size - offset).min(section.page_size);
            let data = if section.compressed {
                crate::r2004_lz::decompress(payload, section.page_size).map_err(|mut e| {
                    e.offset = e.offset.saturating_add(page.offset + 32);
                    e
                })?
            } else {
                if stored < section.page_size {
                    return Err(error(
                        ErrorKind::InvalidStructure,
                        page.offset,
                        "uncompressed page padding missing",
                    ));
                }
                payload.to_vec()
            };
            if data.len() < logical {
                return Err(error(
                    ErrorKind::InvalidStructure,
                    page.offset,
                    "decompressed page logical prefix missing",
                ));
            }
            out[offset..offset + logical].copy_from_slice(&data[..logical]);
        }
        if out.len() > self.limits.max_section_bytes {
            return Err(error(ErrorKind::LimitExceeded, 0, "section output size"));
        }
        Ok(out)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn fixture(name: &str) -> Vec<u8> {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        std::fs::read(std::path::Path::new(&dir).join(name)).unwrap()
    }
    #[test]
    #[ignore = "requires pinned modern public DWG fixtures"]
    fn logical_sections_match_independent_oracle_digests() {
        let table = include_str!("../tests/data/modern_sections.tsv");
        let mut checked = 0;
        for case in ["Line-2004", "Line-2010", "Line-2013", "Line-2018"] {
            let bytes = fixture(&format!("{case}.dwg"));
            let container = open_modern_container(&bytes, &Limits::default()).unwrap();
            let mut count = 0;
            for row in table.lines().filter(|r| !r.starts_with('#')) {
                let f: Vec<_> = row.split('\t').collect();
                if f[0] != case {
                    continue;
                }
                let name = if f[1] == "-" { "" } else { f[1] };
                let data = container.section(name).unwrap();
                let size: usize = f[2].parse().unwrap();
                let crc = u32::from_str_radix(f[3], 16).unwrap();
                assert_eq!(data.len(), size, "{case}/{name} size");
                assert_eq!(crate::crc::crc32(&data), crc, "{case}/{name} bytes");
                count += 1;
                checked += 1;
            }
            assert_eq!(count, container.sections.len());
        }
        assert_eq!(checked, 57);
    }
    #[test]
    #[ignore = "requires pinned modern public DWG fixtures"]
    fn modern_container_checks_crc_payloads_and_limits() {
        let bytes = fixture("Line-2018.dwg");
        let valid = open_modern_container(&bytes, &Limits::default()).unwrap();
        let mut bad = bytes.clone();
        bad[0xa4] ^= 1;
        assert_eq!(
            open_modern_container(&bad, &Limits::default())
                .unwrap_err()
                .kind,
            ErrorKind::InvalidChecksum
        );
        let section = valid
            .sections
            .iter()
            .find(|s| s.name == "AcDb:AcDbObjects")
            .unwrap();
        let page = valid.pages[&section.pages[0].number];
        let mut bad = bytes.clone();
        bad[page.offset + 32] ^= 1;
        let container = open_modern_container(&bad, &Limits::default()).unwrap();
        assert_eq!(
            container.section("AcDb:AcDbObjects").unwrap_err().kind,
            ErrorKind::InvalidChecksum
        );
        let limits = Limits {
            max_section_bytes: 1,
            ..Limits::default()
        };
        assert_eq!(
            open_modern_container(&bytes, &limits).unwrap_err().kind,
            ErrorKind::LimitExceeded
        );
        for end in [0, 5, 128, 235, bytes.len() / 2] {
            assert!(open_modern_container(&bytes[..end], &Limits::default()).is_err());
        }
        assert!(open_modern_container(b"AC1021", &Limits::default()).is_err());
    }
}
