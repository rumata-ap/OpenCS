//! Experimental own reader from ODA Open Design Specification 5.4.1.
//! R2000/R2007+ geometry, layers/units and bounded block placement; no UI importer.
//! Module provenance and verification are in README.md and module headers.
//! No runtime dependencies; accepts bytes identically on native and wasm32.

#![forbid(unsafe_code)]

pub mod annotations;
pub mod bits;
mod codepages;
mod common;
mod crc;
mod curves;
pub mod ellipses;
mod error;
pub mod geometry;
mod hatch_pattern;
pub mod hatch_topology;
pub mod hatches;
mod header_vars;
mod insert;
mod legacy_polyline;
mod line;
mod modern_container;
mod modern_header;
mod modern_objects;
mod modern_scene;
mod modern_tables;
mod object_streams;
mod placement;
pub mod plain_text;
mod r2000;
mod r2004_lz;
pub mod r2007_container;
pub mod r2007_crc;
pub mod r2007_ecc;
pub mod r2007_header;
pub mod r2007_lz;
mod tables;
mod text;
mod version;

pub use annotations::{MText, Text};
pub use common::EntityInfo;
pub use curves::{Arc, Circle, LwPolyline, PolylineSegment, Vertex};
pub use ellipses::Ellipse;
pub use error::{Error, ErrorKind, Limits, Result};
pub use hatches::Hatch;
pub use header_vars::{HeaderVariables, Units};
pub use insert::{AttributeReferences, Insert};
pub use legacy_polyline::{LegacyPolyline, LegacyVertex};
pub use line::{EntitySpace, Line};
pub use modern_container::{open_modern_container, ModernContainer, ModernPageRef, ModernSection};
pub use modern_header::ModernHeader;
pub use modern_objects::{
    read_modern_lines, read_modern_primitives, ModernLines, ModernPrimitives,
};
pub use modern_tables::{ModernBlock, ModernColor, ModernLayer};
pub use placement::{Affine3, PlacedPrimitive, PrimitiveRef};
pub use r2000::Section;
use std::collections::BTreeMap;
pub use tables::{Block, Layer};
pub use text::CadText;
pub use version::{detect_version, Version};

/// Common scene for the checked subset of R2000/R2007/R2010/R2013/R2018.
/// Coordinates stay in source units, unsupported entities remain listed.
/// This does not connect DWG import to Mini FEM or imply complete CAD support.
pub fn read_drawing(bytes: &[u8], limits: &Limits) -> Result<Drawing> {
    if bytes.len() > limits.max_file_bytes {
        return Err(Error::new(ErrorKind::LimitExceeded, 0, "input file size"));
    }
    match detect_version(bytes)? {
        Version::R2000 => read(bytes, limits),
        Version::R2007 | Version::R2010 | Version::R2013 | Version::R2018 => {
            read_modern_primitives(bytes, limits)?.into_drawing()
        }
        _ => Err(Error::new(
            ErrorKind::UnsupportedVersion,
            0,
            "geometry reader supports R2000/R2007/R2010/R2013/R2018 subset",
        )),
    }
}

#[derive(Clone, Debug)]
pub struct Drawing {
    pub version: Version,
    pub code_page: u16,
    pub header: HeaderVariables,
    pub layers: BTreeMap<u64, Layer>,
    pub blocks: BTreeMap<u64, Block>,
    pub inserts: Vec<Insert>,
    pub sections: Vec<Section>,
    pub object_count: usize,
    /// Raw coordinates in drawing units. Use modelspace_instances for block placement.
    pub lines: Vec<Line>,
    pub texts: Vec<Text>,
    pub mtexts: Vec<MText>,
    pub ellipses: Vec<Ellipse>,
    pub hatches: Vec<Hatch>,
    pub arcs: Vec<Arc>,
    pub circles: Vec<Circle>,
    pub polylines: Vec<LwPolyline>,
    pub legacy_polylines: Vec<LegacyPolyline>,
    pub vertices: BTreeMap<u64, LegacyVertex>,
    pub seqends: BTreeMap<u64, EntityInfo>,
    /// Includes non-entity tables/objects; this is not a drawing completeness score.
    pub skipped_object_types: BTreeMap<u16, usize>,
    /// Unsupported optional records, omitted whole with an explicit reason.
    pub skipped_features: BTreeMap<String, usize>,
}

