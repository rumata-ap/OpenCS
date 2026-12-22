use mini_fem_dwg_reader::{
    hatch_topology::{classify, BoundaryLimits, TopologyLimits},
    read_drawing, Affine3, Limits,
};
fn main() -> Result<(), Box<dyn std::error::Error>> {
    for path in std::env::args_os().skip(1) {
        let d = read_drawing(&std::fs::read(path)?, &Limits::default())?;
        let placed = d.modelspace_instances(&Limits::default())?;
        println!(
            "{:?}: objects{} TEXT{} MTEXT{} ELLIPSE{} HATCH{} placed{} skippedFeatures{:?}",
            d.version,
            d.object_count,
            d.texts.len(),
            d.mtexts.len(),
            d.ellipses.len(),
            d.hatches.len(),
            placed.len(),
            d.skipped_features
        );
        let mut success = 0;
        let mut regions = 0;
        let mut holes = 0;
        let mut errors = std::collections::BTreeMap::new();
        let mut doubled = 0;
        let mut patterned = 0;
        for h in &d.hatches {
            if let Some(p) = &h.pattern {
                patterned += 1;
                if p.double_hatch {
                    doubled += 1;
                    if doubled <= 3 {
                        println!(
                            "double pattern families{} angle{} scale{} familyAngles{:?}",
                            p.lines.len(),
                            p.angle,
                            p.scale,
                            p.lines.iter().map(|l| l.angle).collect::<Vec<_>>()
                        );
                    }
                }
            }
            match h
                .boundary_rings(Affine3::IDENTITY, 1., &BoundaryLimits::default())
                .and_then(|rings| classify(&rings, h.style, &TopologyLimits::default()))
            {
                Ok(t) => {
                    success += 1;
                    regions += t.regions.len();
                    holes += t.regions.iter().map(|r| r.holes.len()).sum::<usize>();
                }
                Err(e) => {
                    *errors.entry(e.context).or_insert(0usize) += 1;
                }
            }
        }
        println!("HATCH topology success{success} regions{regions} holes{holes} patterns{patterned} double{doubled} errors{errors:?}");
    }
    Ok(())
}
