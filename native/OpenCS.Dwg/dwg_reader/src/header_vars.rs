//! ODA Open Design Specification 5.4.1 §9 pp.70–80, AC1015 field order only.
//! No anchor search or alternative offset trials. Checked against paired DXF.
use crate::bits::BitReader;
use crate::crc::crc16;
use crate::error::{Error, ErrorKind, Result};
use crate::r2000::{slice, Section};
use crate::text;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Units {
    pub insunits: u16,
}
impl Units {
    /// Common engineering units only. Unitless/unknown codes stay unresolved.
    /// Other INSUNITS values remain available verbatim in `insunits`.
    pub fn millimeters_per_unit(self) -> Option<f64> {
        match self.insunits {
            1 => Some(25.4),
            2 => Some(304.8),
            3 => Some(1_609_344.0),
            4 => Some(1.0),
            5 => Some(10.0),
            6 => Some(1000.0),
            7 => Some(1_000_000.0),
            8 => Some(0.0000254),
            9 => Some(0.0254),
            10 => Some(914.4),
            11 => Some(1e-7),
            12 => Some(1e-6),
            13 => Some(0.001),
            14 => Some(100.0),
            15 => Some(10_000.0),
            16 => Some(100_000.0),
            17 => Some(1e12),
            _ => None,
        }
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct HeaderVariables {
    pub units: Units,
    pub linear_format: u16,
    pub angular_format: u16,
    pub modelspace_handle: u64,
    pub paperspace_handle: u64,
    pub model_insbase: [f64; 3],
    pub model_extmin: [f64; 3],
    pub model_extmax: [f64; 3],
    /// Opaque implementation-specific shorts/padding after documented handles.
    pub opaque_suffix_bits: usize,
}
#[derive(Clone, Copy)]
enum Field {
    B,
    BS,
    BL,
    BD,
    RD,
    H,
    TV,
}
fn skip(r: &mut BitReader<'_>, kind: Field, count: usize) -> Result<()> {
    for _ in 0..count {
        match kind {
            Field::B => {
                r.bit()?;
            }
            Field::BS => {
                r.bit_short()?;
            }
            Field::BL => {
                r.bit_long()?;
            }
            Field::BD => {
                r.bit_double()?;
            }
            Field::RD => {
                r.raw_double()?;
            }
            Field::H => {
                r.handle()?;
            }
            Field::TV => {
                text::read_bytes(r)?;
            }
        }
    }
    Ok(())
}
fn point(r: &mut BitReader<'_>) -> Result<[f64; 3]> {
    Ok([r.bit_double()?, r.bit_double()?, r.bit_double()?])
}
fn space(r: &mut BitReader<'_>) -> Result<[[f64; 3]; 3]> {
    use Field::*;
    let points = [point(r)?, point(r)?, point(r)?]; // INSBASE/EXTMIN/EXTMAX.
    skip(r, RD, 4)?;
    skip(r, BD, 10)?; // LIMMIN/MAX, elevation, UCSORG/X/Y.
    skip(r, H, 2)?;
    skip(r, BS, 1)?;
    skip(r, H, 1)?;
    skip(r, BD, 18)?;
    Ok(points)
}
pub(crate) fn read(bytes: &[u8], section: &Section) -> Result<HeaderVariables> {
    use Field::*;
    let bytes = slice(bytes, section.offset, section.size)?;
    const START: [u8; 16] = [
        0xcf, 0x7b, 0x1f, 0x23, 0xfd, 0xde, 0x38, 0xa9, 0x5f, 0x7c, 0x68, 0xb8, 0x4e, 0x6d, 0x33,
        0x5f,
    ];
    const END: [u8; 16] = [
        0x30, 0x84, 0xe0, 0xdc, 0x02, 0x21, 0xc7, 0x56, 0xa0, 0x83, 0x97, 0x47, 0xb1, 0x92, 0xcc,
        0xa0,
    ];
    if slice(bytes, 0, 16)? != START {
        return Err(Error::new(
            ErrorKind::InvalidStructure,
            section.offset,
            "header variables sentinel",
        ));
    }
    let n = slice(bytes, 16, 4)?;
    let size = u32::from_le_bytes([n[0], n[1], n[2], n[3]]) as usize;
    let data = slice(bytes, 20, size)?;
    let crc_at = 20 + size;
    let stored = slice(bytes, crc_at, 2)?;
    if crc16(slice(bytes, 16, size + 4)?, 0xc0c1) != u16::from_le_bytes([stored[0], stored[1]]) {
        return Err(Error::new(
            ErrorKind::InvalidChecksum,
            section.offset + crc_at,
            "header variables CRC",
        ));
    }
    if slice(bytes, crc_at + 2, 16)? != END || crc_at + 18 != bytes.len() {
        return Err(Error::new(
            ErrorKind::InvalidStructure,
            section.offset + crc_at + 2,
            "header variables end sentinel/size",
        ));
    }
    let r = &mut BitReader::with_origin(data, section.offset + 20)?;
    // pp.70–71: common prologue and twenty R2000 system switches.
    skip(r, BD, 4)?;
    skip(r, TV, 4)?;
    skip(r, BL, 2)?;
    skip(r, H, 1)?;
    skip(r, B, 20)?;
    // p.72: PROXYGRAPHICS/TREEDEPTH then unit formats, remaining short variables.
    skip(r, BS, 2)?;
    let linear_format = r.bit_short()?;
    skip(r, BS, 1)?;
    let angular_format = r.bit_short()?;
    skip(r, BS, 22)?;
    // pp.72–74: LTSCALE..CELTSCALE, dates/timers, colors and current handles.
    skip(r, BD, 21)?;
    skip(r, TV, 1)?;
    skip(r, BL, 8)?;
    skip(r, BS, 1)?;
    skip(r, H, 6)?;
    skip(r, BD, 1)?;
    space(r)?;
    let model = space(r)?;
    skip(r, TV, 2)?;
    // pp.76–78: AC1015 DIM variables; exclude R13/R14 and R2007+ fields.
    skip(r, BD, 9)?;
    skip(r, B, 6)?;
    skip(r, BS, 3)?;
    skip(r, BD, 9)?;
    skip(r, B, 1)?;
    skip(r, BS, 1)?;
    skip(r, B, 4)?;
    skip(r, BS, 3)?;
    skip(r, BS, 11)?;
    skip(r, B, 2)?;
    skip(r, BS, 4)?;
    skip(r, B, 1)?;
    skip(r, BS, 1)?;
    skip(r, H, 5)?;
    skip(r, BS, 2)?;
    skip(r, H, 13)?;
    // pp.78–79: stacked text, dictionaries, flags and INSUNITS.
    skip(r, BS, 2)?;
    skip(r, TV, 2)?;
    skip(r, H, 3)?;
    skip(r, BL, 1)?;
    let units = Units {
        insunits: r.bit_short()?,
    };
    let cepsntype = r.bit_short()?;
    if cepsntype == 3 {
        skip(r, H, 1)?;
    }
    skip(r, TV, 2)?;
    let paperspace_handle = r.handle()?.value;
    let modelspace_handle = r.handle()?.value;
    skip(r, H, 3)?;
    // p.80 calls trailing shorts unknown and not required. Writers differ in
    // suffix/padding length. Preserve the partial-metadata boundary explicitly;
    // the full section is still size/sentinel/CRC checked above. No scanning.
    let opaque_suffix_bits = r.remaining();
    Ok(HeaderVariables {
        units,
        linear_format,
        angular_format,
        modelspace_handle,
        paperspace_handle,
        model_insbase: model[0],
        model_extmin: model[1],
        model_extmax: model[2],
        opaque_suffix_bits,
    })
}
