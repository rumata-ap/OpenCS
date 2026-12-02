using System.Text.Json;
using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class FrameWizardJsonTests
{
    [Fact]
    public void RoundTrip_KeepsAllFields()
    {
        var p = new FrameWizardParams
        {
            Spans = [6, 4.5], Storeys = [4, 3.3], ConsoleLeft = 1.2, BaseSupport = FrameBaseSupport.Pinned,
            Joints = FrameJoints.Rigid, MeshStepM = 0.25,
            Columns = new() { Kind = FemWizardSectionKind.SteelCatalog, Profile = "30К1", Steel = "С345" },
            Beams = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.25, H = 0.5 },
            LoadCases =
            [
                new() { Tag = "Пол", Kind = FemWizardLoadCaseKind.ShortTerm,
                    Loads = [new() { Kind = FrameLoadKind.Distributed, Storey = "2", Span = "left", Q = 12 }] },
                new() { Tag = "W", Kind = FemWizardLoadCaseKind.Wind,
                    Loads = [new() { Kind = FrameLoadKind.Node, Storey = "all", Axis = "1", Fx = 5, Fz = 2, My = 1 }] },
            ],
        };
        string json = FemWizardJson.Write(p);
        Assert.Equal(json, FemWizardJson.Write(FemWizardJson.Read<FrameWizardParams>(json)));
        Assert.Contains("\"baseSupport\": \"pinned\"", json);
        Assert.Contains("\"kind\": \"node\"", json);
    }

    [Fact]
    public void Keys_AcceptNumbersAndStrings()
    {
        var p = FemWizardJson.Read<FrameWizardParams>(
            """{ "loadCases": [ { "tag": "A", "loads": [ { "storey": 2, "span": 1, "q": 3 }, { "kind": "node", "storey": "all", "axis": 3, "fx": 1 } ] } ] }""");
        Assert.Equal(("2", "1"), (p.LoadCases[0].Loads[0].Storey, p.LoadCases[0].Loads[0].Span));
        Assert.Equal(("all", "3"), (p.LoadCases[0].Loads[1].Storey, p.LoadCases[0].Loads[1].Axis));
    }

    [Fact]
    public void Defaults_AreUsable()
    {
        var p = new FrameWizardParams();
        Assert.Equal([6.0], p.Spans);
        Assert.Equal([3.3], p.Storeys);
        Assert.Equal((FrameBaseSupport.Fixed, FrameJoints.Rigid), (p.BaseSupport, p.Joints));
        Assert.Equal((0.4, 0.4), (p.Columns.B, p.Columns.H));
        Assert.Equal((0.3, 0.6), (p.Beams.B, p.Beams.H));
        Assert.Throws<JsonException>(() => FemWizardJson.Read<FrameWizardParams>("""{ "storeyz": [3] }"""));
    }
}
