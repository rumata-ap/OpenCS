using System.Globalization;
using CScore;
using CScore.Fem;
using CScore.Fem.Fields;
using CScore.Fem.Wizards;
using CSfea.CScoreBridge.Structural;
using CSfea.Core;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit.Abstractions;

namespace OpenCS.Gmsh.Tests;

/// <summary>
/// TEST-WIZ-08 (подсрез 5): вынужденные смещения опор мастера плиты — осадка средней опоры полосы против жёсткости той же
/// полосы (сила по линии опоры без опоры: R = k·Δ), осадка колонны-стержня (равновесие, смещение низа), поле из результата
/// той же схемы воспроизводит её перемещения.
/// </summary>
public sealed class PlateWizardDisplacementsTests(ITestOutputHelper output) : IDisposable
{
    public void Dispose() => Loc.SetLanguage(null);

    sealed record Solved(DatabaseService Db, int SchemaId, RcSecantStepFields F, Dictionary<string, FemMeshNode> Nodes);

    static PlateLineParams L(params double[][] pts) => new() { Points = [.. pts] };

    /// <summary>Полоса a × b, h = 0,2, торцы x = 0 и x = a — шарнир, длинные стороны свободны; загружения задаёт тест.</summary>
    static PlateWizardParams Strip(double a, double b, double mesh = 0.25) => new()
    {
        MeshStepM = mesh, Plate = new() { H = 0.2, Concrete = "B25", Rebar = "A500" },
        Contour = new() { Hull = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = a, B = b }, mesh).Hull },
        Sides = PlateContourPresets.RectSides(a, b, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned),
    };

    async Task<int> Create(PlateWizardProject project, PlateWizardParams p, bool withAnalysis = false)
    {
        Loc.SetLanguage("ru-RU");
        var r = await project.CreateAsync(p, withAnalysis);
        Assert.True(r.Ok, string.Join("; ", r.Errors.Select(e => $"{e.Path}: {e.Message}")));
        Assert.True(r.Mesh!.Result.Diagnostics.All(d => !d.IsError), string.Join("; ", r.Mesh.Result.Diagnostics.Select(d => d.Message)));
        return r.Schema!.Id;
    }

    /// <summary>Линейный расчёт одного загружения <paramref name="caseTag"/> схемы.</summary>
    static Solved Solve(DatabaseService db, int schemaId, string caseTag)
    {
        var lc = db.GetFemLoadCases(schemaId).Single(c => c.Tag == caseTag);
        var stage = new FemAnalysisStage
        {
            Tag = caseTag, LoadFactorStep = 1, MaxLoadFactor = 1, LoadExpressionJson = FemAnalysisAuthoring.SingleCase(lc.Id),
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
        return new(db, schemaId, run.LastConvergedFields()!, db.GetFemMeshNodes(schemaId).ToDictionary(n => n.NodeTag));
    }

    static double Rz(Solved s, Func<FemMeshNode, bool> where)
    {
        double sum = 0;
        for (int k = 0; k < s.F.ReactionNodeIds.Length; k++)
            if (s.Nodes.TryGetValue(s.F.ReactionNodeIds[k].ToString(CultureInfo.InvariantCulture), out var n) && where(n))
                sum += s.F.Reactions[k * RcSecantStepFields.NodeComponents + 2];
        return sum;
    }

    /// <summary>Перемещения узлов (6 компонент) по тегу сетки.</summary>
    static Dictionary<string, double[]> Displacements(Solved s)
    {
        var d = new Dictionary<string, double[]>(StringComparer.Ordinal);
        for (int i = 0; i < s.F.NodeIds.Length; i++)
            d[s.F.NodeIds[i].ToString(CultureInfo.InvariantCulture)] = s.F.Displacements[(i * RcSecantStepFields.NodeComponents)..(i * RcSecantStepFields.NodeComponents + 6)];
        return d;
    }

    static double MeanUz(Solved s, Func<FemMeshNode, bool> where)
    {
        var d = Displacements(s);
        var uz = s.Nodes.Values.Where(where).Where(n => d.ContainsKey(n.NodeTag)).Select(n => d[n.NodeTag][2]).ToList();
        Assert.NotEmpty(uz);
        return uz.Average();
    }

    [Fact]
    public async Task Settlement_of_inner_wall_line_matches_strip_stiffness()
    {
        const double delta = 0.010;   // м
        using var project = new PlateWizardProject();
        var db = project.Context.Db;
        static bool OnLine(FemMeshNode n) => Math.Abs(n.X - 6) < 1e-3 && Math.Abs(n.Z) < 1e-6;

        // а) полоса 12×1 на стене-линии x = 6: осадка линии Δ (интерполяция по двум точкам концов)
        var p = Strip(12, 1);
        p.Walls = [new() { Lines = [L([6, 0], [6, 1])] }];
        p.LoadCases = [new() { Tag = "Осадка", SelfWeight = false }];
        p.Displacements = [new()
        {
            Name = "Осадка стены", LoadCase = "Осадка", Method = PlateDisplacementMethod.Interpolate, Radius = 0.75,
            Points = [new() { X = 6, Y = 0, Uz = -delta * 1e3 }, new() { X = 6, Y = 1, Uz = -delta * 1e3 }],
        }];
        int schema = await Create(project, p);
        var field = Assert.Single(db.GetFemFields(schema));
        Assert.Equal(db.GetFemLoadCases(schema).Single().Id, field.Definition.LoadCaseId);
        var s = Solve(db, schema, "Осадка");
        double mid = Rz(s, OnLine), all = Rz(s, _ => true), wMid = MeanUz(s, OnLine);

        // Профиль реакции стены-линии (эпюра на схеме): ΣRz грани = реакция узлов линии, Σ q·трибутарная = ΣRz.
        var chains = db.ResolveFemLineSupports(schema, db.GetFemMembers(schema), db.GetFemMeshNodes(schema),
            db.GetFemMeshElements(schema)).Chains;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < s.F.ReactionNodeIds.Length; i++) index[s.F.ReactionNodeIds[i].ToString(CultureInfo.InvariantCulture)] = i;
        var wall = FemLineSupportReactions.Profiles(chains, tag => index.TryGetValue(tag, out int i)
                ? s.F.Reactions.AsSpan(RcSecantStepFields.NodeComponents * i, 6).ToArray() : null)
            .Single(pr => pr.Nodes.All(n => OnLine(s.Nodes[n.NodeTag])));
        Assert.Equal(mid, wall.Rz, 1e-9 * Math.Abs(mid));
        Assert.Equal(wall.Rz, wall.Nodes.Sum(n => n.Qz * n.Tributary), 1e-9 * Math.Abs(mid));
        Assert.Equal(mid, wall.QzMean * wall.Length, 1e-9 * Math.Abs(mid));

        // б) та же полоса без опоры посередине: погонная по линии x = 6, P = 10 кН — жёсткость k = P / w
        var free = Strip(12, 1);
        free.Zones = [new() { Name = "Л", Kind = PlateZoneKind.Line, Points = [[6, 0], [6, 1]] }];
        free.LoadCases = [new() { Tag = "P", SelfWeight = false, Loads = [new() { Kind = PlateLoadKind.Line, Zone = "Л", Q = 10 }] }];
        var sp = Solve(db, await Create(project, free), "P");
        double k = 10e3 / Math.Abs(MeanUz(sp, OnLine));
        double expected = k * delta;
        double beam = 6 * 30e9 * (1 * 0.2 * 0.2 * 0.2 / 12) * delta / Math.Pow(6, 3);
        output.WriteLine($"TEST-WIZ-08а: R линии = {mid / 1e3:0.###} кН (k·Δ = {expected / 1e3:0.###}, балка 6EIΔ/L³ при E = 30 ГПа — " +
                         $"{beam / 1e3:0.###}), ΣR = {all:0.###} Н, прогиб линии {wMid * 1e3:0.####} мм");
        Assert.InRange(wMid, -delta * 1.0001, -delta * 0.9999);
        Assert.InRange(Math.Abs(all), 0, 1e-6 * Math.Abs(mid));
        Assert.InRange(Math.Abs(mid) / expected, 0.98, 1.02);
        Assert.True(mid < 0);                                       // опора тянет полосу вниз
    }

    [Fact]
    public async Task Settlement_of_bar_column_balances_and_moves_its_bottom()
    {
        const double delta = 0.010;
        using var project = new PlateWizardProject();
        var db = project.Context.Db;
        var p = Strip(6, 6, mesh: 0.3);
        p.Sides = [];
        p.ColumnGroups = [new() { Source = PlateColumnSource.Steps, Steps = new() { X0 = 0, Y0 = 0, StepsX = "6", StepsY = "6" }, HeightBelow = 3 }];
        p.LoadCases = [new() { Tag = "Осадка", SelfWeight = false }];
        p.Displacements = [new() { Name = "C(0;0)", LoadCase = "Осадка", Points = [new() { X = 0, Y = 0, Uz = -delta * 1e3 }] }];
        var s = Solve(db, await Create(project, p), "Осадка");
        var d = Displacements(s);
        string At(double x, double y, double z) => s.Nodes.Values.Single(n => Math.Abs(n.X - x) < 1e-6 && Math.Abs(n.Y - y) < 1e-6 && Math.Abs(n.Z - z) < 1e-6).NodeTag;
        double bottom = d[At(0, 0, -3)][2], other = d[At(6, 6, -3)][2], head = d[At(0, 0, 0)][2];
        double all = Rz(s, _ => true), r00 = Rz(s, n => n.X < 1e-6 && n.Y < 1e-6 && n.Z < -2.999);
        output.WriteLine($"TEST-WIZ-08б: uz низа C(0;0) = {bottom * 1e3:0.####} мм, верха {head * 1e3:0.####} мм, низа C(6;6) = {other * 1e3:0.####} мм, " +
                         $"R C(0;0) = {r00 / 1e3:0.###} кН, ΣR = {all:0.####} Н");
        Assert.Equal(-delta, bottom, 12);
        Assert.Equal(0, other, 12);
        Assert.InRange(head, -delta * 1.01, -delta * 0.99);
        Assert.True(Math.Abs(r00) > 1);
        Assert.InRange(Math.Abs(all), 0, 1e-6 * Math.Abs(r00));
    }

    [Fact]
    public async Task Field_from_result_of_same_schema_reproduces_its_displacements()
    {
        using var project = new PlateWizardProject();
        var db = project.Context.Db;
        var p = Strip(6, 4, mesh: 0.4);
        p.Sides = PlateContourPresets.RectSides(6, 4, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned);
        p.LoadCases = [new() { Tag = "q", SelfWeight = false, Loads = [new() { Q = 10 }] }];
        Loc.SetLanguage("ru-RU");
        var r = await project.CreateAsync(p, withAnalysis: true);
        Assert.True(r.Ok);
        var schema = r.Schema!;
        var analysis = r.Analysis!;
        var result = await FemCsfeaRunner.RunAsync(new FemCsfeaRunContext(db, project.Context.GmshSettings, project.Log), schema, analysis,
            null, CancellationToken.None);
        Assert.Equal("ok", result.Status);
        analysis.ResultId = result.Id;
        db.SaveFemAnalysis(analysis);

        // источник «результат»: расчёт схемы, загружение «q», все узлы
        var source = Assert.Single(FemDisplacementResultSource.Sources(db), x => x.AnalysisId == analysis.Id);
        var warnings = new List<string>();
        var c = Assert.Single(FemDisplacementResultSource.Cases(db, source, warnings));
        var table = FemDisplacementResultSource.Read(db, source, c, onlyConstrained: false);
        int meshNodes = db.GetFemMeshNodes(schema.Id).Count;
        Assert.Equal(meshNodes, table.Points.Count);
        Assert.Contains("q", table.Origin);
        var supportsOnly = FemDisplacementResultSource.Read(db, source, c, onlyConstrained: true);
        Assert.InRange(supportsOnly.Points.Count, 1, meshNodes - 1);

        // поле по всем узлам с закреплением свободных DOF в новом загружении без нагрузок
        var repeat = new FemLoadCase { SchemaId = schema.Id, Tag = "Повтор" };
        db.SaveFemLoadCase(repeat);
        db.SaveFemField(new FemField
        {
            SchemaId = schema.Id, Name = "Из результата", Quantity = FemFieldQuantities.Displacement, HasZ = true, Points = [.. table.Points],
            Definition = new FemFieldDefinition
            {
                LoadCaseId = repeat.Id, FixFreeDofs = true, Origin = table.Origin, Targets = new() { AllNodes = true },
                Columns = [.. FemFieldQuantities.DisplacementComponents.Select(k => new FemFieldColumn(k, k, k.StartsWith('r') ? "рад" : "м", 1))],
                Settings = new FieldSettings(FieldMethod.Match, MatchTolerance: 1e-4),
            },
        });
        db.LoadAll();
        var s = Solve(db, schema.Id, "Повтор");
        var d = Displacements(s);
        var byPoint = s.Nodes.Values.ToDictionary(n => (Math.Round(n.X, 6), Math.Round(n.Y, 6), Math.Round(n.Z, 6)), n => n.NodeTag);
        double worst = 0, peak = 0;
        foreach (var pt in table.Points)
        {
            var got = d[byPoint[(Math.Round(pt.P.X, 6), Math.Round(pt.P.Y, 6), Math.Round(pt.P.Z, 6))]];
            for (int k = 0; k < 3; k++) worst = Math.Max(worst, Math.Abs(got[k] - pt.Values[k]));
            peak = Math.Max(peak, Math.Abs(pt.Values[2]));
        }
        output.WriteLine($"TEST-WIZ-08в: узлов {table.Points.Count} (опорных {supportsOnly.Points.Count}), наибольший прогиб {peak * 1e3:0.###} мм, " +
                         $"наибольшее расхождение {worst * 1e3:0.######} мм; «{table.Origin}»");
        Assert.True(peak > 1e-4);
        Assert.InRange(worst, 0, 1e-9 + 1e-9 * peak);
    }
}
