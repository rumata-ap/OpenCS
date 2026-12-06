using CScore.Fem;
using CScore.Fem.Loads;
using CScore.Planar;
using Xunit;

namespace CScore.Tests.Fem;

/// <summary>Нагрузки в плане: зона (цель region) и погонная по ломаной (вид line) — отбор КЭ, узловые силы, части, глифы, линии сетки.</summary>
public sealed class FemPlanLoadsTests
{
    /// <summary>Сетка 4 × 2 квадратных КЭ 1 × 1 м в плоскости Z = z0, КонЭ «P1»; узел (i, j) — тег j·5 + i + 1.</summary>
    static FemLoadMeshContext Grid(double z0 = 0)
    {
        var nodes = new List<FemMeshNode>();
        for (int j = 0; j <= 2; j++)
            for (int i = 0; i <= 4; i++)
                nodes.Add(new FemMeshNode { NodeTag = (j * 5 + i + 1).ToString(), X = i, Y = j, Z = z0 });
        var elements = new List<FemElement>();
        for (int j = 0; j < 2; j++)
            for (int i = 0; i < 4; i++)
            {
                int a = j * 5 + i + 1;
                elements.Add(new FemElement
                {
                    ElemTag = $"e{j * 4 + i + 1}", ElemType = "shell", ThicknessM = 0.2, SourceMemberTag = "P1",
                    NodeIdsJson = $"[{a},{a + 1},{a + 5},{a + 6}]",   // хранение «1 2 4 3»
                });
            }
        return new FemLoadMeshContext(nodes, elements);
    }

    static FemElementLoad Zone(double q, params (double X, double Y)[] polygon)
    {
        var l = new FemElementLoad { LoadCaseId = 1, TargetKind = FemLoadTargetKinds.Region, LoadKind = FemElementLoadKinds.Uniform };
        l.SetTargetTags(["P1"]);
        l.SetValues([q]);
        l.SetGeometry(polygon);
        return l;
    }

    static FemElementLoad Line(double q, params (double X, double Y)[] path)
    {
        var l = new FemElementLoad { LoadCaseId = 1, TargetKind = FemLoadTargetKinds.Members, LoadKind = FemElementLoadKinds.Line };
        l.SetTargetTags(["P1"]);
        l.SetValues([q]);
        l.SetGeometry(path);
        return l;
    }

    static (double Fz, double Mx, double My) Sum(Dictionary<string, double[]> f, FemLoadMeshContext mesh)
    {
        double fz = 0, mx = 0, my = 0;
        foreach (var (tag, v) in f)
        {
            var n = mesh.NodesByTag[tag];
            fz += v[2];
            mx += n.Y * v[2];
            my -= n.X * v[2];
        }
        return (fz, mx, my);
    }

    [Fact]
    public void Zone_takes_elements_with_centroid_inside()
    {
        var mesh = Grid();
        var diag = new List<FemValidationDiagnostic>();
        var load = Zone(-1000, (0, 0), (2, 0), (2, 1), (0, 1));
        Assert.Equal(["e1", "e2"], FemLoadTargets.Resolve(load, mesh, diag).Select(e => e.ElemTag));
        var f = new Dictionary<string, double[]>();
        FemElementLoadNodalizer.Accumulate(load, mesh, 1, f, diag);
        var (fz, mx, my) = Sum(f, mesh);
        Assert.Equal(-2000, fz, 9);
        Assert.Equal(-2000 * 0.5, mx, 9);   // центр зоны (1; 0,5)
        Assert.Equal(2000 * 1.0, my, 9);
        Assert.DoesNotContain(diag, d => d.IsError);
    }

    [Fact]
    public void Zone_outside_plate_is_empty_target_and_small_polygon_is_error()
    {
        var mesh = Grid();
        var diag = new List<FemValidationDiagnostic>();
        Assert.Empty(FemLoadTargets.Resolve(Zone(-1, (10, 10), (11, 10), (11, 11)), mesh, diag));
        Assert.Contains(diag, d => d.Code == "element_load_target_empty");
        diag.Clear();
        Assert.Empty(FemLoadTargets.Resolve(Zone(-1, (0, 0), (1, 1)), mesh, diag));
        Assert.Contains(diag, d => d.Code == "element_load_region_polygon");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(5.0)]
    public void Line_along_element_edges_gives_resultant_and_centroid(double z0)
    {
        var mesh = Grid(z0);
        var diag = new List<FemValidationDiagnostic>();
        // по общему ребру рядов КЭ y = 1 от x = 0,5 до 3,5 — участок на двух КЭ учитывается один раз
        var load = Line(-2000, (0.5, 1), (3.5, 1));
        var f = new Dictionary<string, double[]>();
        FemElementLoadNodalizer.Accumulate(load, mesh, 1, f, diag);
        var (fz, mx, my) = Sum(f, mesh);
        Assert.Equal(-6000, fz, 9);
        Assert.Equal(-6000 * 1.0, mx, 9);
        Assert.Equal(6000 * 2.0, my, 9);
        Assert.Empty(diag);
        // узлы только на линии y = 1
        Assert.All(f.Where(p => p.Value[2] != 0).Select(p => p.Key), t => Assert.Equal(1, mesh.NodesByTag[t].Y, 12));
    }

