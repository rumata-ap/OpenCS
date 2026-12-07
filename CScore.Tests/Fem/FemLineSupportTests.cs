using System.Text.Json;
using CScore.Fem;
using CScore.Planar;
using Xunit;

namespace CScore.Tests.Fem;

/// <summary>Линейные связи на гранях пластинчатых КонЭ: грани контура, опознание, раскладка на узлы сетки.</summary>
public sealed class FemLineSupportTests
{
    /// <summary>Пластина 4 × 2 м в плоскости XY, отверстие 1 × 0,5 м.</summary>
    static (FemMember Member, PlanarRegion Region) Plate(Frame3D? frame = null)
    {
        var region = new PlanarRegion
        {
            Id = 1,
            Contours =
            [
                new Contour([0, 4, 4, 0, 0], [0, 0, 2, 2, 0], "P") { Type = ContourType.Hull },
                new Contour([1, 1, 2, 2, 1], [0.5, 1, 1, 0.5, 0.5], "H") { Type = ContourType.Hole },
            ],
            Frame = frame ?? Frame3D.Identity,
        };
        return (new FemMember { ElemTag = "P", ElemType = "shell", PlanarRegionId = 1 }, region);
    }

    static FemMeshNode Node(string tag, double x, double y, double z = 0) => new() { NodeTag = tag, X = x, Y = y, Z = z };

    static FemElement Shell(string tag, string member, params int[] nodes) => new()
    {
        ElemTag = tag, ElemType = "shell", SourceMemberTag = member, NodeIdsJson = JsonSerializer.Serialize(nodes),
    };

    static FemLineSupport On(FemPlateEdge edge, int mask = 0, double kz = 0)
    {
        var s = new FemLineSupport { Id = 5, Mask = mask, Kz = kz };
        s.AssignEdge(edge);
        return s;
    }

    /// <summary>Нижняя грань y = 0 с узлами x = 0, 1, 3, 4 (неравномерная цепочка) и верхний ряд — КЭ «P».</summary>
    static (List<FemMeshNode> Nodes, List<FemElement> Elements) StripMesh()
    {
        var nodes = new List<FemMeshNode>
        {
            Node("1", 0, 0), Node("2", 1, 0), Node("3", 3, 0), Node("4", 4, 0),
            Node("5", 0, 2), Node("6", 1, 2), Node("7", 3, 2), Node("8", 4, 2),
        };
        var elements = new List<FemElement>
        {
            Shell("1", "P", 1, 2, 5, 6), Shell("2", "P", 2, 3, 6, 7), Shell("3", "P", 3, 4, 7, 8),
        };
        return (nodes, elements);
    }

    [Fact]
    public void Edges_OuterAndHole_InGlobalAxes()
    {
        var frame = new Frame3D(new PlanarVector3(10, 0, 5), new PlanarVector3(1, 0, 0), new PlanarVector3(0, 0, 1),
            new PlanarVector3(0, -1, 0));
        var (member, region) = Plate(frame);

        var edges = FemLineSupportGeometry.Edges(member, region);

        Assert.Equal(8, edges.Count);
        Assert.Equal(4, edges.Count(e => e.Key.Loop == BoundaryLoop.Outer));
        var second = edges.Single(e => e.Key == new FemPlateEdgeKey("P", BoundaryLoop.Outer, 0, 1));
        Assert.Equal(new PlanarVector3(14, 0, 5), second.A);
        Assert.Equal(new PlanarVector3(14, 0, 7), second.B);
        Assert.Equal(2, second.Length, 12);
        Assert.Equal(0.5, edges.Single(e => e.Key == new FemPlateEdgeKey("P", BoundaryLoop.Hole, 0, 0)).Length, 12);
        Assert.Equal("P, отверстие 1, сторона 1", new FemPlateEdgeKey("P", BoundaryLoop.Hole, 0, 0).ToString());
    }

