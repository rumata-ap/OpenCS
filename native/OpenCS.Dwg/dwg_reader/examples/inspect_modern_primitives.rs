//! Local diagnostic only, no UI/import/conversion or unit inference.
use mini_fem_dwg_reader::{read_modern_primitives, Limits};
fn main() -> Result<(), Box<dyn std::error::Error>> {
    let path = std::env::args_os().nth(1).ok_or("DWG path required")?;
    let drawing = read_modern_primitives(&std::fs::read(path)?, &Limits::default())?;
    println!(
        "{:?}: objects{} LINE{} ARC{} CIRCLE{} LWPOLYLINE{} layers{} blocks{} INSERT{}",
        drawing.version,
        drawing.object_count,
        drawing.lines.len(),
        drawing.arcs.len(),
        drawing.circles.len(),
        drawing.polylines.len(),
        drawing.layers.len(),
        drawing.blocks.len(),
        drawing.inserts.len()
    );
    println!("header {:?}", drawing.header);
    println!(
        "Unicode layer names{}, Unicode block names{}",
        drawing
            .layers
            .values()
            .filter(|v| !v.name.is_ascii())
            .count(),
        drawing
            .blocks
            .values()
            .filter(|v| !v.name.is_ascii())
            .count()
    );
    println!("skipped {:?}", drawing.skipped_object_types);
    if let Some(output) = std::env::args_os().nth(2) {
        let dir = std::path::PathBuf::from(output);
        std::fs::create_dir_all(&dir)?;
        let mut lines: Vec<_> = drawing.lines.iter().collect();
        lines.sort_by_key(|l| l.handle);
        let mut data = Vec::new();
        for l in lines {
            data.extend_from_slice(&l.handle.to_le_bytes());
            data.extend_from_slice(&l.layer_handle.to_le_bytes());
            for v in l.start.into_iter().chain(l.end) {
                data.extend_from_slice(&v.to_le_bytes());
            }
        }
        std::fs::write(dir.join("lines.bin"), data)?;
        let mut names: Vec<_> = drawing
            .layers
            .values()
            .map(|l| (0x33_u16, l.handle, l.name.as_str()))
            .chain(
                drawing
                    .blocks
                    .values()
                    .map(|b| (0x31_u16, b.handle, b.name.as_str())),
            )
            .collect();
        names.sort_by_key(|v| (v.0, v.1));
        let mut text = String::new();
        for (kind, handle, name) in names {
            text.push_str(&format!("{kind}\t{handle}\t{name}\n"));
        }
        std::fs::write(dir.join("names.tsv"), text)?;
    }
    match drawing
        .into_drawing()
        .and_then(|d| d.modelspace_instances(&Limits::default()))
    {
        Ok(instances) => println!("supported visible modelspace instances {}", instances.len()),
        Err(e) => println!("modelspace unavailable: {e:?}"),
    }
    Ok(())
}
