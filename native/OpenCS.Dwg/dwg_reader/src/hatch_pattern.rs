//! Own bounded clipping of explicit stored HATCH pattern definition families.
//! ODA5.4.1 §20.4.75 pp190–191; Autodesk Pattern Data and custom-pattern docs.
//! Stored families are final OCS values: never reapply global angle/scale.
//! Real paired DXF verifies ANGLE scale2 and ANSI31 rotated45/scale10.
use crate::{
    hatch_topology::Topology,
    hatches::{Hatch, Pattern},
    Error, ErrorKind, Result,
};
type Point = [f64; 2];
type Segment = [Point; 2];
#[derive(Clone, Debug)]
pub struct PatternLimits {
    pub max_families: usize,
    pub max_lines: usize,
    pub max_segments: usize,
    pub max_clip_tests: usize,
    pub max_dash_events: usize,
    /// In the same source OCS drawing units as the rings and definitions.
    pub tolerance_units: f64,
}
impl Default for PatternLimits {
    fn default() -> Self {
        Self {
            max_families: 256,
            max_lines: 50_000,
            max_segments: 100_000,
            max_clip_tests: 2_000_000,
            max_dash_events: 1_000_000,
            tolerance_units: 1e-8,
        }
    }
}
fn error(kind: ErrorKind, context: &'static str) -> Error {
    Error::new(kind, 0, context)
}
fn valid(p: Point) -> Result<Point> {
    if p.iter().any(|v| !v.is_finite() || v.abs() > 1e15) {
        return Err(error(
            ErrorKind::InvalidEncoding,
            "HATCH pattern coordinates",
        ));
    }
    Ok(p)
}
fn dot(a: Point, b: Point) -> f64 {
    a[0] * b[0] + a[1] * b[1]
}
fn sub(a: Point, b: Point) -> Point {
    [a[0] - b[0], a[1] - b[1]]
}
fn at(origin: Point, direction: Point, t: f64) -> Result<Point> {
    valid([origin[0] + direction[0] * t, origin[1] + direction[1] * t])
}
struct Work {
    clip: usize,
    dash: usize,
}
impl Work {
    fn clip(&mut self) -> Result<()> {
        if self.clip == 0 {
            return Err(error(
                ErrorKind::LimitExceeded,
                "HATCH pattern clipping work",
            ));
        }
        self.clip -= 1;
        Ok(())
    }
    fn dash(&mut self, count: usize) -> Result<()> {
        if count > self.dash {
            return Err(error(ErrorKind::LimitExceeded, "HATCH pattern dash events"));
        }
        self.dash -= count;
        Ok(())
    }
}
fn location(p: Point, ring: &[Point], eps: f64, work: &mut Work) -> Result<i8> {
    let mut inside = false;
    for i in 0..ring.len() {
        work.clip()?;
        let a = ring[i];
        let b = ring[(i + 1) % ring.len()];
        let ab = sub(b, a);
        let ap = sub(p, a);
        let cross = ab[0] * ap[1] - ab[1] * ap[0];
        if cross.abs() <= eps * ab[0].hypot(ab[1]).max(1.)
            && p[0] >= a[0].min(b[0]) - eps
            && p[0] <= a[0].max(b[0]) + eps
            && p[1] >= a[1].min(b[1]) - eps
            && p[1] <= a[1].max(b[1]) + eps
        {
            return Ok(0);
        }
        if (a[1] > p[1]) != (b[1] > p[1])
            && p[0] < (b[0] - a[0]) * (p[1] - a[1]) / (b[1] - a[1]) + a[0]
        {
            inside = !inside;
        }
    }
    Ok(if inside { 1 } else { -1 })
}
fn filled(
    p: Point,
    rings: &[Vec<Point>],
    topology: &Topology,
    eps: f64,
    work: &mut Work,
) -> Result<bool> {
    for region in &topology.regions {
        if location(p, &rings[region.outer], eps, work)? < 0 {
            continue;
        }
        let mut hole = false;
        for index in &region.holes {
            if location(p, &rings[*index], eps, work)? >= 0 {
                hole = true;
                break;
            }
        }
        if !hole {
            return Ok(true);
        }
    }
    Ok(false)
}
fn emit(output: &mut Vec<Segment>, segment: Segment, limits: &PatternLimits) -> Result<()> {
    if output.last() == Some(&segment) {
        return Ok(());
    }
    if output.len() >= limits.max_segments {
        return Err(error(
            ErrorKind::LimitExceeded,
            "HATCH pattern output segments",
        ));
    }
    output
        .try_reserve(1)
        .map_err(|_| error(ErrorKind::LimitExceeded, "HATCH pattern output allocation"))?;
    output.push(segment);
    Ok(())
}
fn integer_range(
    low: f64,
    high: f64,
    maximum: usize,
    context: &'static str,
) -> Result<Option<(i64, i64, usize)>> {
    if low > high {
        return Ok(None);
    }
    // Exact integer indices are needed for dash phase. Do not silently lose
    // individual lines/cycles through floating-point index rounding.
    if !low.is_finite()
        || !high.is_finite()
        || low.abs() > 4_503_599_627_370_496.
        || high.abs() > 4_503_599_627_370_496.
    {
        return Err(error(ErrorKind::LimitExceeded, context));
    }
    let first = low as i64;
    let last = high as i64;
    let count =
        usize::try_from(last - first + 1).map_err(|_| error(ErrorKind::LimitExceeded, context))?;
    if count > maximum {
        return Err(error(ErrorKind::LimitExceeded, context));
    }
    Ok(Some((first, last, count)))
}
/// Explicit stored families clipped in OCS. The result is not calculation
/// geometry. [p,p] represents an actual zero-length dot in a dash definition.
/// Global Pattern.angle/scale are metadata and must not be applied a second time.
/// Double=1 remains explicit unsupported until a native serialized golden exists.
pub fn pattern_segments(
    pattern: &Pattern,
    rings: &[Vec<Point>],
    topology: &Topology,
    limits: &PatternLimits,
) -> Result<Vec<Segment>> {
    pattern_segments_impl(pattern, rings, topology, limits, false)
}
fn pattern_segments_impl(
    pattern: &Pattern,
    rings: &[Vec<Point>],
    topology: &Topology,
    limits: &PatternLimits,
    ignore_double_flag: bool,
) -> Result<Vec<Segment>> {
    let eps = limits.tolerance_units;
    if !eps.is_finite() || eps <= 0. {
        return Err(error(ErrorKind::InvalidEncoding, "HATCH pattern tolerance"));
    }
    if pattern.double_hatch && !ignore_double_flag {
        return Err(error(
            ErrorKind::UnsupportedFeature,
            "HATCH double pattern serialization not verified",
        ));
    }
    if pattern.lines.len() > limits.max_families {
        return Err(error(
            ErrorKind::LimitExceeded,
            "HATCH pattern family count",
        ));
    }
    if topology.parents.len() != rings.len() || topology.depths.len() != rings.len() {
        return Err(error(
            ErrorKind::InvalidStructure,
            "HATCH pattern topology size",
        ));
    }
    let mut active = std::collections::BTreeSet::new();
    for region in &topology.regions {
        if region.outer >= rings.len() {
            return Err(error(
                ErrorKind::InvalidStructure,
                "HATCH pattern outer index",
            ));
        }
        active.insert(region.outer);
        for hole in &region.holes {
            if *hole >= rings.len() || *hole == region.outer {
                return Err(error(
                    ErrorKind::InvalidStructure,
                    "HATCH pattern hole index",
                ));
            }
            active.insert(*hole);
        }
    }
    if active.is_empty() {
        return Ok(Vec::new());
    }
    if pattern.lines.is_empty() {
        return Err(error(
            ErrorKind::UnsupportedFeature,
            "HATCH pattern has no explicit families",
        ));
    }
    let mut point_count = 0usize;
    for index in &active {
        point_count = point_count
            .checked_add(rings[*index].len())
            .ok_or_else(|| {
                error(
                    ErrorKind::LimitExceeded,
                    "HATCH pattern boundary point overflow",
                )
            })?;
    }
    if point_count > limits.max_clip_tests {
        return Err(error(
            ErrorKind::LimitExceeded,
            "HATCH pattern boundary budget",
        ));
    }
    let mut min = [f64::INFINITY; 2];
    let mut max = [f64::NEG_INFINITY; 2];
    for index in &active {
        if rings[*index].len() < 3 {
            return Err(error(
                ErrorKind::InvalidStructure,
                "short HATCH pattern ring",
            ));
        }
        for p in &rings[*index] {
            valid(*p)?;
            for axis in 0..2 {
                min[axis] = min[axis].min(p[axis]);
                max[axis] = max[axis].max(p[axis]);
            }
        }
    }
    let corners = [min, [max[0], min[1]], max, [min[0], max[1]]];
    let mut work = Work {
        clip: limits.max_clip_tests,
        dash: limits.max_dash_events,
    };
    let mut output = Vec::new();
    let mut line_count = 0usize;
    for family in &pattern.lines {
        valid(family.origin)?;
        valid(family.offset)?;
        if !family.angle.is_finite() {
            return Err(error(
                ErrorKind::InvalidEncoding,
                "HATCH pattern family angle",
            ));
        }
        let direction = [family.angle.cos(), family.angle.sin()];
        let normal = [-direction[1], direction[0]];
        let spacing = dot(family.offset, normal);
        if !spacing.is_finite() || spacing == 0. {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                "HATCH family has zero perpendicular spacing",
            ));
        }
        if spacing.abs() <= eps {
            return Err(error(
                ErrorKind::LimitExceeded,
                "HATCH family spacing below numerical tolerance",
            ));
        }
        let (mut low, mut high) = (f64::INFINITY, f64::NEG_INFINITY);
        for p in corners {
            let index = dot(sub(p, family.origin), normal) / spacing;
            low = low.min(index);
            high = high.max(index);
        }
        let Some((first, last, count)) = integer_range(
            (low - eps / spacing.abs()).ceil(),
            (high + eps / spacing.abs()).floor(),
            limits.max_lines.saturating_sub(line_count),
            "HATCH pattern candidate line budget",
        )?
        else {
            continue;
        };
        line_count += count;
        let mut period = 0.;
        for dash in &family.dashes {
            if !dash.is_finite() {
                return Err(error(ErrorKind::InvalidEncoding, "HATCH dash length"));
            }
            period += dash.abs();
        }
        if !family.dashes.is_empty() && (!period.is_finite() || period == 0.) {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                "HATCH dash cycle has zero length",
            ));
        }
        if !family.dashes.is_empty() && period <= eps {
            return Err(error(
                ErrorKind::LimitExceeded,
                "HATCH dash cycle below numerical tolerance",
            ));
        }
        for k in first..=last {
            let origin = valid([
                family.origin[0] + k as f64 * family.offset[0],
                family.origin[1] + k as f64 * family.offset[1],
            ])?;
            let mut events = Vec::new();
            for index in &active {
                let ring = &rings[*index];
                for edge in 0..ring.len() {
                    work.clip()?;
                    let a = sub(ring[edge], origin);
                    let b = sub(ring[(edge + 1) % ring.len()], origin);
                    let y0 = dot(a, normal);
                    let y1 = dot(b, normal);
                    if y0.abs() <= eps {
                        events.push(dot(a, direction));
                    }
                    if y1.abs() <= eps {
                        events.push(dot(b, direction));
                    }
                    if y0 > eps && y1 < -eps || y0 < -eps && y1 > eps {
                        let fraction = y0 / (y0 - y1);
                        events.push(dot(
                            [
                                a[0] + fraction * (b[0] - a[0]),
                                a[1] + fraction * (b[1] - a[1]),
                            ],
                            direction,
                        ));
                    }
                }
            }
            events.sort_by(f64::total_cmp);
            events.dedup_by(|a, b| (*a - *b).abs() <= eps);
            for interval in events.windows(2) {
                let a = interval[0];
                let b = interval[1];
                if b - a <= eps {
                    continue;
                }
                if !filled(
                    at(origin, direction, a + (b - a) * 0.5)?,
                    rings,
                    topology,
                    eps,
                    &mut work,
                )? {
                    continue;
                }
                if family.dashes.is_empty() {
                    emit(
                        &mut output,
                        [at(origin, direction, a)?, at(origin, direction, b)?],
                        limits,
                    )?;
                    continue;
                }
                let maximum = work.dash / family.dashes.len();
                let Some((cycle_first, cycle_last, cycles)) = integer_range(
                    (a / period).floor(),
                    (b / period).floor(),
                    maximum,
                    "HATCH dash cycle budget",
                )?
                else {
                    continue;
                };
                work.dash(
                    cycles.checked_mul(family.dashes.len()).ok_or_else(|| {
                        error(ErrorKind::LimitExceeded, "HATCH dash event product")
                    })?,
                )?;
                for cycle in cycle_first..=cycle_last {
                    let mut position = cycle as f64 * period;
                    for dash in &family.dashes {
                        if *dash > 0. {
                            let x = a.max(position);
                            let y = b.min(position + dash);
                            if y - x > eps {
                                emit(
                                    &mut output,
                                    [at(origin, direction, x)?, at(origin, direction, y)?],
                                    limits,
                                )?;
                            }
                        } else if *dash == 0. && position >= a - eps && position <= b + eps {
                            let p = at(origin, direction, position)?;
                            if filled(p, rings, topology, eps, &mut work)? {
                                emit(&mut output, [p, p], limits)?;
                            }
                        }
                        position += dash.abs();
                    }
                }
            }
        }
    }
    Ok(output)
}
impl Hatch {
    /// Pattern-only output in raw OCS; callers transform OCS/elevation/INSERT and
    /// units afterwards. Solid/gradient must never be replaced by this output.
    pub fn pattern_segments(
        &self,
        rings_ocs: &[Vec<Point>],
        topology: &Topology,
        limits: &PatternLimits,
    ) -> Result<Vec<Segment>> {
        if self.solid || self.gradient.as_ref().is_some_and(|g| g.enabled != 0) {
            return Err(error(
                ErrorKind::UnsupportedFeature,
                "pattern segments requested for solid/gradient HATCH",
            ));
        }
        let pattern = self.pattern.as_ref().ok_or_else(|| {
            error(
                ErrorKind::InvalidStructure,
                "HATCH pattern definition missing",
            )
        })?;
        pattern_segments_impl(
            pattern,
            rings_ocs,
            topology,
            limits,
            matches!(self.pattern_type, 1 | 2),
        )
    }
}
