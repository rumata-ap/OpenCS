using CScore;
using CScore.Fem;
using CScore.Planar;
using CSlimit.Geometry;
using CSlimit.Plates;

namespace OpenCS.Services.Limit;

/// <summary>
/// Плита МПР: КонЭ одной плоскости, связанные общими сторонами, и её модель CSlimit в плоских осях (u, v) = оси
/// <see cref="Frame"/>. Прогиб w положителен по <see cref="Down"/> — нормали плиты, обращённой вниз.
/// </summary>
public sealed class FemLimitPlate
{
    public required string Tag { get; init; }
    public required IReadOnlyList<string> MemberTags { get; init; }
    public required Frame3D Frame { get; init; }
    /// <summary>Нормаль плиты вниз (направление положительного прогиба), единичная.</summary>
    public required PlanarVector3 Down { get; init; }
    public required PlateLimitModel Model { get; init; }
    /// <summary>Площадь плиты (без отверстий), м².</summary>
    public double Area { get; init; }
    /// <summary>Эталонная нагрузка на плите — одна равномерная по всей плите, кПа; null — иначе.</summary>
    public double? ReferenceQ { get; set; }
    /// <summary>Сумма эталонных сил по нормали (вниз), кН.</summary>
    public double ReferenceTotal { get; set; }
    public List<FemValidationDiagnostic> Diagnostics { get; } = [];

    public Pt ToLocal(PlanarVector3 g)
    {
        var d = g - Frame.Origin;
        return new Pt(d.Dot(Frame.LocalX), d.Dot(Frame.LocalY));
    }

    /// <summary>Расстояние точки от плоскости плиты, м (со знаком по LocalZ).</summary>
    public double Offset(PlanarVector3 g) => (g - Frame.Origin).Dot(Frame.LocalZ);

    public PlanarVector3 ToGlobal(Pt p) => Frame.Origin + Frame.LocalX * p.X + Frame.LocalY * p.Y;

    /// <summary>Точка внутри плиты или на её контуре (не в отверстии).</summary>
    public bool Contains(Pt p, double tol) =>
        Geom2D.InsideOrOn(p, Model.Outer.Points, tol)
        && !Model.Holes.Any(h => Geom2D.InsidePolygon(p, h.Points) && Geom2D.DistanceToBoundary(p, h.Points) > tol);
}

/// <summary>Плиты МПР схемы, общая диагностика и отпечаток входа.</summary>
public sealed record FemLimitModelInput(IReadOnlyList<FemLimitPlate> Plates, IReadOnlyList<FemValidationDiagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.IsError) || Plates.Any(p => p.Diagnostics.Any(d => d.IsError));
}

/// <summary>
/// Перевод МКЭ-схемы в контурные модели МПР (спека среза 1, раздел «Состав модели»): плиты — КонЭ-пластины вида «плита»,
/// касающиеся по сторонам в одной плоскости, сливаются; опоры — линейные связи краёв, стены, колонны (следы АЖТ), точечные
/// закрепления; предельные моменты — по сечению и зонам армирования; эталонная нагрузка — по выражению постановки.
/// Сетка КЭ для геометрии не используется — только для нагрузок, назначенных на КЭ.
/// </summary>
public static partial class FemPlateLimitModelBuilder
{
    /// <summary>Допуск плоскости и стыков, м.</summary>
    public const double Tol = 1e-3;
    /// <summary>Наибольший угол между нормалями частей одной плиты, град.</summary>
    public const double CoplanarAngleDeg = 0.5;

    public static FemLimitModelInput Build(FemLimitSchemaData data, FemPlateLimitParams p)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(p);
        var diag = new List<FemValidationDiagnostic>(data.Diagnostics);
        var regions = data.Regions.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        var filter = p.Plates.Select(t => t.Trim()).Where(t => t.Length > 0).ToHashSet(StringComparer.Ordinal);

        var slabs = data.Members
            .Where(m => m.ElemType == "shell" && m.PlanarRegionId is int id && regions.ContainsKey(id) && IsSlab(m, regions[id]))
            .Where(m => filter.Count == 0 || filter.Contains(m.ElemTag.Trim()))
            .ToList();
        foreach (var missing in filter.Where(t => !slabs.Any(m => m.ElemTag.Trim() == t)))
            diag.Add(new("limit_plate_not_found", $"Плита «{missing}» не найдена среди пластин-плит схемы.", true));
        if (slabs.Count == 0)
        {
            diag.Add(new("limit_no_plates", "В схеме нет плит (пластин вида «плита» с контуром области).", true));
            return new([], diag);
        }

