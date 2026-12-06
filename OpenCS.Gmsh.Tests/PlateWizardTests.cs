using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CScore;
using CScore.Fem;
using CScore.Fem.Wizards;
using CScore.Planar;
using CSfea.CScoreBridge.Structural;
using CSfea.Core;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit.Abstractions;

namespace OpenCS.Gmsh.Tests;

/// <summary>Проект во временной папке с Gmsh (Quads, алгоритм 8) для мастера плиты.</summary>
sealed class PlateWizardProject : IDisposable
{
    const string GmshPath = @"C:\Tools\gmsh-4.15.2-Windows64\gmsh.exe";
    readonly string _root = Path.Combine(Path.GetTempPath(), $"opencs-plate-wizard-{Guid.NewGuid():N}");

    public HeadlessProjectContext Context { get; }
    public ListLog Log { get; } = new();

    public PlateWizardProject(PlanarMeshElementMode mode = PlanarMeshElementMode.Quads, int algorithm = 8)
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "test.db");
        using (var db = new DatabaseService(path))
            db.SaveGmshSettings(new GmshSettings
            {
                ExecutablePath = GmshPath, ArtifactsPath = Path.Combine(_root, "gmsh"), KeepArtifacts = false,
                ElementMode = mode, Algorithm = algorithm,
            });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Context = HeadlessProjectContext.Open(path, Log, new Quiet(), new Idle());
    }

    public static string CatalogDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenCS.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "OpenCS.App", "DataSource");
    }

    public Task<FemWizardResult> CreateAsync(PlateWizardParams p, bool withAnalysis = false, string? tag = null) =>
        FemWizardAuthoring.CreatePlateAsync(Context, p, tag, withAnalysis, null, CancellationToken.None, CatalogDirectory());

    public void Dispose()
    {
        Context.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    public sealed class ListLog : ILogService
    {
        public ObservableCollection<LogEntry> LogEntries { get; } = [];
        public void Info(string message) => LogEntries.Add(new(message, LogLevel.Info, DateTime.Now));
        public void Warning(string message) => LogEntries.Add(new(message, LogLevel.Warning, DateTime.Now));
        public void Error(string message) => LogEntries.Add(new(message, LogLevel.Error, DateTime.Now));
    }

    sealed class Quiet : IUserNotifier
    {
        public void Info(string message, string? title = null) { }
        public void Warning(string message, string? title = null) { }
        public void Error(string message, string? title = null) { }
        public bool Confirm(string message, string? title = null) => true;
    }

    sealed class Idle : IBusyHost
    {
        public bool IsBusy => false;
        public CancellationTokenSource BeginBusyWithCancellation(string message, bool indeterminate = true) => new();
        public void ReportBusyProgress(double fraction, string? message = null) { }
        public void EndBusy(string? message = null) { }
    }
}

/// <summary>Служба мастера плиты (срез 4а): схема, сечение пластины, область, кромки, сетка Gmsh, постановка CSfea.</summary>
[Collection("Loc language")]
public sealed class PlateWizardServiceTests : IDisposable
{
    public PlateWizardServiceTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    static string Text(FemWizardResult r) => string.Join("; ", r.Errors.Select(e => $"{e.Path}: {e.Message}"));

