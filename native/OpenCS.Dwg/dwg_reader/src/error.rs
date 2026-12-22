//! Reader errors and resource policy, specific to this project (not a DWG layout).
//! Tested by `limits_and_bad_inputs` and bounded cursor tests.

use std::fmt;

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum ErrorKind {
    UnexpectedEof,
    InvalidEncoding,
    InvalidStructure,
    InvalidChecksum,
    UnsupportedVersion,
    UnsupportedFeature,
    LimitExceeded,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Error {
    pub kind: ErrorKind,
    /// Offset in bytes in the original input, when available.
    pub offset: usize,
    pub context: &'static str,
}

impl Error {
    pub(crate) fn new(kind: ErrorKind, offset: usize, context: &'static str) -> Self {
        Self {
            kind,
            offset,
            context,
        }
    }
}

impl fmt::Display for Error {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(
            f,
            "{:?} at byte {}: {}",
            self.kind, self.offset, self.context
        )
    }
}
impl std::error::Error for Error {}
pub type Result<T> = std::result::Result<T, Error>;

#[derive(Clone, Debug)]
pub struct Limits {
    pub max_file_bytes: usize,
    pub max_objects: usize,
    pub max_object_bytes: usize,
    pub max_extended_data_bytes: usize,
    pub max_graphics_bytes: usize,
    pub max_reactors: usize,
    pub max_vertices: usize,
    /// Aggregate decoded text bytes, including normalized UTF-8 storage.
    pub max_text_bytes: usize,
    /// Aggregate HATCH boundary, pattern, seed and reference items.
    pub max_hatch_items: usize,
    pub max_block_depth: usize,
    pub max_instances: usize,
    pub max_section_bytes: usize,
    pub max_total_section_bytes: usize,
    pub max_pages: usize,
    pub max_sections: usize,
}

impl Default for Limits {
    fn default() -> Self {
        Self {
            max_file_bytes: 64 * 1024 * 1024,
            max_objects: 1_000_000,
            max_object_bytes: 16 * 1024 * 1024,
            max_extended_data_bytes: 1024 * 1024,
            max_graphics_bytes: 4 * 1024 * 1024,
            max_reactors: 4096,
            max_vertices: 1_000_000,
            max_text_bytes: 8 * 1024 * 1024,
            max_hatch_items: 1_000_000,
            max_block_depth: 32,
            max_instances: 200_000,
            max_section_bytes: 64 * 1024 * 1024,
            max_total_section_bytes: 128 * 1024 * 1024,
            max_pages: 1_000_000,
            max_sections: 256,
        }
    }
}
