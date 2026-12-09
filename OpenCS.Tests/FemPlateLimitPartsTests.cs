using CScore;
using CScore.Fem;
using CScore.Planar;
using CScore.PlateRebar;
using CSlimit.Geometry;
using CSlimit.Plates;
using OpenCS.Services;
using OpenCS.Services.Limit;
using Xunit;
using Xunit.Abstractions;

namespace OpenCS.Tests;

/// <summary>
/// МПР, срез 1: построитель на данных схемы, собранных вручную (без сетки и БД) — слияние частей одной плоскости, плиты на
/// разных отметках, зоны армирования, оси армирования, пружины. Нагрузка добавляется в модель после построения.
/// </summary>
public sealed class FemPlateLimitPartsTests(ITestOutputHelper output)
{
    const double H = 0.5, Q = 10, Area12 = 1.1309733552923256e-3; // ⌀12/100: м²/м

    static readonly Material Concrete = WithId(MaterialCatalog.CreateHeavyConcrete("B20")!, 1);
    static readonly Material Rebar = WithId(MaterialCatalog.CreateRebar("A500")!, 2);

    static Material WithId(Material m, int id) { m.Id = id; return m; }

    static PlateRebarLayer Layer(double asx, double asy, bool top) =>
        new() { Asx = asx, Asy = asy, Zsx = top ? 0.064 : -0.064, Zsy = top ? 0.052 : -0.052 };

    internal static PlateSection Section(int id = 1, double asx = Area12 / 2, double asy = Area12 / 2) => new()
    {
        Id = id, Tag = "П200", H = 0.2, ConcreteMaterialId = 1, RebarMaterialId = 2,
        RebarLayers = [Layer(asx, asy, false), Layer(asx, asy, true)],
    };

    internal static PlanarRegion Region(int id, double x0, double y0, double x1, double y1, double z = 0, Frame3D? frame = null)
    {
        var f = frame ?? Frame3D.Identity with { Origin = new PlanarVector3(0, 0, z) };
        var r = PlanarRegion.CreateFromContour(new Contour { X = [x0, x1, x1, x0], Y = [y0, y0, y1, y1] }, frame: f, tag: $"R{id}");
        r.Id = id;
        return r;
    }

    internal static FemMember Plate(int id, string tag, int region, int section = 1) => new()
    {
        Id = id, ElemTag = tag, ElemType = "shell", PlanarRegionId = region, PlateSectionId = section, Kind = "plate",
    };

    /// <summary>Шарнирная линия в общих осях на КонЭ <paramref name="member"/>.</summary>
    internal static FemLineSupport Line(string member, double x1, double y1, double x2, double y2, double z = 0, int mask = 4) => new()
    {
        MemberTag = member, X1 = x1, Y1 = y1, Z1 = z, X2 = x2, Y2 = y2, Z2 = z, Mask = mask,
    };

    internal static FemLimitSchemaData Data(IReadOnlyList<FemMember> members, IReadOnlyList<PlanarRegion> regions, IReadOnlyList<FemLineSupport> lines,
        IReadOnlyList<PlateSection>? sections = null, IReadOnlyList<FemSpring>? springs = null, IReadOnlyList<FemMeshNode>? nodes = null) => new()
    {
        Members = members, Regions = regions, LineSupports = lines,
        PlateSections = (sections ?? [Section()]).ToDictionary(s => s.Id),
        Materials = new Dictionary<int, Material> { [1] = Concrete, [2] = Rebar },
        Springs = springs ?? [], MeshNodes = nodes ?? [],
    };

    /// <summary>Контур 6 × 6 шарнирно по четырём сторонам — линиями на тех КонЭ, которым принадлежит сторона.</summary>
    internal static List<FemLineSupport> Edges6(Func<double, double, string> owner)
    {
        var l = new List<FemLineSupport>();
        for (int k = 0; k < 6; k++)
        {
            l.Add(Line(owner(k + 0.5, 0.1), k, 0, k + 1, 0));
            l.Add(Line(owner(k + 0.5, 5.9), k, 6, k + 1, 6));
            l.Add(Line(owner(0.1, k + 0.5), 0, k, 0, k + 1));
            l.Add(Line(owner(5.9, k + 0.5), 6, k, 6, k + 1));
        }
        return l;
    }

