using CSlimit.Frames;
using CSlimit.Lp;
using Xunit;

namespace CSlimit.Tests.Frames;

public sealed class FrameLimitSolverTests
{
    static readonly FrameSection Bending = new([
        new(1, 0, 0, 1000), new(-1, 0, 0, 1000),
        new(0, 1, 0, 16), new(0, -1, 0, 16),
        new(0, 0, 1, 16), new(0, 0, -1, 16)
    ]);

    [Theory]
    [InlineData(false, 16)]
    [InlineData(true, 12)]
    public void FixedBeamUnderUniformLoad_CertifiesAnalyticLimitAndHingeLocations(bool permanent, double expected)
    {
        var q = new FrameVector(0, -1, 0);
        var member = new FrameMember(1, 0, 1, new(0, 1, 0), Bending)
        {
            Reference = new(q, q),
            Permanent = permanent ? new(4 * q, 4 * q) : default
        };
        var model = new FrameModel([new(1, new(0, 0, 0), 63), new(2, new(4, 0, 0), 63)], [member]);

        var result = FrameLimitSolver.Solve(model, new(4, 32, 0.01));

        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.InRange(result.Lower!.Value, 0.99 * expected, expected + 1e-6);
        Assert.Equal(expected, result.Upper!.Value, 6);
        Assert.Equal(new[] { 0d, 2d, 4d }, result.Hinges.Select(h => h.Distance).ToArray());
    }

    [Fact]
    public void Cantilever_BiaxialInteractionControlsSpatialMechanism()
    {
        var section = new FrameSection([
            new(1, 0, 0, 100), new(-1, 0, 0, 100),
            new(0, 1, 1, 12), new(0, -1, 1, 12),
            new(0, 1, -1, 12), new(0, -1, -1, 12)
        ])
        {
            Envelope = [new(1, 0, 0, 100), new(-1, 0, 0, 100),
                new(0, 1, 0, 12), new(0, -1, 0, 12), new(0, 0, 1, 12), new(0, 0, -1, 12)]
        };
        var model = new FrameModel(
            [new(1, default, 63), new(2, new(2, 0, 0), 0) { Reference = new(new(0, -2, -1), default) }],
            [new(1, 0, 1, new(0, 1, 0), section)]);

        var result = FrameLimitSolver.Solve(model);

        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.Equal(2, result.Lower!.Value, 6);
        Assert.Equal(2, result.Upper!.Value, 6);
        var hinge = Assert.Single(result.Hinges);
        Assert.Equal(0, hinge.Distance, 6);
        Assert.NotEqual(0, hinge.RotationY);
        Assert.NotEqual(0, hinge.RotationZ);
    }

    [Fact]
    public void Portal_LateralSwayUsesBothColumnsAndRafterEnds()
    {
        var model = new FrameModel(
            [new(1, new(0, 0, 0), 63), new(2, new(0, 3, 0), 28) { Reference = new(new(1, 0, 0), default) },
             new(3, new(4, 3, 0), 28), new(4, new(4, 0, 0), 63)],
            [new(1, 0, 1, new(1, 0, 0), Bending), new(2, 1, 2, new(0, 1, 0), Bending),
             new(3, 3, 2, new(1, 0, 0), Bending)]);

        var result = FrameLimitSolver.Solve(model);

        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.Equal(64d / 3, result.Lower!.Value, 6);
        Assert.Equal(64d / 3, result.Upper!.Value, 6);
    }

    [Fact]
    public void PinReleasedAtBothEndsOfSupportedBeam_HingeFormsInsideSpan()
    {
        var model = new FrameModel(
            [new(1, default, 31), new(2, new(4, 0, 0), 30)],
            [new(1, 0, 1, new(0, 1, 0), Bending)
                { ReleaseI = 32, ReleaseJ = 32, Reference = new(new(0, -1, 0), new(0, -1, 0)) }]);

        var result = FrameLimitSolver.Solve(model, new(4, 32, 0.01));

        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.Equal(8, result.Upper!.Value, 6);
        Assert.Equal(2, Assert.Single(result.Hinges).Distance, 6);
    }

    [Fact]
    public void ReferenceLoadUnloadingFailedPermanentState_DoesNotProduceCapacity()
    {
        var model = new FrameModel(
            [new(1, default, 63), new(2, new(2, 0, 0), 0)
                { Permanent = new(new(0, -10, 0), default), Reference = new(new(0, 1, 0), default) }],
            [new(1, 0, 1, new(0, 1, 0), Bending)]);

        var result = FrameLimitSolver.Solve(model);

        Assert.Equal(LpStatus.Infeasible, result.Status);
        Assert.Null(result.Upper);
    }

    [Fact]
    public void PureTorsion_DoesNotCreateABendingMechanism()
    {
        var model = new FrameModel(
            [new(1, default, 63), new(2, new(2, 0, 0), 0) { Reference = new(default, new(1, 0, 0)) }],
            [new(1, 0, 1, new(0, 1, 0), Bending)]);

        var result = FrameLimitSolver.Solve(model);

        Assert.Equal(LpStatus.Unbounded, result.Status);
        Assert.Empty(result.Hinges);
    }