/// Decode supported AC1015 primitives, layers, units, block headers and inserts.
/// Other records are counted, not interpreted. No implied unit scaling is applied.
/// Fails atomically on corrupt supported records; returns no partial geometry on error.
pub fn read(bytes: &[u8], limits: &Limits) -> Result<Drawing> {
    if bytes.len() > limits.max_file_bytes {
        return Err(Error::new(ErrorKind::LimitExceeded, 0, "input file size"));
    }
    let version = detect_version(bytes)?;
    if version != Version::R2000 {
        return Err(Error::new(
            ErrorKind::UnsupportedVersion,
            0,
            "only AC1015/R2000 decoding is implemented",
        ));
    }
    let header = r2000::header(bytes)?;
    let vars = header_vars::read(
        bytes,
        header.sections.iter().find(|s| s.id == 0).ok_or_else(|| {
            Error::new(
                ErrorKind::InvalidStructure,
                0,
                "header variables section missing",
            )
        })?,
    )?;
    let map = header
        .sections
        .iter()
        .find(|s| s.id == 2)
        .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0x19, "object map missing"))?;
    let objects = r2000::object_map(bytes, map, limits)?;
    let mut drawing = Drawing {
        version,
        code_page: header.code_page,
        header: vars,
        layers: BTreeMap::new(),
        blocks: BTreeMap::new(),
        inserts: Vec::new(),
        sections: header.sections,
        object_count: objects.len(),
        lines: Vec::new(),
        texts: Vec::new(),
        mtexts: Vec::new(),
        ellipses: Vec::new(),
        hatches: Vec::new(),
        arcs: Vec::new(),
        circles: Vec::new(),
        polylines: Vec::new(),
        legacy_polylines: Vec::new(),
        vertices: BTreeMap::new(),
        seqends: BTreeMap::new(),
        skipped_object_types: BTreeMap::new(),
        skipped_features: BTreeMap::new(),
    };
    let mut total_vertices = 0usize;
    let mut text_bytes = 0usize;
    let mut hatch_budget = hatches::Budget {
        used: 0,
        limit: limits.max_hatch_items,
    };
    for object in objects {
        let mut reader = r2000::record(bytes, object, limits)?;
        let kind = reader.bit_short()?;
        if kind == 0 {
            return Err(Error::new(
                ErrorKind::InvalidStructure,
                object.offset,
                "zero object type",
            ));
        }
        if matches!(kind, 1 | 0x2c | 0x23 | 0x4e) {
            let result = (|| {
                let common = common::CommonEntity::begin(reader, object.handle, limits)?;
                match kind {
                    1 => {
                        let value = annotations::read_text(common, None, drawing.code_page)?;
                        charge_text(
                            &mut text_bytes,
                            value.text.bytes.len(),
                            limits,
                            object.offset,
                        )?;
                        drawing.texts.push(value);
                    }
                    0x2c => {
                        let value = annotations::read_mtext(
                            common,
                            None,
                            drawing.code_page,
                            Version::R2000,
                        )?;
                        charge_text(
                            &mut text_bytes,
                            value.text.bytes.len(),
                            limits,
                            object.offset,
                        )?;
                        drawing.mtexts.push(value);
                    }
                    0x23 => drawing.ellipses.push(ellipses::read_common(common)?),
                    _ => drawing.hatches.push(hatches::read_common(
                        common,
                        None,
                        drawing.code_page,
                        Version::R2000,
                        &mut hatch_budget,
                    )?),
                }
                Ok(())
            })();
            optional_record(
                result,
                kind,
                &mut drawing.skipped_object_types,
                &mut drawing.skipped_features,
            )?;
        } else if kind == 0x0a || kind == 0x0b {
            if total_vertices >= limits.max_vertices {
                return Err(Error::new(
                    ErrorKind::LimitExceeded,
                    object.offset,
                    "total vertex budget",
                ));
            }
            let vertex = legacy_polyline::read_vertex(reader, object.handle, limits, kind == 0x0b)?;
            drawing.vertices.insert(object.handle, vertex);
            total_vertices += 1;
        } else if kind == 0x0f || kind == 0x10 {
            drawing
                .legacy_polylines
                .push(legacy_polyline::read_polyline(
                    reader,
                    object.handle,
                    limits,
                    kind == 0x10,
                )?);
        } else if kind == 6 {
            let info = common::CommonEntity::begin(reader, object.handle, limits)?.finish()?;
            drawing.seqends.insert(object.handle, info);
        } else if kind == 0x33 {
            let layer = tables::read_layer(reader, object.handle, drawing.code_page, limits)?;
            drawing.layers.insert(object.handle, layer);
        } else if kind == 0x31 {
            let block = tables::read_block(reader, object.handle, drawing.code_page, limits)?;
            drawing.blocks.insert(object.handle, block);
        } else if kind == 7 || kind == 8 {
            drawing
                .inserts
                .push(insert::read(reader, object.handle, limits, kind == 8)?);
        } else if kind == 0x11 || kind == 0x12 {
            let (circle, angles) =
                curves::read_circle(reader, object.handle, limits, kind == 0x11)?;
            if let Some([start_angle, end_angle]) = angles {
                drawing.arcs.push(Arc {
                    circle,
                    start_angle,
                    end_angle,
                });
            } else {
                drawing.circles.push(circle);
            }
        } else if kind == 0x4d {
            let mut remaining = limits.clone();
            remaining.max_vertices = limits.max_vertices - total_vertices;
            let poly = curves::read_lwpolyline(reader, object.handle, &remaining)?;
            total_vertices += poly.vertices.len();
            drawing.polylines.push(poly);
        } else if kind == 0x13 {
            let line = line::read(reader, object.handle, limits)?;
            drawing.lines.try_reserve(1).map_err(|_| {
                Error::new(ErrorKind::LimitExceeded, object.offset, "LINE allocation")
            })?;
            drawing.lines.push(line);
        } else {
            *drawing.skipped_object_types.entry(kind).or_default() += 1;
        }
    }
    legacy_polyline::assemble(&mut drawing, limits)?;
    Ok(drawing)
}

