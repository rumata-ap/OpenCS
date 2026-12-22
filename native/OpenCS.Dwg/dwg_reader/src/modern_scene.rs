//! Own common-model adapter; format provenance lives in modern_tables/header.
//! Consumes validated modern metadata into the same bounded block traversal used
//! by R2000. No Mini FEM/UI dependency. Paired DXF verifies placed LINE endpoints.
use crate::{CadText, Drawing, Error, ErrorKind, ModernPrimitives, Result};
use std::collections::{BTreeMap, BTreeSet};

impl ModernPrimitives {
    /// Normalize Unicode text storage, preserve raw coordinates and counted
    /// block ownership. ACI/RGB are retained separately; transparency remains raw.
    /// Unknown entities stay listed as skipped; this is not a complete CAD scene.
    pub fn into_drawing(self) -> Result<Drawing> {
        let header = self.header.ok_or_else(|| {
            Error::new(ErrorKind::InvalidStructure, 0, "modern header unavailable")
        })?;
        let mut layers = BTreeMap::new();
        for (handle, layer) in self.layers {
            let (color_index, true_color) = match layer.color.value >> 24 {
                0xc3 if layer.color.value & 0xffff <= 256 => {
                    ((layer.color.value & 0xffff) as i16, None)
                }
                0xc2 => (256, Some(layer.color.value & 0x00ff_ffff)),
                _ => {
                    return Err(Error::new(
                        ErrorKind::UnsupportedFeature,
                        0,
                        "unsupported layer color method in common scene",
                    ))
                }
            };
            layers.insert(
                handle,
                crate::Layer {
                    handle,
                    name: CadText::from_unicode(layer.name),
                    flags: layer.flags,
                    color_index,
                    true_color,
                    xref_index: None,
                    xref_dependent: None,
                    modern_xref_flags: Some(layer.xref_flags),
                    linetype_handle: layer.linetype_handle,
                },
            );
        }
        let mut blocks = BTreeMap::new();
        for (handle, block) in self.blocks {
            let mut seen = BTreeSet::new();
            for member in &block.owned_entities {
                if !self.object_handles.contains(member) || !seen.insert(*member) {
                    return Err(Error::new(
                        ErrorKind::InvalidStructure,
                        0,
                        "missing or duplicate block-owned handle",
                    ));
                }
            }
            blocks.insert(
                handle,
                crate::Block {
                    handle,
                    name: CadText::from_unicode(block.name),
                    base: block.base,
                    is_xref: block.is_xref,
                    overlaid: block.overlaid,
                    xref_path: CadText::from_unicode(block.xref_path),
                    description: CadText::from_unicode(block.description),
                    anonymous: block.anonymous,
                    has_attributes: block.has_attributes,
                    begin_entity: block.begin_entity,
                    first_entity: None,
                    last_entity: None,
                    owned_entities: Some(block.owned_entities),
                    end_entity: block.end_entity,
                    insert_handles: block.insert_handles,
                    layout_handle: block.layout_handle,
                },
            );
        }
        Ok(Drawing {
            version: self.version,
            code_page: 65001,
            header: header.variables,
            layers,
            blocks,
            inserts: self.inserts,
            sections: Vec::new(),
            object_count: self.object_count,
            lines: self.lines,
            texts: self.texts,
            mtexts: self.mtexts,
            ellipses: self.ellipses,
            hatches: self.hatches,
            arcs: self.arcs,
            circles: self.circles,
            polylines: self.polylines,
            legacy_polylines: self.legacy_polylines,
            vertices: self.vertices,
            seqends: self.seqends,
            skipped_object_types: self.skipped_object_types,
            skipped_features: self.skipped_features,
        })
    }
}
