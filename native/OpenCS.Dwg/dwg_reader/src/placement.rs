//! ODA 5.4.1 §§20.4.9–10 pp.112–114, §20.4.52 pp.158–160;
//! Autodesk DXF INSERT/OCS coordinate semantics. Own bounded graph traversal
//! and affine algebra; paired DXF placement and analytical transform tests.
use crate::error::{Error, ErrorKind, Limits, Result};
use crate::geometry::{finite, Ocs};
use crate::{Drawing, EntitySpace, Insert};
use std::collections::BTreeMap;

fn error(kind: ErrorKind, context: &'static str) -> Error {
    Error::new(kind, 0, context)
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Affine3 {
    pub rows: [[f64; 4]; 3],
}
impl Affine3 {
    pub const IDENTITY: Self = Self {
        rows: [
            [1.0, 0.0, 0.0, 0.0],
            [0.0, 1.0, 0.0, 0.0],
            [0.0, 0.0, 1.0, 0.0],
        ],
    };
    pub fn point(self, p: [f64; 3]) -> Result<[f64; 3]> {
        finite(std::array::from_fn(|i| {
            self.rows[i][0] * p[0]
                + self.rows[i][1] * p[1]
                + self.rows[i][2] * p[2]
                + self.rows[i][3]
        }))
    }
    /// Transform a direction/axis without translation or point subtraction.
    pub fn vector(self, v: [f64; 3]) -> Result<[f64; 3]> {
        finite(std::array::from_fn(|i| {
            (0..3).map(|j| self.rows[i][j] * v[j]).sum()
        }))
    }
    /// Matrix product self * child; points are column vectors.
    pub fn compose(self, child: Self) -> Result<Self> {
        let rows = std::array::from_fn(|i| {
            std::array::from_fn(|j| {
                (0..3)
                    .map(|k| self.rows[i][k] * child.rows[k][j])
                    .sum::<f64>()
                    + if j == 3 { self.rows[i][3] } else { 0.0 }
            })
        });
        for row in rows {
            finite(row)?;
        }
        Ok(Self { rows })
    }
    pub fn from_insert(insert: &Insert, base: [f64; 3], column: usize, row: usize) -> Result<Self> {
        if column >= insert.columns || row >= insert.rows {
            return Err(error(ErrorKind::InvalidStructure, "INSERT cell index"));
        }
        let ocs = Ocs::new(insert.extrusion)?;
        let (sin, cos) = insert.rotation.sin_cos();
        let dx = column as f64 * insert.column_spacing;
        let dy = row as f64 * insert.row_spacing;
        let at = ocs.to_world([
            insert.position[0] + cos * dx - sin * dy,
            insert.position[1] + sin * dx + cos * dy,
            insert.position[2],
        ])?;
        let mut rows = [[0.0; 4]; 3];
        for i in 0..3 {
            rows[i][0] = (ocs.x[i] * cos + ocs.y[i] * sin) * insert.scale[0];
            rows[i][1] = (-ocs.x[i] * sin + ocs.y[i] * cos) * insert.scale[1];
            rows[i][2] = ocs.z[i] * insert.scale[2];
            rows[i][3] = at[i] - (0..3).map(|j| rows[i][j] * base[j]).sum::<f64>();
            finite(rows[i])?;
        }
        Ok(Self { rows })
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub enum PrimitiveRef {
    Line(usize),
    Text(usize),
    MText(usize),
    Ellipse(usize),
    Hatch(usize),
    Arc(usize),
    Circle(usize),
    LwPolyline(usize),
    LegacyPolyline(usize),
}
#[derive(Clone, Debug, PartialEq)]
pub struct PlacedPrimitive {
    pub source: PrimitiveRef,
    pub source_handle: u64,
    pub transform: Affine3,
    pub layer_handle: u64,
    pub color_index: u16,
    pub true_color: Option<u32>,
    pub color_book_handle: Option<u64>,
    /// Raw source transparency word; layer XRECORD transparency is not resolved.
    pub transparency: Option<u32>,
    pub insert_path: Vec<u64>,
    /// The innermost placed INSERT cell, including distinct MINSERT copies.
    pub block_instance: Option<usize>,
}
#[derive(Clone, Copy)]
struct Info {
    handle: u64,
    space: EntitySpace,
    layer: u64,
    color: u16,
    invisible: bool,
    true_color: Option<u32>,
    color_book_handle: Option<u64>,
    transparency: Option<u32>,
}
#[derive(Clone, Copy)]
struct Style {
    index: u16,
    rgb: Option<u32>,
    book: Option<u64>,
}
#[derive(Clone, Copy)]
enum Node {
    Primitive(PrimitiveRef),
    Insert(usize),
}
impl Drawing {
    fn primitive_info(&self, p: PrimitiveRef) -> Result<Info> {
        let info = match p {
            PrimitiveRef::Line(i) => {
                let l = self
                    .lines
                    .get(i)
                    .ok_or_else(|| error(ErrorKind::InvalidStructure, "LINE index"))?;
                return Ok(Info {
                    handle: l.handle,
                    space: l.space,
                    layer: l.layer_handle,
                    color: l.color_index,
                    invisible: l.invisible,
                    true_color: l.true_color,
                    color_book_handle: l.color_book_handle,
                    transparency: l.transparency,
                });
            }
            PrimitiveRef::Text(i) => self.texts.get(i).map(|a| &a.info),
            PrimitiveRef::MText(i) => self.mtexts.get(i).map(|a| &a.info),
            PrimitiveRef::Ellipse(i) => self.ellipses.get(i).map(|a| &a.info),
            PrimitiveRef::Hatch(i) => self.hatches.get(i).map(|a| &a.info),
            PrimitiveRef::Arc(i) => self.arcs.get(i).map(|a| &a.circle.info),
            PrimitiveRef::Circle(i) => self.circles.get(i).map(|a| &a.info),
            PrimitiveRef::LwPolyline(i) => self.polylines.get(i).map(|a| &a.info),
            PrimitiveRef::LegacyPolyline(i) => self.legacy_polylines.get(i).map(|a| &a.info),
        }
        .ok_or_else(|| error(ErrorKind::InvalidStructure, "primitive index"))?;
        Ok(Info {
            handle: info.handle,
            space: info.space,
            layer: info.layer_handle,
            color: info.color_index,
            invisible: info.invisible,
            true_color: info.true_color,
            color_book_handle: info.color_book_handle,
            transparency: info.transparency,
        })
    }
    /// Supported visible primitives only; never a claim of complete CAD geometry.
    /// Retains an affine transform so nonuniform/mirrored circles are not replaced
    /// by incorrect circular arcs. Units remain original drawing units.
    pub fn modelspace_instances(&self, limits: &Limits) -> Result<Vec<PlacedPrimitive>> {
        let root = self.header.modelspace_handle;
        if !self.blocks.contains_key(&root) {
            return Err(error(
                ErrorKind::InvalidStructure,
                "modelspace block missing",
            ));
        }
        let owner = |space| match space {
            EntitySpace::Model => root,
            EntitySpace::Paper => self.header.paperspace_handle,
            EntitySpace::OwnedBy(h) => h,
        };
        let mut groups: BTreeMap<u64, Vec<Node>> = BTreeMap::new();
        for p in (0..self.lines.len())
            .map(PrimitiveRef::Line)
            .chain((0..self.texts.len()).map(PrimitiveRef::Text))
            .chain((0..self.mtexts.len()).map(PrimitiveRef::MText))
            .chain((0..self.ellipses.len()).map(PrimitiveRef::Ellipse))
            .chain((0..self.hatches.len()).map(PrimitiveRef::Hatch))
            .chain((0..self.arcs.len()).map(PrimitiveRef::Arc))
            .chain((0..self.circles.len()).map(PrimitiveRef::Circle))
            .chain((0..self.polylines.len()).map(PrimitiveRef::LwPolyline))
            .chain((0..self.legacy_polylines.len()).map(PrimitiveRef::LegacyPolyline))
        {
            groups
                .entry(owner(self.primitive_info(p)?.space))
                .or_default()
                .push(Node::Primitive(p));
        }
        for (i, insert) in self.inserts.iter().enumerate() {
            groups
                .entry(owner(insert.info.space))
                .or_default()
                .push(Node::Insert(i));
        }
        // Modern block membership is explicit. Do not include an unreferenced
        // record merely because it names a plausible owner/modelspace mode.
        let mut all_nodes = BTreeMap::new();
        for (owner, nodes) in &groups {
            for node in nodes {
                let handle = match *node {
                    Node::Primitive(p) => self.primitive_info(p)?.handle,
                    Node::Insert(i) => self.inserts[i].info.handle,
                };
                if all_nodes.insert(handle, (*owner, *node)).is_some() {
                    return Err(error(
                        ErrorKind::InvalidStructure,
                        "duplicate primitive handle",
                    ));
                }
            }
        }
        for block in self.blocks.values() {
            if let Some(owned) = &block.owned_entities {
                let mut declared = std::collections::BTreeSet::new();
                let mut nodes = Vec::new();
                for handle in owned {
                    if !declared.insert(*handle) {
                        return Err(error(ErrorKind::InvalidStructure, "duplicate owned entity"));
                    }
                    if let Some((owner, node)) = all_nodes.get(handle) {
                        if *owner != block.handle {
                            return Err(error(
                                ErrorKind::InvalidStructure,
                                "owned entity owner mismatch",
                            ));
                        }
                        nodes.push(*node);
                    }
                }
                groups.insert(block.handle, nodes);
            }
        }
        // DWG object map is handle ordered. Preserve this stable source order.
        for nodes in groups.values_mut() {
            nodes.sort_by_key(|node| match *node {
                Node::Primitive(p) => self.primitive_info(p).map_or(0, |i| i.handle),
                Node::Insert(i) => self.inserts[i].info.handle,
            });
        }
        let mut context = Context {
            output: Vec::new(),
            visited: 0,
            blocks: vec![root],
            inserts: Vec::new(),
            instance: None,
        };
        expand(
            self,
            &groups,
            &mut context,
            root,
            Affine3::IDENTITY,
            None,
            None,
            limits,
        )?;
        Ok(context.output)
    }
    pub fn placed_line(&self, placed: &PlacedPrimitive) -> Result<[[f64; 3]; 2]> {
        let PrimitiveRef::Line(i) = placed.source else {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                "placed primitive is not LINE",
            ));
        };
        let l = self
            .lines
            .get(i)
            .ok_or_else(|| error(ErrorKind::InvalidStructure, "LINE index"))?;
        Ok([
            placed.transform.point(l.start)?,
            placed.transform.point(l.end)?,
        ])
    }
}
struct Context {
    output: Vec<PlacedPrimitive>,
    visited: usize,
    blocks: Vec<u64>,
    inserts: Vec<u64>,
    instance: Option<usize>,
}

fn effective(
    drawing: &Drawing,
    info: Info,
    parent_layer: Option<u64>,
    parent_color: Option<Style>,
) -> Result<Option<(u64, Style)>> {
    if info.invisible {
        return Ok(None);
    }
    let layer = drawing
        .layers
        .get(&info.layer)
        .ok_or_else(|| error(ErrorKind::InvalidStructure, "entity layer missing"))?;
    let layer_handle = if layer.name.bytes == b"0" {
        parent_layer.unwrap_or(info.layer)
    } else {
        info.layer
    };
    let layer = drawing
        .layers
        .get(&layer_handle)
        .ok_or_else(|| error(ErrorKind::InvalidStructure, "effective layer missing"))?;
    if !layer.visible() {
        return Ok(None);
    }
    let own = Style {
        index: info.color,
        rgb: info.true_color,
        book: info.color_book_handle,
    };
    let color = if own.rgb.is_some() || own.book.is_some() {
        own
    } else {
        match info.color {
            0 => parent_color.unwrap_or(Style {
                index: 7,
                rgb: None,
                book: None,
            }),
            256 => Style {
                index: layer.color_index.unsigned_abs(),
                rgb: layer.true_color,
                book: None,
            },
            _ => own,
        }
    };
    Ok(Some((layer_handle, color)))
}

#[allow(clippy::too_many_arguments)]
fn expand(
    drawing: &Drawing,
    groups: &BTreeMap<u64, Vec<Node>>,
    context: &mut Context,
    block: u64,
    transform: Affine3,
    parent_layer: Option<u64>,
    parent_color: Option<Style>,
    limits: &Limits,
) -> Result<()> {
    if let Some(nodes) = groups.get(&block) {
        for node in nodes {
            if context.visited >= limits.max_instances {
                return Err(error(
                    ErrorKind::LimitExceeded,
                    "block traversal/instance budget",
                ));
            }
            context.visited += 1;
            match *node {
                Node::Primitive(source) => {
                    let info = drawing.primitive_info(source)?;
                    let Some((layer_handle, color)) =
                        effective(drawing, info, parent_layer, parent_color)?
                    else {
                        continue;
                    };
                    if let PrimitiveRef::LegacyPolyline(index) = source {
                        if drawing.legacy_polylines[index].fitted() {
                            return Err(error(
                                ErrorKind::UnsupportedFeature,
                                "fitted legacy POLYLINE placement",
                            ));
                        }
                    }
                    context.output.try_reserve(1).map_err(|_| {
                        error(ErrorKind::LimitExceeded, "placed primitive allocation")
                    })?;
                    context.output.push(PlacedPrimitive {
                        source,
                        source_handle: info.handle,
                        transform,
                        layer_handle,
                        color_index: color.index,
                        true_color: color.rgb,
                        color_book_handle: color.book,
                        transparency: info.transparency,
                        insert_path: context.inserts.clone(),
                        block_instance: context.instance,
                    });
                }
                Node::Insert(index) => {
                    let insert = &drawing.inserts[index];
                    let i = &insert.info;
                    let Some((layer, color)) = effective(
                        drawing,
                        Info {
                            handle: i.handle,
                            space: i.space,
                            layer: i.layer_handle,
                            color: i.color_index,
                            invisible: i.invisible,
                            true_color: i.true_color,
                            color_book_handle: i.color_book_handle,
                            transparency: i.transparency,
                        },
                        parent_layer,
                        parent_color,
                    )?
                    else {
                        continue;
                    };
                    let child = drawing.blocks.get(&insert.block_handle).ok_or_else(|| {
                        error(ErrorKind::InvalidStructure, "INSERT block missing")
                    })?;
                    if child.is_xref || child.overlaid {
                        return Err(error(
                            ErrorKind::UnsupportedFeature,
                            "external block expansion unavailable",
                        ));
                    }
                    if context.blocks.contains(&child.handle) {
                        return Err(error(
                            ErrorKind::InvalidStructure,
                            "cyclic block references",
                        ));
                    }
                    if context.blocks.len() > limits.max_block_depth.min(128) {
                        return Err(error(ErrorKind::LimitExceeded, "block nesting depth"));
                    }
                    let cells = insert
                        .rows
                        .checked_mul(insert.columns)
                        .ok_or_else(|| error(ErrorKind::LimitExceeded, "MINSERT array product"))?;
                    if cells > limits.max_instances.saturating_sub(context.visited) {
                        return Err(error(ErrorKind::LimitExceeded, "MINSERT array budget"));
                    }
                    context.blocks.push(child.handle);
                    context.inserts.push(i.handle);
                    let parent_instance = context.instance;
                    for row in 0..insert.rows {
                        for column in 0..insert.columns {
                            context.visited += 1;
                            context.instance = Some(context.visited);
                            let child_transform = transform
                                .compose(Affine3::from_insert(insert, child.base, column, row)?)?;
                            expand(
                                drawing,
                                groups,
                                context,
                                child.handle,
                                child_transform,
                                Some(layer),
                                Some(color),
                                limits,
                            )?;
                        }
                    }
                    context.instance = parent_instance;
                    context.inserts.pop();
                    context.blocks.pop();
                }
            }
        }
    }
    Ok(())
}