    [Fact]
    public void Match_ByKey_ThenByEnds_ElseLost()
    {
        var (member, region) = Plate();
        var edges = FemLineSupportGeometry.Edges(member, region);
        var support = On(edges[2]); // верхняя грань (4,2) → (0,2)

        Assert.Same(edges[2], FemLineSupportGeometry.Match(support, edges));

        // Контур перенумерован: начало с вершины (0,2) — та же грань стала стороной 1, ключ не совпадает.
        region.Contours[0] = new Contour([4, 0, 0, 4, 4], [2, 2, 0, 0, 2], "P") { Type = ContourType.Hull };
        var renumbered = FemLineSupportGeometry.Edges(member, region);
        var found = FemLineSupportGeometry.Match(support, renumbered);
        Assert.NotNull(found);
        Assert.Equal(0, found!.Key.StartVertex);

        // Грань исчезла (контур изменён).
        region.Contours[0] = new Contour([0, 5, 5, 0, 0], [0, 0, 3, 3, 0], "P") { Type = ContourType.Hull };
        Assert.Null(FemLineSupportGeometry.Match(support, FemLineSupportGeometry.Edges(member, region)));
    }

    [Fact]
    public void Chain_Tributary_SumsToLength()
    {
        var (member, region) = Plate();
        var bottom = FemLineSupportGeometry.Edges(member, region)[0];
        var (nodes, _) = StripMesh();
        var byTag = nodes.ToDictionary(n => n.NodeTag);

        var chain = FemLineSupportResolver.Chain(bottom, byTag.Keys, byTag, out bool gap);

        Assert.False(gap);
        Assert.Equal(new[] { "1", "2", "3", "4" }, chain.Select(c => c.NodeTag));
        Assert.Equal(new[] { 0.5, 1.5, 1.5, 0.5 }, chain.Select(c => c.Tributary));
        Assert.Equal(4, chain.Sum(c => c.Tributary), 12);
    }

    [Fact]
    public void ToNodal_RigidAndElastic()
    {
        var (member, region) = Plate();
        var edges = FemLineSupportGeometry.EdgesByMember([member], [region]);
        var (nodes, elements) = StripMesh();
        var bottom = edges["P"][0];
        var hinge = On(bottom, mask: 0b111);
        var elastic = On(edges["P"][1], kz: 5e6); // правая грань x = 4: узлы 4 и 8
        elastic.Id = 6;

        var r = FemLineSupportResolver.ToNodal([hinge, elastic], edges, nodes, elements);

        Assert.Empty(r.Diagnostics);
        Assert.Equal(new[] { "1", "2", "3", "4" }, r.Supports.Select(s => s.NodeTag));
        Assert.All(r.Supports, s => Assert.Equal(0b111, s.Mask));
        Assert.All(r.Supports, s => Assert.Equal("line:5", s.Origin));
        Assert.Equal(new[] { "4", "8" }, r.Springs.Select(s => s.NodeTag));
        Assert.Equal(5e6 * 2, r.Springs.Sum(s => s.Kz), 6); // Σ = k′·L
        Assert.Equal(2, r.Chains.Count);

        // Общий путь резолвера: угол 4 — и закрепление, и пружина; пружина по закреплённому Z отбрасывается.
        var (supports, springs) = r.AppendTo([], []);
        var resolved = FemBoundaryResolver.Resolve([], nodes, elements, supports, springs, []);
        Assert.Equal(0b111, resolved.SupportMasks["4"]);
        Assert.Equal(new[] { "8" }, resolved.Springs.Select(s => s.MeshNodeTag));
        Assert.Contains(resolved.Diagnostics, d => d.Code == "spring_in_fixed_dof");
    }

    [Fact]
    public void ToNodal_Diagnostics()
    {
        var (member, region) = Plate();
        var edges = FemLineSupportGeometry.EdgesByMember([member], [region]);
        var (nodes, elements) = StripMesh();

        var lost = On(edges["P"][0], mask: 4);
        lost.X1 = 99;
        var noMesh = On(edges["P"][0], mask: 4);
        var gap = On(edges["P"][4], mask: 4); // грань отверстия — узлов сетки на ней нет

        var r = FemLineSupportResolver.ToNodal([lost], edges, nodes, elements);
        Assert.Equal(new[] { "line_support_edge_lost" }, r.Diagnostics.Select(d => d.Code));

        r = FemLineSupportResolver.ToNodal([noMesh], edges, nodes, []);
        Assert.Equal(new[] { "line_support_no_mesh" }, r.Diagnostics.Select(d => d.Code));

        r = FemLineSupportResolver.ToNodal([gap], edges, nodes, elements);
        Assert.Equal(new[] { "line_support_gap" }, r.Diagnostics.Select(d => d.Code));
        Assert.True(r.Diagnostics[0].IsError);
        Assert.Empty(r.Supports);
    }

