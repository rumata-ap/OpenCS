using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class TrussWizardJsonTests
{
    [Fact]
    public void RoundTrip_KeepsAllFields()
    {
        var p = new TrussWizardParams
        {
            Outline = TrussOutline.Gable, Lattice = TrussLattice.TriangularPosts, Joints = TrussJoints.ContinuousChords,
            HingedMembers = ["TC2", "W5"], HingedNodes = ["9"],
            Span = 18, Panels = 8, Height = 1.2, RidgeHeight = 2.7, Supports = TrussChord.Top, MeshStepM = 0.25,
            Chords = new() { Kind = FemWizardSectionKind.SteelCatalog, Profile = "160 x 6", Steel = "С345" },
            Web = new() { Kind = FemWizardSectionKind.Existing, Tag = "Уголок" },
            LoadCases =
            [
                new() { Tag = "S", Kind = FemWizardLoadCaseKind.Snow,
                    Loads = [new() { Kind = TrussLoadKind.Distributed, Chord = TrussChord.Top, Q = 6, ToNodes = false }] },
                new() { Tag = "P", Loads = [new() { Chord = TrussChord.Bottom, Node = "3", Fx = 1, Fz = 20 }] },
            ],
        };
        string json = FemWizardJson.Write(p);
        Assert.Equal(json, FemWizardJson.Write(FemWizardJson.Read<TrussWizardParams>(json)));
        Assert.Contains("\"lattice\": \"triangularPosts\"", json);
        Assert.Contains("\"supports\": \"top\"", json);
        Assert.Contains("\"joints\": \"continuousChords\"", json);
        Assert.Contains("\"hingedNodes\"", json);
    }

    [Fact]
    public void NodeKey_AcceptsNumberOrString_Defaults()
    {
        var p = FemWizardJson.Read<TrussWizardParams>(
            """{ "loadCases": [ { "tag": "A", "loads": [ { "node": 2, "fz": 3 }, { "kind": "distributed", "q": 1 } ] } ] }""");
        Assert.Equal("2", p.LoadCases[0].Loads[0].Node);
        Assert.Equal(TrussChord.Top, p.LoadCases[0].Loads[1].Chord);
        Assert.True(p.LoadCases[0].Loads[1].ToNodes);
        Assert.Equal((TrussOutline.Parallel, TrussLattice.Diagonal, TrussJoints.Pinned, 6), (p.Outline, p.Lattice, p.Joints, p.Panels));
    }
}
