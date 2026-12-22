//! ODA 5.4.1 §§20.4.11–12 pp.114–115, §§20.4.16–17 pp.116–118.
//! R2000 entity links / R2010+ counted POLYLINE/VERTEX ownership.
//! Paired R2000 2D/3D and modern3D DXF tests; no coordinate sorting.
use crate::bits::BitReader;
use crate::common::{resolved, CommonEntity, EntityInfo};
use crate::error::{Error, ErrorKind, Limits, Result};
use crate::geometry::{bulge_arc, Ocs};
use crate::{Drawing, EntitySpace, PolylineSegment};
use std::collections::BTreeSet;

#[derive(Clone, Debug, PartialEq)]
pub struct LegacyVertex {
    pub info: EntityInfo,
    pub is_3d: bool,
    pub flags: u8,
    pub point: [f64; 3],
    pub start_width: f64,
    pub end_width: f64,
    pub bulge: f64,
    pub tangent: f64,
    pub vertex_id: Option<u32>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct LegacyPolyline {
    pub info: EntityInfo,
    pub is_3d: bool,
    pub flags: u16,
    pub curve_type: u16,
    pub start_width: f64,
    pub end_width: f64,
    pub thickness: f64,
    pub elevation: f64,
    pub extrusion: [f64; 3],
    pub first_vertex: u64,
    pub last_vertex: u64,
    pub seqend_handle: u64,
    pub vertex_handles: Vec<u64>,
    /// Modern files store this list explicitly; R2000 follows entity links.
    pub counted_vertices: bool,
}
impl LegacyPolyline {
    pub fn closed(&self) -> bool {
        self.flags & 1 != 0
    }
    pub fn fitted(&self) -> bool {
        self.flags & 6 != 0 || self.curve_type != 0
    }
    pub fn segment_count(&self) -> usize {
        self.vertex_handles.len().saturating_sub(1)
            + usize::from(self.closed() && !self.vertex_handles.is_empty())
    }
}
pub(crate) fn read_vertex(
    reader: BitReader<'_>,
    handle: u64,
    limits: &Limits,
    is_3d: bool,
) -> Result<LegacyVertex> {
    read_vertex_common(CommonEntity::begin(reader, handle, limits)?, is_3d, false)
}
pub(crate) fn read_vertex_common(
    mut c: CommonEntity<'_>,
    is_3d: bool,
    modern: bool,
) -> Result<LegacyVertex> {
    let r = &mut c.streams.data;
    let flags = r.byte()?;
    let point = [r.bit_double()?, r.bit_double()?, r.bit_double()?];
    let (start_width, end_width, bulge, tangent, vertex_id) = if is_3d {
        (0.0, 0.0, 0.0, 0.0, None)
    } else {
        let start = r.bit_double()?;
        let end = if start < 0.0 { -start } else { r.bit_double()? };
        let bulge = r.bit_double()?;
        let id = if modern { Some(r.bit_long()?) } else { None };
        (start.abs(), end, bulge, r.bit_double()?, id)
    };
    if end_width < 0.0 {
        return Err(r.error(ErrorKind::InvalidEncoding, "negative vertex end width"));
    }
    let info = c.finish()?;
    Ok(LegacyVertex {
        info,
        is_3d,
        flags,
        point,
        start_width,
        end_width,
        bulge,
        tangent,
        vertex_id,
    })
}
pub(crate) fn read_polyline(
    reader: BitReader<'_>,
    handle: u64,
    limits: &Limits,
    is_3d: bool,
) -> Result<LegacyPolyline> {
    read_polyline_common(
        CommonEntity::begin(reader, handle, limits)?,
        limits,
        is_3d,
        false,
    )
}
pub(crate) fn read_polyline_common(
    mut c: CommonEntity<'_>,
    limits: &Limits,
    is_3d: bool,
    modern: bool,
) -> Result<LegacyPolyline> {
    let handle = c.streams.handle;
    let r = &mut c.streams.data;
    let (flags, curve_type, start_width, end_width, thickness, elevation, extrusion) = if is_3d {
        let spline = r.byte()?;
        let closed = r.byte()?;
        let curve_type = if spline & 1 != 0 {
            5
        } else if spline & 2 != 0 {
            6
        } else {
            0
        };
        (
            u16::from(closed & 1) | 8 | if curve_type != 0 { 4 } else { 0 },
            curve_type,
            0.0,
            0.0,
            0.0,
            0.0,
            [0.0, 0.0, 1.0],
        )
    } else {
        let flags = r.bit_short()?;
        let curve_type = r.bit_short()?;
        let start = r.bit_double()?;
        let end = r.bit_double()?;
        let thickness = r.thickness()?;
        let elevation = r.bit_double()?;
        let extrusion = r.extrusion()?;
        Ocs::new(extrusion)?;
        (
            flags, curve_type, start, end, thickness, elevation, extrusion,
        )
    };
    let count = if modern { r.bit_long()? as usize } else { 0 };
    if count > limits.max_vertices {
        return Err(r.error(ErrorKind::LimitExceeded, "POLYLINE owned vertices"));
    }
    let info = c.references()?;
    let r = &mut c.streams.handles;
    let mut vertex_handles = Vec::new();
    let (first_vertex, last_vertex) = if modern {
        if count > r.remaining() / 8 {
            return Err(r.error(ErrorKind::UnexpectedEof, "owned vertices exceed handles"));
        }
        vertex_handles
            .try_reserve_exact(count)
            .map_err(|_| r.error(ErrorKind::LimitExceeded, "owned vertex handles allocation"))?;
        for _ in 0..count {
            vertex_handles.push(resolved(r, handle)?);
        }
        (
            vertex_handles.first().copied().unwrap_or(0),
            vertex_handles.last().copied().unwrap_or(0),
        )
    } else {
        (resolved(r, handle)?, resolved(r, handle)?)
    };
    let seqend_handle = resolved(r, handle)?;
    c.streams.handles_finished()?;
    Ok(LegacyPolyline {
        info,
        is_3d,
        flags,
        curve_type,
        start_width,
        end_width,
        thickness,
        elevation,
        extrusion,
        first_vertex,
        last_vertex,
        seqend_handle,
        vertex_handles,
        counted_vertices: modern,
    })
}
pub(crate) fn assemble(drawing: &mut Drawing, limits: &Limits) -> Result<()> {
    assemble_parts(
        &mut drawing.legacy_polylines,
        &drawing.vertices,
        &drawing.seqends,
        limits,
    )
}
pub(crate) fn assemble_parts(
    polys: &mut [LegacyPolyline],
    vertices: &std::collections::BTreeMap<u64, LegacyVertex>,
    seqends: &std::collections::BTreeMap<u64, EntityInfo>,
    limits: &Limits,
) -> Result<()> {
    let mut total = 0usize;
    for poly in polys {
        if !seqends.contains_key(&poly.seqend_handle) {
            return Err(Error::new(
                ErrorKind::InvalidStructure,
                0,
                "POLYLINE SEQEND missing",
            ));
        }
        if seqends[&poly.seqend_handle].space != EntitySpace::OwnedBy(poly.info.handle) {
            return Err(Error::new(
                ErrorKind::InvalidStructure,
                0,
                "POLYLINE SEQEND owner mismatch",
            ));
        }
        if poly.counted_vertices {
            let mut seen = BTreeSet::new();
            for handle in &poly.vertex_handles {
                if total >= limits.max_vertices {
                    return Err(Error::new(
                        ErrorKind::LimitExceeded,
                        0,
                        "POLYLINE owned vertex budget",
                    ));
                }
                if !seen.insert(*handle) {
                    return Err(Error::new(
                        ErrorKind::InvalidStructure,
                        0,
                        "duplicate owned vertex",
                    ));
                }
                let v = vertices.get(handle).ok_or_else(|| {
                    Error::new(ErrorKind::InvalidStructure, 0, "owned vertex missing")
                })?;
                if v.is_3d != poly.is_3d || v.info.space != EntitySpace::OwnedBy(poly.info.handle) {
                    return Err(Error::new(
                        ErrorKind::InvalidStructure,
                        0,
                        "owned vertex type/owner mismatch",
                    ));
                }
                total += 1;
            }
            continue;
        }
        if poly.first_vertex == 0 && poly.last_vertex == 0 {
            continue;
        }
        if poly.first_vertex == 0 || poly.last_vertex == 0 {
            return Err(Error::new(
                ErrorKind::InvalidStructure,
                0,
                "partial empty POLYLINE chain",
            ));
        }
        let mut current = poly.first_vertex;
        let mut visited = BTreeSet::new();
        loop {
            if total >= limits.max_vertices {
                return Err(Error::new(
                    ErrorKind::LimitExceeded,
                    0,
                    "POLYLINE linked vertex budget",
                ));
            }
            if !visited.insert(current) {
                return Err(Error::new(
                    ErrorKind::InvalidStructure,
                    0,
                    "cyclic POLYLINE vertex links",
                ));
            }
            let v = vertices.get(&current).ok_or_else(|| {
                Error::new(
                    ErrorKind::InvalidStructure,
                    0,
                    "POLYLINE vertex reference missing",
                )
            })?;
            if v.is_3d != poly.is_3d || v.info.space != EntitySpace::OwnedBy(poly.info.handle) {
                return Err(Error::new(
                    ErrorKind::InvalidStructure,
                    0,
                    "POLYLINE vertex type/owner mismatch",
                ));
            }
            poly.vertex_handles.try_reserve(1).map_err(|_| {
                Error::new(ErrorKind::LimitExceeded, 0, "POLYLINE chain allocation")
            })?;
            poly.vertex_handles.push(current);
            total += 1;
            if current == poly.last_vertex {
                break;
            }
            current = match v.info.next_entity {
                Some(next) => next,
                None => current.checked_add(1).ok_or_else(|| {
                    Error::new(
                        ErrorKind::InvalidStructure,
                        0,
                        "default vertex link overflow",
                    )
                })?,
            };
        }
    }
    Ok(())
}
impl Drawing {
    pub fn legacy_world_vertex(&self, polyline: usize, index: usize) -> Result<[f64; 3]> {
        let p = self
            .legacy_polylines
            .get(polyline)
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "POLYLINE index"))?;
        let h = p
            .vertex_handles
            .get(index)
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "POLYLINE vertex index"))?;
        let v = self
            .vertices
            .get(h)
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "POLYLINE vertex missing"))?;
        if p.is_3d {
            Ok(v.point)
        } else {
            Ocs::new(p.extrusion)?.to_world([v.point[0], v.point[1], p.elevation])
        }
    }
    pub fn legacy_segment(&self, polyline: usize, index: usize) -> Result<PolylineSegment> {
        let p = self
            .legacy_polylines
            .get(polyline)
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "POLYLINE index"))?;
        if p.fitted() {
            return Err(Error::new(
                ErrorKind::UnsupportedFeature,
                0,
                "fitted legacy POLYLINE geometry",
            ));
        }
        if index >= p.segment_count() {
            return Err(Error::new(
                ErrorKind::InvalidStructure,
                0,
                "POLYLINE segment index",
            ));
        }
        let next = (index + 1) % p.vertex_handles.len();
        let a = self
            .vertices
            .get(&p.vertex_handles[index])
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "POLYLINE vertex missing"))?;
        let b = self
            .vertices
            .get(&p.vertex_handles[next])
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "POLYLINE vertex missing"))?;
        if !p.is_3d {
            if let Some(arc) =
                bulge_arc([a.point[0], a.point[1]], [b.point[0], b.point[1]], a.bulge)?
            {
                let ocs = Ocs::new(p.extrusion)?;
                return Ok(PolylineSegment::Arc {
                    center: ocs.to_world([arc.center[0], arc.center[1], p.elevation])?,
                    radius: arc.radius,
                    ocs,
                    start_angle: arc.start_angle,
                    sweep: arc.sweep,
                });
            }
        }
        Ok(PolylineSegment::Line {
            start: self.legacy_world_vertex(polyline, index)?,
            end: self.legacy_world_vertex(polyline, next)?,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    #[ignore = "requires pinned R2018 PolyLine3D fixture"]
    fn counted_vertex_duplicates_missing_refs_seqend_owner_and_budget_fail() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let bytes = std::fs::read(std::path::Path::new(&dir).join("PolyLine3D-2018.dwg")).unwrap();
        let raw = crate::read_modern_primitives(&bytes, &Limits::default()).unwrap();
        let index = raw.legacy_polylines.iter().position(|p| p.is_3d).unwrap();
        let mut polys = raw.legacy_polylines.clone();
        let first = polys[index].vertex_handles[0];
        polys[index].vertex_handles.push(first);
        assert_eq!(
            assemble_parts(&mut polys, &raw.vertices, &raw.seqends, &Limits::default())
                .unwrap_err()
                .kind,
            ErrorKind::InvalidStructure
        );
        let mut vertices = raw.vertices.clone();
        vertices.remove(&first);
        assert_eq!(
            assemble_parts(
                &mut raw.legacy_polylines.clone(),
                &vertices,
                &raw.seqends,
                &Limits::default()
            )
            .unwrap_err()
            .kind,
            ErrorKind::InvalidStructure
        );
        let mut seqends = raw.seqends.clone();
        seqends
            .get_mut(&raw.legacy_polylines[index].seqend_handle)
            .unwrap()
            .space = EntitySpace::Model;
        assert_eq!(
            assemble_parts(
                &mut raw.legacy_polylines.clone(),
                &raw.vertices,
                &seqends,
                &Limits::default()
            )
            .unwrap_err()
            .kind,
            ErrorKind::InvalidStructure
        );
        let limits = Limits {
            max_vertices: 0,
            ..Limits::default()
        };
        assert_eq!(
            assemble_parts(
                &mut raw.legacy_polylines.clone(),
                &raw.vertices,
                &raw.seqends,
                &limits
            )
            .unwrap_err()
            .kind,
            ErrorKind::LimitExceeded
        );
    }
}
