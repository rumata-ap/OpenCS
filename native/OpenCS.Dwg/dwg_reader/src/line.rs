//! ODA 5.4.1 §§20.4.1–20.4.2 pp.106–108, §20.4.21 p.120, §28 p.261.
//! R2000 common entity, LINE fields and common references. No scanning/fallback.
//! Tested against AutoCAD's published coordinate dump for Line.dwg (2000).

use crate::bits::BitReader;
use crate::error::{Limits, Result};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum EntitySpace {
    Model,
    Paper,
    OwnedBy(u64),
}

#[derive(Clone, Debug, PartialEq)]
pub struct Line {
    pub handle: u64,
    pub space: EntitySpace,
    pub layer_handle: u64,
    pub start: [f64; 3],
    pub end: [f64; 3],
    pub thickness: f64,
    pub extrusion: [f64; 3],
    pub color_index: u16,
    pub true_color: Option<u32>,
    pub transparency: Option<u32>,
    pub color_book_handle: Option<u64>,
    pub shadow_flags: Option<u8>,
    pub shadow_handle: Option<u64>,
    pub invisible: bool,
}

pub(crate) fn read(reader: BitReader<'_>, expected_handle: u64, limits: &Limits) -> Result<Line> {
    read_common(crate::common::CommonEntity::begin(
        reader,
        expected_handle,
        limits,
    )?)
}
pub(crate) fn read_common(mut common: crate::common::CommonEntity<'_>) -> Result<Line> {
    let reader = &mut common.streams.data;
    let z_zero = reader.bit()?;
    let x1 = reader.raw_double()?;
    let x2 = reader.default_double(x1)?;
    let y1 = reader.raw_double()?;
    let y2 = reader.default_double(y1)?;
    let (z1, z2) = if z_zero {
        (0.0, 0.0)
    } else {
        let z = reader.raw_double()?;
        (z, reader.default_double(z)?)
    };
    let thickness = reader.thickness()?;
    let extrusion = reader.extrusion()?;
    let info = common.finish()?;
    Ok(Line {
        handle: info.handle,
        space: info.space,
        layer_handle: info.layer_handle,
        start: [x1, y1, z1],
        end: [x2, y2, z2],
        thickness,
        extrusion,
        color_index: info.color_index,
        true_color: info.true_color,
        transparency: info.transparency,
        color_book_handle: info.color_book_handle,
        shadow_flags: info.shadow_flags,
        shadow_handle: info.shadow_handle,
        invisible: info.invisible,
    })
}
