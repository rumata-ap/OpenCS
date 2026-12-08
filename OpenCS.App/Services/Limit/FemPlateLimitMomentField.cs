using CScore;
using CScore.Fem;
using CScore.Planar;
using CScore.PlateRebar;
using CSlimit.Geometry;
using CSlimit.Plates;

namespace OpenCS.Services.Limit;

/// <summary>
/// Поле предельных моментов плиты МПР: часть (КонЭ) по попаданию точки, в ней — сечение и разрешённые зоны армирования
/// (<see cref="PlateRebarFieldResolver"/> в осях области части), моменты — по кэшу комбинаций
/// (<see cref="FemPlateLimitMomentCache"/>). Pos — растяжение нижней грани плиты: у части, чья нормаль области смотрит
/// вниз, Pos и Neg сечения меняются местами. Угол — ось x области части (ось x сечения) в осях плиты плюс угол слоёв.
/// </summary>
internal sealed class FemPlateLimitMomentField : IPlateMomentField
{
    internal sealed record Part(string Tag, IReadOnlyList<Pt> Polygon, PlanarRegion Region, PlateSection Section,
        FemPlateLimitMomentCache Cache, bool Flipped, double AngleDeg, double Thickness, Func<Pt, PlanarVector3> ToGlobal);

    readonly IReadOnlyList<Part> _parts;

    public FemPlateLimitMomentField(IReadOnlyList<Part> parts, IReadOnlyList<IReadOnlyList<Pt>> boundaries)
    {
        _parts = parts;
        Boundaries = boundaries;
    }

    public IReadOnlyList<IReadOnlyList<Pt>> Boundaries { get; }

    /// <summary>Диагностика разрешения зон (конфликты приоритетов), накопленная при расчёте.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, byte> Conflicts { get; } = new();

    public PlateMoments At(Pt p)
    {
        var part = _parts.Count == 1 ? _parts[0] : _parts.FirstOrDefault(x => Geom2D.InsidePolygon(p, x.Polygon)) ?? _parts.MinBy(x => Geom2D.DistanceToBoundary(p, x.Polygon))!;
        var local = PlanarBoundaryFrameConverter.ToLocalPoint(part.Region.Frame, part.ToGlobal(p));
        var resolved = PlateRebarFieldResolver.Resolve(new PlateRebarField(part.Section.RebarLayers, part.Region.RebarZones), local.X, local.Y);
        if (resolved.Diagnostics.Count > 0) Conflicts.TryAdd(part.Tag, 0);
        var layers = resolved.Layers.Select(l => Shifted(l, part.Section.H, part.Thickness)).ToList();
        var section = part.Thickness == part.Section.H ? part.Section : CloneWithH(part.Section, part.Thickness);
        var m = part.Cache.Get(section, layers);
        if (part.Flipped) m = new PlateMoments(m.MxNeg, m.MyNeg, m.MxPos, m.MyPos);
        double angle = part.AngleDeg + (resolved.Layers.FirstOrDefault(l => l.Asx > 0 || l.Asy > 0)?.Angle ?? 0);
        return m with { AngleDeg = angle };
    }

    static PlateRebarLayer Shifted(PlateRebarLayer l, double sectionH, double h)
    {
        if (sectionH == h) return l;
        var c = l.Clone();
        c.Zsx = Shift(c.Zsx, sectionH, h);
        c.Zsy = Shift(c.Zsy, sectionH, h);
        return c;
    }

    /// <summary>Расстояние от грани сохраняется при толщине, отличной от толщины сечения.</summary>
    static double Shift(double z, double sectionH, double h) =>
        z == 0 ? z : Math.Sign(z) * (h / 2.0 - (sectionH / 2.0 - Math.Abs(z)));

    static PlateSection CloneWithH(PlateSection s, double h) => new()
    {
        Id = s.Id, Tag = s.Tag, H = h, NLayers = s.NLayers, ConcreteMaterialId = s.ConcreteMaterialId, RebarMaterialId = s.RebarMaterialId,
        RebarLayers = s.RebarLayers, TensionConcrete = s.TensionConcrete, ConcreteDiagramType = s.ConcreteDiagramType,
    };
}

