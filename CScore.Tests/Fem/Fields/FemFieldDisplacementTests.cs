using CScore.Fem;
using CScore.Fem.Fields;
using Xunit;

namespace CScore.Tests.Fem.Fields;

/// <summary>Поля заданных смещений: реестр, цели (закреплённые узлы), перенос на узлы, сборка кинематики.</summary>
public class FemFieldDisplacementTests
{
    /// <summary>Узлы 1…5 по оси X с шагом 1 м (z = 0), узел 6 — под узлом 3 (z = −3); закреплены 1 (Z), 3 (Z, повороты), 6 (все).</summary>
    static FemFieldMeshContext Context()
    {
        var nodes = Enumerable.Range(1, 5).Select(i => new FemMeshNode { NodeTag = i.ToString(), X = i - 1, Y = 0, Z = 0 }).ToList();
        nodes.Add(new FemMeshNode { NodeTag = "6", X = 2, Y = 0, Z = -3 });
        var elements = new List<FemElement>
        {
            new() { ElemTag = "1", ElemType = "beam", NodeIdsJson = "[1,2]" },
            new() { ElemTag = "2", ElemType = "beam", NodeIdsJson = "[6,3]" },
        };
        return new FemFieldMeshContext(nodes, elements, [], [], [])
        {
            Constrained = new Dictionary<string, int> { ["1"] = 0b000100, ["3"] = 0b011100, ["6"] = 0b111111 },
        };
    }

    static FemField Field(int id, params FieldPoint[] points) => new()
    {
        Id = id, Name = "Осадка", Quantity = FemFieldQuantities.Displacement, HasZ = true, SortOrder = id,
        Definition = new FemFieldDefinition
        {
            LoadCaseId = 10,
            Columns = [new("Uz", "uz", "мм", 1e-3), new("Ux", "ux", "мм", 1e-3)],
            Settings = new FieldSettings(FieldMethod.Match, MatchTolerance: 0.3),
        },
        Points = [.. points],
    };

    static FieldPoint P(double x, double y, double z, params double[] v) => new(new(x, y, z), v);

    [Fact]
    public void Registry_DisplacementIsLoadCaseBound_SignedUnits()
    {
        var q = FemFieldQuantities.Get(FemFieldQuantities.Displacement);
        Assert.True(q.LoadCaseBound);
        Assert.True(q.AllowNegative);
        Assert.Equal(FemFieldTargetKind.MeshNode, q.Target);
        Assert.Equal(["ux", "uy", "uz", "rx", "ry", "rz"], q.Components);
        Assert.Equal(1e-3, FemFieldQuantities.Units(q.Code, "uz", 9.80665)[0].ToSi);
        Assert.Equal("мрад", FemFieldQuantities.Units(q.Code, "ry", 9.80665)[0].Label);
        Assert.False(FemFieldQuantities.Get(FemFieldQuantities.Spring).LoadCaseBound);
    }

    [Fact]
    public void Definition_DefaultsNotWritten_NewPropertiesRoundTrip()
    {
        var plain = new FemFieldDefinition();
        Assert.DoesNotContain("LoadCaseId", plain.ToJson());
        Assert.DoesNotContain("FixFreeDofs", plain.ToJson());
        Assert.DoesNotContain("AllNodes", plain.ToJson());
        var d = new FemFieldDefinition { LoadCaseId = 7, FixFreeDofs = true, Origin = "результат", Targets = new() { AllNodes = true } };
        var back = FemFieldDefinition.FromJson(d.ToJson());
        Assert.Equal(7, back.LoadCaseId);
        Assert.True(back.FixFreeDofs);
        Assert.True(back.Targets.AllNodes);
        Assert.Equal("результат", back.Origin);
    }

    [Fact]
    public void Targets_OnlyConstrainedNodes_UnlessAllNodes()
    {
        var f = Field(1);
        Assert.Equal(["1", "3", "6"], FemFieldEvaluator.ResolveTargets(f, Context()).Nodes.Select(n => n.Tag));
        f.Definition.Targets.AllNodes = true;
        Assert.Equal(6, FemFieldEvaluator.ResolveTargets(f, Context()).Nodes.Count);
        // без сведений о закреплениях — все узлы
        Assert.Equal(6, FemFieldEvaluator.ResolveTargets(Field(1), Context() with { Constrained = null }).Nodes.Count);
    }

