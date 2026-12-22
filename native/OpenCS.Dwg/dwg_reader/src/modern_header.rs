//! ODA5.4.1 section9 pp.70-80,2.11 p.13,20.1 p.101.
//! Sequential R2010+ HEADER prefix through INSUNITS/model/paper roots, with
//! separate data/strings/handles. No anchor scanning or guessed unit defaults.
//! Real paired DXF fixtures verify units/root handles/INSBASE/EXTMIN/EXTMAX.
use crate::bits::BitReader;
use crate::crc::crc16;
use crate::object_streams::{split, unicode};
use crate::r2000::slice;
use crate::{Error, ErrorKind, HeaderVariables, Result, Units, Version};

#[derive(Clone, Debug, PartialEq)]
pub struct ModernHeader {
    pub variables: HeaderVariables,
    pub unread_data_bits: usize,
    pub unread_string_bits: usize,
    pub unread_handle_bits: usize,
    /// Bytes after the declared header frame; page checksums still cover them.
    pub trailing_section_bytes: usize,
}
struct Cursor<'a> {
    data: BitReader<'a>,
    strings: BitReader<'a>,
    handles: BitReader<'a>,
}
#[derive(Clone, Copy)]
enum F {
    B,
    BS,
    BL,
    BD,
    RD,
    H,
    TV,
    RC,
    CMC,
}
impl Cursor<'_> {
    fn skip(&mut self, f: F, n: usize) -> Result<()> {
        for _ in 0..n {
            match f {
                F::B => {
                    self.data.bit()?;
                }
                F::BS => {
                    self.data.bit_short()?;
                }
                F::BL => {
                    self.data.bit_long()?;
                }
                F::BD => {
                    self.data.bit_double()?;
                }
                F::RD => {
                    self.data.raw_double()?;
                }
                F::RC => {
                    self.data.byte()?;
                }
                F::H => {
                    self.handles.handle()?;
                }
                F::TV => {
                    unicode(&mut self.strings)?;
                }
                F::CMC => {
                    self.data.bit_short()?;
                    self.data.bit_long()?;
                    let flags = self.data.byte()?;
                    if flags & !3 != 0 {
                        return Err(self
                            .data
                            .error(ErrorKind::InvalidEncoding, "header CMC flags"));
                    }
                    if flags & 1 != 0 {
                        unicode(&mut self.strings)?;
                    }
                    if flags & 2 != 0 {
                        unicode(&mut self.strings)?;
                    }
                }
            }
        }
        Ok(())
    }
    fn point(&mut self) -> Result<[f64; 3]> {
        Ok([
            self.data.bit_double()?,
            self.data.bit_double()?,
            self.data.bit_double()?,
        ])
    }
    fn space(&mut self) -> Result<[[f64; 3]; 3]> {
        use F::*;
        let values = [self.point()?, self.point()?, self.point()?];
        self.skip(RD, 4)?;
        self.skip(BD, 10)?;
        self.skip(H, 2)?;
        self.skip(BS, 1)?;
        self.skip(H, 1)?;
        self.skip(BD, 18)?;
        Ok(values)
    }
}