    [Fact]
    public void Diagonal_line_partly_outside_reports_loaded_length()
    {
        var mesh = Grid();
        var diag = new List<FemValidationDiagnostic>();
        var load = Line(-1000, (-1, -1), (2, 2));   // внутри — от (0;0) до (2;2), √8 м
        var f = new Dictionary<string, double[]>();
        FemElementLoadNodalizer.Accumulate(load, mesh, 1, f, diag);
        var (fz, mx, my) = Sum(f, mesh);
        Assert.Equal(-1000 * Math.Sqrt(8), fz, 6);
        Assert.Equal(fz * 1.0, mx, 6);    // центр участка (1; 1)
        Assert.Equal(-fz * 1.0, my, 6);
        Assert.Contains(diag, d => d.Code == "element_load_line_outside" && !d.IsError);
    }

    [Fact]
    public void Line_pieces_per_element_sum_to_resultant_and_glyphs_follow_pieces()
    {
        var mesh = Grid();
        var load = Line(-500, (0.25, 0.5), (3.75, 1.5));
        var pieces = mesh.Elements.SelectMany(e => FemElementLoadPieces.Of(load, e, mesh, 1)).Cast<FemLinePiece>().ToList();
        double total = pieces.Sum(p => (p.B - p.A).Length * p.QA.Z);
        double len = Math.Sqrt(3.5 * 3.5 + 1);
        Assert.Equal(-500 * len, total, 9);
        var lc = new FemLoadCase { Id = 1 };
        var glyphs = FemElementLoadGlyphs.Build([(lc, 1.0)], [load], mesh);
        Assert.Equal(pieces.Count, glyphs.Arrows.Count);
        Assert.Single(glyphs.Labels);
    }

    [Fact]
    public void Plan_lines_dedupe_and_keep_zone_closed()
    {
        var a = Zone(-1, (0, 0), (2, 0), (2, 1));
        var b = Zone(-2, (0, 0), (2, 0), (2, 1));   // та же зона в другом загружении
        var c = Line(-1, (0, 1), (4, 1));
        var lines = FemLoadPlanLines.For("P1", [a, b, c]);
        Assert.Equal(2, lines.Count);
        Assert.True(lines[0].Closed);
        Assert.False(lines[1].Closed);
        Assert.Empty(FemLoadPlanLines.For("P2", [a, b, c]));
    }

    [Fact]
    public void Geometry_json_round_trips_and_copy_keeps_it()
    {
        var l = Zone(-1, (0, 0), (2.5, 0), (2.5, 1));
        var json = l.GeometryJson;
        var back = new FemElementLoad { GeometryJson = json };
        Assert.Equal(l.Geometry, back.Geometry);
        Assert.Equal(json, l.Copy().GeometryJson);
        Assert.Null(new FemElementLoad().GeometryJson);
        Assert.Empty(new FemElementLoad { GeometryJson = "[[1]]" }.Geometry);
    }

    [Fact]
    public void Mesh_plan_embeds_zone_and_line_inside_region_only()
    {
        var region = PlanarRegion.CreateFromContour(new Contour { X = [0, 6, 6, 0], Y = [0, 0, 4, 4] }, [],
            frame: new Frame3D(new PlanarVector3(0, 0, 3), new PlanarVector3(1, 0, 0), new PlanarVector3(0, 1, 0), new PlanarVector3(0, 0, 1)),
            tag: "P1");
        var member = new FemMember { Id = 1, ElemTag = "P1", ElemType = "shell", NodeIdsJson = "[]", PlanarRegionId = region.Id };
        var plain = FemPlanarMeshPlan.Constraints(1, [], [member], new FemPlanarMeshPrefix(new FemPlanarMaterializationResult()), region);
        // зона с выходом за контур: кусок по кромке y = 0 отбрасывается, за контуром — обрезается
        var lines = new List<FemLoadPlanLine>
        {
            new([(-1, 0), (3, 0), (3, 2), (-1, 2)], true),
            new([(1, 3), (5, 3)], false),
        };
        var with = FemPlanarMeshPlan.Constraints(1, [], [member], new FemPlanarMeshPrefix(new FemPlanarMaterializationResult()), region,
            loadLines: lines);
        var curves = with.Constraints.Where(c => c.Id.StartsWith("load-line:", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, curves.Count);   // x = 3 (0…2), y = 2 (0…3), линия y = 3
        Assert.All(curves.SelectMany(c => c.Geometry.Points), p => Assert.InRange(p.U, 0, 6));
        Assert.NotEqual(plain.SourceFingerprint, with.SourceFingerprint);
    }
}
