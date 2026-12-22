//! ODA5.4.1 sections5.2 pp.39-40,5.3 pp.48-49: R21 system pages/maps.
//! Own RS/repetition/CRC64/LZ pipeline. No geometry support implied by this API.
use crate::r2000::slice;
use crate::r2007_crc::{decode_seed, mirrored, seed_one};
use crate::r2007_ecc::{decode_interleaved, ReedSolomonKind};
use crate::r2007_header::{read_file_header, R2007FileHeader};
use crate::{Error, ErrorKind, Limits, Result};
use std::collections::BTreeMap;

fn error(kind: ErrorKind, at: usize, text: &'static str) -> Error {
    Error::new(kind, at, text)
}
fn address(value: u64) -> Result<usize> {
    usize::try_from(value).map_err(|_| error(ErrorKind::LimitExceeded, 0, "R21 address on target"))
}
struct SystemPage {
    at: usize,
    compressed: u64,
    uncompressed: u64,
    factor: u64,
    seed: u64,
    crc_compressed: u64,
    crc_uncompressed: u64,
}
fn system_page(bytes: &[u8], page: &SystemPage, limits: &Limits) -> Result<Vec<u8>> {
    let count = address(page.compressed)?;
    let decoded = address(page.uncompressed)?;
    let factor = address(page.factor)?;
    if count == 0 || factor == 0 {
        return Err(error(
            ErrorKind::InvalidStructure,
            page.at,
            "R21 empty system page",
        ));
    }
    if decoded > limits.max_section_bytes || count > limits.max_section_bytes {
        return Err(error(
            ErrorKind::LimitExceeded,
            page.at,
            "R21 system page size",
        ));
    }
    let aligned = count
        .checked_add(7)
        .map(|v| v & !7)
        .ok_or_else(|| error(ErrorKind::LimitExceeded, page.at, "R21 page alignment"))?;
    let repeated = aligned
        .checked_mul(factor)
        .ok_or_else(|| error(ErrorKind::LimitExceeded, page.at, "R21 repeated page size"))?;
    let blocks = repeated
        .checked_add(238)
        .ok_or_else(|| error(ErrorKind::LimitExceeded, page.at, "R21 RS block count"))?
        / 239;
    let stored = blocks
        .checked_mul(255)
        .ok_or_else(|| error(ErrorKind::LimitExceeded, page.at, "R21 RS encoded size"))?;
    let data = decode_interleaved(
        slice(bytes, page.at, stored)?,
        blocks,
        ReedSolomonKind::System,
        limits.max_section_bytes,
    )?;
    let payload = &data[..count];
    if mirrored(payload, seed_one(page.seed, count)) != page.crc_compressed {
        return Err(error(
            ErrorKind::InvalidChecksum,
            page.at,
            "R21 system compressed CRC64",
        ));
    }
    for copy in 1..factor {
        if data[copy * aligned..(copy + 1) * aligned] != data[..aligned] {
            return Err(error(
                ErrorKind::InvalidStructure,
                page.at,
                "R21 repeated page copies differ",
            ));
        }
    }
    let out = if count == decoded {
        payload.to_vec()
    } else if count < decoded {
        crate::r2007_lz::decompress(payload, decoded, limits.max_section_bytes)?
    } else {
        return Err(error(
            ErrorKind::InvalidStructure,
            page.at,
            "R21 compressed system size",
        ));
    };
    if mirrored(&out, seed_one(page.seed, decoded)) != page.crc_uncompressed {
        return Err(error(
            ErrorKind::InvalidChecksum,
            page.at,
            "R21 system decoded CRC64",
        ));
    }
    Ok(out)
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct R2007Page {
    pub id: i64,
    pub offset: usize,
    pub size: usize,
}
#[derive(Clone, Debug)]
pub struct R2007Pages {
    pub header: R2007FileHeader,
    pub pages: BTreeMap<u64, R2007Page>,
}

/// Read the verified R2007 physical-page map. Does not decode data sections/entities.
pub fn read_page_map(bytes: &[u8], limits: &Limits) -> Result<R2007Pages> {
    let header = read_file_header(bytes, limits)?;
    let at = address(header.page_map_offset)?
        .checked_add(0x480)
        .ok_or_else(|| error(ErrorKind::LimitExceeded, 0, "R21 page-map address"))?;
    let data = system_page(
        bytes,
        &SystemPage {
            at,
            compressed: header.page_map_compressed,
            uncompressed: header.page_map_uncompressed,
            factor: header.page_map_factor,
            seed: u64::from(decode_seed(header.page_map_seed)),
            crc_compressed: header.page_map_crc_compressed,
            crc_uncompressed: header.page_map_crc_uncompressed,
        },
        limits,
    )?;
    if data.len() % 16 != 0 || data.len() / 16 != address(header.pages)? {
        return Err(error(
            ErrorKind::InvalidStructure,
            at,
            "R21 page-map row count",
        ));
    }
    let mut pages = BTreeMap::new();
    let mut offset = 0x480usize;
    for row in data.chunks_exact(16) {
        let size =
            address(u64::from_le_bytes(row[..8].try_into().map_err(|_| {
                error(ErrorKind::UnexpectedEof, at, "R21 page size")
            })?))?;
        let id = i64::from_le_bytes(
            row[8..16]
                .try_into()
                .map_err(|_| error(ErrorKind::UnexpectedEof, at, "R21 page ID"))?,
        );
        let index = id.unsigned_abs();
        if size == 0 || id == 0 || index > header.max_page_id || pages.contains_key(&index) {
            return Err(error(
                ErrorKind::InvalidStructure,
                at,
                "R21 physical-page identity",
            ));
        }
        slice(bytes, offset, size)?;
        pages.insert(index, R2007Page { id, offset, size });
        offset = offset
            .checked_add(size)
            .ok_or_else(|| error(ErrorKind::LimitExceeded, at, "R21 physical-page sum"))?;
    }
    if pages
        .get(&header.page_map_id)
        .is_none_or(|p| p.id <= 0 || p.offset != at)
    {
        return Err(error(
            ErrorKind::InvalidStructure,
            at,
            "R21 page-map self location",
        ));
    }
    Ok(R2007Pages { header, pages })
}

#[derive(Clone, Debug)]
pub struct R2007DataPage {
    pub offset: usize,
    /// Declared capacity hint, not the actual compressed physical allocation.
    pub size: usize,
    pub id: u64,
    pub uncompressed: usize,
    pub compressed: usize,
    pub checksum: u32,
    pub crc: u64,
}
#[derive(Clone, Debug)]
pub struct R2007Section {
    pub name: String,
    pub size: usize,
    /// Writer target; whole objects may make a page exceed this nominal size.
    pub max_page_size: usize,
    pub encryption: u64,
    pub encoding: u64,
    pub pages: Vec<R2007DataPage>,
}
#[derive(Debug)]
pub struct R2007Container<'a> {
    bytes: &'a [u8],
    pub header: R2007FileHeader,
    pub pages: BTreeMap<u64, R2007Page>,
    pub sections: Vec<R2007Section>,
    limits: Limits,
}
struct Cursor<'a> {
    bytes: &'a [u8],
    at: usize,
}
impl Cursor<'_> {
    fn u64(&mut self) -> Result<u64> {
        let value = u64::from_le_bytes(
            slice(self.bytes, self.at, 8)?
                .try_into()
                .map_err(|_| error(ErrorKind::UnexpectedEof, self.at, "R21 map integer"))?,
        );
        self.at += 8;
        Ok(value)
    }
    fn name(&mut self, count: usize) -> Result<String> {
        // Real R21 map stores byte length including UTF16 NUL, unlike the
        // character-count label in section5.2's table. CRC-verified map + names
        // are checked against independent section metadata, no trial layouts.
        if count == 0 {
            return Ok(String::new());
        }
        if count % 2 != 0 {
            return Err(error(
                ErrorKind::InvalidStructure,
                self.at,
                "R21 section-name byte count",
            ));
        }
        let data = slice(self.bytes, self.at, count)?;
        let mut units = Vec::new();
        units.try_reserve_exact(count / 2).map_err(|_| {
            error(
                ErrorKind::LimitExceeded,
                self.at,
                "R21 section-name allocation",
            )
        })?;
        for pair in data.chunks_exact(2) {
            units.push(u16::from_le_bytes([pair[0], pair[1]]));
        }
        self.at += count;
        if units.pop() != Some(0) {
            return Err(error(
                ErrorKind::InvalidStructure,
                self.at,
                "R21 section-name terminator",
            ));
        }
        String::from_utf16(&units).map_err(|_| {
            error(
                ErrorKind::InvalidEncoding,
                self.at,
                "R21 section-name UTF16",
            )
        })
    }
}
/// Open verified R2007 section metadata. Individual payloads are checked lazily
/// by section(). Top-level drawing import remains unsupported until verified.
pub fn open_r2007_container<'a>(bytes: &'a [u8], limits: &Limits) -> Result<R2007Container<'a>> {
    let R2007Pages { header, pages } = read_page_map(bytes, limits)?;
    let physical = pages.get(&header.section_map_id).ok_or_else(|| {
        error(
            ErrorKind::InvalidStructure,
            0,
            "R21 section-map page missing",
        )
    })?;
    let data = system_page(
        bytes,
        &SystemPage {
            at: physical.offset,
            compressed: header.section_map_compressed,
            uncompressed: header.section_map_uncompressed,
            factor: header.section_map_factor,
            seed: u64::from(decode_seed(header.section_map_seed)),
            crc_compressed: header.section_map_crc_compressed,
            crc_uncompressed: header.section_map_crc_uncompressed,
        },
        limits,
    )?;
    let mut cursor = Cursor {
        bytes: &data,
        at: 0,
    };
    let mut sections: Vec<R2007Section> = Vec::new();
    let mut total = 0usize;
    let mut all_pages = 0usize;
    while cursor.at < data.len() {
        if sections.len() >= limits.max_sections {
            return Err(error(
                ErrorKind::LimitExceeded,
                cursor.at,
                "R21 section count",
            ));
        }
        let size = address(cursor.u64()?)?;
        let max_page_size = address(cursor.u64()?)?;
        let encryption = cursor.u64()?;
        cursor.u64()?;
        let chars = address(cursor.u64()?)?;
        cursor.u64()?;
        let encoding = cursor.u64()?;
        let count = address(cursor.u64()?)?;
        let name = cursor.name(chars)?;
        if sections.iter().any(|s| s.name == name) {
            return Err(error(
                ErrorKind::InvalidStructure,
                cursor.at,
                "R21 duplicate section name",
            ));
        }
        total = total
            .checked_add(size)
            .ok_or_else(|| error(ErrorKind::LimitExceeded, cursor.at, "R21 section total"))?;
        all_pages = all_pages
            .checked_add(count)
            .ok_or_else(|| error(ErrorKind::LimitExceeded, cursor.at, "R21 page-ref total"))?;
        if size > limits.max_section_bytes
            || max_page_size > limits.max_section_bytes
            || total > limits.max_total_section_bytes
            || all_pages > limits.max_pages
        {
            return Err(error(
                ErrorKind::LimitExceeded,
                cursor.at,
                "R21 section budgets",
            ));
        }
        if count > (data.len() - cursor.at) / 56 {
            return Err(error(
                ErrorKind::UnexpectedEof,
                cursor.at,
                "R21 page refs exceed map",
            ));
        }
        let mut refs = Vec::new();
        refs.try_reserve_exact(count).map_err(|_| {
            error(
                ErrorKind::LimitExceeded,
                cursor.at,
                "R21 page refs allocation",
            )
        })?;
        let mut last_end = 0;
        for _ in 0..count {
            let offset = address(cursor.u64()?)?;
            let page_size = address(cursor.u64()?)?;
            let id = cursor.u64()?;
            let uncompressed = address(cursor.u64()?)?;
            let compressed = address(cursor.u64()?)?;
            let checksum = u32::try_from(cursor.u64()?)
                .map_err(|_| error(ErrorKind::InvalidStructure, cursor.at, "R21 checksum width"))?;
            let crc = cursor.u64()?;
            let physical = pages.get(&id).ok_or_else(|| {
                error(
                    ErrorKind::InvalidStructure,
                    cursor.at,
                    "R21 data page ID missing",
                )
            })?;
            let end = offset.checked_add(uncompressed).ok_or_else(|| {
                error(ErrorKind::LimitExceeded, cursor.at, "R21 logical page end")
            })?;
            if physical.id <= 0
                || page_size == 0
                || page_size > limits.max_section_bytes
                || offset < last_end
                || end > size
                || compressed > uncompressed
            {
                return Err(error(
                    ErrorKind::InvalidStructure,
                    cursor.at,
                    "R21 logical/physical page range",
                ));
            }
            last_end = end;
            refs.push(R2007DataPage {
                offset,
                size: page_size,
                id,
                uncompressed,
                compressed,
                checksum,
                crc,
            });
        }
        sections.push(R2007Section {
            name,
            size,
            max_page_size,
            encryption,
            encoding,
            pages: refs,
        });
    }
    if sections.len() != address(header.sections)? {
        return Err(error(
            ErrorKind::InvalidStructure,
            cursor.at,
            "R21 declared section count",
        ));
    }
    Ok(R2007Container {
        bytes,
        header,
        pages,
        sections,
        limits: limits.clone(),
    })
}
impl R2007Container<'_> {
    pub fn section(&self, name: &str) -> Result<Vec<u8>> {
        let section = self
            .sections
            .iter()
            .find(|s| s.name == name)
            .ok_or_else(|| error(ErrorKind::InvalidStructure, 0, "R21 named section missing"))?;
        if section.size > self.limits.max_section_bytes {
            return Err(error(
                ErrorKind::LimitExceeded,
                0,
                "R21 section output budget",
            ));
        }
        if section.encryption != 0 && section.encryption != 2 {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                0,
                "R21 section encryption",
            ));
        }
        let mut output = Vec::new();
        output
            .try_reserve_exact(section.size)
            .map_err(|_| error(ErrorKind::LimitExceeded, 0, "R21 section allocation"))?;
        output.resize(section.size, 0);
        for reference in &section.pages {
            let physical = *self.pages.get(&reference.id).ok_or_else(|| {
                error(ErrorKind::InvalidStructure, 0, "R21 page reference missing")
            })?;
            let decoded = match section.encoding {
                1 => {
                    // Non-interleaved pages expose contiguous original data.
                    // Verify its CRC64/checksum below; parity/padding is not
                    // interpreted in this layout (no repair is attempted).
                    if reference.compressed > physical.size || reference.compressed > reference.size
                    {
                        return Err(error(
                            ErrorKind::InvalidStructure,
                            physical.offset,
                            "R21 direct payload exceeds page",
                        ));
                    }
                    slice(self.bytes, physical.offset, reference.compressed)?.to_vec()
                }
                4 => {
                    let aligned = reference
                        .compressed
                        .checked_add(7)
                        .map(|v| v & !7)
                        .ok_or_else(|| {
                            error(
                                ErrorKind::LimitExceeded,
                                physical.offset,
                                "R21 data alignment",
                            )
                        })?;
                    let blocks = aligned.checked_add(250).ok_or_else(|| {
                        error(
                            ErrorKind::LimitExceeded,
                            physical.offset,
                            "R21 data block count",
                        )
                    })? / 251;
                    let stored = blocks.checked_mul(255).ok_or_else(|| {
                        error(
                            ErrorKind::LimitExceeded,
                            physical.offset,
                            "R21 encoded data size",
                        )
                    })?;
                    if stored > physical.size || stored > reference.size {
                        return Err(error(
                            ErrorKind::InvalidStructure,
                            physical.offset,
                            "R21 encoded data exceeds page",
                        ));
                    }
                    crate::r2007_ecc::decode_interleaved(
                        slice(self.bytes, physical.offset, stored)?,
                        blocks,
                        ReedSolomonKind::Data,
                        self.limits.max_section_bytes,
                    )?
                }
                _ => {
                    return Err(error(
                        ErrorKind::UnsupportedFeature,
                        physical.offset,
                        "R21 section RS encoding",
                    ))
                }
            };
            let payload = &decoded[..reference.compressed];
            if mirrored(payload, seed_one(self.header.crc_seed, payload.len())) != reference.crc {
                return Err(error(
                    ErrorKind::InvalidChecksum,
                    physical.offset,
                    "R21 data CRC64",
                ));
            }
            let data = if reference.compressed == reference.uncompressed {
                payload.to_vec()
            } else {
                crate::r2007_lz::decompress(
                    payload,
                    reference.uncompressed,
                    self.limits.max_section_bytes,
                )?
            };
            if crate::r2007_crc::page_checksum(self.header.crc_seed, &data) != reference.checksum {
                return Err(error(
                    ErrorKind::InvalidChecksum,
                    physical.offset,
                    "R21 data checksum",
                ));
            }
            let end = reference
                .offset
                .checked_add(reference.uncompressed)
                .ok_or_else(|| {
                    error(
                        ErrorKind::LimitExceeded,
                        physical.offset,
                        "R21 output page end",
                    )
                })?;
            output
                .get_mut(reference.offset..end)
                .ok_or_else(|| {
                    error(
                        ErrorKind::InvalidStructure,
                        physical.offset,
                        "R21 output page range",
                    )
                })?
                .copy_from_slice(&data);
        }
        Ok(output)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    #[ignore = "requires pinned R2007 public Line fixture"]
    fn real_page_map_passes_rs_repetitions_and_both_crc64() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let bytes = std::fs::read(std::path::Path::new(&dir).join("Line-2007.dwg")).unwrap();
        let map = read_page_map(&bytes, &Limits::default()).unwrap();
        assert_eq!(map.pages.len(), 20);
        assert_eq!(map.pages[&23].offset, 0x480);
        assert_eq!(map.pages[&23].size, 1024);
        let mut bad = bytes.clone();
        bad[0x480 + 17] ^= 1;
        assert_eq!(
            read_page_map(&bad, &Limits::default()).unwrap_err().kind,
            ErrorKind::InvalidChecksum
        );
    }
    #[test]
    #[ignore = "requires pinned R2007 public Line fixture"]
    fn real_section_map_and_payload_integrity() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let bytes = std::fs::read(std::path::Path::new(&dir).join("Line-2007.dwg")).unwrap();
        let c = open_r2007_container(&bytes, &Limits::default()).unwrap();
        assert_eq!(c.sections.len(), 14);
        for section in &c.sections {
            let data = c
                .section(&section.name)
                .unwrap_or_else(|e| panic!("{}:{e:?}", section.name));
            assert_eq!(data.len(), section.size);
        }
        let rows = include_str!("../tests/data/r2007_sections.tsv");
        let mut count = 0;
        for row in rows.lines().filter(|r| !r.starts_with('#')) {
            let f: Vec<_> = row.split('\t').collect();
            let data = c.section(f[0]).unwrap();
            assert_eq!(data.len(), f[1].parse::<usize>().unwrap());
            assert_eq!(
                crate::crc::crc32(&data),
                u32::from_str_radix(f[2], 16).unwrap()
            );
            count += 1;
        }
        assert_eq!(count, 13);
        for (name, encoding) in [("AcDb:FileDepList", 1), ("AcDb:AcDbObjects", 4)] {
            let s = c.sections.iter().find(|s| s.name == name).unwrap();
            assert_eq!(s.encoding, encoding);
            let mut bad = bytes.clone();
            let at = c.pages[&s.pages[0].id].offset;
            bad[at + 3] ^= 1;
            let damaged = open_r2007_container(&bad, &Limits::default()).unwrap();
            assert_eq!(
                damaged.section(name).unwrap_err().kind,
                ErrorKind::InvalidChecksum
            );
        }
    }
}