    [Fact]
    public async Task Defaults_CreateSchemaMeshAndAnalysis_ThatRuns()
    {
        using var project = new PlateWizardProject();
        var ctx = project.Context;
        var r = await project.CreateAsync(FemWizardDefaults.Plate(), withAnalysis: true, tag: "Плита");

        Assert.True(r.Ok, Text(r));
        var schema = r.Schema!;
        Assert.Equal(0.25, ctx.Db.GetFemSchemaMeshSteps(schema.Id).Plate);
        Assert.Equal(2, ctx.Db.GetFemNodes(schema.Id).Count);   // опорные вершины A и B
        var member = Assert.Single(ctx.Db.GetFemMembers(schema.Id));
        Assert.Equal(("P1", "shell"), (member.ElemTag, member.ElemType));
        Assert.NotNull(member.PlanarRegionId);
        var plate = ctx.Db.PlateSections.Single(s => s.Id == member.PlateSectionId);
        Assert.Equal(0.2, plate.H);
        Assert.Contains("200", plate.Tag);
        Assert.Equal(["Плита 200 B25"], r.Created.Sections);
        Assert.Equal(4, ctx.Db.GetFemLineSupports(schema.Id).Count);
        Assert.Single(ctx.Db.GetFemElementLoads(schema.Id));
        Assert.True(r.Mesh!.Result.Diagnostics.All(d => !d.IsError), string.Join("; ", r.Mesh.Result.Diagnostics));
        Assert.True(ctx.Db.GetFemMeshElements(schema.Id).Count(e => e.ElemType == "shell") >= 500); // 6 × 6 / 0,25²

        var done = await FemAnalysisExecutor.RunAndSaveAsync(ctx, r.Analysis!);
        Assert.Equal("ok", done!.Status);
    }

    [Fact]
    public async Task SecondCreate_ReusesPlateSection_ExistingMissingFails()
    {
        using var project = new PlateWizardProject();
        var ctx = project.Context;
        var p = FemWizardDefaults.Plate();
        p.MeshStepM = 1;
        var r1 = await project.CreateAsync(p);
        var r2 = await project.CreateAsync(p);
        Assert.True(r2.Ok, Text(r2));
        Assert.Equal(["Плита 200 B25"], r2.Created.ReusedSections);
        Assert.Single(ctx.Db.PlateSections);
        Assert.NotEqual(r1.Schema!.Tag, r2.Schema!.Tag);

        int schemas = ctx.Db.FemSchemas.Count;
        p.Plate = new() { Kind = FemWizardPlateKind.Existing, Tag = "Нет такой" };
        var r3 = await project.CreateAsync(p);
        Assert.False(r3.Ok);
        Assert.Contains(r3.Errors, e => e.Path == "plate.tag");
        Assert.Equal(schemas, ctx.Db.FemSchemas.Count);

        p.Plate.Tag = "плита 200 b25";
        var r4 = await project.CreateAsync(p);
        Assert.True(r4.Ok, Text(r4));
        Assert.Equal(ctx.Db.PlateSections.Single().Id, ctx.Db.GetFemMembers(r4.Schema!.Id).Single().PlateSectionId);
    }
}

/// <summary>
/// TEST-WIZ-04: плита мастера (Миндлин, CSfea линейно, Gmsh Quads) против Кирхгофа: шарнирное опирание по контуру — ряд
/// Навье; защемление по контуру (квадрат) — таблицы Тимошенко. h/a = 1/50; прогиб и моменты в точке — квадратичная
/// аппроксимация значений узлов (прогиб) и центров КЭ (моменты) в круге около точки. Знак OpenCS: плюс M растягивает
/// верх, под нагрузкой вниз в пролёте M &lt; 0.
/// </summary>
[Collection("Loc language")]
public sealed class PlateWizardAnalyticTests(ITestOutputHelper output) : IDisposable
{
    const double H = 0.12, Q = 10, Nu = 0.2;   // м, кПа

    public void Dispose() => Loc.SetLanguage(null);

    sealed record Solved(double D, Func<double, double, double> W, Func<double, double, int, double> M);

