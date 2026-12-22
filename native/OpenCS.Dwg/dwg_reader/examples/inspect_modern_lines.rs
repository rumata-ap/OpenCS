//! Diagnostic raw LINE definitions; no modern modelspace placement or unit inference.
use mini_fem_dwg_reader::{read_modern_lines, Limits};
fn main() -> Result<(), Box<dyn std::error::Error>> {
    let file = std::env::args_os().nth(1).ok_or("DWG path required")?;
    let bytes = std::fs::read(file)?;
    let result = read_modern_lines(&bytes, &Limits::default())?;
    println!(
        "{:?}: {} objects, {} raw LINE, skipped {:?}",
        result.version,
        result.object_count,
        result.lines.len(),
        result.skipped_object_types
    );
    for line in result.lines.iter().take(8) {
        println!(
            "{:X} {:?} -> {:?}, layer {:X}, {:?}",
            line.handle, line.start, line.end, line.layer_handle, line.space
        );
    }
    Ok(())
}
