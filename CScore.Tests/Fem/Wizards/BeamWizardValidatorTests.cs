using CScore.Fem.Wizards;
using Xunit;
using static CScore.Fem.Wizards.BeamSupportPresets;

namespace CScore.Tests.Fem.Wizards;

public class BeamWizardValidatorTests
{
    static BeamLoadCaseParams Case(string tag, params BeamLoadParams[] loads) => new() { Tag = tag, Loads = [.. loads] };

    static BeamWizardParams Valid() => new() { Spans = [6], LoadCases = [Case("A")] };

    static void Has(List<FemWizardIssue> issues, string path, string key) =>
        Assert.Contains(issues, i => i.Path == path && i.Key == key);

    [Fact]
    public void Defaults_AreValid() => Assert.Empty(BeamWizardValidator.Validate(Valid()));

    [Fact]
    public void NoSpansNoConsoles_Error()
    {
        var p = Valid(); p.Spans = [];
        Has(BeamWizardValidator.Validate(p), "spans", "WizardErrSpansEmpty");
    }

    [Fact]
    public void NonPositiveSpanAndConsoleAndStep_Errors()
    {
        var p = Valid(); p.Spans = [6, 0]; p.ConsoleLeft = -1; p.MeshStepM = 0;
        var e = BeamWizardValidator.Validate(p);
        Has(e, "spans[1]", "WizardErrPositive");
        Has(e, "consoleLeft", "WizardErrPositive");
        Has(e, "meshStepM", "WizardErrPositive");
    }

    [Fact]
    public void Cantilever_NeedsFixedSupport()
    {
        var p = Valid(); p.Spans = []; p.ConsoleRight = 3;
        Has(BeamWizardValidator.Validate(p), "supports", "WizardErrMechanismVertical"); // одна шарнирная опора
        p.Supports = [Fixed];
        Assert.Empty(BeamWizardValidator.Validate(p));
    }

    [Fact]
    public void Spatial_WithoutAxialOrTorsionOrY_Mechanisms()
    {
        var p = Valid(); p.Spatial = true; p.Supports = [Tz, Tz];
        var e = BeamWizardValidator.Validate(p);
        Has(e, "supports", "WizardErrMechanismAxial");
        Has(e, "supports", "WizardErrMechanismTorsion");
        Has(e, "supports", "WizardErrMechanismHorizontal");
        Assert.DoesNotContain(e, i => i.Key == "WizardErrMechanismVertical");
    }

    [Fact]
    public void Plane_LocksOutOfPlane()
    {
        var p = Valid(); p.Supports = [Tx | Tz, Tz]; // плоский режим добавит Ty, Rx, Rz
        Assert.Empty(BeamWizardValidator.Validate(p));
    }

    [Fact]
    public void Mask_OutOfRange()
    {
        var p = Valid(); p.Supports = [64];
        Has(BeamWizardValidator.Validate(p), "supports[0]", "WizardErrMask");
    }

    [Fact]
    public void Section_FieldsByKind()
    {
        var p = Valid(); p.Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0, Concrete = " " };
        var e = BeamWizardValidator.Validate(p);
        Has(e, "section.b", "WizardErrPositive");
        Has(e, "section.concrete", "WizardErrRequired");
        p.Section = new() { Kind = FemWizardSectionKind.Existing };
        Has(BeamWizardValidator.Validate(p), "section.tag", "WizardErrRequired");
        p.Section = new() { Kind = FemWizardSectionKind.SteelCatalog, Steel = "" };
        e = BeamWizardValidator.Validate(p);
        Has(e, "section.profile", "WizardErrRequired");
        Has(e, "section.steel", "WizardErrRequired");
    }

    [Fact]
    public void LoadCases_TagsAndGamma()
    {
        var p = Valid(); p.LoadCases = [Case("A"), Case(" a "), Case("")];
        p.LoadCases[0].GammaF = 0;
        var e = BeamWizardValidator.Validate(p);
        Has(e, "loadCases[1].tag", "WizardErrTagDuplicate");
        Has(e, "loadCases[2].tag", "WizardErrRequired");
        Has(e, "loadCases[0].gammaF", "WizardErrPositive");
        p.LoadCases = [];
        Has(BeamWizardValidator.Validate(p), "loadCases", "WizardErrLoadCasesEmpty");
    }

    [Fact]
    public void Loads_SpanAndRanges()
    {
        var p = Valid(); p.ConsoleRight = 2;
        p.LoadCases = [Case("A",
            new() { Span = "3", Q1 = 1 },
            new() { Kind = BeamLoadKind.Point, Span = "all", Fz = 1 },
            new() { Span = "1", Q1 = 1, From = 5, To = 7 },
            new() { Span = "right", Q1 = 1, From = 1, To = 1 },
            new() { Kind = BeamLoadKind.Point, Span = "right", X = 2.5, Fz = 1 },
            new() { Span = "left", Q1 = 1 })];
        var e = BeamWizardValidator.Validate(p);
        Has(e, "loadCases[0].loads[0].span", "WizardErrSpanUnknown");
        Has(e, "loadCases[0].loads[1].span", "WizardErrPointNeedsSpan");
        Has(e, "loadCases[0].loads[2].to", "WizardErrLoadRange");
        Has(e, "loadCases[0].loads[3].to", "WizardErrLoadRange");
        Has(e, "loadCases[0].loads[4].x", "WizardErrPointRange");
        Has(e, "loadCases[0].loads[5].span", "WizardErrSpanUnknown"); // левой консоли нет
    }

    [Fact]
    public void NonFinite_IsNumberError()
    {
        var p = Valid(); p.LoadCases = [Case("A", new BeamLoadParams { Q1 = double.NaN })];
        Has(BeamWizardValidator.Validate(p), "loadCases[0].loads[0].q1", "WizardErrNumber");
    }
}
