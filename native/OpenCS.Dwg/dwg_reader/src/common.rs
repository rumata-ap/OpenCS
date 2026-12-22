//! ODA 5.4.1 §§20.1–20.2 pp.100–103,20.4.1–20.4.2 pp.106–108,28 p.261.
//! Shared bounded entity streams; regression tested on LINE/ARC/CIRCLE/LWPOLYLINE.
use crate::bits::BitReader;
use crate::error::{ErrorKind, Limits, Result};
use crate::line::EntitySpace;

#[derive(Clone, Debug, PartialEq)]
pub struct EntityInfo {
    pub handle: u64,
    pub space: EntitySpace,
    pub layer_handle: u64,
    pub color_index: u16,
    pub true_color: Option<u32>,
    pub transparency: Option<u32>,
    pub color_book_handle: Option<u64>,
    pub shadow_flags: Option<u8>,
    pub shadow_handle: Option<u64>,
    pub invisible: bool,
    pub linetype_scale: f64,
    pub lineweight: u8,
    pub previous_entity: Option<u64>,
    pub next_entity: Option<u64>,
}

pub(crate) fn resolved(reader: &mut BitReader<'_>, handle: u64) -> Result<u64> {
    let at = reader.offset();
    reader.handle()?.resolve(handle).map_err(|mut e| {
        e.offset = at;
        e
    })
}

pub(crate) struct Streams<'a> {
    pub data: BitReader<'a>,
    pub handles: BitReader<'a>,
    pub handle: u64,
}

impl<'a> Streams<'a> {
    pub fn begin(mut data: BitReader<'a>, expected: u64, limits: &Limits) -> Result<Self> {
        let end = data.u32_le()? as usize;
        Self::with_bounds(data, end, end, expected, limits)
    }
    pub fn begin_modern(
        data: BitReader<'a>,
        end: usize,
        expected: u64,
        limits: &Limits,
    ) -> Result<Self> {
        let flag = end
            .checked_sub(1)
            .ok_or_else(|| data.error(ErrorKind::InvalidStructure, "empty data stream"))?;
        let mut strings = data.clone();
        strings.seek(flag)?;
        if strings.bit()? {
            return Err(strings.error(ErrorKind::UnsupportedFeature, "primitive string stream"));
        }
        Self::with_bounds(data, flag, end, expected, limits)
    }
    pub(crate) fn with_bounds(
        mut data: BitReader<'a>,
        data_end: usize,
        handle_start: usize,
        expected: u64,
        limits: &Limits,
    ) -> Result<Self> {
        let mut handles = data.clone();
        data.restrict(data_end)?;
        handles.seek(handle_start)?;
        let own = data.handle()?;
        if own.code != 0 || own.value == 0 || own.value != expected {
            return Err(data.error(
                ErrorKind::InvalidStructure,
                "object handle differs from map",
            ));
        }
        let mut eed_total = 0usize;
        loop {
            let size = usize::from(data.bit_short()?);
            if size == 0 {
                break;
            }
            eed_total = eed_total
                .checked_add(size)
                .ok_or_else(|| data.error(ErrorKind::LimitExceeded, "EED sum"))?;
            if eed_total > limits.max_extended_data_bytes {
                return Err(data.error(ErrorKind::LimitExceeded, "extended entity data"));
            }
            data.handle()?;
            data.skip_bytes(size)?;
        }
        Ok(Self {
            data,
            handles,
            handle: own.value,
        })
    }
    pub fn data_finished(&self) -> Result<()> {
        if self.data.remaining() != 0 {
            return Err(self.data.error(
                ErrorKind::InvalidStructure,
                "fields do not reach handle stream",
            ));
        }
        Ok(())
    }
    pub fn handles_finished(&self) -> Result<()> {
        if self.handles.remaining() > 7 {
            return Err(self
                .handles
                .error(ErrorKind::InvalidStructure, "trailing handle data"));
        }
        Ok(())
    }
}

