//! Autodesk DXF OCS / Arbitrary Axis Algorithm documentation (2024), and
//! POLYLINE bulge definition tan(included_angle/4). Independent vector algebra.
//! Sources and analytical handedness/semicircle tests are recorded in README.
use crate::error::{Error, ErrorKind, Result};

fn invalid(context: &'static str) -> Error {
    Error::new(ErrorKind::InvalidEncoding, 0, context)
}
pub(crate) fn finite<const N: usize>(p: [f64; N]) -> Result<[f64; N]> {
    if p.iter().all(|v| v.is_finite()) {
        Ok(p)
    } else {
        Err(invalid("nonfinite derived geometry"))
    }
}
fn cross(a: [f64; 3], b: [f64; 3]) -> [f64; 3] {
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]
}
fn unit(a: [f64; 3]) -> Result<[f64; 3]> {
    finite(a)?;
    let max = a.iter().map(|x| x.abs()).fold(0.0, f64::max);
    if max == 0.0 {
        return Err(invalid("zero extrusion vector"));
    }
    let a = a.map(|v| v / max);
    let n = a[0].hypot(a[1]).hypot(a[2]);
    Ok(a.map(|v| v / n))
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Ocs {
    pub x: [f64; 3],
    pub y: [f64; 3],
    pub z: [f64; 3],
}
impl Ocs {
    pub fn new(normal: [f64; 3]) -> Result<Self> {
        let z = unit(normal)?;
        let seed = if z[0].abs() < 1.0 / 64.0 && z[1].abs() < 1.0 / 64.0 {
            [0.0, 1.0, 0.0]
        } else {
            [0.0, 0.0, 1.0]
        };
        let x = unit(cross(seed, z))?;
        let y = cross(z, x);
        Ok(Self { x, y, z })
    }
    pub fn to_world(self, p: [f64; 3]) -> Result<[f64; 3]> {
        finite(std::array::from_fn(|i| {
            self.x[i] * p[0] + self.y[i] * p[1] + self.z[i] * p[2]
        }))
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct BulgeArc {
    pub center: [f64; 2],
    pub radius: f64,
    pub start_angle: f64,
    pub sweep: f64,
}

pub fn bulge_arc(start: [f64; 2], end: [f64; 2], bulge: f64) -> Result<Option<BulgeArc>> {
    finite(start)?;
    finite(end)?;
    finite([bulge])?;
    if bulge == 0.0 {
        return Ok(None);
    }
    let dx = end[0] - start[0];
    let dy = end[1] - start[1];
    let length = dx.hypot(dy);
    if length == 0.0 || !length.is_finite() {
        return Err(invalid("bulge with degenerate chord"));
    }
    let offset = length * 0.25 * (1.0 / bulge - bulge);
    let center = finite([
        start[0] + dx * 0.5 - dy / length * offset,
        start[1] + dy * 0.5 + dx / length * offset,
    ])?;
    let radius = length * 0.25 * (bulge.abs() + 1.0 / bulge.abs());
    finite([radius])?;
    Ok(Some(BulgeArc {
        center,
        radius,
        start_angle: (start[1] - center[1]).atan2(start[0] - center[0]),
        sweep: 4.0 * bulge.atan(),
    }))
}