// Shared policy: an unsupported optional entity is skipped whole, never half a
// text/closed hatch. Bad CRC, invalid structure/encoding and budgets stay fatal.
pub(crate) fn optional_record(
    result: Result<()>,
    kind: u16,
    types: &mut BTreeMap<u16, usize>,
    features: &mut BTreeMap<String, usize>,
) -> Result<()> {
    match result {
        Ok(()) => Ok(()),
        Err(error) if error.kind == ErrorKind::UnsupportedFeature => {
            *types.entry(kind).or_default() += 1;
            *features
                .entry(format!("type0x{kind:04X}: {}", error.context))
                .or_default() += 1;
            Ok(())
        }
        Err(error) => Err(error),
    }
}
pub(crate) fn charge_text(
    used: &mut usize,
    bytes: usize,
    limits: &Limits,
    at: usize,
) -> Result<()> {
    *used = used
        .checked_add(bytes)
        .ok_or_else(|| Error::new(ErrorKind::LimitExceeded, at, "text bytes overflow"))?;
    if *used > limits.max_text_bytes {
        return Err(Error::new(
            ErrorKind::LimitExceeded,
            at,
            "aggregate decoded text bytes",
        ));
    }
    Ok(())
}

#[cfg(test)]
mod optional_record_tests {
    use super::*;
    #[test]
    fn unsupported_optional_is_reported_whole_but_corruption_and_limits_stay_fatal() {
        let mut types = BTreeMap::new();
        let mut features = BTreeMap::new();
        optional_record(
            Err(Error::new(
                ErrorKind::UnsupportedFeature,
                17,
                "unknown HATCH boundary edge",
            )),
            0x4e,
            &mut types,
            &mut features,
        )
        .unwrap();
        assert_eq!(types.get(&0x4e), Some(&1));
        assert_eq!(features.values().sum::<usize>(), 1);
        for kind in [
            ErrorKind::InvalidChecksum,
            ErrorKind::InvalidStructure,
            ErrorKind::InvalidEncoding,
            ErrorKind::LimitExceeded,
        ] {
            assert!(optional_record(
                Err(Error::new(kind, 17, "bad record")),
                0x4e,
                &mut types,
                &mut features
            )
            .is_err());
        }
        assert_eq!(types.get(&0x4e), Some(&1));
    }
}
