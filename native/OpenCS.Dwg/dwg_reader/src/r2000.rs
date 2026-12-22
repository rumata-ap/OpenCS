//! ODA 5.4.1 §§3.2.5–3.2.6 pp.20–21, §23.1 p.243, §20.4.1 p.106.
//! File directory, delta-coded object map and bounded records for AC1015 only.
//! Verified by public R2000 fixtures, checksum corruption and map-bound tests.

use crate::bits::BitReader;
use crate::crc::crc16;
use crate::error::{Error, ErrorKind, Limits, Result};

#[derive(Clone, Debug)]
pub struct Section {
    pub id: u8,
    pub offset: usize,
    pub size: usize,
}

#[derive(Debug)]
pub(crate) struct Header {
    pub code_page: u16,
    pub sections: Vec<Section>,
}

#[derive(Clone, Copy, Debug)]
pub(crate) struct ObjectLocation {
    pub handle: u64,
    pub offset: usize,
}

fn error(kind: ErrorKind, at: usize, context: &'static str) -> Error {
    Error::new(kind, at, context)
}

pub(crate) fn slice(bytes: &[u8], at: usize, count: usize) -> Result<&[u8]> {
    let end = at
        .checked_add(count)
        .ok_or_else(|| error(ErrorKind::InvalidStructure, at, "byte range overflow"))?;
    bytes
        .get(at..end)
        .ok_or_else(|| error(ErrorKind::UnexpectedEof, at, "byte range"))
}

