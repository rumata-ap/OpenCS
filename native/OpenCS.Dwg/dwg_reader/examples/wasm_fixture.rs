//! Test-only native/WASM fixture harness. Not part of the default library build.
//! Embeds an externally downloaded sample at compile time; no filesystem at runtime.
//! DWG_READER_WASM_FIXTURE must name the absolute Line-2000.dwg path.

use mini_fem_dwg_reader::{
    read, read_modern_lines, read_modern_primitives, CadText, EntitySpace, Limits,
};

#[no_mangle]
pub extern "C" fn verify_fixture() -> u32 {
    let bytes = include_bytes!(env!("DWG_READER_WASM_FIXTURE"));
    let Ok(drawing) = read(bytes, &Limits::default()) else {
        return 1;
    };
    if drawing.object_count != 222 || drawing.lines.len() != 1 {
        return 2;
    }
    let line = &drawing.lines[0];
    if line.handle != 0x1ca || line.layer_handle != 0x10 || line.space != EntitySpace::Model {
        return 3;
    }
    let expected = [
        21.60776672302099,
        2.811923503435004,
        0.0,
        11.03073729285442,
        16.63754473799147,
        0.0,
    ];
    if !line
        .start
        .into_iter()
        .chain(line.end)
        .zip(expected)
        .all(|(a, b)| (a - b).abs() < 1e-11)
    {
        return 4;
    }
    let model_bytes = include_bytes!(env!("DWG_READER_WASM_MODEL"));
    let Ok(model) = read(model_bytes, &Limits::default()) else {
        return 5;
    };
    if model.object_count != 750
        || model.lines.len() != 68
        || model.arcs.len() != 5
        || model.circles.len() != 1
        || model.polylines.len() != 11
    {
        return 6;
    }
    if model.layers.len() != 5
        || model.blocks.len() != 16
        || model.inserts.len() != 10
        || model.header.units.insunits != 4
    {
        return 7;
    }
    let Some(arc) = model.arcs.iter().find(|a| a.circle.info.handle == 0x3ab) else {
        return 8;
    };
    if (arc.circle.radius - 391.2614390878535).abs() > 1e-10 || arc.start_point().is_err() {
        return 9;
    }
    for poly in &model.polylines {
        for i in 0..poly.segment_count() {
            if poly.segment(i).is_err() {
                return 10;
            }
        }
    }
    let Ok(placed) = model.modelspace_instances(&Limits::default()) else {
        return 11;
    };
    if placed.is_empty() || !placed.iter().any(|p| !p.insert_path.is_empty()) {
        return 12;
    }
    for p in placed
        .iter()
        .filter(|p| matches!(p.source, mini_fem_dwg_reader::PrimitiveRef::Line(_)))
    {
        if model.placed_line(p).is_err() {
            return 13;
        }
    }
    let text = CadText {
        bytes: vec![0xd1, 0xf2, 0xe5, 0xed, 0xfb, 0x5f, 0xa8, 0xe6],
        code_page: 29,
    };
    if text.to_utf8().as_deref() != Ok("Стены_Ёж") {
        return 14;
    }
    let legacy = include_bytes!(env!("DWG_READER_WASM_LEGACY"));
    let Ok(legacy) = read(legacy, &Limits::default()) else {
        return 15;
    };
    if legacy.legacy_polylines.is_empty() || legacy.vertices.len() < 4 {
        return 16;
    }
    if legacy.modelspace_instances(&Limits::default()).is_err() {
        return 17;
    }
    let modern = include_bytes!(env!("DWG_READER_WASM_MODERN"));
    let Ok(modern) = read_modern_lines(modern, &Limits::default()) else {
        return 18;
    };
    if modern.lines.len() != 1
        || modern.lines[0].handle != line.handle
        || modern.lines[0].start != line.start
        || modern.lines[0].end != line.end
    {
        return 19;
    }
    let bytes = include_bytes!(env!("DWG_READER_WASM_MODERN_MODEL"));
    let Ok(raw) = read_modern_primitives(bytes, &Limits::default()) else {
        return 20;
    };
    if raw.arcs.len() != 5
        || raw.circles.len() != 1
        || raw.polylines.len() != 11
        || raw.inserts.len() != 10
        || raw.header.as_ref().map(|h| h.variables.units.insunits) != Some(4)
    {
        return 21;
    }
    for poly in &raw.polylines {
        for i in 0..poly.segment_count() {
            if poly.segment(i).is_err() {
                return 22;
            }
        }
    }
    let Ok(scene) = raw.into_drawing() else {
        return 23;
    };
    let Ok(instances) = scene.modelspace_instances(&Limits::default()) else {
        return 24;
    };
    if !instances.iter().any(|p| !p.insert_path.is_empty()) {
        return 25;
    }
    for p in instances
        .iter()
        .filter(|p| matches!(p.source, mini_fem_dwg_reader::PrimitiveRef::Line(_)))
    {
        if scene.placed_line(p).is_err() {
            return 26;
        }
    }
    let bytes = include_bytes!(env!("DWG_READER_WASM_MODERN_LEGACY"));
    let Ok(raw) = read_modern_primitives(bytes, &Limits::default()) else {
        return 27;
    };
    let Some(poly) = raw.legacy_polylines.iter().find(|p| p.is_3d) else {
        return 28;
    };
    let Some(old) = legacy.legacy_polylines.iter().find(|p| p.is_3d) else {
        return 29;
    };
    if poly.vertex_handles != old.vertex_handles || !poly.counted_vertices {
        return 30;
    }
    for h in &poly.vertex_handles {
        if raw.vertices[h].point != legacy.vertices[h].point {
            return 31;
        }
    }
    if raw
        .into_drawing()
        .and_then(|s| s.modelspace_instances(&Limits::default()))
        .is_err()
    {
        return 32;
    }
    let bytes = include_bytes!(env!("DWG_READER_WASM_R2007_MODEL"));
    if mini_fem_dwg_reader::read_drawing(bytes, &Limits::default())
        .and_then(|s| s.modelspace_instances(&Limits::default()))
        .is_err()
    {
        return 39;
    }
    let Ok(raw) = read_modern_primitives(bytes, &Limits::default()) else {
        return 33;
    };
    if raw.arcs.len() != 5
        || raw.circles.len() != 1
        || raw.polylines.len() != 11
        || raw.inserts.len() != 10
        || raw.header.as_ref().map(|h| h.variables.units.insunits) != Some(4)
    {
        return 34;
    }
    let Ok(scene) = raw.into_drawing() else {
        return 35;
    };
    let Ok(placed) = scene.modelspace_instances(&Limits::default()) else {
        return 36;
    };
    if !placed.iter().any(|p| !p.insert_path.is_empty()) {
        return 37;
    }
    for p in placed
        .iter()
        .filter(|p| matches!(p.source, mini_fem_dwg_reader::PrimitiveRef::Line(_)))
    {
        if scene.placed_line(p).is_err() {
            return 38;
        }
    }
    0
}