    [Fact]
    public void ToNodal_OnlyOwnMemberNodes()
    {
        var (member, region) = Plate();
        var edges = FemLineSupportGeometry.EdgesByMember([member], [region]);
        var (nodes, elements) = StripMesh();
        // Чужой КЭ с узлом посередине грани: узел не из сетки «P» — не закрепляется.
        nodes.Add(Node("9", 2, 0));
        nodes.Add(Node("10", 2, -1));
        elements.Add(Shell("9", "Q", 9, 10, 3, 2));

        var r = FemLineSupportResolver.ToNodal([On(edges["P"][0], mask: 4)], edges, nodes, elements);

        Assert.DoesNotContain(r.Supports, s => s.NodeTag == "9");
    }

    [Fact]
    public void SetStiffnesses_DropsFixedDofs()
    {
        var s = new FemLineSupport { Mask = 0b100 };
        s.SetStiffnesses([1, 2, 3, 4, 5, 6]);
        Assert.Equal(new double[] { 1, 2, 0, 4, 5, 6 }, s.Stiffnesses);
        Assert.Equal(0b111011, s.SpringMask);
        Assert.True(s.IsActive);
        Assert.False(new FemLineSupport().IsActive);
    }

    [Fact]
    public void EdgeRotationBit_ByEdgeAndPlateNormal()
    {
        // Плита в XY: грань вдоль X — поворот вокруг Y, вдоль Y — вокруг X.
        var (member, region) = Plate();
        var edges = FemLineSupportGeometry.Edges(member, region);
        Assert.Equal(1 << 4, FemLineSupportGeometry.EdgeRotationBit(edges[0]));
        Assert.Equal(1 << 3, FemLineSupportGeometry.EdgeRotationBit(edges[1]));

        // Стена в XZ, низ вдоль X — поворот вокруг Z (в плоскости стены).
        var wall = new Frame3D(PlanarVector3.Zero, new(1, 0, 0), new(0, 0, 1), new(0, -1, 0));
        var (wm, wr) = Plate(wall);
        Assert.Equal(1 << 5, FemLineSupportGeometry.EdgeRotationBit(FemLineSupportGeometry.Edges(wm, wr)[0]));

        // Наклонная грань — бита нет; при раскладке — ограничение оси поворота каждому узлу грани, поступательные связи
        // остаются; предупреждение — только для решателей без таких ограничений (OpenSees).
        var skew = new FemPlateEdge(new FemPlateEdgeKey("P", BoundaryLoop.Outer, 0, 0), new(0, 0, 0), new(1, 1, 0), new(0, 0, 1));
        Assert.Null(FemLineSupportGeometry.EdgeRotationBit(skew));
        var nodes = new List<FemMeshNode> { Node("1", 0, 0), Node("2", 1, 1), Node("3", 0, 1) };
        var s = new FemLineSupport { Id = 7, Mask = 0b100, FixEdgeRotation = true };
        s.AssignEdge(skew);
        var r = FemLineSupportResolver.ToNodal([s], new Dictionary<string, List<FemPlateEdge>> { ["P"] = [skew] }, nodes,
            [Shell("1", "P", 1, 2, 3)]);
        Assert.Empty(r.Diagnostics);
        Assert.All(r.Supports, x => Assert.Equal(0b100, x.Mask));
        Assert.Equal(["1", "2"], r.AxisConstraints.Select(a => a.NodeTag));
        var axis = r.AxisConstraints[0];
        // m = n × t, n = (0, 0, 1), t = (1, 1)/√2 → m = (−1, 1)/√2: в плоскости, ⟂ грани, единичная
        Assert.Equal(0, axis.Az, 12);
        Assert.Equal(0, axis.Ax + axis.Ay, 12);
        Assert.Equal(1, Math.Sqrt(axis.Ax * axis.Ax + axis.Ay * axis.Ay), 12);
        Assert.Equal("line:7", axis.Origin);
        Assert.Equal("line_support_edge_rotation_skew", FemLineSupportResolver.SkewRotationDiagnostic(r)!.Code);
    }