        var plates = new List<FemLimitPlate>();
        foreach (var group in CoplanarGroups(slabs, regions))
            plates.AddRange(BuildGroup(data, p, group, regions, diag));
        return new(plates, diag);
    }

    static bool IsSlab(FemMember m, PlanarRegion r) =>
        m.Kind is { } kind ? kind == "plate" : PlanarKindClassifier.Classify(r.Frame, out _) == "plate";

    /// <summary>Группы КонЭ одной плоскости: нормали в пределах 0,5°, расстояние между плоскостями ≤ 1 мм.</summary>
    static List<List<FemMember>> CoplanarGroups(List<FemMember> slabs, Dictionary<int, PlanarRegion> regions)
    {
        double cos = Math.Cos(CoplanarAngleDeg * Math.PI / 180);
        var groups = new List<List<FemMember>>();
        foreach (var m in slabs)
        {
            var f = regions[m.PlanarRegionId!.Value].Frame;
            var g = groups.FirstOrDefault(g =>
            {
                var f0 = regions[g[0].PlanarRegionId!.Value].Frame;
                return Math.Abs(f.LocalZ.Dot(f0.LocalZ)) >= cos && Math.Abs((f.Origin - f0.Origin).Dot(f0.LocalZ)) <= Tol;
            });
            if (g == null) groups.Add([m]); else g.Add(m);
        }
        return groups;
    }

    static IEnumerable<FemLimitPlate> BuildGroup(FemLimitSchemaData data, FemPlateLimitParams p, List<FemMember> group,
        Dictionary<int, PlanarRegion> regions, List<FemValidationDiagnostic> diag)
    {
        var frame = regions[group[0].PlanarRegionId!.Value].Frame;
        var down = frame.LocalZ.Z <= 0 ? frame.LocalZ : frame.LocalZ * -1;
        Pt Local(PlanarVector3 g) { var d = g - frame.Origin; return new Pt(d.Dot(frame.LocalX), d.Dot(frame.LocalY)); }
        List<Pt> LoopOf(PlanarRegion r, Contour c) => OpenLoop(c).Select(q => Local(PlanarBoundaryFrameConverter.ToGlobalPoint(r.Frame, q))).ToList();

        var hulls = group.Select(m => { var r = regions[m.PlanarRegionId!.Value]; return (IReadOnlyList<Pt>)LoopOf(r, r.RequireHull()); }).ToList();
        var (outlines, error) = PlanarOutlineUnion.Union(hulls, Tol);
        if (error != null)
        {
            diag.Add(new("limit_plates_overlap", $"Плиты {string.Join(", ", group.Select(m => $"«{m.ElemTag}»"))}: {error}", true,
                group.Select(m => m.ElemTag).ToArray()));
            yield break;
        }

        foreach (var outline in outlines)
        {
            var parts = outline.Pieces.Select(i => group[i]).ToList();
            var holes = outline.Holes.Select(h => (IReadOnlyList<Pt>)h).ToList();
            foreach (var m in parts)
            {
                var r = regions[m.PlanarRegionId!.Value];
                foreach (var h in r.Holes) holes.Add(LoopOf(r, h));
            }
            string tag = parts.Count == 1 ? parts[0].ElemTag : string.Join(" + ", parts.Select(m => m.ElemTag));
            var supports = new FemLimitSupportSet();
            var model = new PlateLimitModel
            {
                Outer = PlateLoop.Uniform(outline.Outer, EdgeSupport.Free),
                Holes = holes.Select(h => PlateLoop.Uniform(Ccw(h, false), EdgeSupport.Free)).ToList(),
                Moments = PlateMoments.Isotropic(1, 1), // заменяется полем моментов
            };
            var plate = new FemLimitPlate
            {
                Tag = tag, MemberTags = parts.Select(m => m.ElemTag).ToList(), Frame = frame, Down = down, Model = model,
                Area = Geom2D.SignedArea(outline.Outer) - holes.Sum(h => Math.Abs(Geom2D.SignedArea(h))),
            };
            var partPolygons = parts.Select(m => hulls[group.IndexOf(m)]).ToList();
            var final = Supports(data, plate, parts, regions, supports);
            var withMoments = Moments(data, p, final, parts, partPolygons, regions);
            FemPlateLimitLoads.Apply(data, withMoments, parts);
            withMoments.Model.UserYieldLines.AddRange(UserLines(p, withMoments, parts, regions));
            yield return withMoments;
        }
    }

    /// <summary>Линии излома пользователя из областей частей плиты: (u, v) области → общие → оси плиты. Куски частей
    /// складываются (стык на шве не нужен: CSlimit находит пересечения и притягивает вершины к контуру). Линия без
    /// вершин в плите пропускается с предупреждением.</summary>
    static IEnumerable<UserYieldLine> UserLines(FemPlateLimitParams p, FemLimitPlate plate, List<FemMember> parts,
        Dictionary<int, PlanarRegion> regions)
    {
        if (!p.UseUserYieldLines) yield break;
        foreach (var m in parts)
        {
            var r = regions[m.PlanarRegionId!.Value];
            int k = 0;
            foreach (var pts in RegionLinesLocal(r, plate))
            {
                k++;
                if (pts.Count < 2) continue;
                if (pts.Any(q => plate.Contains(q, Tol))) yield return new UserYieldLine(pts);
                else plate.Diagnostics.Add(new("limit_user_line_outside",
                    $"Плита «{plate.Tag}»: линия {k} пластины «{m.ElemTag}» вне плиты — пропущена.", false, [m.ElemTag]));
            }
        }
    }

    /// <summary>Линии схемы области в осях плиты (по одной на линию, в порядке хранения).</summary>
    internal static IEnumerable<List<Pt>> RegionLinesLocal(PlanarRegion r, FemLimitPlate plate) =>
        r.YieldLines.Select(l => l.Points
            .Select(q => plate.ToLocal(PlanarBoundaryFrameConverter.ToGlobalPoint(r.Frame, new PlanarVector3(q.U, q.V, 0))))
            .ToList());

    internal static List<PlanarVector3> OpenLoop(Contour c)
    {
        int n = c.X.Count;
        if (n > 1 && c.X[0] == c.X[n - 1] && c.Y[0] == c.Y[n - 1]) n--;
        return Enumerable.Range(0, n).Select(i => new PlanarVector3(c.X[i], c.Y[i], 0)).ToList();
    }

    internal static IReadOnlyList<Pt> Ccw(IReadOnlyList<Pt> p, bool ccw)
    {
        bool isCcw = Geom2D.SignedArea(p) > 0;
        return isCcw == ccw ? p : p.Reverse().ToList();
    }
}
