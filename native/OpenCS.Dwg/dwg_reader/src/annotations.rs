//! Own checked subset from ODA5.4.1 §§20.4.3 pp108–109 and20.4.46 pp148–150.
//! TEXT/MTEXT wire fields, strict TV/TU, bounded records/streams; no UI/layout.
//! Unified object-loop entry is used by read_drawing; standalone API is diagnostic.
use crate::{
    bits::BitReader,
    common::{resolved, CommonEntity},
    r2000, CadText, EntityInfo, Error, ErrorKind, Limits, Result, Version,
};
use std::collections::BTreeMap;

#[derive(Clone, Debug, PartialEq)]
pub struct Text {
    pub info: EntityInfo,
    pub data_flags: u8,
    pub elevation: f64,
    pub insertion: [f64; 2],
    pub alignment: [f64; 2],
    pub extrusion: [f64; 3],
    pub thickness: f64,
    pub oblique: f64,
    pub rotation: f64,
    pub height: f64,
    pub width_factor: f64,
    pub text: CadText,
    pub generation: u16,
    pub horizontal: u16,
    pub vertical: u16,
    pub style_handle: u64,
}
impl Text {
    pub fn world_insertion(&self) -> Result<[f64; 3]> {
        crate::geometry::Ocs::new(self.extrusion)?.to_world([
            self.insertion[0],
            self.insertion[1],
            self.elevation,
        ])
    }
    pub fn world_alignment(&self) -> Result<[f64; 3]> {
        crate::geometry::Ocs::new(self.extrusion)?.to_world([
            self.alignment[0],
            self.alignment[1],
            self.elevation,
        ])
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Background {
    /// Stored as BD. ODA5.4.1 p149 incorrectly labels this BL despite default1.5;
    /// fractional1.25 is confirmed by real R2018 MTEXT and strict stream ends.
    pub scale: f64,
    pub legacy_color: u16,
    pub color_value: u32,
    pub color_name: Option<CadText>,
    pub book_name: Option<CadText>,
    pub transparency: u32,
}
#[derive(Clone, Debug, PartialEq)]
pub struct MText {
    pub info: EntityInfo,
    pub insertion: [f64; 3],
    pub extrusion: [f64; 3],
    pub x_axis: [f64; 3],
    pub rectangle_width: f64,
    pub rectangle_height: Option<f64>,
    pub height: f64,
    pub attachment: u16,
    pub direction: u16,
    pub extents_height: f64,
    pub extents_width: f64,
    pub text: CadText,
    pub style_handle: u64,
    pub line_spacing_style: u16,
    pub line_spacing_factor: f64,
    pub unknown_bit: bool,
    pub background_flags: Option<u32>,
    pub background: Option<Background>,
    pub r2018_layout: Option<R2018Layout>,
}

#[derive(Clone, Debug, PartialEq)]
pub struct Columns {
    pub kind: u16,
    pub height_count: u32,
    pub width: f64,
    pub gutter: f64,
    pub auto_height: bool,
    pub reversed: bool,
    pub heights: Vec<f64>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct PlainLayout {
    pub version: u16,
    pub default_flag: bool,
    pub registered_application: u64,
    pub attachment: u32,
    pub x_axis: [f64; 3],
    pub insertion: [f64; 3],
    pub rectangle_width: f64,
    pub rectangle_height: f64,
    pub extents_width: f64,
    pub extents_height: f64,
    pub columns: Option<Columns>,
}
#[derive(Clone, Debug, PartialEq)]
pub enum R2018Layout {
    Annotative,
    Plain(PlainLayout),
}
#[derive(Clone, Debug)]
pub struct Annotations {
    pub version: Version,
    pub object_count: usize,
    pub texts: Vec<Text>,
    pub mtexts: Vec<MText>,
    pub skipped: BTreeMap<u16, usize>,
}

fn point(r: &mut BitReader<'_>) -> Result<[f64; 3]> {
    Ok([r.bit_double()?, r.bit_double()?, r.bit_double()?])
}
fn read_string(
    c: &mut CommonEntity<'_>,
    strings: &mut Option<BitReader<'_>>,
    code_page: u16,
) -> Result<CadText> {
    if let Some(s) = strings {
        Ok(CadText::from_unicode(crate::object_streams::unicode(s)?))
    } else {
        crate::text::read(&mut c.streams.data, code_page)
    }
}
fn finish_strings(strings: &Option<BitReader<'_>>) -> Result<()> {
    if let Some(s) = strings {
        if s.remaining() != 0 {
            return Err(s.error(
                ErrorKind::InvalidStructure,
                "trailing annotation string data",
            ));
        }
    }
    Ok(())
}
pub(crate) fn read_text(
    mut c: CommonEntity<'_>,
    mut strings: Option<BitReader<'_>>,
    code_page: u16,
) -> Result<Text> {
    let r = &mut c.streams.data;
    let data_flags = r.byte()?;
    let elevation = if data_flags & 1 == 0 {
        r.raw_double()?
    } else {
        0.
    };
    let insertion = [r.raw_double()?, r.raw_double()?];
    let alignment = if data_flags & 2 == 0 {
        [
            r.default_double(insertion[0])?,
            r.default_double(insertion[1])?,
        ]
    } else {
        insertion
    };
    let extrusion = r.extrusion()?;
    crate::geometry::Ocs::new(extrusion)?;
    let thickness = r.thickness()?;
    let oblique = if data_flags & 4 == 0 {
        r.raw_double()?
    } else {
        0.
    };
    let rotation = if data_flags & 8 == 0 {
        r.raw_double()?
    } else {
        0.
    };
    let height = r.raw_double()?;
    let width_factor = if data_flags & 0x10 == 0 {
        r.raw_double()?
    } else {
        1.
    };
    if height <= 0. || width_factor <= 0. {
        return Err(r.error(
            ErrorKind::InvalidEncoding,
            "nonpositive TEXT height/width factor",
        ));
    }
    let value = read_string(&mut c, &mut strings, code_page)?;
    value.to_utf8()?;
    let r = &mut c.streams.data;
    let generation = if data_flags & 0x20 == 0 {
        r.bit_short()?
    } else {
        0
    };
    let horizontal = if data_flags & 0x40 == 0 {
        r.bit_short()?
    } else {
        0
    };
    let vertical = if data_flags & 0x80 == 0 {
        r.bit_short()?
    } else {
        0
    };
    if generation & !6 != 0 || horizontal > 5 || vertical > 3 {
        return Err(r.error(
            ErrorKind::InvalidEncoding,
            "TEXT alignment/generation flags",
        ));
    }
    finish_strings(&strings)?;
    let info = c.references()?;
    let style_handle = resolved(&mut c.streams.handles, info.handle)?;
    c.streams.handles_finished()?;
    Ok(Text {
        info,
        data_flags,
        elevation,
        insertion,
        alignment,
        extrusion,
        thickness,
        oblique,
        rotation,
        height,
        width_factor,
        text: value,
        generation,
        horizontal,
        vertical,
        style_handle,
    })
}
pub(crate) fn read_mtext(
    mut c: CommonEntity<'_>,
    mut strings: Option<BitReader<'_>>,
    code_page: u16,
    version: Version,
) -> Result<MText> {
    let r = &mut c.streams.data;
    let insertion = point(r)?;
    let extrusion = point(r)?;
    let x_axis = point(r)?;
    crate::geometry::Ocs::new(extrusion)?;
    if x_axis.iter().all(|v| *v == 0.) {
        return Err(r.error(ErrorKind::InvalidEncoding, "zero MTEXT x axis"));
    }
    let rectangle_width = r.bit_double()?;
    let rectangle_height = if version != Version::R2000 {
        Some(r.bit_double()?)
    } else {
        None
    };
    let height = r.bit_double()?;
    let attachment = r.bit_short()?;
    let direction = r.bit_short()?;
    let extents_height = r.bit_double()?;
    let extents_width = r.bit_double()?;
    if height <= 0.
        || rectangle_width < 0.
        || rectangle_height.is_some_and(|v| v < 0.)
        || !(1..=9).contains(&attachment)
        || ![1, 3, 5].contains(&direction)
    {
        return Err(r.error(
            ErrorKind::InvalidEncoding,
            "MTEXT size/attachment/direction",
        ));
    }
    let value = read_string(&mut c, &mut strings, code_page)?;
    value.to_utf8()?;
    let r = &mut c.streams.data;
    let line_spacing_style = r.bit_short()?;
    let line_spacing_factor = r.bit_double()?;
    let unknown_bit = r.bit()?;
    if ![1, 2].contains(&line_spacing_style) || line_spacing_factor <= 0. {
        return Err(r.error(ErrorKind::InvalidEncoding, "MTEXT line spacing"));
    }
    let background_flags = if version != Version::R2000 {
        Some(r.bit_long()?)
    } else {
        None
    };
    let background = if background_flags
        .is_some_and(|flags| flags & 1 != 0 || version == Version::R2018 && flags & 0x10 != 0)
    {
        let scale = r.bit_double()?;
        let legacy_color = r.bit_short()?;
        let color_value = r.bit_long()?;
        let flags = r.byte()?;
        if flags & !3 != 0 {
            return Err(r.error(ErrorKind::UnsupportedFeature, "MTEXT CMC color flags"));
        }
        let color_name = if flags & 1 != 0 {
            Some(read_string(&mut c, &mut strings, code_page)?)
        } else {
            None
        };
        let book_name = if flags & 2 != 0 {
            Some(read_string(&mut c, &mut strings, code_page)?)
        } else {
            None
        };
        let transparency = c.streams.data.bit_long()?;
        Some(Background {
            scale,
            legacy_color,
            color_value,
            color_name,
            book_name,
            transparency,
        })
    } else {
        None
    };
    let mut r2018_layout = if version == Version::R2018 {
        let r = &mut c.streams.data;
        if r.bit()? {
            let version = r.bit_short()?;
            if !matches!(version, 0 | 4) {
                return Err(r.error(ErrorKind::UnsupportedFeature, "MTEXT R2018 layout version"));
            }
            let default_flag = r.bit()?;
            let attachment = r.bit_long()?;
            let x_axis = point(r)?;
            let insertion = point(r)?;
            let rectangle_width = r.bit_double()?;
            let rectangle_height = r.bit_double()?;
            let extents_width = r.bit_double()?;
            let extents_height = r.bit_double()?;
            let column_type = r.bit_short()?;
            if column_type > 2 {
                return Err(r.error(ErrorKind::InvalidEncoding, "MTEXT column type"));
            }
            let columns = if column_type != 0 {
                let height_count = r.bit_long()?;
                if height_count > 4096 {
                    return Err(r.error(ErrorKind::LimitExceeded, "MTEXT column count"));
                }
                let width = r.bit_double()?;
                let gutter = r.bit_double()?;
                let auto_height = r.bit()?;
                let reversed = r.bit()?;
                let mut heights = Vec::new();
                if !auto_height && column_type == 2 {
                    heights
                        .try_reserve_exact(height_count as usize)
                        .map_err(|_| {
                            r.error(ErrorKind::LimitExceeded, "MTEXT column heights allocation")
                        })?;
                    for _ in 0..height_count {
                        heights.push(r.bit_double()?);
                    }
                }
                Some(Columns {
                    kind: column_type,
                    height_count,
                    width,
                    gutter,
                    auto_height,
                    reversed,
                    heights,
                })
            } else {
                None
            };
            Some(R2018Layout::Plain(PlainLayout {
                version,
                default_flag,
                registered_application: 0,
                attachment,
                x_axis,
                insertion,
                rectangle_width,
                rectangle_height,
                extents_width,
                extents_height,
                columns,
            }))
        } else {
            Some(R2018Layout::Annotative)
        }
    } else {
        None
    };
    finish_strings(&strings)?;
    let info = c.references()?;
    let style_handle = resolved(&mut c.streams.handles, info.handle)?;
    if let Some(R2018Layout::Plain(layout)) = &mut r2018_layout {
        layout.registered_application = resolved(&mut c.streams.handles, info.handle)?;
    }
    c.streams.handles_finished()?;
    Ok(MText {
        info,
        insertion,
        extrusion,
        x_axis,
        rectangle_width,
        rectangle_height,
        height,
        attachment,
        direction,
        extents_height,
        extents_width,
        text: value,
        style_handle,
        line_spacing_style,
        line_spacing_factor,
        unknown_bit,
        background_flags,
        background,
        r2018_layout,
    })
}

/// Raw prototype annotations, R2000/R2007/R2010/R2013/R2018. No graphical layout.
/// Each mapped record is CRC-checked; any malformed supported text is atomic.
pub fn read_annotations(bytes: &[u8], limits: &Limits) -> Result<Annotations> {
    if bytes.len() > limits.max_file_bytes {
        return Err(Error::new(
            ErrorKind::LimitExceeded,
            0,
            "annotation input size",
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
            "annotation prototype R2000/R2007/R2010/R2013/R2018",
        ));
    }
    let (objects, locations, code_page) = if version == Version::R2000 {
        let header = r2000::header(bytes)?;
        let map =
            header.sections.iter().find(|s| s.id == 2).ok_or_else(|| {
                Error::new(ErrorKind::InvalidStructure, 0, "annotation object map")
            })?;
        (
            std::borrow::Cow::Borrowed(bytes),
            r2000::object_map(bytes, map, limits)?,
            header.code_page,
        )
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
        (std::borrow::Cow::Owned(objects), locations, 65001)
    };
    let mut output = Annotations {
        version,
        object_count: locations.len(),
        texts: vec![],
        mtexts: vec![],
        skipped: BTreeMap::new(),
    };
    let mut text_bytes = 0usize;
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
                "zero annotation object type",
            ));
        }
        if ![1, 0x2c].contains(&ty) {
            *output.skipped.entry(ty).or_default() += 1;
            continue;
        }
        let (common, strings) = if version == Version::R2000 {
            (CommonEntity::begin(r, location.handle, limits)?, None)
        } else {
            let (c, s) = CommonEntity::begin_modern_text(r, end, location.handle, version, limits)?;
            (c, Some(s))
        };
        let decoded_size = if ty == 1 {
            let v = read_text(common, strings, code_page)?;
            let size = v.text.bytes.len();
            output.texts.push(v);
            size
        } else {
            let v = read_mtext(common, strings, code_page, version)?;
            let size = v.text.bytes.len();
            output.mtexts.push(v);
            size
        };
        text_bytes = text_bytes.checked_add(decoded_size).ok_or_else(|| {
            Error::new(
                ErrorKind::LimitExceeded,
                location.offset,
                "annotation text bytes overflow",
            )
        })?;
        if text_bytes > limits.max_text_bytes {
            return Err(Error::new(
                ErrorKind::LimitExceeded,
                location.offset,
                "annotation text bytes budget",
            ));
        }
    }
    Ok(output)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[derive(Default)]
    struct Wire {
        bytes: Vec<u8>,
        bits: usize,
    }
    impl Wire {
        fn put(&mut self, v: u64, n: usize) {
            for bit in (0..n).rev() {
                if self.bits % 8 == 0 {
                    self.bytes.push(0);
                }
                if v & (1 << bit) != 0 {
                    let last = self.bytes.len() - 1;
                    self.bytes[last] |= 1 << (7 - self.bits % 8);
                }
                self.bits += 1;
            }
        }
        fn bytes(&mut self, bytes: &[u8]) {
            for v in bytes {
                self.put(u64::from(*v), 8);
            }
        }
        fn short(&mut self, v: u16) {
            if v == 0 {
                self.put(2, 2)
            } else if v <= 255 {
                self.put(1, 2);
                self.put(u64::from(v), 8);
            } else {
                self.put(0, 2);
                self.bytes(&v.to_le_bytes());
            }
        }
        fn raw(&mut self, v: f64) {
            self.bytes(&v.to_le_bytes());
        }
        fn long(&mut self, value: u32) {
            self.put(0, 2);
            self.bytes(&value.to_le_bytes());
        }
        fn double(&mut self, value: f64) {
            self.put(0, 2);
            self.raw(value);
        }
        fn point(&mut self, point: [f64; 3]) {
            for value in point {
                self.double(value);
            }
        }
        fn unicode(&mut self, value: &str) {
            let units: Vec<_> = value.encode_utf16().collect();
            self.short(units.len() as u16);
            for unit in units {
                self.bytes(&unit.to_le_bytes());
            }
        }
    }
    // Own synthetic modern common/body/string/handle streams, ODA §§20.1–2,
    // 20.4.46. No container/CAD-authorship claim; native external regression
    // separately checks the complete original file with record/container CRCs.
    fn background_wire(scale: f64, flags: u32) -> (Vec<u8>, usize) {
        let mut s = Wire::default();
        s.bytes(&[1, 0x40]); // own handle
        s.short(0); // EED
        s.put(0, 1); // proxy graphics
        s.put(2, 2); // modelspace
        s.long(0); // reactors
        s.put(1, 1); // missing extension dictionary
        s.put(0, 1); // associated data store
        s.short(256); // ByLayer
        s.double(1.); // linetype scale
        s.put(0, 6); // linetype/plotstyle/material
        s.put(0, 8); // shadow
        s.put(0, 3); // visual styles
        s.short(0); // visibility
        s.put(31, 8); // lineweight
        s.point([12., 34., 0.]);
        s.point([0., 0., 1.]);
        s.point([1., 0., 0.]);
        for value in [20., 10., 2.5] {
            s.double(value);
        }
        s.short(5); // attachment
        s.short(1); // direction
        s.double(5.); // extents height
        s.double(15.); // extents width
        s.short(1); // spacing style
        s.double(1.); // spacing factor
        s.put(0, 1);
        s.long(flags);
        s.double(scale); // regression: fractional BD, not BL
        s.short(0); // CMC legacy index
        s.long(0xc2112233); // packed color
        s.put(3, 8); // color/book names in string stream
        s.long(0x0200007f); // preserve raw transparency
        s.put(1, 1); // non-annotative layout
        s.short(4);
        s.put(1, 1); // default flag
        s.long(5); // redundant attachment
        s.point([1., 0., 0.]);
        s.point([12., 34., 0.]);
        for value in [20., 10., 15., 5.] {
            s.double(value);
        }
        s.short(0); // no columns
        let string_start = s.bits;
        for text in ["Текст", "Цвет", "Книга"] {
            s.unicode(text);
        }
        let string_size = (s.bits - string_start) as u16;
        s.bytes(&string_size.to_le_bytes());
        s.put(1, 1); // has string stream
        let end = s.bits;
        s.bytes(&[1, 2, 1, 3, 1, 4]); // layer,STYLE,APPID
        (s.bytes, end)
    }
    fn parse_background(bytes: &[u8], end: usize) -> Result<MText> {
        let (common, strings) = CommonEntity::begin_modern_text(
            BitReader::new(bytes)?,
            end,
            0x40,
            Version::R2018,
            &Limits::default(),
        )?;
        read_mtext(common, Some(strings), 65001, Version::R2018)
    }
    #[test]
    fn fractional_background_scale_preserves_cmc_layout_unicode_and_handle_boundaries() {
        for flags in [1, 3, 0x10] {
            for scale in [1., 1.25, 1.5, 2.75] {
                let (bytes, end) = background_wire(scale, flags);
                let text = parse_background(&bytes, end).unwrap();
                let background = text.background.unwrap();
                assert_eq!(background.scale, scale);
                assert_eq!(background.legacy_color, 0);
                assert_eq!(background.color_value, 0xc2112233);
                assert_eq!(background.transparency, 0x0200007f);
                assert_eq!(background.color_name.unwrap().to_utf8().unwrap(), "Цвет");
                assert_eq!(background.book_name.unwrap().to_utf8().unwrap(), "Книга");
                assert_eq!(text.text.to_utf8().unwrap(), "Текст");
                assert_eq!(text.style_handle, 3);
                assert_eq!(text.info.layer_handle, 2);
                let Some(R2018Layout::Plain(layout)) = text.r2018_layout else {
                    panic!("layout");
                };
                assert_eq!(layout.registered_application, 4);
                assert_eq!(layout.insertion, [12., 34., 0.]);
                assert_eq!(layout.attachment, 5);
                for length in 0..bytes.len() {
                    assert!(
                        parse_background(&bytes[..length], end).is_err(),
                        "truncation{length}"
                    );
                }
            }
        }
        let (bytes, end) = background_wire(f64::NAN, 1);
        assert_eq!(
            parse_background(&bytes, end).unwrap_err().kind,
            ErrorKind::InvalidEncoding
        );
    }
    // Own synthetic ODA stream, not generated by any CAD library.
    fn text_wire(flags: u8) -> Vec<u8> {
        let mut s = Wire::default();
        s.bytes(&[0; 4]);
        s.bytes(&[1, 0x40]);
        s.short(0);
        s.put(0, 1); // own handle,EED,graphics
        s.put(2, 2);
        s.put(2, 2);
        s.put(1, 1); // modelspace,zero reactors,nolinks
        s.short(256);
        s.put(1, 2);
        s.put(0, 2);
        s.put(0, 2);
        s.short(0);
        s.put(31, 8);
        s.put(u64::from(flags), 8);
        if flags & 1 == 0 {
            s.raw(7.);
        }
        s.raw(1.);
        s.raw(2.);
        if flags & 2 == 0 {
            s.put(3, 2);
            s.raw(3.);
            s.put(3, 2);
            s.raw(4.);
        }
        s.put(1, 1);
        s.put(1, 1); // default extrusion and zero thickness
        if flags & 4 == 0 {
            s.raw(0.2);
        }
        if flags & 8 == 0 {
            s.raw(0.4);
        }
        s.raw(4.);
        if flags & 16 == 0 {
            s.raw(0.8);
        }
        s.short(3);
        s.bytes(b"abc");
        if flags & 32 == 0 {
            s.short(2);
        }
        if flags & 64 == 0 {
            s.short(1);
        }
        if flags & 128 == 0 {
            s.short(2);
        }
        let end = s.bits as u32;
        s.bytes(&[0, 1, 2, 1, 3]); // xdictionary,layer,style
        s.bytes[..4].copy_from_slice(&end.to_le_bytes());
        s.bytes
    }
    #[test]
    fn every_text_dataflags_combination_defaults_and_truncation() {
        for flags in 0..=255 {
            let bytes = text_wire(flags);
            let c = CommonEntity::begin(BitReader::new(&bytes).unwrap(), 0x40, &Limits::default())
                .unwrap();
            let t = read_text(c, None, 30).unwrap();
            assert_eq!(t.elevation, if flags & 1 == 0 { 7. } else { 0. });
            assert_eq!(
                t.alignment,
                if flags & 2 == 0 { [3., 4.] } else { [1., 2.] }
            );
            assert_eq!(t.oblique, if flags & 4 == 0 { 0.2 } else { 0. });
            assert_eq!(t.rotation, if flags & 8 == 0 { 0.4 } else { 0. });
            assert_eq!(t.width_factor, if flags & 16 == 0 { 0.8 } else { 1. });
            assert_eq!(t.generation, if flags & 32 == 0 { 2 } else { 0 });
            assert_eq!(t.horizontal, if flags & 64 == 0 { 1 } else { 0 });
            assert_eq!(t.vertical, if flags & 128 == 0 { 2 } else { 0 });
            assert_eq!(t.text.to_utf8().unwrap(), "abc");
            assert_eq!(t.style_handle, 3);
            assert_eq!(t.info.layer_handle, 2);
            for length in 0..bytes.len() {
                let result = BitReader::new(&bytes[..length])
                    .and_then(|r| CommonEntity::begin(r, 0x40, &Limits::default()))
                    .and_then(|c| read_text(c, None, 30));
                assert!(result.is_err(), "flags{flags},length{length}");
            }
        }
    }
}
