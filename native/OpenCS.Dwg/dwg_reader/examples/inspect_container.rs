//! Research diagnostic; container sections only, no geometry support claim.
use mini_fem_dwg_reader::{open_modern_container, Limits};
fn main() -> Result<(), Box<dyn std::error::Error>> {
    let mut args = std::env::args_os().skip(1);
    let source = args.next().ok_or("DWG path required")?;
    let output = args.next().map(std::path::PathBuf::from);
    let bytes = std::fs::read(source)?;
    if mini_fem_dwg_reader::detect_version(&bytes)? == mini_fem_dwg_reader::Version::R2007 {
        let c =
            mini_fem_dwg_reader::r2007_container::open_r2007_container(&bytes, &Limits::default())?;
        if let Some(dir) = &output {
            std::fs::create_dir_all(dir)?;
        }
        for s in &c.sections {
            let data = c.section(&s.name)?;
            println!(
                "{}: {} bytes, {} pages, encoding{}",
                s.name,
                data.len(),
                s.pages.len(),
                s.encoding
            );
            if let Some(dir) = &output {
                let safe: String = s
                    .name
                    .chars()
                    .map(|c| {
                        if c.is_ascii_alphanumeric() || c == '_' {
                            c
                        } else {
                            '_'
                        }
                    })
                    .collect();
                std::fs::write(dir.join(format!("{safe}.bin")), data)?;
            }
        }
        return Ok(());
    }
    let container = open_modern_container(&bytes, &Limits::default())?;
    println!(
        "{:?}: {} sections",
        container.version,
        container.sections.len()
    );
    if let Some(dir) = &output {
        std::fs::create_dir_all(dir)?;
    }
    for section in &container.sections {
        let data = container.section(&section.name)?;
        println!(
            "{}: {} bytes, {} pages, compressed={}",
            section.name,
            data.len(),
            section.pages.len(),
            section.compressed
        );
        if let Some(dir) = &output {
            let safe: String = section
                .name
                .chars()
                .map(|c| {
                    if c.is_ascii_alphanumeric() || c == '_' {
                        c
                    } else {
                        '_'
                    }
                })
                .collect();
            std::fs::write(dir.join(format!("{safe}.bin")), data)?;
        }
    }
    Ok(())
}
