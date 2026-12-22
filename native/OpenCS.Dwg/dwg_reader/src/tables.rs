//! ODA 5.4.1 §20.1 pp.100–101; §§20.4.52/54 pp.158–162 (AC1015).
//! LAYER and BLOCK_HEADER records, with original code-page text and references.
use crate::bits::BitReader;
use crate::common::{resolved, Streams};
use crate::error::{ErrorKind, Limits, Result};
use crate::text::{self, CadText};

#[derive(Clone, Debug, PartialEq)]
pub struct Layer {
    pub handle: u64,
    pub name: CadText,
    pub flags: u16,
    pub color_index: i16,
    pub true_color: Option<u32>,
    pub xref_index: Option<i32>,
    pub xref_dependent: Option<bool>,
    pub modern_xref_flags: Option<u16>,
    pub linetype_handle: u64,
}
impl Layer {
    pub fn frozen(&self) -> bool {
        self.flags & 1 != 0
    }
    pub fn off(&self) -> bool {
        self.flags & 2 != 0 || self.color_index < 0
    }
    pub fn locked(&self) -> bool {
        self.flags & 8 != 0
    }
    pub fn plotting(&self) -> bool {
        self.flags & 16 != 0
    }
    pub fn visible(&self) -> bool {
        !self.frozen() && !self.off()
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Block {
    pub handle: u64,
    pub name: CadText,
    pub base: [f64; 3],
    pub is_xref: bool,
    pub overlaid: bool,
    pub xref_path: CadText,
    pub description: CadText,
    pub anonymous: bool,
    pub has_attributes: bool,
    pub begin_entity: u64,
    pub first_entity: Option<u64>,
    pub last_entity: Option<u64>,
    /// Counted modern ownership; None for R2000 link-based ownership.
    pub owned_entities: Option<Vec<u64>>,
    pub end_entity: u64,
    pub insert_handles: Vec<u64>,
    pub layout_handle: u64,
}

struct Object<'a> {
    streams: Streams<'a>,
    reactors: usize,
}
impl<'a> Object<'a> {
    fn begin(reader: BitReader<'a>, handle: u64, limits: &Limits) -> Result<Self> {
        let mut streams = Streams::begin(reader, handle, limits)?;
        let reactors = streams.data.bit_long()? as usize;
        if reactors > limits.max_reactors {
            return Err(streams
                .data
                .error(ErrorKind::LimitExceeded, "object reactor count"));
        }
        Ok(Self { streams, reactors })
    }
    fn references(&mut self) -> Result<()> {
        self.streams.data_finished()?;
        let h = self.streams.handle;
        let r = &mut self.streams.handles;
        resolved(r, h)?;
        for _ in 0..self.reactors {
            resolved(r, h)?;
        }
        resolved(r, h)?;
        Ok(())
    }
}

pub(crate) fn read_layer(
    reader: BitReader<'_>,
    handle: u64,
    code_page: u16,
    limits: &Limits,
) -> Result<Layer> {
    let mut o = Object::begin(reader, handle, limits)?;
    let r = &mut o.streams.data;
    let name = text::read(r, code_page)?;
    let _flag64 = r.bit()?;
    let xref_index = i32::from(r.bit_short()?) - 1;
    let xref_dependent = r.bit()?;
    let flags = r.bit_short()?;
    let color_index = r.bit_short()? as i16;
    o.references()?;
    let r = &mut o.streams.handles;
    resolved(r, handle)?; // External reference block.
    resolved(r, handle)?; // Plotstyle.
    let linetype_handle = resolved(r, handle)?;
    // The specification lists an additional unknown NULL handle. It is absent
    // in the public R2000 samples; if explicitly present, retain strict framing.
    if r.remaining() > 7 {
        resolved(r, handle)?;
    }
    o.streams.handles_finished()?;
    Ok(Layer {
        handle,
        name,
        flags,
        color_index,
        true_color: None,
        xref_index: Some(xref_index),
        xref_dependent: Some(xref_dependent),
        modern_xref_flags: None,
        linetype_handle,
    })
}

pub(crate) fn read_block(
    reader: BitReader<'_>,
    handle: u64,
    code_page: u16,
    limits: &Limits,
) -> Result<Block> {
    let mut o = Object::begin(reader, handle, limits)?;
    let r = &mut o.streams.data;
    let name = text::read(r, code_page)?;
    let _flag64 = r.bit()?;
    let _xref_index = r.bit_short()?;
    let _xref_dependent = r.bit()?;
    let anonymous = r.bit()?;
    let has_attributes = r.bit()?;
    let is_xref = r.bit()?;
    let overlaid = r.bit()?;
    let _loaded = r.bit()?;
    let base = [r.bit_double()?, r.bit_double()?, r.bit_double()?];
    let xref_path = text::read(r, code_page)?;
    let mut inserts = 0usize;
    while r.byte()? != 0 {
        inserts += 1;
        if inserts > limits.max_objects {
            return Err(r.error(ErrorKind::LimitExceeded, "block insert count"));
        }
    }
    let description = text::read(r, code_page)?;
    let preview = r.bit_long()? as usize;
    if preview > limits.max_graphics_bytes {
        return Err(r.error(ErrorKind::LimitExceeded, "block preview size"));
    }
    r.skip_bytes(preview)?;
    o.references()?;
    let r = &mut o.streams.handles;
    resolved(r, handle)?;
    let begin_entity = resolved(r, handle)?;
    let (first_entity, last_entity) = if !is_xref && !overlaid {
        (Some(resolved(r, handle)?), Some(resolved(r, handle)?))
    } else {
        (None, None)
    };
    let end_entity = resolved(r, handle)?;
    let mut insert_handles = Vec::new();
    insert_handles
        .try_reserve_exact(inserts)
        .map_err(|_| r.error(ErrorKind::LimitExceeded, "block references allocation"))?;
    for _ in 0..inserts {
        insert_handles.push(resolved(r, handle)?);
    }
    let layout_handle = resolved(r, handle)?;
    o.streams.handles_finished()?;
    Ok(Block {
        handle,
        name,
        base,
        is_xref,
        overlaid,
        xref_path,
        description,
        anonymous,
        has_attributes,
        begin_entity,
        first_entity,
        last_entity,
        owned_entities: None,
        end_entity,
        insert_handles,
        layout_handle,
    })
}