fn u32_at(bytes: &[u8], at: usize) -> Result<u32> {
    let b = slice(bytes, at, 4)?;
    Ok(u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
}

pub(crate) fn header(bytes: &[u8]) -> Result<Header> {
    let count = u32_at(bytes, 0x15)? as usize;
    let xor = match count {
        3 => 0xa598,
        4 => 0x8101,
        5 => 0x3cc4,
        6 => 0x8461,
        _ => {
            return Err(error(
                ErrorKind::InvalidStructure,
                0x15,
                "section count outside R2000 range 3..6",
            ))
        }
    };
    let end = 0x19 + count * 9;
    let check = slice(bytes, end, 18)?;
    let expected = u16::from_le_bytes([check[0], check[1]]);
    if crc16(&bytes[..end], 0) ^ xor != expected {
        return Err(error(ErrorKind::InvalidChecksum, end, "file header CRC"));
    }
    const SENTINEL: [u8; 16] = [
        0x95, 0xa0, 0x4e, 0x28, 0x99, 0x82, 0x1a, 0xe5, 0x5e, 0x41, 0xe0, 0x5f, 0x9d, 0x3a, 0x4d,
        0x00,
    ];
    if check[2..] != SENTINEL {
        return Err(error(
            ErrorKind::InvalidStructure,
            end + 2,
            "file header sentinel",
        ));
    }
    let mut sections: Vec<Section> = Vec::with_capacity(count);
    for i in 0..count {
        let at = 0x19 + i * 9;
        let id = bytes[at];
        let offset = u32_at(bytes, at + 1)? as usize;
        let size = u32_at(bytes, at + 5)? as usize;
        if sections.iter().any(|s| s.id == id) {
            return Err(error(
                ErrorKind::InvalidStructure,
                at,
                "duplicate section id",
            ));
        }
        slice(bytes, offset, size)?;
        if size != 0 && offset < end + 18 {
            return Err(error(
                ErrorKind::InvalidStructure,
                at,
                "section overlaps file header",
            ));
        }
        sections.push(Section { id, offset, size });
    }
    let cp = slice(bytes, 0x13, 2)?;
    Ok(Header {
        code_page: u16::from_le_bytes([cp[0], cp[1]]),
        sections,
    })
}

pub(crate) fn object_map(
    bytes: &[u8],
    section: &Section,
    limits: &Limits,
) -> Result<Vec<ObjectLocation>> {
    let map = slice(bytes, section.offset, section.size)?;
    object_map_data(map, section.offset, bytes.len(), limits)
}

pub(crate) fn object_map_data(
    map: &[u8],
    origin: usize,
    objects_len: usize,
    limits: &Limits,
) -> Result<Vec<ObjectLocation>> {
    let mut page_at = 0usize;
    let mut objects: Vec<ObjectLocation> = Vec::new();
    loop {
        let length_bytes = slice(map, page_at, 2)?;
        let length = usize::from(u16::from_be_bytes([length_bytes[0], length_bytes[1]]));
        // Section23.1 gives nominal2032. Actual writers flush after a complete
        // handle/address pair: example_2000 reaches2033, Dynblocks2018 reaches2035.
        // Permit one bounded pair (two MCs, at most10 bytes each) of overshoot,
        // plus the two-byte prefix. CRC and each MC remain independently checked.
        if !(2..=2032 + 2 + 20).contains(&length) {
            return Err(error(
                ErrorKind::InvalidStructure,
                origin + page_at,
                "object-map page size",
            ));
        }
        let page = slice(map, page_at, length)?;
        let stored = slice(map, page_at + length, 2)?;
        if crc16(page, 0xc0c1) != u16::from_be_bytes([stored[0], stored[1]]) {
            return Err(error(
                ErrorKind::InvalidChecksum,
                origin + page_at,
                "object-map page CRC",
            ));
        }
        page_at += length + 2;
        if length == 2 {
            if page_at != map.len() {
                return Err(error(
                    ErrorKind::InvalidStructure,
                    origin + page_at,
                    "bytes after object-map terminator",
                ));
            }
            return Ok(objects);
        }
        let mut reader = BitReader::with_origin(&page[2..], origin + page_at - length)?;
        // Each page's first pair is absolute. Checked against the two-page
        // example_2000.dwg: second page begins handle 2983, address 200836.
        let mut last_handle = 0u64;
        let mut last_offset = 0i64;
        while reader.remaining() != 0 {
            if objects.len() >= limits.max_objects {
                return Err(reader.error(ErrorKind::LimitExceeded, "object count"));
            }
            let dh = reader.modular_unsigned()?;
            let delta = reader.modular_signed()?;
            if dh == 0 {
                return Err(reader.error(ErrorKind::InvalidStructure, "zero handle delta"));
            }
            last_handle = last_handle
                .checked_add(dh)
                .ok_or_else(|| reader.error(ErrorKind::InvalidStructure, "handle overflow"))?;
            if objects
                .last()
                .is_some_and(|object| object.handle >= last_handle)
            {
                return Err(reader.error(
                    ErrorKind::InvalidStructure,
                    "object-map handles not increasing",
                ));
            }
            last_offset = last_offset.checked_add(delta).ok_or_else(|| {
                reader.error(ErrorKind::InvalidStructure, "object offset overflow")
            })?;
            let offset = usize::try_from(last_offset).map_err(|_| {
                reader.error(ErrorKind::InvalidStructure, "negative object address")
            })?;
            if offset >= objects_len {
                return Err(reader.error(ErrorKind::UnexpectedEof, "object address"));
            }
            objects
                .try_reserve(1)
                .map_err(|_| reader.error(ErrorKind::LimitExceeded, "object-map allocation"))?;
            objects.push(ObjectLocation {
                handle: last_handle,
                offset,
            });
        }
    }
}

pub(crate) fn record<'a>(
    bytes: &'a [u8],
    object: ObjectLocation,
    limits: &Limits,
) -> Result<BitReader<'a>> {
    let tail = slice(
        bytes,
        object.offset,
        bytes.len().saturating_sub(object.offset),
    )?;
    let mut prefix = BitReader::with_origin(tail, object.offset)?;
    let length = prefix.modular_short()? as usize;
    if length == 0 {
        return Err(prefix.error(ErrorKind::InvalidStructure, "empty object record"));
    }
    if length > limits.max_object_bytes {
        return Err(prefix.error(ErrorKind::LimitExceeded, "object record size"));
    }
    let prefix_size = prefix.position() / 8;
    let data_at = object.offset + prefix_size;
    let body = slice(bytes, data_at, length)?;
    let checksum = slice(bytes, data_at + length, 2)?;
    let raw = slice(bytes, object.offset, prefix_size + length)?;
    if crc16(raw, 0xc0c1) != u16::from_le_bytes([checksum[0], checksum[1]]) {
        return Err(error(
            ErrorKind::InvalidChecksum,
            object.offset,
            "object record CRC",
        ));
    }
    BitReader::with_origin(body, data_at)
}
