//! ODA 5.4.1 §3.2.1 p.19. Tested by `versions_are_not_support_claims`.
use crate::error::{Error, ErrorKind, Result};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Version {
    R13,
    R14,
    R2000,
    R2004,
    R2007,
    R2010,
    R2013,
    R2018,
}

pub fn detect_version(bytes: &[u8]) -> Result<Version> {
    let magic = bytes
        .get(..6)
        .ok_or_else(|| Error::new(ErrorKind::UnexpectedEof, 0, "version signature"))?;
    match magic {
        b"AC1012" => Ok(Version::R13),
        b"AC1014" => Ok(Version::R14),
        b"AC1015" => Ok(Version::R2000),
        b"AC1018" => Ok(Version::R2004),
        b"AC1021" => Ok(Version::R2007),
        b"AC1024" => Ok(Version::R2010),
        b"AC1027" => Ok(Version::R2013),
        b"AC1032" => Ok(Version::R2018),
        _ => Err(Error::new(
            ErrorKind::UnsupportedVersion,
            0,
            "unknown DWG signature",
        )),
    }
}
