using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class TrussWizardValidatorTests
{
    static TrussWizardParams Ok() => new()
    {
        LoadCases = [new() { Tag = "S", Loads = [new() { Kind = TrussLoadKind.Distributed, Q = 5 }] }],
    };

    static List<string> Paths(TrussWizardParams p) => TrussWizardValidator.Validate(p).Select(i => $"{i.Path}:{i.Key}").ToList();

    [Fact]
    public void Defaults_Ok() => Assert.Empty(Paths(Ok()));

    [Fact]
    public void Geometry()
    {
        var p = Ok(); p.Span = 0; p.Panels = 1;
        Assert.Equal(["span:WizardErrPositive", "panels:WizardErrTrussPanelsMin"], Paths(p));
        p = Ok(); p.Outline = TrussOutline.Gable; p.Panels = 5;
        Assert.Equal(["panels:WizardErrTrussPanelsEven"], Paths(p));
        p = Ok(); p.Lattice = TrussLattice.Triangular; p.Panels = 5;
        Assert.Equal(["panels:WizardErrTrussPanelsEven"], Paths(p));
        p = Ok(); p.Lattice = TrussLattice.Triangular; p.Outline = TrussOutline.Triangular; p.Panels = 4;
        Assert.Equal(["panels:WizardErrTrussPanelsWarrenRidge"], Paths(p));
        p.Panels = 6;
        Assert.Empty(Paths(p));
    }

    [Fact]
    public void Heights_OnlyUsedOnesChecked()
    {
        var p = Ok(); p.RidgeHeight = 0;
        Assert.Empty(Paths(p));                       // parallel: ridgeHeight не нужна
        p.Outline = TrussOutline.Mono;
        Assert.Equal(["ridgeHeight:WizardErrPositive"], Paths(p));
        p = Ok(); p.Outline = TrussOutline.Triangular; p.Height = 0;
        Assert.Empty(Paths(p));                       // triangular: height не нужна
    }

    [Fact]
    public void WarrenRidge_ParityBySupports()
    {
        // «Молодечно»: двускатная, треугольная решётка, опоры по верхнему поясу — n/2 чётно.
        var p = Ok(); p.Outline = TrussOutline.Gable; p.Lattice = TrussLattice.Triangular; p.Supports = TrussChord.Top;
        p.Panels = 12;
        Assert.Empty(Paths(p));
        p.Panels = 10;
        Assert.Equal(["panels:WizardErrTrussPanelsWarrenRidgeTop"], Paths(p));
        p.Supports = TrussChord.Bottom;
        Assert.Empty(Paths(p));
        p = Ok(); p.Lattice = TrussLattice.Triangular; p.Supports = TrussChord.Top;   // параллельные пояса — конька нет
        Assert.Empty(Paths(p));
    }

    [Fact]
    public void PointHinges_TagsMustExist()
    {
        var p = Ok();
        p.HingedMembers = ["w3", "TC9", "BC1"];          // регистр не важен; у фермы по умолчанию TC1…TC6
        p.HingedNodes = ["14", "15", "x"];
        Assert.Equal(["hingedMembers[1]:WizardErrTrussMemberUnknown", "hingedNodes[1]:WizardErrTrussNodeUnknown",
            "hingedNodes[2]:WizardErrTrussNodeUnknown"], Paths(p));
    }

    [Fact]
    public void Sections_AndLoads()
    {
        var p = Ok();
        p.Chords = new() { Kind = FemWizardSectionKind.SteelCatalog, Profile = "" };
        p.Web = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0 };
        p.LoadCases.Add(new() { Tag = "s", Loads = [new() { Chord = TrussChord.Bottom, Node = "9", Fz = double.NaN }] });
        Assert.Equal(["chords.profile:WizardErrRequired", "web.b:WizardErrPositive", "loadCases[1].tag:WizardErrTagDuplicate",
            "loadCases[1].loads[0].fz:WizardErrNumber", "loadCases[1].loads[0].node:WizardErrChordNodeUnknown"], Paths(p));
    }
}
