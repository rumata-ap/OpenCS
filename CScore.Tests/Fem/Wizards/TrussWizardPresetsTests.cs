using Xunit;
using CScore.Fem.Wizards;

namespace CScore.Tests.Fem.Wizards;

public class TrussWizardPresetsTests
{
    [Theory]
    [InlineData(18, 12, 1.94)]
    [InlineData(24, 16, 2.24)]
    [InlineData(30, 20, 2.54)]
    public void Molodechno_SeriesGeometry_KeepsSectionsAndLoads(double span, int panels, double ridge)
    {
        var p = new TrussWizardParams
        {
            Joints = TrussJoints.Rigid, HingedMembers = ["W1"], HingedNodes = ["2"],
            LoadCases = [new() { Tag = "S", Loads = [new() { Kind = TrussLoadKind.Distributed, Q = 6 }] }],
        };
        var chords = p.Chords;
        TrussWizardPresets.ApplyMolodechno(p, span);
        Assert.Equal((TrussOutline.Gable, TrussLattice.Triangular, TrussChord.Top), (p.Outline, p.Lattice, p.Supports));
        Assert.Equal((span, panels, 1.04, ridge), (p.Span, p.Panels, p.Height, p.RidgeHeight));
        Assert.Empty(p.HingedMembers);
        Assert.Empty(p.HingedNodes);
        Assert.Equal(TrussJoints.Rigid, p.Joints);
        Assert.Same(chords, p.Chords);
        Assert.Single(p.LoadCases[0].Loads);
        Assert.Empty(TrussWizardValidator.Validate(p));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrussWizardPresets.ApplyMolodechno(p, 21));
    }
}