pub(crate) fn read(bytes: &[u8], version: Version, maintenance: u8) -> Result<ModernHeader> {
    use F::*;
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
            0,
            "modern header sentinel",
        ));
    }
    let mut prefix = BitReader::with_origin(slice(bytes, 16, bytes.len().saturating_sub(16))?, 16)?;
    let size = prefix.u32_le()? as usize;
    if version == Version::R2018 || (version != Version::R2007 && maintenance > 3) {
        if prefix.u32_le()? != 0 {
            return Err(prefix.error(ErrorKind::LimitExceeded, "64-bit header size"));
        }
    }
    let at = 16 + prefix.position() / 8;
    let data = slice(bytes, at, size)?;
    let crc_at = at + size;
    let stored = slice(bytes, crc_at, 2)?;
    if crc16(slice(bytes, 16, crc_at - 16)?, 0xc0c1) != u16::from_le_bytes([stored[0], stored[1]]) {
        return Err(Error::new(
            ErrorKind::InvalidChecksum,
            crc_at,
            "modern header CRC",
        ));
    }
    if slice(bytes, crc_at + 2, 16)? != END {
        return Err(Error::new(
            ErrorKind::InvalidStructure,
            crc_at + 2,
            "modern header end sentinel",
        ));
    }
    let mut reader = BitReader::with_origin(data, at)?;
    // The RL endbit is also stored in R2010+, despite section9's "R2007 Only".
    // Its origin is the beginning of this data buffer (it includes the RL).
    let end = reader.u32_le()? as usize;
    let mut handles = reader.clone();
    handles.seek(end)?;
    let (data_end, strings) = split(&reader, end)?;
    reader.restrict(data_end)?;
    let mut c = Cursor {
        data: reader,
        strings,
        handles,
    };
    if matches!(version, Version::R2013 | Version::R2018) {
        // Real fixtures store default0 using a three-bit zero BLL length.
        // Nonzero REQUIREDVERSIONS is deliberately not interpreted yet.
        if c.data.bits(3)? != 0 {
            return Err(c
                .data
                .error(ErrorKind::UnsupportedFeature, "nonzero REQUIREDVERSIONS"));
        }
    }
    c.skip(BD, 4)?;
    c.skip(TV, 4)?;
    c.skip(BL, 2)?;
    c.skip(B, 21)?;
    c.skip(BS, 2)?;
    let linear_format = c.data.bit_short()?;
    c.skip(BS, 1)?;
    let angular_format = c.data.bit_short()?;
    c.skip(BS, 3)?;
    c.skip(BL, 3)?;
    c.skip(BS, 19)?;
    c.skip(BD, 21)?;
    c.skip(BL, 11)?;
    c.skip(CMC, 1)?;
    c.data.handle()?; // HANDSEED is explicitly in normal data, not handle stream.
    c.skip(H, 6)?;
    c.skip(BD, 1)?;
    c.space()?;
    let model = c.space()?;
    c.skip(TV, 2)?;
    c.skip(BD, 11)?;
    c.skip(BS, 1)?;
    c.skip(CMC, 1)?;
    c.skip(B, 6)?;
    c.skip(BS, 4)?;
    c.skip(BD, 9)?;
    c.skip(B, 1)?;
    c.skip(BS, 1)?;
    c.skip(B, 4)?;
    c.skip(CMC, 3)?;
    c.skip(BS, 11)?;
    c.skip(B, 2)?;
    c.skip(BS, 4)?;
    c.skip(B, 1)?;
    c.skip(BS, 1)?;
    c.skip(B, 1)?; // DIMFXLON R2007+
    if version != Version::R2007 {
        c.skip(B, 1)?;
        c.skip(BD, 1)?;
        c.skip(TV, 1)?;
        c.skip(BD, 1)?;
        c.skip(TV, 1)?;
    }
    c.skip(H, 8)?;
    c.skip(BS, 2)?;
    c.skip(H, 12)?;
    c.skip(BS, 2)?;
    c.skip(TV, 2)?;
    c.skip(H, 6)?;
    if matches!(version, Version::R2013 | Version::R2018) {
        c.skip(H, 1)?;
    }
    c.skip(BL, 1)?;
    let units = Units {
        insunits: c.data.bit_short()?,
    };
    if c.data.bit_short()? == 3 {
        c.skip(H, 1)?;
    }
    c.skip(TV, 2)?;
    c.skip(RC, 6)?;
    c.skip(BS, 2)?;
    c.skip(RC, 2)?;
    c.skip(TV, 1)?;
    let paperspace_handle = c.handles.handle()?.value;
    let modelspace_handle = c.handles.handle()?.value;
    c.skip(H, 3)?;
    let unread_data_bits = c.data.remaining();
    let unread_string_bits = c.strings.remaining();
    let unread_handle_bits = c.handles.remaining();
    Ok(ModernHeader {
        variables: HeaderVariables {
            units,
            linear_format,
            angular_format,
            modelspace_handle,
            paperspace_handle,
            model_insbase: model[0],
            model_extmin: model[1],
            model_extmax: model[2],
            opaque_suffix_bits: unread_data_bits + unread_string_bits + unread_handle_bits,
        },
        unread_data_bits,
        unread_string_bits,
        unread_handle_bits,
        trailing_section_bytes: bytes.len() - (crc_at + 18),
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    #[ignore = "requires pinned modern public fixture"]
    fn framed_header_crc_and_truncation_are_checked() {
        let dir = std::env::var_os("DWG_READER_FIXTURES").expect("fixture directory");
        let file = std::fs::read(std::path::Path::new(&dir).join("Line-2018.dwg")).unwrap();
        let c = crate::open_modern_container(&file, &crate::Limits::default()).unwrap();
        let bytes = c.section("AcDb:Header").unwrap();
        let valid = read(&bytes, Version::R2018, file[11]).unwrap();
        assert!(valid.trailing_section_bytes > 0);
        let mut bad = bytes.clone();
        bad[50] ^= 1;
        assert_eq!(
            read(&bad, Version::R2018, file[11]).unwrap_err().kind,
            ErrorKind::InvalidChecksum
        );
        for end in [0, 15, 24, 100] {
            assert!(read(&bytes[..end], Version::R2018, file[11]).is_err());
        }
        let mut bad = bytes.clone();
        bad[28] |= 0x20;
        let size = u32::from_le_bytes(bad[16..20].try_into().unwrap()) as usize;
        let at = 24 + size;
        let crc = crc16(&bad[16..at], 0xc0c1);
        bad[at..at + 2].copy_from_slice(&crc.to_le_bytes());
        assert_eq!(
            read(&bad, Version::R2018, file[11]).unwrap_err().kind,
            ErrorKind::UnsupportedFeature
        );
    }
}
