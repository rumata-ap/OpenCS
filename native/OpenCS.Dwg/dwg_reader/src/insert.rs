//! ODA 5.4.1 §§20.4.9–20.4.10 pp.112–114, R2000/R2010+.
//! INSERT/MINSERT scale opcodes and owned attribute references; no guessed fields.
use crate::bits::BitReader;
use crate::common::{resolved, CommonEntity, EntityInfo};
use crate::error::{ErrorKind, Limits, Result};
use crate::geometry::Ocs;
#[derive(Clone, Debug, PartialEq)]
pub struct Insert {
    pub info: EntityInfo,
    pub block_handle: u64,
    pub position: [f64; 3],
    pub scale: [f64; 3],
    pub rotation: f64,
    pub extrusion: [f64; 3],
    pub attributes: Option<AttributeReferences>,
    pub columns: usize,
    pub rows: usize,
    pub column_spacing: f64,
    pub row_spacing: f64,
}
#[derive(Clone, Debug, PartialEq)]
pub enum AttributeReferences {
    Linked { first: u64, last: u64, seqend: u64 },
    Owned { handles: Vec<u64>, seqend: u64 },
}
pub(crate) fn read(
    reader: BitReader<'_>,
    handle: u64,
    limits: &Limits,
    multiple: bool,
) -> Result<Insert> {
    read_common(
        CommonEntity::begin(reader, handle, limits)?,
        limits,
        multiple,
        false,
    )
}
pub(crate) fn read_common(
    mut c: CommonEntity<'_>,
    limits: &Limits,
    multiple: bool,
    modern: bool,
) -> Result<Insert> {
    let handle = c.streams.handle;
    let r = &mut c.streams.data;
    let position = [r.bit_double()?, r.bit_double()?, r.bit_double()?];
    let scale = match r.bits(2)? {
        3 => [1.0; 3],
        1 => [1.0, r.default_double(1.0)?, r.default_double(1.0)?],
        2 => [r.raw_double()?; 3],
        _ => {
            let x = r.raw_double()?;
            [x, r.default_double(x)?, r.default_double(x)?]
        }
    };
    let rotation = r.bit_double()?;
    let extrusion = [r.bit_double()?, r.bit_double()?, r.bit_double()?];
    Ocs::new(extrusion)?;
    let has_attributes = r.bit()?;
    let owned = if modern && has_attributes {
        r.bit_long()? as usize
    } else {
        0
    };
    if owned > limits.max_objects {
        return Err(r.error(ErrorKind::LimitExceeded, "INSERT owned attributes"));
    }
    let (columns, rows, column_spacing, row_spacing) = if multiple {
        let columns = usize::from(r.bit_short()?);
        let rows = usize::from(r.bit_short()?);
        let sx = r.bit_double()?;
        let sy = r.bit_double()?;
        if columns == 0 || rows == 0 {
            return Err(r.error(ErrorKind::InvalidStructure, "empty MINSERT array"));
        }
        (columns, rows, sx, sy)
    } else {
        (1, 1, 0.0, 0.0)
    };
    let info = c.references()?;
    let r = &mut c.streams.handles;
    let block_handle = resolved(r, handle)?;
    let attributes = if has_attributes && modern {
        if owned > r.remaining() / 8 {
            return Err(r.error(ErrorKind::UnexpectedEof, "attribute handles exceed INSERT"));
        }
        let mut handles = Vec::new();
        handles
            .try_reserve_exact(owned)
            .map_err(|_| r.error(ErrorKind::LimitExceeded, "attribute handles allocation"))?;
        for _ in 0..owned {
            handles.push(resolved(r, handle)?);
        }
        Some(AttributeReferences::Owned {
            handles,
            seqend: resolved(r, handle)?,
        })
    } else if has_attributes {
        Some(AttributeReferences::Linked {
            first: resolved(r, handle)?,
            last: resolved(r, handle)?,
            seqend: resolved(r, handle)?,
        })
    } else {
        None
    };
    c.streams.handles_finished()?;
    Ok(Insert {
        info,
        block_handle,
        position,
        scale,
        rotation,
        extrusion,
        attributes,
        columns,
        rows,
        column_spacing,
        row_spacing,
    })
}