    [Fact]
    public void Glyphs_FromEdgeGeometry()
    {
        var (member, region) = Plate();
        var edges = FemLineSupportGeometry.Edges(member, region);
        var hinge = On(edges[0], mask: 0b100);      // 4 м, шаг 3·0,28 → 5 участков, 6 точек
        var spring = On(edges[1], kz: 1e7);         // 2 м → 3 участка, 4 точки

        var set = FemBoundaryGlyphs.BuildLines([(hinge, edges[0]), (spring, edges[1]), (new FemLineSupport(), edges[2])], 0.28);

        Assert.Equal(2, set.EdgeCount);
        Assert.Equal(6, set.TotalLength, 12);
        Assert.Equal(2, set.Edges.Count);
        Assert.Equal(6 * 4 + 1, set.Supports.Count);  // знак Tz — 4 отрезка, плюс «земля»
        Assert.Equal(4 * 15 + 1, set.Springs.Count);  // пружина — 14 отрезков зигзага и «земля», плюс линия
        Assert.True(FemBoundaryGlyphs.BuildLines([], 0.28).IsEmpty);
    }

    static PlanarConstraintObject Line(string id, params (double U, double V)[] points) =>
        PlanarConstraintObject.Curve(id, points.Select(p => new PlanarPoint2D(p.U, p.V)),
            new PlanarStructuralFacet(PlanarStructuralKind.None), new PlanarMeshFacet(PlanarMeshKind.EmbeddedCurve));

    [Fact]
    public void Edges_InnerLines_FromManualCurves()
    {
        var (member, region) = Plate();
        region.ConstraintObjects.Add(Line("w", (0.5, 1.5), (3, 1.5), (3, 0.2)));
        var derived = Line("d", (0.2, 0.2), (0.8, 0.2));
        derived.IsDerived = true;
        region.ConstraintObjects.Add(derived);
        region.ConstraintObjects.Add(PlanarConstraintObject.Point("p", new(3.5, 1.5),
            new PlanarStructuralFacet(PlanarStructuralKind.None), new PlanarMeshFacet(PlanarMeshKind.EmbeddedPoint)));

        var inner = FemLineSupportGeometry.Edges(member, region).Where(e => e.Key.Loop == BoundaryLoop.Inner).ToList();

        Assert.Equal(2, inner.Count);
        Assert.Equal(new FemPlateEdgeKey("P", BoundaryLoop.Inner, 0, 1), inner[1].Key);
        Assert.Equal(new PlanarVector3(3, 1.5, 0), inner[1].A);
        Assert.Equal(new PlanarVector3(3, 0.2, 0), inner[1].B);
        Assert.Equal("P, линия 1, отрезок 2", inner[1].Key.ToString());
    }

    [Fact]
    public void ToNodal_InnerLine_ChainOnMeshNodes()
    {
        var (member, region) = Plate();
        region.Contours.RemoveAt(1);   // без отверстия
        region.ConstraintObjects.Add(Line("w", (0, 1), (4, 1)));
        var edges = FemLineSupportGeometry.EdgesByMember([member], [region]);
        var nodes = new List<FemMeshNode>
        {
            Node("1", 0, 0), Node("2", 1, 0), Node("3", 3, 0), Node("4", 4, 0),
            Node("5", 0, 1), Node("6", 1, 1), Node("7", 3, 1), Node("8", 4, 1),
            Node("9", 0, 2), Node("10", 1, 2), Node("11", 3, 2), Node("12", 4, 2),
        };
        var elements = new List<FemElement>
        {
            Shell("1", "P", 1, 2, 5, 6), Shell("2", "P", 2, 3, 6, 7), Shell("3", "P", 3, 4, 7, 8),
            Shell("4", "P", 5, 6, 9, 10), Shell("5", "P", 6, 7, 10, 11), Shell("6", "P", 7, 8, 11, 12),
        };
        var line = edges["P"].Single(e => e.Key.Loop == BoundaryLoop.Inner);

        var r = FemLineSupportResolver.ToNodal([On(line, mask: 4)], edges, nodes, elements);

        Assert.Empty(r.Diagnostics);
        Assert.Equal(["5", "6", "7", "8"], r.Supports.Select(s => s.NodeTag));
        Assert.Equal(4, r.Chains.Single().Nodes.Sum(n => n.Tributary), 12);
    }

