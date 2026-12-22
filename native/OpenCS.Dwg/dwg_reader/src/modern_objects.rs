//! ODA5.4.1 section2.12 pp.13-14,20.1-20.2 pp.100-103,
//!20.4.1-2 pp.106-108,20.4.21 p.120,23.1 p.243,28 p.261.
//! Own R2007/R2010+ record framing and raw primitives, separate from placement.
//! Exact coordinates/handles checked against independently published ASCII DXF.
//! LAYER Unicode streams have strict bounds and UTF-16 conversion.

use crate::bits::BitReader;
use crate::crc::crc16;
use crate::r2000::{object_map_data, slice, ObjectLocation};
use crate::{open_modern_container, Error, ErrorKind, Limits, Line, Result, Version};
use std::collections::BTreeMap;

#[derive(Clone, Debug)]
pub struct ModernLines {
    pub version: Version,
    pub object_count: usize,
    /// Raw definitions, including unreferenced/block/paper entities. No unit scaling.
    pub lines: Vec<Line>,
    pub skipped_object_types: BTreeMap<u16, usize>,
}

pub(crate) fn record<'a>(
    bytes: &'a [u8],
    object: ObjectLocation,
    limits: &Limits,
) -> Result<(BitReader<'a>, usize)> {
    let mut prefix = BitReader::with_origin(
        slice(
            bytes,
            object.offset,
            bytes.len().saturating_sub(object.offset),
        )?,
        object.offset,
    )?;
    let length = prefix.modular_short()? as usize;
    if length == 0 || length > limits.max_object_bytes {
        return Err(prefix.error(ErrorKind::LimitExceeded, "modern object size"));
    }
    let handle_bits = usize::try_from(prefix.modular_unsigned()?)
        .map_err(|_| prefix.error(ErrorKind::LimitExceeded, "handle stream size"))?;
    let prefix_size = prefix.position() / 8;
    let at = object
        .offset
        .checked_add(prefix_size)
        .ok_or_else(|| prefix.error(ErrorKind::LimitExceeded, "object address"))?;
    let body = slice(bytes, at, length)?;
    let expected = slice(bytes, at + length, 2)?;
    let raw = slice(bytes, object.offset, prefix_size + length)?;
    if crc16(raw, 0xc0c1) != u16::from_le_bytes([expected[0], expected[1]]) {
        return Err(Error::new(
            ErrorKind::InvalidChecksum,
            object.offset,
            "modern object CRC",
        ));
    }
    let reader = BitReader::with_origin(body, at)?;
    let end = reader
        .remaining()
        .checked_sub(handle_bits)
        .ok_or_else(|| reader.error(ErrorKind::InvalidStructure, "handle stream exceeds record"))?;
    Ok((reader, end))
}

pub(crate) fn object_type(reader: &mut BitReader<'_>) -> Result<u16> {
    Ok(match reader.bits(2)? {
        0 => u16::from(reader.byte()?),
        1 => 0x1f0 + u16::from(reader.byte()?),
        _ => reader.u16_le()?,
    })
}

fn read_line(
    data: BitReader<'_>,
    end: usize,
    expected: u64,
    version: Version,
    limits: &Limits,
) -> Result<Line> {
    crate::line::read_common(crate::common::CommonEntity::begin_modern(
        data, end, expected, version, limits,
    )?)
}

#[derive(Clone, Debug)]
pub struct ModernPrimitives {
    pub version: Version,
    pub object_count: usize,
    pub lines: Vec<Line>,
    pub texts: Vec<crate::Text>,
    pub mtexts: Vec<crate::MText>,
    pub ellipses: Vec<crate::Ellipse>,
    pub hatches: Vec<crate::Hatch>,
    pub arcs: Vec<crate::Arc>,
    pub circles: Vec<crate::Circle>,
    pub polylines: Vec<crate::LwPolyline>,
    pub layers: BTreeMap<u64, crate::ModernLayer>,
    pub blocks: BTreeMap<u64, crate::ModernBlock>,
    pub inserts: Vec<crate::Insert>,
    pub header: Option<crate::ModernHeader>,
    pub legacy_polylines: Vec<crate::LegacyPolyline>,
    pub vertices: BTreeMap<u64, crate::LegacyVertex>,
    pub seqends: BTreeMap<u64, crate::EntityInfo>,
    pub(crate) object_handles: std::collections::BTreeSet<u64>,
    pub skipped_object_types: BTreeMap<u16, usize>,
    pub skipped_features: BTreeMap<String, usize>,
}
/// Raw modern primitives/metadata. Use into_drawing for bounded common placement.
pub fn read_modern_primitives(bytes: &[u8], limits: &Limits) -> Result<ModernPrimitives> {
    read_modern(bytes, limits, true)
}

