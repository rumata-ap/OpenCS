//! ODA5.4.1 sections20.1 pp.100-101,20.4.54 pp.161-162,2.11 p.13.
//! Own R2010+ LAYER with separate strict TU stream and raw CMC color.
//! Modern xref flags are a single BS (observed + paired-DXF verified), unlike
//! the older B/BS/B prescription printed without version scope in20.4.54.
use crate::bits::BitReader;
use crate::common::{resolved, Streams};
use crate::object_streams::{split, unicode};
use crate::{ErrorKind, Limits, Result, Version};

#[derive(Clone, Debug, PartialEq)]
pub struct ModernColor {
    pub legacy_index: u16,
    pub value: u32,
    pub color_name: Option<String>,
    pub book_name: Option<String>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct ModernLayer {
    pub handle: u64,
    pub name: String,
    /// Modern packed xref data retained verbatim, not guessed as an index.
    pub xref_flags: u16,
    pub flags: u16,
    pub color: ModernColor,
    pub linetype_handle: u64,
    pub material_handle: u64,
    pub plotstyle_handle: u64,
}
impl ModernLayer {
    pub fn frozen(&self) -> bool {
        self.flags & 1 != 0
    }
    pub fn off(&self) -> bool {
        self.flags & 2 != 0
    }
    pub fn locked(&self) -> bool {
        self.flags & 8 != 0
    }
    pub fn visible(&self) -> bool {
        !self.frozen() && !self.off()
    }
}

#[derive(Clone, Debug, PartialEq)]
pub struct ModernBlock {
    pub handle: u64,
    pub name: String,
    pub xref_flags: u16,
    pub anonymous: bool,
    pub has_attributes: bool,
    pub is_xref: bool,
    pub overlaid: bool,
    pub loaded: bool,
    pub base: [f64; 3],
    pub xref_path: String,
    pub description: String,
    pub insert_units: u16,
    pub explodable: bool,
    pub block_scaling: u8,
    pub begin_entity: u64,
    pub owned_entities: Vec<u64>,
    pub end_entity: u64,
    pub insert_handles: Vec<u64>,
    pub layout_handle: u64,
}

/// ODA5.4.1 section20.4.52 pp.158-160; counted ownership replaces old link chain.
pub(crate) fn read_block(
    reader: BitReader<'_>,
    end: usize,
    expected: u64,
    version: Version,
    limits: &Limits,
) -> Result<ModernBlock> {
    let (data_end, mut strings) = split(&reader, end)?;
    let mut streams = Streams::with_bounds(reader, data_end, end, expected, limits)?;
    let r = &mut streams.data;
    let reactors = r.bit_long()? as usize;
    if reactors > limits.max_reactors {
        return Err(r.error(ErrorKind::LimitExceeded, "block reactors"));
    }
    let xdic_missing = r.bit()?;
    if matches!(version, Version::R2013 | Version::R2018) && r.bit()? {
        return Err(r.error(ErrorKind::UnsupportedFeature, "block data store"));
    }
    let name = unicode(&mut strings)?;
    let xref_flags = r.bit_short()?;
    let anonymous = r.bit()?;
    let has_attributes = r.bit()?;
    let is_xref = r.bit()?;
    let overlaid = r.bit()?;
    let loaded = r.bit()?;
    let owned = r.bit_long()? as usize;
    if owned > limits.max_objects {
        return Err(r.error(ErrorKind::LimitExceeded, "block owned entities"));
    }
    let base = [r.bit_double()?, r.bit_double()?, r.bit_double()?];
    let xref_path = unicode(&mut strings)?;
    let mut inserts = 0usize;
    while r.byte()? != 0 {
        inserts += 1;
        if inserts > limits.max_objects {
            return Err(r.error(ErrorKind::LimitExceeded, "block inserts"));
        }
    }
    let description = unicode(&mut strings)?;
    let preview = r.bit_long()? as usize;
    if preview > limits.max_graphics_bytes {
        return Err(r.error(ErrorKind::LimitExceeded, "block preview"));
    }
    r.skip_bytes(preview)?;
    let insert_units = r.bit_short()?;
    let explodable = r.bit()?;
    let block_scaling = r.byte()?;
    streams.data_finished()?;
    if strings.remaining() != 0 {
        return Err(strings.error(ErrorKind::InvalidStructure, "trailing block strings"));
    }
    let h = &mut streams.handles;
    resolved(h, expected)?;
    for _ in 0..reactors {
        resolved(h, expected)?;
    }
    if !xdic_missing {
        resolved(h, expected)?;
    }
    resolved(h, expected)?;
    let begin_entity = resolved(h, expected)?;
    if owned > h.remaining() / 8 {
        return Err(h.error(ErrorKind::UnexpectedEof, "owned handles exceed record"));
    }
    let mut owned_entities = Vec::new();
    owned_entities
        .try_reserve_exact(owned)
        .map_err(|_| h.error(ErrorKind::LimitExceeded, "owned handles allocation"))?;
    for _ in 0..owned {
        owned_entities.push(resolved(h, expected)?);
    }
    let end_entity = resolved(h, expected)?;
    if inserts > h.remaining() / 8 {
        return Err(h.error(ErrorKind::UnexpectedEof, "insert handles exceed record"));
    }
    let mut insert_handles = Vec::new();
    insert_handles
        .try_reserve_exact(inserts)
        .map_err(|_| h.error(ErrorKind::LimitExceeded, "insert handles allocation"))?;
    for _ in 0..inserts {
        insert_handles.push(resolved(h, expected)?);
    }
    let layout_handle = resolved(h, expected)?;
    streams.handles_finished()?;
    Ok(ModernBlock {
        handle: expected,
        name,
        xref_flags,
        anonymous,
        has_attributes,
        is_xref,
        overlaid,
        loaded,
        base,
        xref_path,
        description,
        insert_units,
        explodable,
        block_scaling,
        begin_entity,
        owned_entities,
        end_entity,
        insert_handles,
        layout_handle,
    })
}

pub(crate) fn read_layer(
    reader: BitReader<'_>,
    end: usize,
    expected: u64,
    version: Version,
    limits: &Limits,
) -> Result<ModernLayer> {
    let (data_end, mut strings) = split(&reader, end)?;
    let mut streams = Streams::with_bounds(reader, data_end, end, expected, limits)?;
    let r = &mut streams.data;
    let reactors = r.bit_long()? as usize;
    if reactors > limits.max_reactors {
        return Err(r.error(ErrorKind::LimitExceeded, "layer reactors"));
    }
    let xdic_missing = r.bit()?;
    if matches!(version, Version::R2013 | Version::R2018) && r.bit()? {
        return Err(r.error(ErrorKind::UnsupportedFeature, "layer data store"));
    }
    let name = unicode(&mut strings)?;
    let xref_flags = r.bit_short()?;
    let flags = r.bit_short()?;
    let legacy_index = r.bit_short()?;
    let value = r.bit_long()?;
    let color_flags = r.byte()?;
    if color_flags & !3 != 0 {
        return Err(r.error(ErrorKind::InvalidEncoding, "CMC flags"));
    }
    let color_name = if color_flags & 1 != 0 {
        Some(unicode(&mut strings)?)
    } else {
        None
    };
    let book_name = if color_flags & 2 != 0 {
        Some(unicode(&mut strings)?)
    } else {
        None
    };
    if strings.remaining() != 0 {
        return Err(strings.error(ErrorKind::InvalidStructure, "trailing layer strings"));
    }
    streams.data_finished()?;
    let h = &mut streams.handles;
    resolved(h, expected)?;
    for _ in 0..reactors {
        resolved(h, expected)?;
    }
    if !xdic_missing {
        resolved(h, expected)?;
    }
    resolved(h, expected)?;
    let plotstyle_handle = resolved(h, expected)?;
    let material_handle = resolved(h, expected)?;
    let linetype_handle = resolved(h, expected)?;
    if h.remaining() > 7 {
        resolved(h, expected)?;
    }
    streams.handles_finished()?;
    Ok(ModernLayer {
        handle: expected,
        name,
        xref_flags,
        flags,
        color: ModernColor {
            legacy_index,
            value,
            color_name,
            book_name,
        },
        linetype_handle,
        material_handle,
        plotstyle_handle,
    })
}
