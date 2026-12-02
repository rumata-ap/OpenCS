using CScore.Fem;
using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class FrameWizardValidatorTests
{
    static FrameWizardParams Ok() => new()
    {
        Spans = [6, 4], Storeys = [4, 3], ConsoleRight = 1.5,
        LoadCases = [new() { Tag = "A", Loads = [new() { Q = 10 }, new() { Kind = FrameLoadKind.Node, Storey = "2", Axis = "right", Fx = 3 }] }],
    };

    static List<string> Paths(FrameWizardParams p) => FrameWizardValidator.Validate(p).Select(i => i.Path).ToList();

    [Fact]
    public void Valid_NoIssues() => Assert.Empty(FrameWizardValidator.Validate(Ok()));

    [Fact]
    public void Geometry_PositiveAndNonEmpty()
    {
        var p = Ok();
        p.Spans[1] = 0; p.Storeys[0] = -3; p.ConsoleRight = 0; p.MeshStepM = 0;
        Assert.Equal(["spans[1]", "storeys[0]", "consoleRight", "meshStepM"], Paths(p));
        Assert.Contains("spans", Paths(new FrameWizardParams { Spans = [], LoadCases = Ok().LoadCases }));
        Assert.Contains("storeys", Paths(new FrameWizardParams { Storeys = [], LoadCases = Ok().LoadCases }));
    }

    [Fact]
    public void PinnedJointsOnPinnedBase_IsMechanism()
    {
        var p = Ok();
        p.Joints = FrameJoints.Pinned;
        Assert.Empty(Paths(p));
        p.BaseSupport = FrameBaseSupport.Pinned;
        var issue = Assert.Single(FrameWizardValidator.Validate(p));
        Assert.Equal(("joints", "WizardErrFrameMechanism"), (issue.Path, issue.Key));
    }

    [Fact]
    public void Sections_UseRolePrefix()
    {
        var p = Ok();
        p.Columns.B = 0;
        p.Beams = new() { Kind = FemWizardSectionKind.SteelCatalog };
        Assert.Equal(["columns.b", "beams.profile"], Paths(p));
    }

    [Fact]
    public void LoadTargets_Checked()
    {
        var p = Ok();
        p.LoadCases[0].Loads =
        [
            new() { Storey = "3", Q = 1 },
            new() { Span = "left", Q = 1 },
            new() { Kind = FrameLoadKind.Node, Axis = "4", Fx = 1 },
            new() { Kind = FrameLoadKind.Node, Axis = "left", Fx = 1 },
            new() { Kind = FrameLoadKind.Node, Storey = "all", Axis = "3", Fz = double.NaN },
        ];
        Assert.Equal(["loadCases[0].loads[0].storey", "loadCases[0].loads[1].span", "loadCases[0].loads[2].axis",
            "loadCases[0].loads[3].axis", "loadCases[0].loads[4].fz"], Paths(p));
    }

    [Fact]
    public void CaseHeaders_LikeBeam()
    {
        var p = Ok();
        p.LoadCases.Add(new() { Tag = " a ", GammaF = 0 });
        Assert.Equal(["loadCases[1].tag", "loadCases[1].gammaF"], Paths(p));
        Assert.Equal(["loadCases"], Paths(new FrameWizardParams()));
    }

    [Fact]
    public void Helpers_AxesLevelsTargets()
    {
        var p = Ok();
        p.ConsoleLeft = 1;
        Assert.Equal([1.0, 7, 11], FrameWizard.AxisXs(p));
        Assert.Equal([0.0, 4, 7], FrameWizard.Levels(p));
        Assert.Equal(["left", "1", "2", "right"], FrameWizard.Segments(p).Select(s => s.Key));
        Assert.Equal([1, 2], FrameWizard.StoreyTargets(p, "all"));
        Assert.Equal([12.5], FrameWizard.AxisTargets(p, "right"));
        Assert.Equal([0.0], FrameWizard.AxisTargets(p, "LEFT"));
        Assert.Empty(FrameWizard.AxisTargets(p, "0"));
        Assert.Equal(FemBoundaryDofs.All, FrameWizard.BaseMask(p));
        p.BaseSupport = FrameBaseSupport.Pinned;
        Assert.Equal(FemBoundaryDofs.All & ~BeamSupportPresets.Ry, FrameWizard.BaseMask(p));
    }
}