    static double Solve(FemLimitPlate plate)
    {
        plate.Model.AreaLoads.Add(new AreaLoad(Q));
        var r = PlateLimitSolver.Solve(plate.Model, new PlateLimitOptions(H));
        Assert.True(r.Status == PlateLimitStatus.Ok, $"{r.Status}: {string.Join("; ", r.Messages)}");
        return r.Lambda * Q;
    }

    static string Diag(FemLimitModelInput i) => string.Join("; ", i.Diagnostics.Concat(i.Plates.SelectMany(p => p.Diagnostics)).Select(d => d.Message));

    [Fact]
    public void OnePart_TwoParts_FourParts_SameLambda()
    {
        var one = FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1)], [Region(1, 0, 0, 6, 6)], Edges6((_, _) => "P1")), new());
        var two = FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1), Plate(2, "P2", 2)], [Region(1, 0, 0, 3, 6), Region(2, 3, 0, 6, 6)],
            Edges6((x, _) => x < 3 ? "P1" : "P2")), new());
        var four = FemPlateLimitModelBuilder.Build(Data(
            [Plate(1, "A", 1), Plate(2, "B", 2), Plate(3, "C", 3), Plate(4, "D", 4)],
            [Region(1, 0, 0, 3, 3), Region(2, 3, 0, 6, 3), Region(3, 0, 3, 3, 6), Region(4, 3, 3, 6, 6)],
            Edges6((x, y) => (x < 3, y < 3) switch { (true, true) => "A", (false, true) => "B", (true, false) => "C", _ => "D" })), new());
        foreach (var i in new[] { one, two, four }) Assert.False(i.HasErrors, Diag(i));
        var p1 = Assert.Single(one.Plates); var p2 = Assert.Single(two.Plates); var p4 = Assert.Single(four.Plates);
        Assert.Equal(4, p2.Model.Outer.Points.Count(q => q.X is 0 or 6 && q.Y is 0 or 6));
        Assert.All(p4.Model.Outer.Edges, e => Assert.Equal(EdgeSupport.Simple, e));
        Assert.Equal(["A", "B", "C", "D"], p4.MemberTags);
        double a = Solve(p1), b = Solve(p2), c = Solve(p4);
        output.WriteLine($"λ·q: 1 часть {a:F4}, 2 части {b:F4}, 4 части {c:F4} кПа");
        Assert.Equal(a, b, 1e-6 * a);
        Assert.Equal(a, c, 1e-6 * a);
    }

    [Fact]
    public void TwoLevels_TwoPlates()
    {
        var i = FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1), Plate(2, "P2", 2)], [Region(1, 0, 0, 6, 6), Region(2, 0, 0, 6, 6, z: 3)],
            [.. Edges6((_, _) => "P1"), .. Edges6((_, _) => "P2").Select(l => { l.Z1 = l.Z2 = 3; return l; })]), new());
        Assert.False(i.HasErrors, Diag(i));
        Assert.Equal(2, i.Plates.Count);
        Assert.All(i.Plates, p => Assert.All(p.Model.Outer.Edges, e => Assert.Equal(EdgeSupport.Simple, e)));
    }

    [Fact]
    public void Overlap_IsError()
    {
        var i = FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1), Plate(2, "P2", 2)], [Region(1, 0, 0, 4, 4), Region(2, 2, 2, 6, 6)], []), new());
        Assert.Contains(i.Diagnostics, d => d.IsError && d.Message.Contains("перекрываются"));
    }

    [Fact]
    public void RebarZone_Stronger_RaisesLambda_AndCachesCombinations()
    {
        var plain = Assert.Single(FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1)], [Region(1, 0, 0, 6, 6)], Edges6((_, _) => "P1")), new()).Plates);
        var region = Region(1, 0, 0, 6, 6);
        region.RebarZones.Add(new RebarZone
        {
            Name = "усиление", Face = RebarFace.MinusN, Priority = 1, Operation = RebarZoneOperation.Add,
            Polygon = [new() { U = 2, V = 2 }, new() { U = 4, V = 2 }, new() { U = 4, V = 4 }, new() { U = 2, V = 4 }],
            Layout = Layer(Area12, Area12, false),
        });
        var zoned = Assert.Single(FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1)], [region], Edges6((_, _) => "P1")), new()).Plates);
        Assert.Contains(zoned.Model.MomentField!.Boundaries, b => b.Count == 4 && b.All(q => q.X is 2 or 4));
        var inside = zoned.Model.MomentField.At(new Pt(3, 3));
        var outside = zoned.Model.MomentField.At(new Pt(1, 1));
        output.WriteLine($"m⁺x в зоне {inside.MxPos:F2}, вне {outside.MxPos:F2}");
        Assert.True(inside.MxPos > outside.MxPos * 1.5);
        Assert.Equal(outside.MxNeg, inside.MxNeg, 1e-9);
        double a = Solve(plain), b = Solve(zoned);
        output.WriteLine($"λ·q: без зоны {a:F3}, с зоной {b:F3}");
        Assert.True(b > a * 1.01);
    }

    /// <summary>Плита из двух частей: левая — оси области вдоль общих X, правая — повёрнуты на 90° (x области вдоль
    /// общей Y). Ортотропная арматура правой части в осях плиты — с углом 90°; λ — как у ручной модели, где у правой
    /// половины моменты переставлены.</summary>
    [Fact]
    public void PartAxesRotated90_SameAsSwappedMoments()
    {
        var orth = Section(asx: Area12, asy: Area12 / 4);
        var left = Region(1, 0, 0, 3, 4);
        var rotFrame = new Frame3D(new PlanarVector3(0, 0, 0), new PlanarVector3(0, 1, 0), new PlanarVector3(-1, 0, 0), new PlanarVector3(0, 0, 1));
        // правая часть [3; 6] × [0; 4] в осях области: u = y, v = −x
        var right = PlanarRegion.CreateFromContour(new Contour { X = [0, 4, 4, 0], Y = [-3, -3, -6, -6] }, frame: rotFrame, tag: "R2");
        right.Id = 2;
        var lines = new List<FemLineSupport>
        {
            Line("P1", 0, 0, 3, 0), Line("P2", 3, 0, 6, 0), Line("P2", 6, 0, 6, 4), Line("P2", 6, 4, 3, 4), Line("P1", 3, 4, 0, 4), Line("P1", 0, 4, 0, 0),
        };
        var input = FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1), Plate(2, "P2", 2)], [left, right], lines, [orth]), new());
        Assert.False(input.HasErrors, Diag(input));
        var plate = Assert.Single(input.Plates);
        var mL = plate.Model.MomentField!.At(new Pt(1.5, 2));
        var mR = plate.Model.MomentField.At(new Pt(4.5, 2));
        Assert.Equal(0, mL.AngleDeg, 1e-9);
        Assert.Equal(90, mR.AngleDeg, 1e-9);

        var manual = new PlateLimitModel { Outer = PlateLoop.Rectangle(0, 0, 6, 4, EdgeSupport.Simple), Moments = mL };
        manual.Zones.Add(new RebarZoneMoments([new(3, 0), new(6, 0), new(6, 4), new(3, 4)], new PlateMoments(mL.MyPos, mL.MxPos, mL.MyNeg, mL.MxNeg)));
        double a = Solve(plate), b = SolveManual(manual);
        output.WriteLine($"λ·q: схема {a:F4}, вручную {b:F4} кПа");
        Assert.Equal(b, a, 1e-6 * b);
    }

    static double SolveManual(PlateLimitModel m)
    {
        m.AreaLoads.Add(new AreaLoad(Q));
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(H));
        Assert.Equal(PlateLimitStatus.Ok, r.Status);
        return r.Lambda * Q;
    }

    [Fact]
    public void Springs_Warning_And_ElasticFoundation_Error()
    {
        FemMeshNode Node(string tag, double x, double y) => new() { NodeTag = tag, X = x, Y = y, Z = 0 };
        var nodes = new[] { Node("1", 3, 3), Node("2", 2, 2) };
        var springs = new[] { new FemSpring { NodeTag = "1", Kz = 1e6 }, new FemSpring { NodeTag = "2", Kz = 1e6 } };
        var supported = FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1)], [Region(1, 0, 0, 6, 6)], Edges6((_, _) => "P1"), springs: springs, nodes: nodes), new());
        Assert.Contains(supported.Plates[0].Diagnostics, d => d.Code == "limit_springs_ignored" && !d.IsError);
        var floating = FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1)], [Region(1, 0, 0, 6, 6)], [], springs: springs, nodes: nodes), new());
        Assert.Contains(floating.Plates[0].Diagnostics, d => d.Code == "limit_elastic_foundation" && d.IsError);
    }

    [Fact]
    public void ClampedInnerLine_RigidStrip()
    {
        var i = FemPlateLimitModelBuilder.Build(Data([Plate(1, "P1", 1)], [Region(1, 0, 0, 6, 6)],
            [.. Edges6((_, _) => "P1"), Line("P1", 3, 0, 3, 6, mask: 4 | 16)]), new());
        var p = Assert.Single(i.Plates);
        Assert.Empty(p.Model.Walls);
        var strip = Assert.Single(p.Model.Columns);
        Assert.Equal(6e-3, Math.Abs(Geom2D.SignedArea(strip.Polygon)), 1e-9);
    }

    [Fact]
    public void MissingSection_Error()
    {
        var m = Plate(1, "P1", 1);
        m.PlateSectionId = null;
        var i = FemPlateLimitModelBuilder.Build(Data([m], [Region(1, 0, 0, 6, 6)], Edges6((_, _) => "P1")), new());
        Assert.Contains(i.Plates[0].Diagnostics, d => d.Code == "limit_no_plate_section" && d.IsError);
    }

    static YieldLinePolyline YL(params (double U, double V)[] pts) =>
        new() { Points = [.. pts.Select(p => new RebarZonePoint { U = p.U, V = p.V })] };

    /// <summary>Схема пользователя собирается из пластин: у составной плиты куски частей складываются, флаг снят — линий нет.</summary>
    [Fact]
    public void UserLines_FromRegions_TwoParts_AndFlag()
    {
        var r1 = Region(1, 0, 0, 3, 6);
        var r2 = Region(2, 3, 0, 6, 6);
        r1.YieldLines = [YL((0, 0), (3, 3)), YL((0, 6), (3, 3))];
        r2.YieldLines = [YL((3, 3), (6, 0)), YL((3, 3), (6, 6))];
        var data = Data([Plate(1, "П1", 1), Plate(2, "П2", 2)], [r1, r2], Edges6((x, _) => x < 3 ? "П1" : "П2"));

        var input = FemPlateLimitModelBuilder.Build(data, new FemPlateLimitParams());
        var plate = Assert.Single(input.Plates);
        Assert.Equal(4, plate.Model.UserYieldLines.Count);
        Assert.Contains(plate.Model.UserYieldLines, l => l.Points.Any(p => Math.Abs(p.X - 6) < 1e-9 && Math.Abs(p.Y) < 1e-9));

        var off = FemPlateLimitModelBuilder.Build(data, new FemPlateLimitParams { UseUserYieldLines = false });
        Assert.Empty(off.Plates[0].Model.UserYieldLines);
    }

    /// <summary>Линия, ни одна вершина которой не в плите, пропускается с предупреждением.</summary>
    [Fact]
    public void UserLines_OutsidePlate_Warning()
    {
        var r = Region(1, 0, 0, 6, 6);
        r.YieldLines = [YL((0, 0), (6, 6)), YL((10, 10), (12, 12))];
        var data = Data([Plate(1, "П1", 1)], [r], Edges6((_, _) => "П1"));
        var input = FemPlateLimitModelBuilder.Build(data, new FemPlateLimitParams());
        Assert.Single(input.Plates[0].Model.UserYieldLines);
        Assert.Contains("линия 2 пластины «П1» вне плиты", Diag(input));
    }
}
