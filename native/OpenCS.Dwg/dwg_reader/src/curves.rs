//! ODA 5.4.1 §§20.4.18/20.4.20 pp.118–120; §20.4.85 pp.204–205.
//! R2000/R2010+ ARC/CIRCLE/LWPOLYLINE, including modern BL vertex IDs.
//! Verified against public DXF records; common streams are separate.
use crate::bits::BitReader;
use crate::common::{CommonEntity, EntityInfo};
use crate::error::{Error, ErrorKind, Limits, Result};
use crate::geometry::{bulge_arc, Ocs};

#[derive(Clone, Debug, PartialEq)]
pub struct Circle {
    pub info: EntityInfo,
    pub center: [f64; 3],
    pub radius: f64,
    pub thickness: f64,
    pub extrusion: [f64; 3],
}
impl Circle {
    pub fn world_center(&self) -> Result<[f64; 3]> {
        Ocs::new(self.extrusion)?.to_world(self.center)
    }
    pub fn world_point(&self, angle: f64) -> Result<[f64; 3]> {
        Ocs::new(self.extrusion)?.to_world([
            self.center[0] + self.radius * angle.cos(),
            self.center[1] + self.radius * angle.sin(),
            self.center[2],
        ])
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Arc {
    pub circle: Circle,
    pub start_angle: f64,
    pub end_angle: f64,
}
impl Arc {
    pub fn sweep(&self) -> f64 {
        (self.end_angle - self.start_angle).rem_euclid(std::f64::consts::TAU)
    }
    pub fn start_point(&self) -> Result<[f64; 3]> {
        self.circle.world_point(self.start_angle)
    }
    pub fn end_point(&self) -> Result<[f64; 3]> {
        self.circle.world_point(self.end_angle)
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Vertex {
    pub point: [f64; 2],
    pub bulge: f64,
    pub start_width: f64,
    pub end_width: f64,
    pub vertex_id: Option<u32>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct LwPolyline {
    pub info: EntityInfo,
    pub flags: u16,
    pub constant_width: f64,
    pub elevation: f64,
    pub thickness: f64,
    pub extrusion: [f64; 3],
    pub vertices: Vec<Vertex>,
}
#[derive(Clone, Debug, PartialEq)]
pub enum PolylineSegment {
    Line {
        start: [f64; 3],
        end: [f64; 3],
    },
    Arc {
        center: [f64; 3],
        radius: f64,
        ocs: Ocs,
        start_angle: f64,
        sweep: f64,
    },
}
impl LwPolyline {
    /// DWG internal bits 512/256 correspond to DXF closed/plinegen 1/128.
    /// Verified on the paired public sample, including positive/negative bulges.
    pub fn closed(&self) -> bool {
        self.flags & 512 != 0
    }
    pub fn plinegen(&self) -> bool {
        self.flags & 256 != 0
    }
    pub fn segment_count(&self) -> usize {
        self.vertices.len().saturating_sub(1)
            + usize::from(self.closed() && !self.vertices.is_empty())
    }
    pub fn world_vertex(&self, index: usize) -> Result<[f64; 3]> {
        let v = self
            .vertices
            .get(index)
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "polyline vertex index"))?;
        Ocs::new(self.extrusion)?.to_world([v.point[0], v.point[1], self.elevation])
    }
    pub fn segment(&self, index: usize) -> Result<PolylineSegment> {
        if index >= self.segment_count() {
            return Err(Error::new(
                ErrorKind::InvalidStructure,
                0,
                "polyline segment index",
            ));
        }
        let a = &self.vertices[index];
        let b = &self.vertices[(index + 1) % self.vertices.len()];
        let ocs = Ocs::new(self.extrusion)?;
        if let Some(arc) = bulge_arc(a.point, b.point, a.bulge)? {
            Ok(PolylineSegment::Arc {
                center: ocs.to_world([arc.center[0], arc.center[1], self.elevation])?,
                radius: arc.radius,
                ocs,
                start_angle: arc.start_angle,
                sweep: arc.sweep,
            })
        } else {
            Ok(PolylineSegment::Line {
                start: self.world_vertex(index)?,
                end: self.world_vertex((index + 1) % self.vertices.len())?,
            })
        }
    }
}

fn point(reader: &mut BitReader<'_>) -> Result<[f64; 3]> {
    Ok([
        reader.bit_double()?,
        reader.bit_double()?,
        reader.bit_double()?,
    ])
}
pub(crate) fn read_circle(
    reader: BitReader<'_>,
    handle: u64,
    limits: &Limits,
    is_arc: bool,
) -> Result<(Circle, Option<[f64; 2]>)> {
    read_circle_common(CommonEntity::begin(reader, handle, limits)?, is_arc)
}
pub(crate) fn read_circle_common(
    mut c: CommonEntity<'_>,
    is_arc: bool,
) -> Result<(Circle, Option<[f64; 2]>)> {
    let r = &mut c.streams.data;
    let center = point(r)?;
    let radius = r.bit_double()?;
    if radius <= 0.0 {
        return Err(r.error(ErrorKind::InvalidEncoding, "nonpositive radius"));
    }
    let thickness = r.thickness()?;
    let extrusion = r.extrusion()?;
    Ocs::new(extrusion)?;
    let angles = if is_arc {
        Some([r.bit_double()?, r.bit_double()?])
    } else {
        None
    };
    let info = c.finish()?;
    Ok((
        Circle {
            info,
            center,
            radius,
            thickness,
            extrusion,
        },
        angles,
    ))
}

pub(crate) fn read_lwpolyline(
    reader: BitReader<'_>,
    handle: u64,
    limits: &Limits,
) -> Result<LwPolyline> {
    read_lwpolyline_common(CommonEntity::begin(reader, handle, limits)?, limits, false)
}
pub(crate) fn read_lwpolyline_common(
    mut c: CommonEntity<'_>,
    limits: &Limits,
    modern: bool,
) -> Result<LwPolyline> {
    let r = &mut c.streams.data;
    let flags = r.bit_short()?;
    let constant_width = if flags & 4 != 0 { r.bit_double()? } else { 0.0 };
    let elevation = if flags & 8 != 0 { r.bit_double()? } else { 0.0 };
    let thickness = if flags & 2 != 0 { r.bit_double()? } else { 0.0 };
    let extrusion = if flags & 1 != 0 {
        point(r)?
    } else {
        [0.0, 0.0, 1.0]
    };
    Ocs::new(extrusion)?;
    let count = r.bit_long()? as usize;
    let bulges = if flags & 16 != 0 {
        r.bit_long()? as usize
    } else {
        0
    };
    let ids = if modern && flags & 1024 != 0 {
        r.bit_long()? as usize
    } else {
        0
    };
    let widths = if flags & 32 != 0 {
        r.bit_long()? as usize
    } else {
        0
    };
    if count > limits.max_vertices {
        return Err(r.error(ErrorKind::LimitExceeded, "polyline vertices"));
    }
    if (bulges != 0 && bulges != count)
        || (widths != 0 && widths != count)
        || (ids != 0 && ids != count)
    {
        return Err(r.error(ErrorKind::InvalidStructure, "polyline attribute counts"));
    }
    let minimum = count
        .checked_mul(4)
        .and_then(|v| bulges.checked_mul(2).and_then(|n| v.checked_add(n)))
        .and_then(|v| ids.checked_mul(2).and_then(|n| v.checked_add(n)))
        .and_then(|v| widths.checked_mul(4).and_then(|n| v.checked_add(n)));
    if minimum.is_none_or(|minimum| minimum > r.remaining()) {
        return Err(r.error(ErrorKind::UnexpectedEof, "polyline arrays exceed record"));
    }
    let mut vertices = Vec::new();
    vertices
        .try_reserve_exact(count)
        .map_err(|_| r.error(ErrorKind::LimitExceeded, "polyline allocation"))?;
    for i in 0..count {
        let point = if i == 0 {
            [r.raw_double()?, r.raw_double()?]
        } else {
            let p: &Vertex = &vertices[i - 1];
            [r.default_double(p.point[0])?, r.default_double(p.point[1])?]
        };
        vertices.push(Vertex {
            point,
            bulge: 0.0,
            start_width: constant_width,
            end_width: constant_width,
            vertex_id: None,
        });
    }
    for v in vertices.iter_mut().take(bulges) {
        v.bulge = r.bit_double()?;
    }
    for v in vertices.iter_mut().take(ids) {
        v.vertex_id = Some(r.bit_long()?);
    }
    for v in vertices.iter_mut().take(widths) {
        v.start_width = r.bit_double()?;
        v.end_width = r.bit_double()?;
    }
    if constant_width < 0.0
        || vertices
            .iter()
            .any(|v| v.start_width < 0.0 || v.end_width < 0.0)
    {
        return Err(r.error(ErrorKind::InvalidEncoding, "negative polyline width"));
    }
    let info = c.finish()?;
    Ok(LwPolyline {
        info,
        flags,
        constant_width,
        elevation,
        thickness,
        extrusion,
        vertices,
    })
}
