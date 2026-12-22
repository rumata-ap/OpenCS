//! Development diagnostic for verified R2007 file-header metadata.
use mini_fem_dwg_reader::{
    r2007_ecc::{decode_interleaved, ReedSolomonKind},
    r2007_lz::decompress,
};
fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let file = std::fs::read(args.first().ok_or("DWG path required")?)?;
    mini_fem_dwg_reader::r2007_header::read_file_header(&file, &Default::default())?;
    let raw = decode_interleaved(
        file.get(0x80..0x80 + 765).ok_or("header EOF")?,
        3,
        ReedSolomonKind::System,
        717,
    )?;
    let n = i64::from_le_bytes(raw[24..32].try_into()?);
    let header = if n < 0 {
        raw.get(32..32 + usize::try_from(-n)?)
            .ok_or("uncompressed header EOF")?
            .to_vec()
    } else {
        decompress(
            raw.get(32..32 + usize::try_from(n)?)
                .ok_or("compressed header EOF")?,
            0x110,
            0x110,
        )?
    };
    println!(
        "RS and both header CRC64 verified, LZ decoded {} bytes",
        header.len()
    );
    for (i, chunk) in header.chunks_exact(8).enumerate() {
        println!(
            "{:03X} {:016X}",
            i * 8,
            u64::from_le_bytes(chunk.try_into()?)
        );
    }
    if let Some(path) = args.get(1) {
        std::fs::write(path, header)?;
    }
    Ok(())
}