/// Read raw LINE definitions in R2007/R2010/R2013/R2018. This is not a complete drawing:
/// no modern units/layer names/root reachability/INSERT expansion is provided yet.
/// All mapped records are checksum-checked; supported malformed LINE fails atomically.
pub fn read_modern_lines(bytes: &[u8], limits: &Limits) -> Result<ModernLines> {
    let data = read_modern(bytes, limits, false)?;
    Ok(ModernLines {
        version: data.version,
        object_count: data.object_count,
        lines: data.lines,
        skipped_object_types: data.skipped_object_types,
    })
}
fn read_modern(bytes: &[u8], limits: &Limits, curves: bool) -> Result<ModernPrimitives> {
    let version = crate::detect_version(bytes)?;
    if !matches!(
        version,
        Version::R2007 | Version::R2010 | Version::R2013 | Version::R2018
    ) {
        return Err(Error::new(
            ErrorKind::UnsupportedVersion,
            0,
            "modern primitive reader requires R2007/R2010/R2013/R2018",
        ));
    }
    let (objects, map, header_bytes) = if version == Version::R2007 {
        let c = crate::r2007_container::open_r2007_container(bytes, limits)?;
        (
            c.section("AcDb:AcDbObjects")?,
            c.section("AcDb:Handles")?,
            if curves {
                Some(c.section("AcDb:Header")?)
            } else {
                None
            },
        )
    } else {
        let c = open_modern_container(bytes, limits)?;
        (
            c.section("AcDb:AcDbObjects")?,
            c.section("AcDb:Handles")?,
            if curves {
                Some(c.section("AcDb:Header")?)
            } else {
                None
            },
        )
    };
    let header = header_bytes
        .as_ref()
        .map(|data| crate::modern_header::read(data, version, slice(bytes, 11, 1)?[0]))
        .transpose()?;
    if slice(&objects, 0, 4)? != [0xca, 0x0d, 0, 0] {
        return Err(Error::new(
            ErrorKind::InvalidStructure,
            0,
            "objects section marker",
        ));
    }
    let locations = object_map_data(&map, 0, objects.len(), limits)?;
    let mut drawing = ModernPrimitives {
        version,
        object_count: locations.len(),
        lines: Vec::new(),
        texts: Vec::new(),
        mtexts: Vec::new(),
        ellipses: Vec::new(),
        hatches: Vec::new(),
        arcs: Vec::new(),
        circles: Vec::new(),
        polylines: Vec::new(),
        layers: BTreeMap::new(),
        blocks: BTreeMap::new(),
        inserts: Vec::new(),
        header,
        legacy_polylines: Vec::new(),
        vertices: BTreeMap::new(),
        seqends: BTreeMap::new(),
        object_handles: locations.iter().map(|o| o.handle).collect(),
        skipped_object_types: BTreeMap::new(),
        skipped_features: BTreeMap::new(),
    };
    let mut vertices = 0usize;
    let mut text_bytes = 0usize;
    let mut hatch_budget = crate::hatches::Budget {
        used: 0,
        limit: limits.max_hatch_items,
    };
    let mut owned_vertices = 0usize;
    for location in locations {
        let (data, end, ty) = if version == Version::R2007 {
            let mut r = crate::r2000::record(&objects, location, limits)?;
            let ty = r.bit_short()?;
            let end = r.u32_le()? as usize;
            (r, end, ty)
        } else {
            let (mut r, end) = record(&objects, location, limits)?;
            let ty = object_type(&mut r)?;
            (r, end, ty)
        };
        if ty == 0 {
            return Err(Error::new(
                ErrorKind::InvalidStructure,
                location.offset,
                "zero object type",
            ));
        }
        if curves && matches!(ty, 1 | 0x2c | 0x23 | 0x4e) {
            let result = (|| {
                if ty == 0x23 {
                    let c = crate::common::CommonEntity::begin_modern(
                        data,
                        end,
                        location.handle,
                        version,
                        limits,
                    )?;
                    drawing.ellipses.push(crate::ellipses::read_common(c)?);
                } else {
                    let (c, strings) = crate::common::CommonEntity::begin_modern_text(
                        data,
                        end,
                        location.handle,
                        version,
                        limits,
                    )?;
                    match ty {
                        1 => {
                            let value = crate::annotations::read_text(c, Some(strings), 65001)?;
                            crate::charge_text(
                                &mut text_bytes,
                                value.text.bytes.len(),
                                limits,
                                location.offset,
                            )?;
                            drawing.texts.push(value);
                        }
                        0x2c => {
                            let value =
                                crate::annotations::read_mtext(c, Some(strings), 65001, version)?;
                            crate::charge_text(
                                &mut text_bytes,
                                value.text.bytes.len(),
                                limits,
                                location.offset,
                            )?;
                            drawing.mtexts.push(value);
                        }
                        _ => drawing.hatches.push(crate::hatches::read_common(
                            c,
                            Some(strings),
                            65001,
                            version,
                            &mut hatch_budget,
                        )?),
                    }
                }
                Ok(())
            })();
            crate::optional_record(
                result,
                ty,
                &mut drawing.skipped_object_types,
                &mut drawing.skipped_features,
            )?;
        } else if ty == 0x13 {
            drawing
                .lines
                .push(read_line(data, end, location.handle, version, limits)?);
        } else if curves && matches!(ty, 0x0a | 0x0b | 0x0f | 0x10 | 6) {
            let c = crate::common::CommonEntity::begin_modern(
                data,
                end,
                location.handle,
                version,
                limits,
            )?;
            if matches!(ty, 0x0a | 0x0b) {
                if vertices >= limits.max_vertices {
                    return Err(Error::new(
                        ErrorKind::LimitExceeded,
                        location.offset,
                        "aggregate vertices",
                    ));
                }
                drawing.vertices.insert(
                    location.handle,
                    crate::legacy_polyline::read_vertex_common(
                        c,
                        ty == 0x0b,
                        version != Version::R2007,
                    )?,
                );
                vertices += 1;
            } else if ty == 6 {
                drawing.seqends.insert(location.handle, c.finish()?);
            } else {
                let mut remaining = limits.clone();
                remaining.max_vertices = limits.max_vertices.saturating_sub(owned_vertices);
                let poly =
                    crate::legacy_polyline::read_polyline_common(c, &remaining, ty == 0x10, true)?;
                owned_vertices += poly.vertex_handles.len();
                drawing.legacy_polylines.push(poly);
            }
        } else if curves && matches!(ty, 7 | 8) {
            let c = crate::common::CommonEntity::begin_modern(
                data,
                end,
                location.handle,
                version,
                limits,
            )?;
            drawing
                .inserts
                .push(crate::insert::read_common(c, limits, ty == 8, true)?);
        } else if curves && ty == 0x31 {
            drawing.blocks.insert(
                location.handle,
                crate::modern_tables::read_block(data, end, location.handle, version, limits)?,
            );
        } else if curves && ty == 0x33 {
            drawing.layers.insert(
                location.handle,
                crate::modern_tables::read_layer(data, end, location.handle, version, limits)?,
            );
        } else if curves && matches!(ty, 0x11 | 0x12 | 0x4d) {
            let common = crate::common::CommonEntity::begin_modern(
                data,
                end,
                location.handle,
                version,
                limits,
            )?;
            if ty == 0x4d {
                let mut remaining = limits.clone();
                remaining.max_vertices = limits.max_vertices.saturating_sub(vertices);
                let poly = crate::curves::read_lwpolyline_common(
                    common,
                    &remaining,
                    version != Version::R2007,
                )?;
                vertices = vertices.checked_add(poly.vertices.len()).ok_or_else(|| {
                    Error::new(
                        ErrorKind::LimitExceeded,
                        location.offset,
                        "aggregate vertices",
                    )
                })?;
                drawing.polylines.push(poly);
            } else {
                let (circle, angles) = crate::curves::read_circle_common(common, ty == 0x11)?;
                if let Some([start_angle, end_angle]) = angles {
                    drawing.arcs.push(crate::Arc {
                        circle,
                        start_angle,
                        end_angle,
                    });
                } else {
                    drawing.circles.push(circle);
                }
            }
        } else {
            *drawing.skipped_object_types.entry(ty).or_insert(0) += 1;
        }
    }
    crate::legacy_polyline::assemble_parts(
        &mut drawing.legacy_polylines,
        &drawing.vertices,
        &drawing.seqends,
        limits,
    )?;
    Ok(drawing)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    #[ignore = "requires pinned large public Dynblocks2018 fixture"]
    fn large_map_and_all_raw_line_coordinates_match_independent_oracle() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let bytes = std::fs::read(std::path::Path::new(&dir).join("Dynblocks-2018.dwg")).unwrap();
        let result = read_modern_primitives(&bytes, &Limits::default()).unwrap();
        let row = include_str!("../tests/data/dynblocks_lines.tsv")
            .lines()
            .find(|s| !s.starts_with('#'))
            .unwrap();
        let fields: Vec<_> = row.split('\t').collect();
        assert_eq!(result.object_count, fields[0].parse::<usize>().unwrap());
        assert_eq!(result.lines.len(), fields[1].parse::<usize>().unwrap());
        let mut lines: Vec<_> = result.lines.iter().collect();
        lines.sort_by_key(|l| l.handle);
        let mut data = Vec::new();
        for line in lines {
            data.extend_from_slice(&line.handle.to_le_bytes());
            data.extend_from_slice(&line.layer_handle.to_le_bytes());
            for v in line.start.into_iter().chain(line.end) {
                data.extend_from_slice(&v.to_le_bytes());
            }
        }
        assert_eq!(data.len(), fields[2].parse::<usize>().unwrap());
        assert_eq!(
            crate::crc::crc32(&data),
            u32::from_str_radix(fields[3], 16).unwrap()
        );
        assert!(result
            .into_drawing()
            .unwrap()
            .modelspace_instances(&Limits::default())
            .is_ok());
        let tiny = Limits {
            max_objects: 100,
            ..Limits::default()
        };
        assert_eq!(
            read_modern_primitives(&bytes, &tiny).unwrap_err().kind,
            ErrorKind::LimitExceeded
        );
    }
    #[test]
    #[ignore = "requires pinned R2018 public DWG fixture"]
    fn record_crc_and_handle_identity_are_checked_before_line_is_returned() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let bytes = std::fs::read(std::path::Path::new(&dir).join("Line-2018.dwg")).unwrap();
        let limits = Limits::default();
        let c = open_modern_container(&bytes, &limits).unwrap();
        let objects = c.section("AcDb:AcDbObjects").unwrap();
        let map = c.section("AcDb:Handles").unwrap();
        let loc = object_map_data(&map, 0, objects.len(), &limits)
            .unwrap()
            .into_iter()
            .find(|o| o.handle == 0x1ca)
            .unwrap();
        let (mut reader, end) = record(&objects, loc, &limits).unwrap();
        assert_eq!(object_type(&mut reader).unwrap(), 0x13);
        assert_eq!(
            read_line(reader.clone(), end, loc.handle + 1, c.version, &limits)
                .unwrap_err()
                .kind,
            ErrorKind::InvalidStructure
        );
        assert!(read_line(reader, end - 1, loc.handle, c.version, &limits).is_err());
        let mut bad = objects.clone();
        bad[loc.offset + 8] ^= 1;
        assert_eq!(
            record(&bad, loc, &limits).unwrap_err().kind,
            ErrorKind::InvalidChecksum
        );
        let tiny = Limits {
            max_object_bytes: 1,
            ..limits.clone()
        };
        assert_eq!(
            record(&objects, loc, &tiny).unwrap_err().kind,
            ErrorKind::LimitExceeded
        );
        let tiny = Limits {
            max_objects: 1,
            ..limits
        };
        assert_eq!(
            read_modern_lines(&bytes, &tiny).unwrap_err().kind,
            ErrorKind::LimitExceeded
        );
    }
}
