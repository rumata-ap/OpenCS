//! Local diagnostic only. No networking, GUI or application integration.
use mini_fem_dwg_reader::{read, Limits};

fn main() -> Result<(), Box<dyn std::error::Error>> {
    for path in std::env::args_os().skip(1) {
        let limits = Limits::default();
        if std::fs::metadata(&path)?.len() > limits.max_file_bytes as u64 {
            return Err("file exceeds input limit".into());
        }
        let bytes = std::fs::read(&path)?;
        let drawing = read(&bytes, &limits)?;
        println!(
            "{:?}: {:?}, objects={}, LINE={}, ARC={}, CIRCLE={}, LWPOLYLINE={}, layers={}, blocks={}, INSERT={}, INSUNITS={}, skipped={:?}",
            path,
            drawing.version,
            drawing.object_count,
            drawing.lines.len(),
            drawing.arcs.len(),drawing.circles.len(),drawing.polylines.len(),drawing.layers.len(),drawing.blocks.len(),drawing.inserts.len(),drawing.header.units.insunits,
            drawing.skipped_object_types
        );
        let placed = drawing.modelspace_instances(&limits)?;
        println!(
            "legacy POLYLINE={}, VERTEX={}",
            drawing.legacy_polylines.len(),
            drawing.vertices.len()
        );
        println!(
            "modelspace: {} placed primitives, {} placed LINE",
            placed.len(),
            placed
                .iter()
                .filter(|p| matches!(p.source, mini_fem_dwg_reader::PrimitiveRef::Line(_)))
                .count()
        );
        for line in drawing.lines.iter().take(8) {
            println!("{line:?}");
        }
    }
    Ok(())
}
