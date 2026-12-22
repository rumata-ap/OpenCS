//! Own ODA5.4.1 §20.4.75 pp188–191, §20.3 fixed/dynamic type distinction.
//! Raw fixed-type0x4E HATCH reader. Dynamic class numbers are skipped;
//! boundaries/patterns are preserved, not yet filled or converted to FEM objects.
use crate::{
    bits::BitReader,
    common::{resolved, CommonEntity},
    r2000, CadText, EntityInfo, Error, ErrorKind, Limits, Result, Version,
};
use std::{borrow::Cow, collections::BTreeMap};

#[derive(Clone, Debug, PartialEq)]
pub struct GradientColor {
    pub position: f64,
    pub index: u16,
    pub rgb: u32,
    pub ignored: u8,
}
#[derive(Clone, Debug, PartialEq)]
pub struct Gradient {
    pub enabled: u32,
    pub reserved: u32,
    pub angle: f64,
    pub shift: f64,
    pub single_color: u32,
    pub tint: f64,
    pub colors: Vec<GradientColor>,
    pub name: CadText,
}
#[derive(Clone, Debug, PartialEq)]
pub struct SplineBoundary {
    pub degree: u32,
    pub rational: bool,
    pub periodic: bool,
    pub knots: Vec<f64>,
    pub controls: Vec<[f64; 2]>,
    pub weights: Vec<f64>,
    pub fit_points: Vec<[f64; 2]>,
    pub start_tangent: Option<[f64; 2]>,
    pub end_tangent: Option<[f64; 2]>,
}
#[derive(Clone, Debug, PartialEq)]
pub enum Edge {
    Line {
        start: [f64; 2],
        end: [f64; 2],
    },
    Arc {
        center: [f64; 2],
        radius: f64,
        start: f64,
        end: f64,
        ccw: bool,
    },
    Ellipse {
        center: [f64; 2],
        major: [f64; 2],
        ratio: f64,
        start: f64,
        end: f64,
        ccw: bool,
    },
    Spline(SplineBoundary),
}
#[derive(Clone, Debug, PartialEq)]
pub struct HatchVertex {
    pub point: [f64; 2],
    pub bulge: f64,
}
#[derive(Clone, Debug, PartialEq)]
pub enum BoundaryGeometry {
    Edges(Vec<Edge>),
    Polyline {
        closed: bool,
        bulges_present: bool,
        vertices: Vec<HatchVertex>,
    },
}
#[derive(Clone, Debug, PartialEq)]
pub struct Boundary {
    pub flags: u32,
    pub geometry: BoundaryGeometry,
    pub object_handles: Vec<u64>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct PatternLine {
    pub angle: f64,
    pub origin: [f64; 2],
    pub offset: [f64; 2],
    pub dashes: Vec<f64>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct Pattern {
    pub angle: f64,
    pub scale: f64,
    pub double_hatch: bool,
    pub lines: Vec<PatternLine>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct Hatch {
    pub info: EntityInfo,
    pub elevation: f64,
    pub extrusion: [f64; 3],
    pub name: CadText,
    pub solid: bool,
    pub associative: bool,
    pub gradient: Option<Gradient>,
    pub paths: Vec<Boundary>,
    pub style: u16,
    pub pattern_type: u16,
    pub pattern: Option<Pattern>,
    pub pixel_size: Option<f64>,
    pub seeds: Vec<[f64; 2]>,
}
pub(crate) struct Budget {
    pub(crate) used: usize,
    pub(crate) limit: usize,
}
impl Budget {
    fn add(&mut self, count: usize, r: &BitReader<'_>, minimum_bits: usize) -> Result<()> {
        if count > self.limit.saturating_sub(self.used) {
            return Err(r.error(
                ErrorKind::LimitExceeded,
                "HATCH aggregate boundary/pattern items",
            ));
        }
        if minimum_bits != 0 && count > r.remaining() / minimum_bits {
            return Err(r.error(ErrorKind::UnexpectedEof, "HATCH array exceeds record"));
        }
        self.used += count;
        Ok(())
    }
}
fn reserve<T>(count: usize, r: &BitReader<'_>) -> Result<Vec<T>> {
    let mut v = Vec::new();
    v.try_reserve_exact(count)
        .map_err(|_| r.error(ErrorKind::LimitExceeded, "HATCH array allocation"))?;
    Ok(v)
}
fn p2(r: &mut BitReader<'_>) -> Result<[f64; 2]> {
    Ok([r.raw_double()?, r.raw_double()?])
}
fn b2(r: &mut BitReader<'_>) -> Result<[f64; 2]> {
    Ok([r.bit_double()?, r.bit_double()?])
}
fn text(
    data: &mut BitReader<'_>,
    strings: &mut Option<BitReader<'_>>,
    code_page: u16,
) -> Result<CadText> {
    let value = if let Some(s) = strings {
        CadText::from_unicode(crate::object_streams::unicode(s)?)
    } else {
        crate::text::read(data, code_page)?
    };
    value.to_utf8()?;
    Ok(value)
}
fn edge(r: &mut BitReader<'_>, version: Version, budget: &mut Budget) -> Result<Edge> {
    Ok(match r.byte()? {
        1 => Edge::Line {
            start: p2(r)?,
            end: p2(r)?,
        },
        2 => {
            let center = p2(r)?;
            let radius = r.bit_double()?;
            let start = r.bit_double()?;
            let end = r.bit_double()?;
            let ccw = r.bit()?;
            if radius <= 0. {
                return Err(r.error(ErrorKind::InvalidEncoding, "HATCH arc radius"));
            }
            Edge::Arc {
                center,
                radius,
                start,
                end,
                ccw,
            }
        }
        3 => {
            let center = p2(r)?;
            let major = p2(r)?;
            let ratio = r.bit_double()?;
            let start = r.bit_double()?;
            let end = r.bit_double()?;
            let ccw = r.bit()?;
            if major == [0.; 2] || ratio <= 0. || ratio > 1. {
                return Err(r.error(ErrorKind::InvalidEncoding, "HATCH ellipse axes"));
            }
            Edge::Ellipse {
                center,
                major,
                ratio,
                start,
                end,
                ccw,
            }
        }
        4 => {
            let degree = r.bit_long()?;
            let rational = r.bit()?;
            let periodic = r.bit()?;
            if degree == 0 || degree > 32 {
                return Err(r.error(ErrorKind::UnsupportedFeature, "HATCH spline degree"));
            }
            let nk = r.bit_long()? as usize;
            let np = r.bit_long()? as usize;
            budget.add(nk, r, 2)?;
            budget.add(np, r, 128)?;
            let mut knots = reserve(nk, r)?;
            for _ in 0..nk {
                knots.push(r.bit_double()?);
            }
            if knots.windows(2).any(|v| v[0] > v[1]) {
                return Err(r.error(ErrorKind::InvalidEncoding, "HATCH spline knot order"));
            }
            let mut controls = reserve(np, r)?;
            let mut weights = reserve(if rational { np } else { 0 }, r)?;
            for _ in 0..np {
                controls.push(p2(r)?);
                if rational {
                    let w = r.bit_double()?;
                    if w <= 0. {
                        return Err(r.error(ErrorKind::InvalidEncoding, "HATCH spline weight"));
                    }
                    weights.push(w);
                }
            }
            let (fit_points, start_tangent, end_tangent) =
                if matches!(version, Version::R2010 | Version::R2013 | Version::R2018) {
                    let count = r.bit_long()? as usize;
                    budget.add(count, r, 128)?;
                    let mut fit = reserve(count, r)?;
                    for _ in 0..count {
                        fit.push(p2(r)?);
                    }
                    (fit, Some(p2(r)?), Some(p2(r)?))
                } else {
                    (vec![], None, None)
                };
            Edge::Spline(SplineBoundary {
                degree,
                rational,
                periodic,
                knots,
                controls,
                weights,
                fit_points,
                start_tangent,
                end_tangent,
            })
        }
        _ => return Err(r.error(ErrorKind::UnsupportedFeature, "unknown HATCH boundary edge")),
    })
}
pub(crate) fn read_common(
    mut c: CommonEntity<'_>,
    mut strings: Option<BitReader<'_>>,
    code_page: u16,
    version: Version,
    budget: &mut Budget,
) -> Result<Hatch> {
    let r = &mut c.streams.data;
    let gradient = if version != Version::R2000 {
        let enabled = r.bit_long()?;
        let reserved = r.bit_long()?;
        let angle = r.bit_double()?;
        let shift = r.bit_double()?;
        let single_color = r.bit_long()?;
        let tint = r.bit_double()?;
        let count = r.bit_long()? as usize;
        budget.add(count, r, 14)?;
        let mut colors = reserve(count, r)?;
        for _ in 0..count {
            colors.push(GradientColor {
                position: r.bit_double()?,
                index: r.bit_short()?,
                rgb: r.bit_long()?,
                ignored: r.byte()?,
            });
        }
        let name = text(r, &mut strings, code_page)?;
        Some(Gradient {
            enabled,
            reserved,
            angle,
            shift,
            single_color,
            tint,
            colors,
            name,
        })
    } else {
        None
    };
    let elevation = r.bit_double()?;
    let extrusion = [r.bit_double()?, r.bit_double()?, r.bit_double()?];
    crate::geometry::Ocs::new(extrusion)?;
    let name = text(r, &mut strings, code_page)?;
    let solid = r.bit()?;
    let associative = r.bit()?;
    let count = r.bit_long()? as usize;
    budget.add(count, r, 4)?;
    let mut paths = reserve(count, r)?;
    let mut handle_counts = reserve(count, r)?;
    let mut derived = false;
    for _ in 0..count {
        let flags = r.bit_long()?;
        derived |= flags & 4 != 0;
        let geometry = if flags & 2 == 0 {
            let count = r.bit_long()? as usize;
            budget.add(count, r, 8)?;
            let mut edges = reserve(count, r)?;
            for _ in 0..count {
                edges.push(edge(r, version, budget)?);
            }
            BoundaryGeometry::Edges(edges)
        } else {
            let bulges_present = r.bit()?;
            let closed = r.bit()?;
            let count = r.bit_long()? as usize;
            budget.add(count, r, 128)?;
            let mut vertices = reserve(count, r)?;
            for _ in 0..count {
                vertices.push(HatchVertex {
                    point: p2(r)?,
                    bulge: if bulges_present { r.bit_double()? } else { 0. },
                });
            }
            BoundaryGeometry::Polyline {
                closed,
                bulges_present,
                vertices,
            }
        };
        let handles = r.bit_long()? as usize;
        budget.add(handles, r, 0)?;
        handle_counts.push(handles);
        paths.push(Boundary {
            flags,
            geometry,
            object_handles: vec![],
        });
    }
    let style = r.bit_short()?;
    let pattern_type = r.bit_short()?;
    if style > 2 || pattern_type > 2 {
        return Err(r.error(ErrorKind::InvalidEncoding, "HATCH style/pattern type"));
    }
    let pattern = if !solid {
        let angle = r.bit_double()?;
        let scale = r.bit_double()?;
        let double_hatch = r.bit()?;
        let count = usize::from(r.bit_short()?);
        budget.add(count, r, 12)?;
        let mut lines = reserve(count, r)?;
        for _ in 0..count {
            let angle = r.bit_double()?;
            let origin = b2(r)?;
            let offset = b2(r)?;
            let count = usize::from(r.bit_short()?);
            budget.add(count, r, 2)?;
            let mut dashes = reserve(count, r)?;
            for _ in 0..count {
                dashes.push(r.bit_double()?);
            }
            lines.push(PatternLine {
                angle,
                origin,
                offset,
                dashes,
            });
        }
        Some(Pattern {
            angle,
            scale,
            double_hatch,
            lines,
        })
    } else {
        None
    };
    let pixel_size = if derived { Some(r.bit_double()?) } else { None };
    let count = r.bit_long()? as usize;
    budget.add(count, r, 128)?;
    let mut seeds = reserve(count, r)?;
    for _ in 0..count {
        seeds.push(p2(r)?);
    }
    if let Some(s) = &strings {
        if s.remaining() != 0 {
            return Err(s.error(ErrorKind::InvalidStructure, "trailing HATCH string data"));
        }
    }
    let info = c.references()?;
    for (path, count) in paths.iter_mut().zip(handle_counts) {
        path.object_handles = reserve(count, &c.streams.handles)?;
        for _ in 0..count {
            path.object_handles
                .push(resolved(&mut c.streams.handles, info.handle)?);
        }
    }
    c.streams.handles_finished()?;
    Ok(Hatch {
        info,
        elevation,
        extrusion,
        name,
        solid,
        associative,
        gradient,
        paths,
        style,
        pattern_type,
        pattern,
        pixel_size,
        seeds,
    })
}
#[derive(Clone, Debug)]
pub struct Hatches {
    pub version: Version,
    pub object_count: usize,
    pub hatches: Vec<Hatch>,
    pub skipped: BTreeMap<u16, usize>,
}
pub fn read_hatches(bytes: &[u8], limits: &Limits) -> Result<Hatches> {
    if bytes.len() > limits.max_file_bytes {
        return Err(Error::new(ErrorKind::LimitExceeded, 0, "HATCH input size"));
    }
    let version = crate::detect_version(bytes)?;
    if !matches!(
        version,
        Version::R2000 | Version::R2007 | Version::R2010 | Version::R2013 | Version::R2018
    ) {
        return Err(Error::new(
            ErrorKind::UnsupportedVersion,
            0,
            "HATCH prototype versions",
        ));
    }
    let (objects, locations, code_page) = if version == Version::R2000 {
        let header = r2000::header(bytes)?;
        let map = header
            .sections
            .iter()
            .find(|s| s.id == 2)
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "HATCH object map"))?;
        (
            Cow::Borrowed(bytes),
            r2000::object_map(bytes, map, limits)?,
            header.code_page,
        )
    } else {
        let (objects, map) = if version == Version::R2007 {
            let c = crate::r2007_container::open_r2007_container(bytes, limits)?;
            (c.section("AcDb:AcDbObjects")?, c.section("AcDb:Handles")?)
        } else {
            let c = crate::open_modern_container(bytes, limits)?;
            (c.section("AcDb:AcDbObjects")?, c.section("AcDb:Handles")?)
        };
        let locations = r2000::object_map_data(&map, 0, objects.len(), limits)?;
        (Cow::Owned(objects), locations, 65001)
    };
    let mut output = Hatches {
        version,
        object_count: locations.len(),
        hatches: vec![],
        skipped: BTreeMap::new(),
    };
    let mut budget = Budget {
        used: 0,
        limit: limits.max_hatch_items,
    };
    for location in locations {
        let (r, end, ty) = if matches!(version, Version::R2000 | Version::R2007) {
            let mut r = r2000::record(&objects, location, limits)?;
            let ty = r.bit_short()?;
            let end = if version == Version::R2007 {
                r.u32_le()? as usize
            } else {
                0
            };
            (r, end, ty)
        } else {
            let (mut r, end) = crate::modern_objects::record(&objects, location, limits)?;
            let ty = crate::modern_objects::object_type(&mut r)?;
            (r, end, ty)
        };
        if ty == 0 {
            return Err(Error::new(
                ErrorKind::InvalidStructure,
                location.offset,
                "zero HATCH scan object type",
            ));
        }
        if ty != 0x4e {
            *output.skipped.entry(ty).or_default() += 1;
            continue;
        }
        let (common, strings) = if version == Version::R2000 {
            (CommonEntity::begin(r, location.handle, limits)?, None)
        } else {
            let (c, s) = CommonEntity::begin_modern_text(r, end, location.handle, version, limits)?;
            (c, Some(s))
        };
        output.hatches.push(read_common(
            common,
            strings,
            code_page,
            version,
            &mut budget,
        )?);
    }
    Ok(output)
}
