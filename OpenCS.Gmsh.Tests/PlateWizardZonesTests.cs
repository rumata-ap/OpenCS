using System.Globalization;
using CScore;
using CScore.Fem;
using CScore.Fem.Wizards;
using CSfea.CScoreBridge.Structural;
using CSfea.Core;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit.Abstractions;

namespace OpenCS.Gmsh.Tests;

/// <summary>
/// TEST-WIZ-07 (подсрез 4): нагрузки по зонам и линиям — равнодействующая зоны = q·площадь её части на плите (минус
/// отверстия) при любой сетке (граница вшита), погонная — q·длина на плите, шахматное загружение — симметрия реакций.
/// </summary>
public sealed class PlateWizardZonesTests(ITestOutputHelper output) : IDisposable
{
    public void Dispose() => Loc.SetLanguage(null);

    /// <summary>Плита a × b, h = 0,2, все стороны — шарнир; загружение «q» без собственного веса с нагрузками <paramref name="loads"/>.</summary>
    static PlateWizardParams Slab(double a, double b, double mesh, List<PlateZoneParams> zones, params PlateLoadParams[] loads) => new()
    {
        MeshStepM = mesh, Plate = new() { H = 0.2, Concrete = "B25", Rebar = "A500" },
        Contour = new() { Hull = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = a, B = b }, mesh).Hull },
        Sides = PlateContourPresets.RectSides(a, b, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned),
        Zones = zones,
        LoadCases = [new() { Tag = "q", SelfWeight = false, Loads = [.. loads] }],
    };

    sealed record Solved(RcSecantStepFields F, Dictionary<string, FemMeshNode> Nodes, int Elements);

    async Task<Solved> Run(PlateWizardProject project, PlateWizardParams p)
    {
        Loc.SetLanguage("ru-RU");
        var r = await project.CreateAsync(p);
        Assert.True(r.Ok, string.Join("; ", r.Errors.Select(e => $"{e.Path}: {e.Message}")));
        Assert.True(r.Mesh!.Result.Diagnostics.All(d => !d.IsError), string.Join("; ", r.Mesh.Result.Diagnostics.Select(d => d.Message)));
        var db = project.Context.Db;
        int schemaId = r.Schema!.Id;
        var lc = db.GetFemLoadCases(schemaId).Single();
        var stage = new FemAnalysisStage
        {
            Tag = "q", LoadFactorStep = 1, MaxLoadFactor = 1, LoadExpressionJson = FemAnalysisAuthoring.SingleCase(lc.Id),
        };
        var input = FemCsfeaInputBuilder.Build(db, schemaId, new FemCsfeaSetup { Stages = [stage] });
        Assert.DoesNotContain(input.Diagnostics, x => x.IsError);
        var adapted = FemRcModelAdapter.Adapt(input);
        Assert.False(adapted.HasErrors, string.Join("; ", adapted.Report));
        var run = RcSecantAnalysis.Run(adapted.Model, new RcSecantOptions
        {
            PhysicallyLinear = true, Solver = new SecantPicardOptions { TolDisplacement = 1e-12 },
        });
        Assert.True(run.Result.Completed, run.Result.Message ?? "");
        return new(run.LastConvergedFields()!, db.GetFemMeshNodes(schemaId).ToDictionary(n => n.NodeTag), db.GetFemMeshElements(schemaId).Count);
    }

    static double Rz(Solved s, Func<FemMeshNode, bool> where)
    {
        double sum = 0;
        for (int k = 0; k < s.F.ReactionNodeIds.Length; k++)
            if (s.Nodes.TryGetValue(s.F.ReactionNodeIds[k].ToString(CultureInfo.InvariantCulture), out var n) && where(n))
                sum += s.F.Reactions[k * RcSecantStepFields.NodeComponents + 2];
        return sum;
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.3)]
    public async Task Zone_resultant_equals_q_times_area_on_slab_at_any_mesh(double mesh)
    {
        using var project = new PlateWizardProject();
        // треугольная зона (площадь 6) и прямоугольная за кромкой и над отверстием: 3 × 2,5 − 1 = 6,5 м² на плите
        var p = Slab(6, 4, mesh,
            [new() { Name = "Т", Points = [[0, 0], [4, 0], [0, 3]] }, new() { Name = "П", Points = [[3, 0.5], [7, 0.5], [7, 3], [3, 3]] }],
            new() { Kind = PlateLoadKind.Zone, Zone = "Т", Q = 10 }, new() { Kind = PlateLoadKind.Zone, Zone = "П", Q = 4 });
        p.Contour.Holes.Add([[4, 1], [5, 1], [5, 2], [4, 2]]);
        var s = await Run(project, p);
        double all = Rz(s, _ => true), expected = (10 * 6 + 4 * 6.5) * 1e3;
        output.WriteLine($"TEST-WIZ-07а, шаг {mesh}: ΣR = {all / 1e3:0.####} кН (q·A = {expected / 1e3:0.####}), КЭ {s.Elements}");
        Assert.InRange(all / expected, 1 - 1e-6, 1 + 1e-6);
    }

    [Fact]
    public async Task Line_resultant_equals_q_times_length_on_slab()
    {
        using var project = new PlateWizardProject();
        // наклонная линия (длина √22,25) и линия через отверстие (на плите 2 м из 3)
        var p = Slab(6, 4, 0.4,
            [new() { Name = "Н", Kind = PlateZoneKind.Line, Points = [[1, 0.5], [5, 3]] },
             new() { Name = "О", Kind = PlateZoneKind.Line, Points = [[3, 1.5], [6, 1.5]] }],
            new() { Kind = PlateLoadKind.Line, Zone = "Н", Q = 5 }, new() { Kind = PlateLoadKind.Line, Zone = "О", Q = 2 });
        p.Contour.Holes.Add([[4, 1], [5, 1], [5, 2], [4, 2]]);
        var s = await Run(project, p);
        double all = Rz(s, _ => true), expected = (5 * Math.Sqrt(16 + 6.25) + 2 * 2) * 1e3;
        output.WriteLine($"TEST-WIZ-07б: ΣR = {all / 1e3:0.####} кН (q·L = {expected / 1e3:0.####})");
        Assert.InRange(all / expected, 1 - 1e-6, 1 + 1e-6);
    }

    [Fact]
    public async Task Checkerboard_load_gives_symmetric_side_reactions()
    {
        using var project = new PlateWizardProject();
        // квадрат 6 × 6, нагружены четверти A (0–3; 0–3) и D (3–6; 3–6): по симметрии реакции четырёх сторон равны
        var zones = new List<PlateZoneParams>
        {
            new() { Name = "A", Points = [[0, 0], [3, 0], [3, 3], [0, 3]] }, new() { Name = "B", Points = [[3, 0], [6, 0], [6, 3], [3, 3]] },
            new() { Name = "C", Points = [[0, 3], [3, 3], [3, 6], [0, 6]] }, new() { Name = "D", Points = [[3, 3], [6, 3], [6, 6], [3, 6]] },
        };
        var p = Slab(6, 6, 0.25, zones, new() { Kind = PlateLoadKind.Zone, Zone = "A", Q = 10 }, new() { Kind = PlateLoadKind.Zone, Zone = "D", Q = 10 });
        var s = await Run(project, p);
        const double e = 1e-6;
        double left = Rz(s, n => n.X < e && n.Y > e && n.Y < 6 - e), right = Rz(s, n => n.X > 6 - e && n.Y > e && n.Y < 6 - e);
        double bottom = Rz(s, n => n.Y < e && n.X > e && n.X < 6 - e), top = Rz(s, n => n.Y > 6 - e && n.X > e && n.X < 6 - e);
        double all = Rz(s, _ => true);
        output.WriteLine($"TEST-WIZ-07в: ΣR = {all / 1e3:0.###} кН (180), стороны без углов: x=0 {left / 1e3:0.###}, x=6 {right / 1e3:0.###}, " +
                         $"y=0 {bottom / 1e3:0.###}, y=6 {top / 1e3:0.###}");
        Assert.InRange(all / 180e3, 1 - 1e-6, 1 + 1e-6);
        foreach (var r in new[] { right, bottom, top }) Assert.InRange(r / left, 0.99, 1.01);
    }
}
