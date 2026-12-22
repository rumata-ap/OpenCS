//! Test-only single-pass scene fixture module, without filesystem/runtime imports.
use mini_fem_dwg_reader::{
    hatch_topology::{classify, BoundaryLimits, TopologyLimits},
    plain_text::{normalize, TextLimits},
    read_drawing, Limits, PrimitiveRef,
};
fn near(a: f64, b: f64) -> bool {
    (a - b).abs() <= 1e-9 * b.abs().max(1.)
}
fn equivalent(text: &str, expected: &str) -> bool {
    let hex: String = text.as_bytes().iter().map(|v| format!("{v:02x}")).collect();
    if hex == expected {
        return true;
    }
    let bytes: Vec<u8> = expected
        .as_bytes()
        .chunks_exact(2)
        .map(|p| u8::from_str_radix(std::str::from_utf8(p).unwrap(), 16).unwrap())
        .collect();
    match (
        normalize(text, &Default::default()),
        normalize(std::str::from_utf8(&bytes).unwrap(), &Default::default()),
    ) {
        (Ok(a), Ok(b)) => a == b,
        _ => false,
    }
}
fn verify(bytes: &[u8], version: &str) -> bool {
    let Ok(mut d) = read_drawing(bytes, &Limits::default()) else {
        return false;
    };
    if d.texts.len() != 2
        || d.mtexts.len() != 18
        || d.ellipses.len() != 1
        || d.hatches.len() != 1
        || !d.skipped_features.is_empty()
    {
        return false;
    }
    for row in include_str!("../tests/data/annotation_golden.tsv")
        .lines()
        .filter(|s| !s.starts_with('#'))
    {
        let f: Vec<_> = row.split('\t').collect();
        if f[0] != version {
            continue;
        }
        let handle = u64::from_str_radix(f[2], 16).unwrap();
        let layer = u64::from_str_radix(f[3], 16).unwrap();
        let style = u64::from_str_radix(f[4], 16).unwrap();
        let n: Vec<f64> = f[6..].iter().map(|v| v.parse().unwrap()).collect();
        let (info, style_handle, text, point, height) = if f[1] == "TEXT" {
            let Some(t) = d.texts.iter().find(|t| t.info.handle == handle) else {
                return false;
            };
            (
                &t.info,
                t.style_handle,
                &t.text,
                [t.insertion[0], t.insertion[1], t.elevation],
                t.height,
            )
        } else {
            let Some(t) = d.mtexts.iter().find(|t| t.info.handle == handle) else {
                return false;
            };
            (&t.info, t.style_handle, &t.text, t.insertion, t.height)
        };
        if info.layer_handle != layer
            || style_handle != style
            || !point.into_iter().zip(&n[..3]).all(|(a, b)| near(a, *b))
            || !near(height, n[9])
        {
            return false;
        }
        let Ok(raw) = text.to_utf8() else {
            return false;
        };
        if !equivalent(&raw, f[5]) {
            return false;
        }
    }
    let ellipse = &d.ellipses[0];
    for (t, expected) in [
        (0., [2311.3011778056607, 3260.062676885748, 0.]),
        (
            std::f64::consts::FRAC_PI_2,
            [3349.9846392593813, 2279.13762793509, 0.],
        ),
    ] {
        let Ok(point) = ellipse.point(t) else {
            return false;
        };
        if !point.into_iter().zip(expected).all(|(a, b)| near(a, b)) {
            return false;
        }
    }
    let h = &d.hatches[0];
    let Ok(rings) = h.boundary_rings_ocs(&BoundaryLimits::default()) else {
        return false;
    };
    let Ok(topology) = classify(&rings, h.style, &TopologyLimits::default()) else {
        return false;
    };
    if topology.regions.len() != 1 || !topology.regions[0].holes.is_empty() {
        return false;
    }
    for layer in d.layers.values_mut() {
        layer.flags &= !3;
        layer.color_index = layer.color_index.saturating_abs();
    }
    let Ok(placed) = d.modelspace_instances(&Limits::default()) else {
        return false;
    };
    if !placed
        .iter()
        .any(|p| matches!(p.source, PrimitiveRef::MText(_)))
        || !placed
            .iter()
            .any(|p| matches!(p.source, PrimitiveRef::Hatch(_)))
        || !placed
            .iter()
            .any(|p| matches!(p.source, PrimitiveRef::Ellipse(_)))
    {
        return false;
    }
    read_drawing(&bytes[..bytes.len() / 2], &Limits::default()).is_err()
}
#[no_mangle]
pub extern "C" fn verify_fixture() -> u32 {
    for (bytes, version, code) in [
        (
            include_bytes!(env!("DWG_SCENE_WASM_R2000")).as_slice(),
            "2000",
            1,
        ),
        (
            include_bytes!(env!("DWG_SCENE_WASM_R2007")).as_slice(),
            "2007",
            2,
        ),
        (
            include_bytes!(env!("DWG_SCENE_WASM_R2010")).as_slice(),
            "2010",
            3,
        ),
        (
            include_bytes!(env!("DWG_SCENE_WASM_R2013")).as_slice(),
            "2013",
            4,
        ),
        (
            include_bytes!(env!("DWG_SCENE_WASM_R2018")).as_slice(),
            "2018",
            5,
        ),
    ] {
        if !verify(bytes, version) {
            return code;
        }
    }
    let Ok(d) = read_drawing(
        include_bytes!(env!("DWG_SCENE_WASM_DYN")),
        &Limits::default(),
    ) else {
        return 6;
    };
    if d.ellipses.len() != 162 || d.hatches.len() != 4 {
        return 7;
    }
    let Some(h) = d.hatches.iter().find(|h| h.info.handle == 0x231) else {
        return 8;
    };
    let Ok(rings) = h.boundary_rings_ocs(&Default::default()) else {
        return 9;
    };
    let Ok(t) = classify(&rings, h.style, &Default::default()) else {
        return 10;
    };
    let Ok(segments) = h.pattern_segments(&rings, &t, &Default::default()) else {
        return 11;
    };
    if segments.is_empty() || !segments.iter().all(|[a, b]| near(a[0], b[0])) {
        return 12;
    }
    let Ok(text) = normalize(
        r"{\fArial;\W.9;\U+042F \U+D83D\U+DE00}\P%%c12",
        &TextLimits::default(),
    ) else {
        return 13;
    };
    if text.text != "Я 😀\n∅12" {
        return 14;
    }
    0
}