    Task<Solved> Solve(PlateWizardProject project, double a, double b, PlateEdgeSupport edges) =>
        Solve(project, PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = a, B = b }, 0.25).Hull, edges);

    /// <summary>Плита с контуром <paramref name="hull"/>, все стороны — <paramref name="edges"/>, q по всей плите.</summary>
    async Task<Solved> Solve(PlateWizardProject project, List<double[]> hull, PlateEdgeSupport edges)
    {
        Loc.SetLanguage("ru-RU");
        var p = new PlateWizardParams
        {
            MeshStepM = 0.25, Plate = new() { H = H, Concrete = "B25", Rebar = "A500" },
            Contour = new() { Hull = hull },
            Sides = PlateContourSides.All(hull, edges),
            LoadCases = [new() { Tag = "q", Loads = [new() { Q = Q }] }],
        };
        var r = await project.CreateAsync(p, withAnalysis: false);
        Assert.True(r.Ok, string.Join("; ", r.Errors.Select(e => e.Message)));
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
        var f = run.LastConvergedFields()!;

        var nodes = db.GetFemMeshNodes(schemaId).ToDictionary(n => n.NodeTag);
        var nodePoints = f.NodeIds.Select((id, k) =>
        {
            var n = nodes[id.ToString(CultureInfo.InvariantCulture)];
            return (n.X, n.Y, V: f.Displacements[k * RcSecantStepFields.NodeComponents + 2]);
        }).ToList();
        var elements = db.GetFemMeshElements(schemaId).Where(e => e.ElemType == "shell")
            .ToDictionary(e => int.Parse(e.ElemTag, CultureInfo.InvariantCulture));
        var centroids = f.ShellIds.Select(id =>
        {
            var tags = JsonSerializer.Deserialize<int[]>(elements[id].NodeIdsJson)!;
            var pts = tags.Select(t => nodes[t.ToString(CultureInfo.InvariantCulture)]).ToList();
            return (X: pts.Average(n => n.X), Y: pts.Average(n => n.Y));
        }).ToList();

        var concrete = db.Materials.First(m => m.Id == db.PlateSections.Single().ConcreteMaterialId);
        double d = concrete.E * 1e3 * H * H * H / (12 * (1 - Nu * Nu));   // Material.E — кПа
        return new Solved(d,
            (x, y) => Fit(nodePoints, x, y, 0.6),
            (x, y, c) => Fit(centroids.Select((q, i) =>
                (q.X, q.Y, f.ShellForces[i * RcSecantStepFields.ShellForceComponents + c])).ToList(), x, y, 0.8));
    }

    /// <summary>Значение в (x0; y0) по квадратичной аппроксимации точек круга радиуса r (МНК).</summary>
    static double Fit(IReadOnlyList<(double X, double Y, double V)> points, double x0, double y0, double r)
    {
        var m = new double[6, 7];
        int count = 0;
        foreach (var (x, y, v) in points)
        {
            double dx = x - x0, dy = y - y0;
            if (dx * dx + dy * dy > r * r) continue;
            count++;
            double[] phi = [1, dx, dy, dx * dx, dx * dy, dy * dy];
            for (int i = 0; i < 6; i++)
            {
                for (int j = 0; j < 6; j++) m[i, j] += phi[i] * phi[j];
                m[i, 6] += phi[i] * v;
            }
        }
        Assert.True(count >= 10, $"мало точек для аппроксимации: {count}");
        for (int c = 0; c < 6; c++)
        {
            int pivot = Enumerable.Range(c, 6 - c).MaxBy(i => Math.Abs(m[i, c]));
            for (int j = 0; j < 7; j++) (m[c, j], m[pivot, j]) = (m[pivot, j], m[c, j]);
            for (int i = 0; i < 6; i++)
            {
                if (i == c) continue;
                double k = m[i, c] / m[c, c];
                for (int j = c; j < 7; j++) m[i, j] -= k * m[c, j];
            }
        }
        return m[0, 6] / m[0, 0];
    }

    /// <summary>Ряд Навье (Кирхгоф): прогиб и моменты Mx, My в центре шарнирной плиты a × b под q (вниз — плюс).</summary>
    static (double W, double Mx, double My) Navier(double q, double a, double b, double d)
    {
        double w = 0, kx = 0, ky = 0;
        for (int m = 1; m < 400; m += 2)
            for (int n = 1; n < 400; n += 2)
            {
                double sign = ((m - 1) / 2 + (n - 1) / 2) % 2 == 0 ? 1 : -1;   // sin(mπ/2)·sin(nπ/2)
                double den = m * n * Math.Pow(m * m / (a * a) + n * n / (b * b), 2);
                double amn = 16 * q / (Math.Pow(Math.PI, 6) * d) / den * sign;
                w += amn;
                kx += amn * Math.Pow(m * Math.PI / a, 2);
                ky += amn * Math.Pow(n * Math.PI / b, 2);
            }
        // кривизны −w,xx = kx: момент, растягивающий низ, D(kx + ν ky)
        return (w, d * (kx + Nu * ky), d * (ky + Nu * kx));
    }

    void Report(string name, double got, double reference) =>
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name}: CSfea {got:0.#####}, эталон {reference:0.#####}, отношение {got / reference:0.####}"));

    [Theory]
    [InlineData(6.0, 6.0, PlanarMeshElementMode.Quads, 8)]
    [InlineData(6.0, 6.0, PlanarMeshElementMode.Mixed, 6)]
    [InlineData(6.0, 9.0, PlanarMeshElementMode.Quads, 8)]
    public async Task Pinned_Navier(double a, double b, PlanarMeshElementMode mode, int algorithm)
    {
        using var project = new PlateWizardProject(mode, algorithm);
        var s = await Solve(project, a, b, PlateEdgeSupport.Pinned);
        double q = Q * 1e3;
        var (w, mx, my) = Navier(q, a, b, s.D);
        double gotW = -s.W(a / 2, b / 2), gotMx = -s.M(a / 2, b / 2, 3), gotMy = -s.M(a / 2, b / 2, 4);
        Report("w, м", gotW, w);
        Report("Mx, Н·м/м", gotMx, mx);
        Report("My, Н·м/м", gotMy, my);
        Assert.InRange(gotW / w, 0.98, 1.02);
        Assert.InRange(gotMx / mx, 0.97, 1.03);
        Assert.InRange(gotMy / my, 0.97, 1.03);
    }

    /// <summary>
    /// Квадрат, защемление по контуру (Тимошенко, Войновский-Кригер, «Пластинки и оболочки», табл. 35): w = 0,00126 qa⁴/D,
    /// момент в середине кромки −0,0513 qa² (от ν не зависит), в центре 0,0231 qa² при ν = 0,3 → ×(1 + ν)/1,3.
    /// </summary>
    [Fact]
    public async Task Fixed_Square_Timoshenko()
    {
        const double a = 6;
        using var project = new PlateWizardProject();
        var s = await Solve(project, a, a, PlateEdgeSupport.Fixed);
        double q = Q * 1e3;
        double w = 0.00126 * q * Math.Pow(a, 4) / s.D;
        double mc = 0.0231 * q * a * a * (1 + Nu) / 1.3, me = 0.0513 * q * a * a;
        double gotW = -s.W(a / 2, a / 2), gotMc = -s.M(a / 2, a / 2, 3), gotMe = s.M(a / 2, 0, 4);
        Report("w, м", gotW, w);
        Report("M центр, Н·м/м", gotMc, mc);
        Report("M кромки, Н·м/м", gotMe, me);
        Assert.InRange(gotW / w, 0.97, 1.03);
        Assert.InRange(gotMc / mc, 0.97, 1.03);
        Assert.InRange(gotMe / me, 0.95, 1.05);
    }

    /// <summary>Квадрат 6 × 6 м, повёрнутый на <paramref name="deg"/> вокруг центра (3; 3).</summary>
    static List<double[]> RotatedSquare(double deg)
    {
        double t = deg * Math.PI / 180, c = Math.Cos(t), s = Math.Sin(t);
        List<double[]> square = [[0, 0], [6, 0], [6, 6], [0, 6]];
        return square
            .Select(v => new[] { 3 + c * (v[0] - 3) - s * (v[1] - 3), 3 + s * (v[0] - 3) + c * (v[1] - 3) }).ToList();
    }

    /// <summary>
    /// TEST-WIZ-04б: квадрат, повёрнутый на 30°, совпадает с неповёрнутым (прогиб и момент центра ≤ 0,5 %) — шарнир
    /// наклонных сторон закрепляет поворот кромки ограничением оси (CSfea), защемление — маской. В центре квадрата
    /// Mx = My и Mxy = 0, поэтому момент не зависит от осей; сетка Gmsh у повёрнутого контура своя (Mixed, как в проекте).
    /// </summary>
    [Theory]
    [InlineData(PlateEdgeSupport.Pinned)]
    [InlineData(PlateEdgeSupport.Fixed)]
    public async Task Rotated_square_matches_axis_aligned(PlateEdgeSupport support)
    {
        using var straightProject = new PlateWizardProject();
        var straight = await Solve(straightProject, RotatedSquare(0), support);
        using var rotatedProject = new PlateWizardProject();
        var rotated = await Solve(rotatedProject, RotatedSquare(30), support);
        double w0 = straight.W(3, 3), w30 = rotated.W(3, 3), m0 = straight.M(3, 3, 3), m30 = rotated.M(3, 3, 3);
        Report("w 30° / 0°", w30, w0);
        Report("M 30° / 0°", m30, m0);
        Assert.InRange(w30 / w0, 0.995, 1.005);
        Assert.InRange(m30 / m0, 0.995, 1.005);
    }
}