pub(crate) struct CommonEntity<'a> {
    pub streams: Streams<'a>,
    mode: u64,
    reactors: usize,
    no_links: bool,
    color_index: u16,
    linetype_scale: f64,
    linetype: u64,
    plotstyle: u64,
    invisible: bool,
    lineweight: u8,
    modern: bool,
    xdic_missing: bool,
    material: u64,
    visual: [bool; 3],
    true_color: Option<u32>,
    transparency: Option<u32>,
    color_book: bool,
    shadow_flags: Option<u8>,
}

impl<'a> CommonEntity<'a> {
    pub fn begin(reader: BitReader<'a>, expected: u64, limits: &Limits) -> Result<Self> {
        let mut streams = Streams::begin(reader, expected, limits)?;
        let r = &mut streams.data;
        if r.bit()? {
            let size = r.u32_le()? as usize;
            if size > limits.max_graphics_bytes {
                return Err(r.error(ErrorKind::LimitExceeded, "proxy graphics"));
            }
            r.skip_bytes(size)?;
        }
        let mode = r.bits(2)?;
        if mode == 3 {
            return Err(r.error(ErrorKind::InvalidEncoding, "reserved entity space"));
        }
        let reactors = r.bit_long()? as usize;
        if reactors > limits.max_reactors {
            return Err(r.error(ErrorKind::LimitExceeded, "reactor count"));
        }
        let no_links = r.bit()?;
        let color_index = r.bit_short()?;
        let linetype_scale = r.bit_double()?;
        let linetype = r.bits(2)?;
        let plotstyle = r.bits(2)?;
        let invisible = r.bit_short()? & 1 != 0;
        let lineweight = r.byte()?;
        Ok(Self {
            streams,
            mode,
            reactors,
            no_links,
            color_index,
            linetype_scale,
            linetype,
            plotstyle,
            invisible,
            lineweight,
            modern: false,
            xdic_missing: false,
            material: 0,
            visual: [false; 3],
            true_color: None,
            transparency: None,
            color_book: false,
            shadow_flags: None,
        })
    }
    /// R2010+ common entity per §§20.1–20.2/20.4.1–2, pp.100–108.
    /// Nolinks=1 is implicit in these versions; pinned exact-coordinate tests
    /// verify the field boundary. No coordinate scanning or alternate parsing.
    pub fn begin_modern(
        reader: BitReader<'a>,
        end: usize,
        expected: u64,
        version: crate::Version,
        limits: &Limits,
    ) -> Result<Self> {
        let streams = Streams::begin_modern(reader, end, expected, limits)?;
        Self::from_modern_streams(streams, version, limits)
    }
    // Experimental text stream path. Numeric primitives retain strict no-string entry.
    pub fn begin_modern_text(
        reader: BitReader<'a>,
        end: usize,
        expected: u64,
        version: crate::Version,
        limits: &Limits,
    ) -> Result<(Self, BitReader<'a>)> {
        let (data_end, strings) = crate::object_streams::split(&reader, end)?;
        let streams = Streams::with_bounds(reader, data_end, end, expected, limits)?;
        Ok((
            Self::from_modern_streams(streams, version, limits)?,
            strings,
        ))
    }
    fn from_modern_streams(
        mut streams: Streams<'a>,
        version: crate::Version,
        limits: &Limits,
    ) -> Result<Self> {
        let r = &mut streams.data;
        if r.bit()? {
            return Err(r.error(
                ErrorKind::UnsupportedFeature,
                "modern primitive proxy graphics",
            ));
        }
        let mode = r.bits(2)?;
        if mode == 3 {
            return Err(r.error(ErrorKind::InvalidEncoding, "reserved entity mode"));
        }
        let reactors = r.bit_long()? as usize;
        if reactors > limits.max_reactors {
            return Err(r.error(ErrorKind::LimitExceeded, "reactors"));
        }
        let xdic_missing = r.bit()?;
        if matches!(version, crate::Version::R2013 | crate::Version::R2018) && r.bit()? {
            return Err(r.error(ErrorKind::UnsupportedFeature, "associated data store"));
        }
        let encoded_color = r.bit_short()?;
        let color_book = encoded_color & 0x4000 != 0;
        if color_book && encoded_color & 0x8000 == 0 {
            return Err(r.error(
                ErrorKind::InvalidEncoding,
                "color book without complex color flag",
            ));
        }
        // Section2.11 prints BS for a24-bit RGB, which cannot fit BS.
        // The stored integer is BL; preserve its full value and verify by DXF.
        let true_color = if encoded_color & 0x8000 != 0 && !color_book {
            Some(r.bit_long()?)
        } else {
            None
        };
        let transparency = if encoded_color & 0x2000 != 0 {
            Some(r.bit_long()?)
        } else {
            None
        };
        let color_index = encoded_color & 0x1fff;
        let linetype_scale = r.bit_double()?;
        let linetype = r.bits(2)?;
        let plotstyle = r.bits(2)?;
        let material = r.bits(2)?;
        let shadow_flags = Some(r.byte()?);
        let visual = if version == crate::Version::R2007 {
            [false; 3]
        } else {
            [r.bit()?, r.bit()?, r.bit()?]
        };
        let invisible = r.bit_short()? & 1 != 0;
        let lineweight = r.byte()?;
        Ok(Self {
            streams,
            mode,
            reactors,
            no_links: true,
            color_index,
            linetype_scale,
            linetype,
            plotstyle,
            invisible,
            lineweight,
            modern: true,
            xdic_missing,
            material,
            visual,
            true_color,
            transparency,
            color_book,
            shadow_flags,
        })
    }
    pub fn references(&mut self) -> Result<EntityInfo> {
        self.streams.data_finished()?;
        let h = self.streams.handle;
        let r = &mut self.streams.handles;
        let space = match self.mode {
            0 => EntitySpace::OwnedBy(resolved(r, h)?),
            1 => EntitySpace::Paper,
            _ => EntitySpace::Model,
        };
        for _ in 0..self.reactors {
            resolved(r, h)?;
        }
        if !self.xdic_missing {
            resolved(r, h)?;
        }
        let (previous_entity, next_entity) = if !self.modern && !self.no_links {
            (Some(resolved(r, h)?), Some(resolved(r, h)?))
        } else {
            (None, None)
        };
        let color_book_handle = if self.color_book {
            Some(resolved(r, h)?)
        } else {
            None
        };
        let layer_handle = resolved(r, h)?;
        if self.linetype == 3 {
            resolved(r, h)?;
        }
        if self.material == 3 {
            resolved(r, h)?;
        }
        // R2007 example SEQEND0x41B (CRC verified): shadow flag3 has an
        // additional hard-pointer reference. Preserve it without interpreting
        // CAD shadow rendering; absent from section20.4.2's printed handle list.
        let shadow_handle = if self.shadow_flags == Some(3) {
            Some(resolved(r, h)?)
        } else {
            None
        };
        if self.plotstyle == 3 {
            resolved(r, h)?;
        }
        for present in self.visual {
            if present {
                resolved(r, h)?;
            }
        }
        Ok(EntityInfo {
            handle: h,
            space,
            layer_handle,
            color_index: self.color_index,
            true_color: self.true_color,
            transparency: self.transparency,
            color_book_handle,
            shadow_flags: self.shadow_flags,
            shadow_handle,
            invisible: self.invisible,
            linetype_scale: self.linetype_scale,
            lineweight: self.lineweight,
            previous_entity,
            next_entity,
        })
    }
    pub fn finish(mut self) -> Result<EntityInfo> {
        let info = self.references()?;
        self.streams.handles_finished()?;
        Ok(info)
    }
}
