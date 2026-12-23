use mini_fem_dwg_reader::{plain_text, read_drawing, Limits, PrimitiveRef};

// Little-endian stream: metres per unit (0 if unknown), then records until EOF.
// Text: kind 1/2, insertion XYZ, layer and contents (u32 length + UTF-8).
// Straight segment: kind 3, start XY, end XY and layer.
fn labels(input: &[u8]) -> Result<Vec<u8>, Box<dyn std::error::Error>> {
    let limits = Limits::default();
    let drawing = read_drawing(input, &limits)?;
    let mut result = (drawing.header.units.millimeters_per_unit().unwrap_or(0.0) / 1000.0)
        .to_le_bytes()
        .to_vec();
    for placed in drawing.modelspace_instances(&limits)? {
        if matches!(
            placed.source,
            PrimitiveRef::Line(_) | PrimitiveRef::LwPolyline(_)
        ) {
            let layer = drawing
                .layers
                .get(&placed.layer_handle)
                .ok_or("layer")?
                .name
                .to_utf8()?;
            let mut add = |a, b| -> Result<(), Box<dyn std::error::Error>> {
                if result.len() + layer.len() + 37 > 128 * 1024 * 1024 {
                    return Err("output limit".into());
                }
                result.push(3);
                for point in [a, b] {
                    let p = placed.transform.point(point)?;
                    result.extend(p[0].to_le_bytes());
                    result.extend(p[1].to_le_bytes());
                }
                result.extend((layer.len() as u32).to_le_bytes());
                result.extend(layer.as_bytes());
                Ok(())
            };
            match placed.source {
                PrimitiveRef::Line(i) => {
                    let line = &drawing.lines[i];
                    add(line.start, line.end)?;
                }
                PrimitiveRef::LwPolyline(i) => {
                    let path = &drawing.polylines[i];
                    for j in 0..path.segment_count() {
                        if let Ok(mini_fem_dwg_reader::PolylineSegment::Line { start, end }) =
                            path.segment(j)
                        {
                            add(start, end)?;
                        }
                    }
                }
                _ => unreachable!(),
            }
            continue;
        }
        let (kind, point, text) = match placed.source {
            PrimitiveRef::Text(i) => {
                let t = &drawing.texts[i];
                (1, t.world_insertion()?, &t.text)
            }
            PrimitiveRef::MText(i) => {
                let t = &drawing.mtexts[i];
                (2, t.insertion, &t.text)
            }
            _ => continue,
        };
        let layer = drawing
            .layers
            .get(&placed.layer_handle)
            .ok_or("layer")?
            .name
            .to_utf8()?;
        let raw = text.to_utf8()?;
        let plain = plain_text::normalize(&raw, &Default::default())
            .map(|s| s.text)
            .unwrap_or(raw);
        result.push(kind);
        for coord in placed.transform.point(point)? {
            result.extend(coord.to_le_bytes());
        }
        for value in [layer, plain] {
            if result.len() + value.len() + 4 > 128 * 1024 * 1024 {
                return Err("output limit".into());
            }
            result.extend((value.len() as u32).to_le_bytes());
            result.extend(value.as_bytes());
        }
    }
    Ok(result)
}

/// # Safety
/// Caller supplies a readable byte slice and a writable length. Release returned
/// memory exactly once with opencs_dwg_free and the original length.
#[no_mangle]
pub unsafe extern "C" fn opencs_dwg_labels(
    input: *const u8,
    size: usize,
    len: *mut usize,
) -> *mut u8 {
    if input.is_null() || len.is_null() || size > Limits::default().max_file_bytes {
        return std::ptr::null_mut();
    }
    match std::panic::catch_unwind(|| labels(std::slice::from_raw_parts(input, size))) {
        Ok(Ok(data)) => {
            *len = data.len();
            Box::into_raw(data.into_boxed_slice()) as *mut u8
        }
        _ => std::ptr::null_mut(),
    }
}

/// # Safety
/// Pointer and length must come from opencs_dwg_labels.
#[no_mangle]
pub unsafe extern "C" fn opencs_dwg_free(data: *mut u8, size: usize) {
    drop(Box::from_raw(std::ptr::slice_from_raw_parts_mut(
        data, size,
    )));
}

#[test]
fn survey() {
    let data = labels(include_bytes!(
        "../../../OpenCS.Tests/TestData/Dwg/text.dwg"
    ))
    .unwrap();
    assert!(data.windows(6).any(|s| s == b"250,40"));
    assert!(data.windows(6).any(|s| s == b"257.50"));
}