/// <summary>
/// Подсрез 2: колонны плиты мастера — стержни вниз и вверх с АЖТ по следу, равновесие реакций, сечения колонн; след
/// колонны-стержня снижает пик момента над опорой против точечной опоры.
/// </summary>
[Collection("Loc language")]
public sealed class PlateWizardColumnsTests(ITestOutputHelper output) : IDisposable
{
    const double Q = 10;   // кПа

    public void Dispose() => Loc.SetLanguage(null);

    /// <summary>Плита a × a, h = 0,2, свободные стороны, колонны шагами от (0,6; 0,6), q по всей плите.</summary>
    static PlateWizardParams Slab(double a, string steps, PlateColumnGroupParams? group = null, double mesh = 0.3)
    {
        var hull = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = a, B = a }, mesh).Hull;
        var g = group ?? new PlateColumnGroupParams();
        g.Source = PlateColumnSource.Steps;
        g.Steps = new() { X0 = 0.6, Y0 = 0.6, StepsX = steps, StepsY = steps };
        return new PlateWizardParams
        {
            MeshStepM = mesh, Plate = new() { H = 0.2, Concrete = "B25", Rebar = "A500" },
            Contour = new() { Hull = hull }, Sides = PlateContourSides.All(hull, PlateEdgeSupport.Free),
            ColumnGroups = [g], LoadCases = [new() { Tag = "q", Loads = [new() { Q = Q }] }],
        };
    }

    async Task<(DatabaseService Db, int SchemaId, RcSecantStepFields F)> Run(PlateWizardProject project, PlateWizardParams p)
    {
        Loc.SetLanguage("ru-RU");
        var r = await project.CreateAsync(p);
        Assert.True(r.Ok, string.Join("; ", r.Errors.Select(e => $"{e.Path}: {e.Message}")));
        Assert.True(r.Mesh!.Result.Diagnostics.All(d => !d.IsError), string.Join("; ", r.Mesh.Result.Diagnostics));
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
        return (db, schemaId, run.LastConvergedFields()!);
    }

    static double SumReaction(RcSecantStepFields f, int c) =>
        Enumerable.Range(0, f.ReactionNodeIds.Length).Sum(k => f.Reactions[k * RcSecantStepFields.NodeComponents + c]);

    [Fact]
    public async Task Bar_columns_down_and_up_reactions_balance_and_rigid_junctions()
    {
        using var project = new PlateWizardProject();
        var p = Slab(7.2, "6", new() { Kind = PlateColumnKind.Bar, Support = PlateColumnSupport.Fixed, Above = true, HeightAbove = 3 });
        var (db, schemaId, f) = await Run(project, p);

        Assert.True(db.FemSchemas.Single(s => s.Id == schemaId).AutoRigidJunctions);
        Assert.Equal(8, db.GetFemMembers(schemaId).Count(m => m.ElemType == "beam"));          // 4 вниз + 4 вверх
        Assert.Equal(4, db.GetFemRigidBodies(schemaId).Count);                                   // одно тело на узел плиты
        Assert.Equal(["Колонна 400×400 B25"], project.Context.Db.CrossSections.Select(s => s.Tag));
        double load = Q * 1e3 * 7.2 * 7.2;
        double rz = SumReaction(f, 2), rx = SumReaction(f, 0), ry = SumReaction(f, 1);
        output.WriteLine($"ΣRz = {rz:0.#} Н, нагрузка {load:0.#} Н; ΣRx = {rx:0.###}, ΣRy = {ry:0.###}");
        Assert.InRange(rz / load, 0.995, 1.005);
        Assert.InRange(Math.Abs(rx) + Math.Abs(ry), 0, 1e-6 * load);
    }

    [Fact]
    public async Task Bar_trace_lowers_peak_moment_vs_point_support()
    {
        double Peak((DatabaseService Db, int SchemaId, RcSecantStepFields F) s)
        {
            var nodes = s.Db.GetFemMeshNodes(s.SchemaId).ToDictionary(n => n.NodeTag);
            var elements = s.Db.GetFemMeshElements(s.SchemaId).Where(e => e.ElemType == "shell")
                .ToDictionary(e => int.Parse(e.ElemTag, CultureInfo.InvariantCulture));
            double peak = 0;
            for (int i = 0; i < s.F.ShellIds.Length; i++)
            {
                var pts = JsonSerializer.Deserialize<int[]>(elements[s.F.ShellIds[i]].NodeIdsJson)!
                    .Select(t => nodes[t.ToString(CultureInfo.InvariantCulture)]).ToList();
                double x = pts.Average(n => n.X) - 6.6, y = pts.Average(n => n.Y) - 6.6;
                if (x * x + y * y > 0.6 * 0.6) continue;
                peak = Math.Max(peak, Math.Abs(s.F.ShellForces[i * RcSecantStepFields.ShellForceComponents + 3]));
            }
            return peak;
        }
        using var barProject = new PlateWizardProject();
        var bar = Peak(await Run(barProject, Slab(13.2, "2×6", new() { Kind = PlateColumnKind.Bar, Support = PlateColumnSupport.Fixed })));
        using var pointProject = new PlateWizardProject();
        var point = Peak(await Run(pointProject, Slab(13.2, "2×6", new() { Kind = PlateColumnKind.Point, Support = PlateColumnSupport.Pinned })));
        output.WriteLine($"|Mx| над средней колонной: стержень {bar:0.#}, точка {point:0.#} Н·м/м");
        Assert.True(bar < point, $"стержень {bar}, точка {point}");
    }

    [Fact]
    public async Task Round_column_section_created_then_reused()
    {
        Loc.SetLanguage("ru-RU");
        Loc.SetLanguage("ru-RU");
        using var project = new PlateWizardProject();
        var g = new PlateColumnGroupParams { Section = new() { Kind = FemWizardSectionKind.RcCircle, D = 0.4, Concrete = "B30" } };
        var p = Slab(7.2, "6", g, mesh: 0.6);
        var r1 = await project.CreateAsync(p);
        Assert.True(r1.Ok, string.Join("; ", r1.Errors.Select(e => e.Message)));
        Assert.Contains("Колонна Ø400 B30", r1.Created.Sections);
        var r2 = await project.CreateAsync(p);
        Assert.Contains("Колонна Ø400 B30", r2.Created.ReusedSections);
    }
}

