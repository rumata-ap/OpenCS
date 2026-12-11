using CScore.Fem;
using CScore.LimitSurface;
using CSfea.CScoreBridge.Structural;
using CSlimit.Frames;
using CSlimit.Lp;
using OpenCS.Services.Limit;
using Xunit;

namespace OpenCS.Tests;

public sealed class FemFrameLimitTests
{
    [Theory]
    [InlineData(-3000, 3)]
    [InlineData(3000, 1)]
    public void AsymmetricSectionAndLocalLoad_PreserveSignsAndUnits(double fz, double limit)
    {
        // Локальная Y стержня направлена вверх. Физический Mz = −Mx сечения.
        // Сильная (+Mx) сторона имеет 18 кН·м, слабая (−Mx) — 6 кН·м.
        FrameSection section = FemFrameLimitSection.FromSurface(Box());
        var input = new FemRcModelInput
        {
            MeshNodes = [new() { NodeTag = "1" }, new() { NodeTag = "2", X = 2 }],
            MeshElements = [new() { ElemTag = "1", NodeIdsJson = "[1,2]" }],
            Supports = [new() { NodeTag = "1", Mask = 63 }],
            LoadCases = [new() { Id = 1 }],
            Stages = [],
            MeshNodeLoads = [new() { LoadCaseId = 1, MeshNodeTag = "2", Fz = fz }],
        };
        var built = FemFrameLimitModelBuilder.Build(input, [], [(1, 1.0)], (_, _) => section);
        Assert.Empty(built.Errors);

        var result = FrameLimitSolver.Solve(built.Model);
        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.Equal(limit, result.Lower!.Value, 6);
        Assert.Equal(limit, result.Upper!.Value, 6);
    }

    [Fact]
    public void InteriorPointLoad_StartOfSecondSegmentKeepsOriginalStation()
    {
        var input = new FemRcModelInput
        {
            MeshNodes = [new() { NodeTag = "1" }, new() { NodeTag = "2", X = 4 }],
            MeshElements = [new() { ElemTag = "11", NodeIdsJson = "[1,2]" }],
            Supports = [new() { NodeTag = "1", Mask = 47 }, new() { NodeTag = "2", Mask = 46 }],
            LoadCases = [new() { Id = 1 }],
            Stages = [],
            ElementLoads = [new() { LoadCaseId = 1, TargetKind = "elements", TargetTagsJson = "[\"11\"]",
                LoadKind = "point", Axis = "z", ValuesJson = "[-1000,1]" }],
        };
        var built = FemFrameLimitModelBuilder.Build(input, [], [(1, 1.0)], (_, _) => FemFrameLimitSection.FromSurface(Box()));
        Assert.Empty(built.Errors);
        Assert.Equal(2, built.Model.Members.Count);
        var result = FrameLimitSolver.Solve(built.Model);
        Assert.Equal(LpStatus.Optimal, result.Status);
        // Под силой на шарнирно опёртой балке Mz положителен: 6 / (1 × 3 / 4) = 8.
        Assert.Equal(8, result.Upper!.Value, 6);
        var hinge = Assert.Single(result.Hinges);
        Assert.Equal(1, built.Segments[hinge.MemberTag].Start + hinge.Distance, 6);
        Assert.Equal(1, hinge.Position.X, 6);
    }

    [Fact]
    public void PlanarSection_SlicesBeforeApplyingMomentMagnification()
    {
        var section = FemFrameLimitSection.FromPlanarSurface(Box(), 0, 1, 1, 2);
        var model = new FrameModel([new(1, default, 63), new(2, new(2, 0, 0), 0)
            { Reference = new(new(0, -3, 0), default) }],
            [new(1, 0, 1, new(0, 1, 0), section)]) { Plane = FramePlane.XY };

        var result = FrameLimitSolver.Solve(model);
        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.Equal(1.5, result.Lower!.Value, 6);
        Assert.Equal(1.5, result.Upper!.Value, 6);
    }

    [Fact]
    public void Summary_RoundTripsHingeDisplacementAndDeformed()
    {
        var summary = new FemFrameLimitSummary("fp", 1, 2,
            [new("E1", "B1", 1.5, new(1.5, 0, 0), 0.01, 0.2, -0.1, new(0, -0.3, 0))], [], [],
            [new("E1", [new(new(0, 0, 0), default), new(new(1.5, 0, 0), new(0, -0.3, 0)), new(new(3, 0, 0), new(0, -0.6, 0))])]);

        var parsed = FemFrameLimitSummary.Parse(summary.ToJson());

        Assert.NotNull(parsed);
        Assert.Equal(new FrameVector(0, -0.3, 0), parsed!.Hinges[0].Displacement);
        Assert.NotNull(parsed.Deformed);
        var element = Assert.Single(parsed.Deformed!);
        Assert.Equal("E1", element.ElementTag);
        Assert.Equal(3, element.Points.Count);
        Assert.Equal(new FrameVector(0, -0.6, 0), element.Points[2].Displacement);
    }

    [Fact]
    public void Summary_ParsesLegacyJsonWithoutDisplacements()
    {
        const string json = """{"fingerprint":"fp","lower":1,"upper":2,"hinges":[{"elementTag":"E1","memberTag":"B1","distance":1.5,"position":{"x":1.5,"y":0,"z":0},"extension":0.01,"rotationY":0.2,"rotationZ":-0.1}],"errors":[],"warnings":[]}""";

        var parsed = FemFrameLimitSummary.Parse(json);

        Assert.NotNull(parsed);
        Assert.Null(parsed!.Deformed);
        Assert.Equal(default, parsed.Hinges[0].Displacement);
    }

    static LimitSurfaceMesh Box() => new(
        [new(-100, -6, -8), new(100, -6, -8), new(100, 18, -8), new(-100, 18, -8),
         new(-100, -6, 8), new(100, -6, 8), new(100, 18, 8), new(-100, 18, 8)],
        [(0, 2, 1), (0, 3, 2), (4, 5, 6), (4, 6, 7), (0, 1, 5), (0, 5, 4),
         (1, 2, 6), (1, 6, 5), (2, 3, 7), (2, 7, 6), (3, 0, 4), (3, 4, 7)]);
}
