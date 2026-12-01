using System.Text.Json;
using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class FemWizardJsonTests
{
    [Fact]
    public void RoundTrip_KeepsAllFields()
    {
        var p = new BeamWizardParams
        {
            Spans = [6, 4.5], ConsoleRight = 1.5, Spatial = true, Supports = [BeamSupportPresets.Fixed],
            RotationDeg = 90, MeshStepM = 0.25,
            Section = new() { Kind = FemWizardSectionKind.SteelCatalog, Profile = "30Б1", Steel = "С345" },
            LoadCases =
            [
                new() { Tag = "Пост", Kind = FemWizardLoadCaseKind.Permanent, SelfWeight = true, GammaF = 1.05,
                    Loads = [new() { Kind = BeamLoadKind.Distributed, Span = "2", Q1 = 3, Q2 = 5, From = 1, To = 4 }] },
                new() { Tag = "F", Kind = FemWizardLoadCaseKind.Wind,
                    Loads = [new() { Kind = BeamLoadKind.Point, Span = "right", X = 1.5, Fy = 2, Mx = 1 }] },
            ],
        };
        string json = FemWizardJson.Write(p);
        var back = FemWizardJson.Read<BeamWizardParams>(json);
        Assert.Equal(json, FemWizardJson.Write(back));
        Assert.Contains("\"kind\": \"steelCatalog\"", json);
        Assert.Contains("\"kind\": \"wind\"", json);
        Assert.Contains("30Б1", json); // кириллица без \u-экранирования
    }

    [Fact]
    public void Span_AcceptsNumberAndString()
    {
        var p = FemWizardJson.Read<BeamWizardParams>(
            """{ "spans": [6], "loadCases": [ { "tag": "A", "loads": [ { "span": 1, "q1": 2 }, { "span": "all", "q1": 1 } ] } ] }""");
        Assert.Equal("1", p.LoadCases[0].Loads[0].Span);
        Assert.Equal("all", p.LoadCases[0].Loads[1].Span);
    }

    [Fact]
    public void UnknownField_IsRejected_WithPath()
    {
        var e = Assert.Throws<JsonException>(() => FemWizardJson.Read<BeamWizardParams>("""{ "spanz": [6] }"""));
        Assert.Contains("spanz", e.Message);
    }

    [Fact]
    public void Defaults_AreUsable()
    {
        var p = new BeamWizardParams();
        Assert.Equal([6.0], p.Spans);
        Assert.Equal(FemWizardSectionKind.RcRectangle, p.Section.Kind);
        Assert.Equal(0.5, p.MeshStepM);
        Assert.Empty(p.LoadCases);
    }
}