/// <summary>Стены и балки мастера плиты против аналитики (TEST-WIZ-06).</summary>
public sealed class PlateWizardWallsBeamsTests(ITestOutputHelper output) : IDisposable
{
    const double Q = 10;   // кПа

    public void Dispose() => Loc.SetLanguage(null);

    static PlateLineParams L(params double[][] pts) => new() { Points = [.. pts] };

    /// <summary>Плита a × b, h = 0,2, стороны x = 0 и x = a — шарнир (если <paramref name="endsPinned"/>), прочие свободны, q без собственного веса.</summary>
    static PlateWizardParams Slab(double a, double b, bool endsPinned = true, double mesh = 0.25)
    {
        var hull = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = a, B = b }, mesh).Hull;
        var end = endsPinned ? PlateEdgeSupport.Pinned : PlateEdgeSupport.Free;
        return new PlateWizardParams
        {
            MeshStepM = mesh, Plate = new() { H = 0.2, Concrete = "B25", Rebar = "A500" },
            Contour = new() { Hull = hull },
            Sides = PlateContourPresets.RectSides(a, b, PlateEdgeSupport.Free, end, PlateEdgeSupport.Free, end),
            LoadCases = [new() { Tag = "q", SelfWeight = false, Loads = [new() { Q = Q }] }],
        };
    }

    sealed record Solved(DatabaseService Db, int SchemaId, RcSecantStepFields F, Dictionary<string, FemMeshNode> Nodes);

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
        return new(db, schemaId, run.LastConvergedFields()!, db.GetFemMeshNodes(schemaId).ToDictionary(n => n.NodeTag));
    }

    /// <summary>Σ реакций по Z узлов, отобранных по координатам.</summary>
    static double Rz(Solved s, Func<FemMeshNode, bool> where)
    {
        double sum = 0;
        for (int k = 0; k < s.F.ReactionNodeIds.Length; k++)
            if (s.Nodes.TryGetValue(s.F.ReactionNodeIds[k].ToString(CultureInfo.InvariantCulture), out var n) && where(n))
                sum += s.F.Reactions[k * RcSecantStepFields.NodeComponents + 2];
        return sum;
    }

    [Fact]
    public async Task Two_span_strip_on_inner_wall_line_matches_continuous_beam()
    {
        using var project = new PlateWizardProject();
        var p = Slab(12, 1);
        p.Walls = [new() { Lines = [L([6, 0], [6, 1])] }];
        var s = await Run(project, p);

        double mid = Rz(s, n => Math.Abs(n.X - 6) < 1e-3 && Math.Abs(n.Z) < 1e-6);
        double all = Rz(s, _ => true);
        double expected = 1.25 * Q * 1e3 * 6 * 1;
        output.WriteLine($"TEST-WIZ-06а: R линии = {mid / 1e3:0.##} кН (неразрезная балка {expected / 1e3:0.##}), ΣR = {all / 1e3:0.##} кН");
        Assert.InRange(all / (Q * 1e3 * 12), 0.995, 1.005);
        Assert.InRange(mid / expected, 0.97, 1.03);
        Assert.Contains(s.Db.GetFemLineSupports(s.SchemaId), l => l.Loop == BoundaryLoop.Inner);
    }

    [Fact]
    public async Task Two_span_strip_on_wall_plate_matches_line()
    {
        using var project = new PlateWizardProject();
        var p = Slab(12, 1);
        p.Walls = [new() { Kind = PlateWallKind.Plate, Support = PlateWallSupport.Fixed, Height = 3, Plate = new() { H = 0.2 }, Lines = [L([6, 0], [6, 1])] }];
        var s = await Run(project, p);

        double bottom = Rz(s, n => n.Z < -2.999);
        double left = Rz(s, n => n.X < 1e-3 && Math.Abs(n.Z) < 1e-6), right = Rz(s, n => n.X > 12 - 1e-3 && Math.Abs(n.Z) < 1e-6);
        double expected = 1.25 * Q * 1e3 * 6 * 1;
        output.WriteLine($"TEST-WIZ-06б: R низа стены = {bottom / 1e3:0.##} кН (неразрезная балка {expected / 1e3:0.##}), края {left / 1e3:0.###} / {right / 1e3:0.###} кН");
        Assert.InRange(bottom / expected, 0.97, 1.03);
        Assert.InRange(left / right, 0.99, 1.01);
        Assert.Contains("Стена 200 B25", project.Context.Db.PlateSections.Select(x => x.Tag));
    }

    [Fact]
    public async Task Rib_beam_balances_and_carries_moment()
    {
        using var project = new PlateWizardProject();
        var p = Slab(6, 3);
        p.Beams = [new() { Lines = [L([0, 1.5], [6, 1.5])] }];
        var s = await Run(project, p);

        double all = Rz(s, _ => true);
        Assert.InRange(all / (Q * 1e3 * 18), 0.995, 1.005);
        Assert.True(s.Db.FemSchemas.Single(x => x.Id == s.SchemaId).AutoRigidJunctions);
        Assert.Contains("Балка 300×600 B25", project.Context.Db.CrossSections.Select(x => x.Tag));

        // момент балки у середины пролёта: конец КЭ в x = 3
        var elements = s.Db.GetFemMeshElements(s.SchemaId).Where(e => e.ElemType == "beam")
            .ToDictionary(e => int.Parse(e.ElemTag, CultureInfo.InvariantCulture));
        double m = 0;
        for (int k = 0; k < s.F.BeamIds.Length; k++)
        {
            var ids = JsonSerializer.Deserialize<int[]>(elements[s.F.BeamIds[k]].NodeIdsJson)!;
            for (int end = 0; end < 2; end++)
            {
                var n = s.Nodes[ids[end].ToString(CultureInfo.InvariantCulture)];
                if (Math.Abs(n.X - 3) > 1e-3) continue;
                int o = k * RcSecantStepFields.BeamForceComponents + 6 * end;
                m = Math.Max(m, Math.Max(Math.Abs(s.F.BeamForces[o + 4]), Math.Abs(s.F.BeamForces[o + 5])));
            }
        }
        double total = Q * 1e3 * 3 * 36 / 8;
        output.WriteLine($"TEST-WIZ-06в: ΣR = {all / 1e3:0.##} кН; M балки в середине = {m / 1e3:0.##} кН·м из q·b·L²/8 = {total / 1e3:0.##}");
        Assert.InRange(m / total, 0.3, 1.0);
    }

    [Fact]
    public async Task Wall_line_to_column_and_beam_between_columns_mesh()
    {
        using var project = new PlateWizardProject();
        var p = Slab(12, 6, endsPinned: false, mesh: 0.3);
        p.Walls = [new() { Lines = [L([0, 0], [0, 6]), L([12, 0], [12, 6])] }];
        p.ColumnGroups = [new() { Kind = PlateColumnKind.Bar, Source = PlateColumnSource.Table, Points = [new() { X = 3, Y = 3 }, new() { X = 9, Y = 3 }] }];
        p.Beams = [new() { Lines = [L([3, 3], [9, 3])] }];
        var s = await Run(project, p);
        double all = Rz(s, _ => true);
        output.WriteLine($"TEST-WIZ-06г: ΣR = {all / 1e3:0.##} кН, нагрузка {Q * 72:0.##} кН");
        Assert.InRange(all / (Q * 1e3 * 72), 0.995, 1.005);
    }

    [Fact]
    public async Task Beam_and_wall_sections_named_and_reused()
    {
        Loc.SetLanguage("ru-RU");
        using var project = new PlateWizardProject();
        var p = Slab(6, 3, mesh: 0.5);
        p.Beams = [new() { Lines = [L([0, 1.5], [6, 1.5])] }];
        p.Walls = [new() { Kind = PlateWallKind.Plate, Lines = [L([3, 0], [3, 3])] }];
        var r1 = await project.CreateAsync(p);
        Assert.True(r1.Ok, string.Join("; ", r1.Errors.Select(e => e.Message)));
        Assert.Contains("Балка 300×600 B25", r1.Created.Sections);
        Assert.Contains("Стена 200 B25", r1.Created.Sections);
        var r2 = await project.CreateAsync(p);
        Assert.Contains("Балка 300×600 B25", r2.Created.ReusedSections);
        Assert.Contains("Стена 200 B25", r2.Created.ReusedSections);
    }
}