    [Fact]
    public void SpatialKinkedFrame_UsesBiaxialCapacityInEachLocalBasis()
    {
        var section = new FrameSection([
            new(1, 0, 0, 100), new(-1, 0, 0, 100),
            new(0, 1, 1, 12), new(0, -1, 1, 12),
            new(0, 1, -1, 12), new(0, -1, -1, 12)
        ]);
        var model = new FrameModel(
            [new(1, default, 63), new(2, new(2, 0, 0), 0), new(3, new(2, 3, 0), 0),
             new(4, new(2, 3, 2), 0) { Reference = new(new(1, 2, -1), default) }],
            [new(1, 0, 1, new(0, 1, 0), section), new(2, 1, 2, new(0, 0, 1), section),
             new(3, 2, 3, new(1, 0, 0), section)]);

        var result = FrameLimitSolver.Solve(model);

        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.Equal(1.2, result.Lower!.Value, 6);
        Assert.Equal(1.2, result.Upper!.Value, 6);
        var hinge = Assert.Single(result.Hinges);
        Assert.Equal(2, hinge.MemberTag);
        Assert.Equal(0, hinge.Distance, 6);
    }

    [Fact]
    public void PlaneModel_UsesUniaxialSliceOfAnAsymmetricBiaxialDomain()
    {
        // |My − Mz| ≤ 1 and |My| ≤ 4. In XY, My = 0 and |Mz| ≤ 1.
        var coupled = new FrameSection([
            new(1, 0, 0, 100), new(-1, 0, 0, 100),
            new(0, 1, 0, 4), new(0, -1, 0, 4),
            new(0, 1, -1, 1), new(0, -1, 1, 1)
        ]);
        var model = new FrameModel(
            [new(1, default, 63), new(2, new(1, 0, 0), 63),
             new(3, new(0.5, 0, 0), 28) { Reference = new(new(0, -1, 0), default) }],
            [new(1, 0, 2, new(0, 1, 0), coupled), new(2, 2, 1, new(0, 1, 0), coupled)])
        { Plane = FramePlane.XY };

        var result = FrameLimitSolver.Solve(model);

        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.Equal(8, result.Upper!.Value, 6);
    }

    [Fact]
    public void Cantilever_MechanismDisplacementsFollowLoadAndHingeRotation()
    {
        var section = new FrameSection([
            new(1, 0, 0, 100), new(-1, 0, 0, 100),
            new(0, 1, 1, 12), new(0, -1, 1, 12),
            new(0, 1, -1, 12), new(0, -1, -1, 12)
        ])
        {
            Envelope = [new(1, 0, 0, 100), new(-1, 0, 0, 100),
                new(0, 1, 0, 12), new(0, -1, 0, 12), new(0, 0, 1, 12), new(0, 0, -1, 12)]
        };
        var model = new FrameModel(
            [new(1, default, 63), new(2, new(2, 0, 0), 0) { Reference = new(new(0, -2, -1), default) }],
            [new(1, 0, 1, new(0, 1, 0), section)]);

        var result = FrameLimitSolver.Solve(model);

        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.NotNull(result.NodeDisplacements);
        Assert.NotNull(result.NodeRotations);
        Assert.Equal(2, result.NodeDisplacements!.Count);
        Assert.Equal(2, result.NodeRotations!.Count);
        Assert.Equal(default, result.NodeDisplacements[0]);
        Assert.Equal(default, result.NodeRotations[0]);
        var u = result.NodeDisplacements[1];
        Assert.Equal(0, u.X, 9);
        Assert.True(u.Y < 0, $"expected downward Y displacement, got {u}");
        Assert.True(u.Z < 0, $"expected downward Z displacement, got {u}");
        var hinge = Assert.Single(result.Hinges);
        Assert.Equal(0, hinge.Displacement.X, 9);
        Assert.Equal(0, hinge.Displacement.Y, 9);
        Assert.Equal(0, hinge.Displacement.Z, 9);
        Assert.Equal(hinge.RotationZ * 2, u.Y, 6);
        Assert.Equal(-hinge.RotationY * 2, u.Z, 6);
        Assert.Equal(1, -2 * u.Y - u.Z, 6);
    }

    [Fact]
    public void Portal_MechanismDisplacementsSwayWithLoad()
    {
        var model = new FrameModel(
            [new(1, new(0, 0, 0), 63), new(2, new(0, 3, 0), 28) { Reference = new(new(1, 0, 0), default) },
             new(3, new(4, 3, 0), 28), new(4, new(4, 0, 0), 63)],
            [new(1, 0, 1, new(1, 0, 0), Bending), new(2, 1, 2, new(0, 1, 0), Bending),
             new(3, 3, 2, new(1, 0, 0), Bending)]);

        var result = FrameLimitSolver.Solve(model);

        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.NotNull(result.NodeDisplacements);
        Assert.Equal(4, result.NodeDisplacements!.Count);
        Assert.Equal(default, result.NodeDisplacements[0]);
        Assert.Equal(default, result.NodeDisplacements[3]);
        var topLeft = result.NodeDisplacements[1];
        var topRight = result.NodeDisplacements[2];
        Assert.True(topLeft.X > 0, $"expected sway along +X, got {topLeft}");
        Assert.Equal(topLeft.X, topRight.X, 6);
        Assert.Equal(0, topLeft.Y, 6);
        Assert.Equal(0, topLeft.Z, 9);
        Assert.Equal(1, topLeft.X, 6);
    }

    [Fact]
    public void TrapezoidalLoad_UsesCubicMomentWithCorrectResultantArm()
    {
        var model = new FrameModel([new(1, default, 63), new(2, new(3, 0, 0), 0)],
            [new(1, 0, 1, new(0, 1, 0), Bending) { Reference = new(new(0, -1, 0), new(0, -3, 0)) }]);
        var result = FrameLimitSolver.Solve(model);
        Assert.Equal(LpStatus.Optimal, result.Status);
        Assert.Equal(32.0 / 21, result.Lower!.Value, 6);
        Assert.Equal(32.0 / 21, result.Upper!.Value, 6);
    }
}