    [Fact]
    public void Match_WithZ_PicksColumnBottomUnderPlateNode()
    {
        var computed = FemFieldEvaluator.Compute(Field(1, P(2.1, 0, -3, -10, 0)), Context());
        var uz = computed.Values.Single(v => v.Component == "uz" && v.Value != null);
        Assert.Equal("6", uz.TargetTag);
        Assert.Equal(-0.01, uz.Value!.Value, 12);
    }

    [Fact]
    public void Idw_SpreadsAlongNodesWithinRadius()
    {
        var f = Field(1, P(0, 0, 0, -10, 0), P(4, 0, 0, -20, 0));
        f.HasZ = false;
        f.Definition.Targets.AllNodes = true;
        f.Definition.Settings = new FieldSettings(FieldMethod.Idw, MaxDistance: 2.5);
        var values = FemFieldEvaluator.Compute(f, Context()).Values.Where(v => v.Component == "uz").ToDictionary(v => v.TargetTag, v => v.Value);
        Assert.Equal(-0.010, values["1"]!.Value, 12);
        Assert.Equal(-0.015, values["3"]!.Value, 12);       // посередине — среднее
        Assert.Equal(-0.020, values["5"]!.Value, 12);
        f.Definition.Settings = new FieldSettings(FieldMethod.Idw, MaxDistance: 1.5);
        var near = FemFieldEvaluator.Compute(f, Context());
        Assert.Null(near.Values.Single(v => v.TargetTag == "3" && v.Component == "uz").Value);
        Assert.Contains(near.Evaluation.Diagnostics, d => d.Code == "field_node_unmatched");
    }

    [Fact]
    public void Kinematics_OnlyFixedDofs_FreeNonzeroReported()
    {
        var ctx = Context();
        var f = Field(1, P(0, 0, 0, -10, 5), P(2, 0, -3, -20, 0));
        var layer = new FemFieldLayer(f, FemFieldEvaluator.Compute(f, ctx).Values);
        var r = FemFieldKinematics.Build([layer], ctx.Constrained!, [10]);
        // узел 1: uz закреплён — есть; ux свободен (5 мм) — пропуск с замечанием; узел 6: uz и ux (0) закреплены
        Assert.Contains(new FemMeshNodeKinematicLoad(10, "1", 3, -0.010), r.Loads);
        Assert.DoesNotContain(r.Loads, l => l.MeshNodeTag == "1" && l.Dof == 1);
        Assert.Contains(new FemMeshNodeKinematicLoad(10, "6", 3, -0.020), r.Loads);
        Assert.Contains(new FemMeshNodeKinematicLoad(10, "6", 1, 0), r.Loads);
        Assert.Contains(r.Diagnostics, d => d.Code == "field_displacement_free_dof" && d.Tags.SequenceEqual(["1"]));
    }

    [Fact]
    public void Kinematics_FixFreeDofs_LastFieldWins_MissingLoadCase()
    {
        var ctx = Context();
        var a = Field(1, P(0, 0, 0, -10, 5));
        a.Definition.FixFreeDofs = true;
        var b = Field(2, P(0, 0, 0, -30, 0));
        var c = Field(3, P(0, 0, 0, -50, 0));
        c.Definition.LoadCaseId = 99;
        var layers = new[] { a, b, c }.Select(f => new FemFieldLayer(f, FemFieldEvaluator.Compute(f, ctx).Values)).ToList();
        var r = FemFieldKinematics.Build(layers, ctx.Constrained!, [10]);
        Assert.Contains(new FemMeshNodeKinematicLoad(10, "1", 1, 0.005), r.Loads);     // свободный ux закреплён полем a
        Assert.Single(r.Loads, l => l.MeshNodeTag == "1" && l.Dof == 3);
        Assert.Contains(new FemMeshNodeKinematicLoad(10, "1", 3, -0.030), r.Loads);    // b после a
        Assert.Contains(r.Diagnostics, d => d.Code == "field_displacement_fixes_free");
        Assert.Contains(r.Diagnostics, d => d.Code == "field_displacement_overlap");
        Assert.Contains(r.Diagnostics, d => d.Code == "field_load_case_missing");
        Assert.DoesNotContain(r.Loads, l => l.Value == -0.050);
    }
}