public static partial class FemPlateLimitModelBuilder
{
    static FemLimitPlate Moments(FemLimitSchemaData data, FemPlateLimitParams p, FemLimitPlate plate, List<FemMember> parts,
        List<IReadOnlyList<Pt>> partPolygons, Dictionary<int, PlanarRegion> regions)
    {
        var d = plate.Diagnostics;
        var caches = new Dictionary<(int, int), FemPlateLimitMomentCache>();
        var list = new List<FemPlateLimitMomentField.Part>();
        var boundaries = new List<IReadOnlyList<Pt>>();
        for (int i = 0; i < parts.Count; i++)
        {
            var m = parts[i];
            var r = regions[m.PlanarRegionId!.Value];
            if (m.PlateSectionId is not int sid || !data.PlateSections.TryGetValue(sid, out var section))
            {
                d.Add(new("limit_no_plate_section", $"У плиты «{m.ElemTag}» нет сечения пластины — предельные моменты не определить.", true, [m.ElemTag]));
                continue;
            }
            if (!data.Materials.TryGetValue(section.ConcreteMaterialId, out var concrete) || !data.Materials.TryGetValue(section.RebarMaterialId, out var rebar))
            {
                d.Add(new("limit_no_material", $"Сечение «{section.Tag}» плиты «{m.ElemTag}»: не найден материал бетона или арматуры.", true, [m.ElemTag]));
                continue;
            }
            var key = (section.ConcreteMaterialId, section.RebarMaterialId);
            if (!caches.TryGetValue(key, out var cache)) caches[key] = cache = new FemPlateLimitMomentCache(concrete, rebar, p.CalcType, p.Moments);
            bool flipped = r.Frame.LocalZ.Dot(plate.Down) > 0; // нормаль области вниз: грань −Z сечения — верхняя
            var ax = r.Frame.LocalX;
            double angle = Math.Atan2(ax.Dot(plate.Frame.LocalY), ax.Dot(plate.Frame.LocalX)) * 180 / Math.PI;
            double h = m.ThicknessM is > 0 and var own ? own : section.H;
            list.Add(new(m.ElemTag, partPolygons[i], r, section, cache, flipped, angle, h, plate.ToGlobal));
            if (parts.Count > 1) boundaries.Add(partPolygons[i]);
            foreach (var z in r.RebarZones.Where(z => z.Polygon.Count >= 3))
                boundaries.Add(z.Polygon.Select(q => plate.ToLocal(PlanarBoundaryFrameConverter.ToGlobalPoint(r.Frame, new PlanarVector3(q.U, q.V, 0)))).ToList());
            if (section.RebarLayers.Concat(r.RebarZones.Select(z => z.Layout)).Select(l => l.Angle).Distinct().Count() > 1)
                d.Add(new("limit_rebar_axes_mixed", $"Плита «{m.ElemTag}»: слои арматуры под разными углами — оси Йохансена по первому слою.", false, [m.ElemTag]));
        }

        var model = plate.Model;
        if (list.Count == parts.Count && list.Count > 0)
        {
            var field = new FemPlateLimitMomentField(list, boundaries);
            model.MomentField = field;
            // Опорный масштаб (проверка «не все моменты нулевые» и порог λ ≈ 0) — наибольшие моменты по частям, фоном.
            var bases = list.Select(x => field.At(InteriorPoint(x.Polygon))).ToList();
            var top = new PlateMoments(bases.Max(b => b.MxPos), bases.Max(b => b.MyPos), bases.Max(b => b.MxNeg), bases.Max(b => b.MyNeg));
            model = CopyWith(model, top);
            model.MomentField = field;
            if (top is { MxPos: 0, MyPos: 0, MxNeg: 0, MyNeg: 0 })
                // Без арматуры ни в одной грани CSlimit сказал бы лишь «все предельные моменты равны нулю».
                d.Add(new("limit_plate_without_rebar",
                    $"Плита «{plate.Tag}»: в сечении нет арматуры — предельные моменты нулевые, механизм разрушения не оценить. " +
                    "Задайте армирование: слои арматуры в сечении пластины или зоны армирования конструктивного элемента.",
                    true, [.. list.Select(x => x.Tag).Distinct()]));
            else foreach (var x in list.Zip(bases))
            {
                var b = x.Second;
                if (b.MxNeg == 0 || b.MyNeg == 0)
                    d.Add(new("limit_face_without_rebar", $"Плита «{x.First.Tag}»: у верхней грани нет арматуры (m⁻ = 0) — опорные линии излома без сопротивления.", false, [x.First.Tag]));
                if (b.MxPos == 0 || b.MyPos == 0)
                    d.Add(new("limit_face_without_rebar", $"Плита «{x.First.Tag}»: у нижней грани нет арматуры (m⁺ = 0) — пролётные линии излома без сопротивления.", false, [x.First.Tag]));
            }
        }
        var result = new FemLimitPlate
        {
            Tag = plate.Tag, MemberTags = plate.MemberTags, Frame = plate.Frame, Down = plate.Down, Model = model, Area = plate.Area,
        };
        result.Diagnostics.AddRange(d);
        return result;
    }

    /// <summary>Точка внутри многоугольника (против часовой стрелки): середина первой стороны, сдвинутая внутрь.</summary>
    internal static Pt InteriorPoint(IReadOnlyList<Pt> poly)
    {
        var p = Ccw(poly, true);
        for (int i = 0; i < p.Count; i++)
        {
            Pt a = p[i], b = p[(i + 1) % p.Count], d = b - a;
            double l = d.Length;
            if (l <= 0) continue;
            var q = 0.5 * (a + b) + Math.Min(1e-3, l / 4) * new Pt(-d.Y / l, d.X / l);
            if (Geom2D.InsidePolygon(q, p)) return q;
        }
        return new Pt(p.Average(q => q.X), p.Average(q => q.Y));
    }

    internal static PlateLimitModel CopyWith(PlateLimitModel m, PlateMoments moments)
    {
        var c = new PlateLimitModel { Outer = m.Outer, Holes = m.Holes, Moments = moments, MomentField = m.MomentField };
        c.Columns.AddRange(m.Columns); c.Walls.AddRange(m.Walls); c.PointSupports.AddRange(m.PointSupports);
        c.Zones.AddRange(m.Zones); c.AreaLoads.AddRange(m.AreaLoads); c.PointLoads.AddRange(m.PointLoads);
        c.LineLoads.AddRange(m.LineLoads); c.UserYieldLines.AddRange(m.UserYieldLines);
        return c;
    }
}
