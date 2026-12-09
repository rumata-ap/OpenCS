using CScore.Fem;
using CScore.Planar;
using CSlimit.Geometry;
using OpenCS.Utilites;

namespace OpenCS.Services.Limit;

/// <summary>Подложка редактора пластины: всё в осях (u, v) пластины.</summary>
/// <param name="OtherParts">Полигоны других частей составной плиты.</param>
/// <param name="Columns">Пятна колонн.</param>
/// <param name="Walls">Следы стен.</param>
/// <param name="PointSupports">Точечные опоры.</param>
/// <param name="NeighborLines">Линии схем излома других частей плиты.</param>
/// <param name="Error">Причина, если подложки нет.</param>
public sealed record FemPlateLimitUnderlay(
    IReadOnlyList<IReadOnlyList<(double U, double V)>> OtherParts,
    IReadOnlyList<IReadOnlyList<(double U, double V)>> Columns,
    IReadOnlyList<((double U, double V) A, (double U, double V) B)> Walls,
    IReadOnlyList<(double U, double V)> PointSupports,
    IReadOnlyList<IReadOnlyList<(double U, double V)>> NeighborLines,
    string? Error);

/// <summary>Подложка опор для редактора пластины: та же сборка плиты МПР, что у расчёта (без нагрузки), — контур
/// составной плиты, пятна колонн, следы стен, точечные опоры и линии схем соседних частей в осях (u, v) пластины.</summary>
public static class FemPlateLimitPreview
{
    public static FemPlateLimitUnderlay ForMember(DatabaseService db, int schemaId, string memberTag)
    {
        try
        {
            var analysis = new FemAnalysis { SchemaId = schemaId, Tag = "", Kind = FemPlateLimitRunner.AnalysisKind };
            return ForMember(FemLimitSchemaData.Load(db, schemaId, analysis), memberTag);
        }
        catch (Exception ex) { return Empty(ex.Message); }
    }

    /// <summary>То же на готовых данных (для тестов без БД).</summary>
    public static FemPlateLimitUnderlay ForMember(FemLimitSchemaData data, string memberTag)
    {
        var member = data.Members.FirstOrDefault(m => m.ElemTag.Trim() == memberTag.Trim());
        if (member?.PlanarRegionId is not int rid || data.Regions.FirstOrDefault(r => r.Id == rid) is not { } region)
            return Empty($"Пластина «{memberTag}» не найдена в схеме.");

        // Без фильтра: плита, в которую входит пластина, может быть составной — нужны все её части.
        var input = FemPlateLimitModelBuilder.Build(data, new FemPlateLimitParams { UseUserYieldLines = false });
        var plate = input.Plates.FirstOrDefault(p => p.MemberTags.Contains(member.ElemTag));
        if (plate == null)
        {
            var err = input.Diagnostics.FirstOrDefault(d => d.IsError)?.Message;
            return Empty(err ?? "Пластина не входит ни в одну плиту МПР (не плита или нет контура).");
        }

        var f = region.Frame;
        (double U, double V) UvG(PlanarVector3 g) { var d = g - f.Origin; return (d.Dot(f.LocalX), d.Dot(f.LocalY)); }
        (double U, double V) Uv(Pt p) => UvG(plate.ToGlobal(p));
        List<(double U, double V)> Loop(IEnumerable<Pt> pts) => pts.Select(Uv).ToList();

        var regions = data.Regions.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        var others = new List<IReadOnlyList<(double U, double V)>>();
        var neighborLines = new List<IReadOnlyList<(double U, double V)>>();
        foreach (var tag in plate.MemberTags.Where(t => t != member.ElemTag))
        {
            var m = data.Members.First(x => x.ElemTag == tag);
            var r = regions[m.PlanarRegionId!.Value];
            others.Add(FemPlateLimitModelBuilder.OpenLoop(r.RequireHull())
                .Select(q => UvG(PlanarBoundaryFrameConverter.ToGlobalPoint(r.Frame, q))).ToList());
            foreach (var l in FemPlateLimitModelBuilder.RegionLinesLocal(r, plate)) neighborLines.Add(Loop(l));
        }
        var model = plate.Model;
        return new FemPlateLimitUnderlay(
            others,
            model.Columns.Select(c => (IReadOnlyList<(double U, double V)>)Loop(c.Polygon)).ToList(),
            model.Walls.Select(w => (Uv(w.A), Uv(w.B))).ToList(),
            model.PointSupports.Select(Uv).ToList(),
            neighborLines,
            null);
    }

    static FemPlateLimitUnderlay Empty(string error) => new([], [], [], [], [], error);
}