    /// <summary>
    /// Профиль реакции грани: погонная q узла = реакция × доля угла / приходящаяся длина; Σ q·трибутарная = ΣR грани;
    /// угловой узел делится поровну; <see cref="FemLineSupportReactions.Compute"/> — проекция профилей.
    /// </summary>
    [Fact]
    public void Reaction_profiles_split_corner_and_sum_to_edge_totals()
    {
        var edgeA = new FemPlateEdge(new FemPlateEdgeKey("P", BoundaryLoop.Outer, 0, 0),
            new PlanarVector3(0, 0, 0), new PlanarVector3(2, 0, 0), new PlanarVector3(0, -1, 0));
        var edgeB = new FemPlateEdge(new FemPlateEdgeKey("P", BoundaryLoop.Outer, 0, 1),
            new PlanarVector3(2, 0, 0), new PlanarVector3(2, 1, 0), new PlanarVector3(1, 0, 0));
        // Грань A: узлы 1 (0), 2 (1), 3 (2 — угол); грань B: 3 (0), 4 (1).
        var chains = new List<FemLineSupportChain>
        {
            new(new FemLineSupport(), edgeA, [new("1", 0, 0.5), new("2", 1, 1), new("3", 2, 0.5)]),
            new(new FemLineSupport(), edgeB, [new("3", 0, 0.5), new("4", 1, 0.5)]),
        };
        var reactions = new Dictionary<string, double[]>
        {
            ["1"] = [0, 0, 10, 0, 0, 0], ["2"] = [1, 0, 30, 0, 0, 0], ["3"] = [0, 2, 20, 0, 0, 0], ["4"] = [0, 0, 8, 0, 0, 0],
        };

        var profiles = FemLineSupportReactions.Profiles(chains, t => reactions.GetValueOrDefault(t));

        Assert.Equal(2, profiles.Count);
        var a = profiles[0];
        Assert.Equal(edgeA.Key, a.Key);
        Assert.Equal(2, a.Length, 12);
        Assert.Equal(10 + 30 + 10, a.Rz, 12);                 // угол 3 — половина
        Assert.Equal(1, a.Rx, 12);
        Assert.Equal(1, a.Ry, 12);
        Assert.Equal([20.0, 30.0, 20.0], a.Nodes.Select(n => n.Qz));   // 10/0,5; 30/1; 10/0,5
        Assert.Equal(a.Rz, a.Nodes.Sum(n => n.Qz * n.Tributary), 12);
        Assert.Equal(1.0, a.Nodes[1].Qx, 12);
        Assert.Equal(25, a.QzMean, 12);
        Assert.Equal((20.0, 30.0), (a.QzMin, a.QzMax));
        var b = profiles[1];
        Assert.Equal(10 + 8, b.Rz, 12);
        Assert.Equal(b.Rz, b.Nodes.Sum(n => n.Qz * n.Tributary), 12);

        var rows = FemLineSupportReactions.Compute(chains, t => reactions.GetValueOrDefault(t));
        Assert.Equal(profiles.Select(p => (p.Key, p.Length, p.Rx, p.Ry, p.Rz, p.QzMean, p.QzMin, p.QzMax)),
            rows.Select(r => (r.Key, r.Length, r.Rx, r.Ry, r.Rz, r.QzMean, r.QzMin, r.QzMax)));
    }
}
