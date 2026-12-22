//! Own ODA5.4.1 §20.4.39 p136 and Autodesk ELLIPSE WCS parameterization.
//! Raw ellipse fields, checked common streams and CRC;
//! no UI/layout or claim about unknown CAD classes. Paired DXF tests below.
use crate::{
    bits::BitReader, common::CommonEntity, r2000, Affine3, EntityInfo, Error, ErrorKind, Limits,
    Result, Version,
};
use std::{borrow::Cow, collections::BTreeMap, f64::consts::TAU};

fn invalid(context: &'static str) -> Error {
    Error::new(ErrorKind::InvalidEncoding, 0, context)
}
#[derive(Clone, Debug, PartialEq)]
pub struct Ellipse {
    pub info: EntityInfo,
    /// Both center and major axis vector are already WCS, not OCS.
    pub center: [f64; 3],
    pub major: [f64; 3],
    pub extrusion: [f64; 3],
    pub ratio: f64,
    pub start: f64,
    pub end: f64,
}
impl Ellipse {
    pub fn minor(&self) -> Result<[f64; 3]> {
        crate::geometry::finite(self.major)?;
        if !self.ratio.is_finite() || self.ratio <= 0. || self.ratio > 1. {
            return Err(invalid("ellipse axis ratio"));
        }
        let normal = crate::geometry::Ocs::new(self.extrusion)?.z;
        let scale = self.major.iter().map(|v| v.abs()).fold(0., f64::max);
        if scale == 0. {
            return Err(invalid("zero ellipse major axis"));
        }
        let unit = self.major.map(|v| v / scale);
        let dot = (0..3).map(|i| normal[i] * unit[i]).sum::<f64>();
        if dot.abs() > 1e-9 * unit[0].hypot(unit[1]).hypot(unit[2]) {
            return Err(invalid("ellipse major axis outside plane"));
        }
        crate::geometry::finite([
            (normal[1] * self.major[2] - normal[2] * self.major[1]) * self.ratio,
            (normal[2] * self.major[0] - normal[0] * self.major[2]) * self.ratio,
            (normal[0] * self.major[1] - normal[1] * self.major[0]) * self.ratio,
        ])
    }
    pub fn sweep(&self) -> Result<f64> {
        let delta = self.end - self.start;
        if !delta.is_finite() || delta.abs() > TAU + 1e-10 {
            return Err(invalid("ellipse parameter interval"));
        }
        Ok(if (delta.abs() - TAU).abs() < 1e-10 {
            TAU
        } else {
            delta.rem_euclid(TAU)
        })
    }
    pub fn closed(&self) -> Result<bool> {
        Ok(self.sweep()? == TAU)
    }
    pub fn point(&self, t: f64) -> Result<[f64; 3]> {
        if !t.is_finite() {
            return Err(invalid("ellipse point parameter"));
        }
        let minor = self.minor()?;
        crate::geometry::finite(std::array::from_fn(|i| {
            self.center[i] + self.major[i] * t.cos() + minor[i] * t.sin()
        }))
    }
    /// Center is transformed as a point, axes as vectors. Shear/reflection stay.
    pub fn placed_axes(&self, transform: Affine3) -> Result<[[f64; 3]; 3]> {
        let center = transform.point(self.center)?;
        let minor = self.minor()?;
        let vector = |axis: [f64; 3]| {
            crate::geometry::finite(std::array::from_fn(|i| {
                (0..3).map(|j| transform.rows[i][j] * axis[j]).sum()
            }))
        };
        Ok([center, vector(self.major)?, vector(minor)?])
    }
}
fn point(r: &mut BitReader<'_>) -> Result<[f64; 3]> {
    Ok([r.bit_double()?, r.bit_double()?, r.bit_double()?])
}
pub(crate) fn read_common(mut c: CommonEntity<'_>) -> Result<Ellipse> {
    let r = &mut c.streams.data;
    let center = point(r)?;
    let major = point(r)?;
    let extrusion = point(r)?;
    let ratio = r.bit_double()?;
    let start = r.bit_double()?;
    let end = r.bit_double()?;
    let ellipse = Ellipse {
        info: c.finish()?,
        center,
        major,
        extrusion,
        ratio,
        start,
        end,
    };
    ellipse.minor()?;
    ellipse.sweep()?;
    ellipse.point(start)?;
    ellipse.point(end)?;
    Ok(ellipse)
}
#[derive(Clone, Debug)]
pub struct Ellipses {
    pub version: Version,
    pub object_count: usize,
    pub ellipses: Vec<Ellipse>,
    pub skipped: BTreeMap<u16, usize>,
}
pub fn read_ellipses(bytes: &[u8], limits: &Limits) -> Result<Ellipses> {
    if bytes.len() > limits.max_file_bytes {
        return Err(Error::new(
            ErrorKind::LimitExceeded,
            0,
            "ellipse input size",
        ));
    }
    let version = crate::detect_version(bytes)?;
    if !matches!(
        version,
        Version::R2000 | Version::R2007 | Version::R2010 | Version::R2013 | Version::R2018
    ) {
        return Err(Error::new(
            ErrorKind::UnsupportedVersion,
            0,
            "ellipse prototype versions",
        ));
    }
    let (objects, locations) = if version == Version::R2000 {
        let header = r2000::header(bytes)?;
        let map = header
            .sections
            .iter()
            .find(|s| s.id == 2)
            .ok_or_else(|| Error::new(ErrorKind::InvalidStructure, 0, "ellipse object map"))?;
        (Cow::Borrowed(bytes), r2000::object_map(bytes, map, limits)?)
    } else {
        let (objects, map) = if version == Version::R2007 {
            let container = crate::r2007_container::open_r2007_container(bytes, limits)?;
            (
                container.section("AcDb:AcDbObjects")?,
                container.section("AcDb:Handles")?,
            )
        } else {
            let container = crate::open_modern_container(bytes, limits)?;
            (
                container.section("AcDb:AcDbObjects")?,
                container.section("AcDb:Handles")?,
            )
        };
        let locations = r2000::object_map_data(&map, 0, objects.len(), limits)?;
        (Cow::Owned(objects), locations)
    };
    let mut output = Ellipses {
        version,
        object_count: locations.len(),
        ellipses: vec![],
        skipped: BTreeMap::new(),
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
                "zero ellipse scan object type",
            ));
        }
        if ty != 0x23 {
            *output.skipped.entry(ty).or_default() += 1;
            continue;
        }
        let common = if version == Version::R2000 {
            CommonEntity::begin(r, location.handle, limits)?
        } else {
            CommonEntity::begin_modern(r, end, location.handle, version, limits)?
        };
        output.ellipses.push(read_common(common)?);
    }
    Ok(output)
}
