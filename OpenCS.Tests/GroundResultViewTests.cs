using CSground.Calculations.Sp22;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.ViewModels.Ground;
using Xunit;

namespace OpenCS.Tests;

public class GroundResultViewTests
{
    [Fact]
    public void ReadById_WithoutLayers_AndLegacyJson()
    {
        GroundCalcResult Make(int id) => new()
        {
            Id = id,
            TargetId = 3,
            ResultJson = "{\"Options\":{},\"Smm\":" + id + ",\"Resistance\":{\"R\":120}}"
        };
        var report = GroundResultsVM.Read([Make(3), Make(5)], 5);
        Assert.Equal(5, report.Smm);
        Assert.Equal(120, report.Resistance!.R);
        Assert.Empty(report.Layers);
        Assert.Empty(GroundResultsVM.Fields(report));
        Assert.Throws<System.Text.Json.JsonException>(() => GroundResultsVM.Read([new() { Id = 2 }], 2));
    }

    [Fact]
    public void Comparison_UsesMetres_OnlyForSettlement()
    {
        GroundProbe a = new(0, 0, 18.42, ProbeKind.Node, 0);
        var b = a with { X = 4.2, Value = 14.21 };
        var diff = GroundResultsVM.Compare(a, b, GroundField.Wmm);
        Assert.Equal(-4.21, diff.Delta, 8);
        Assert.Equal(4.21 / 4200, diff.Ratio!.Value, 9);
        Assert.Null(GroundResultsVM.Compare(a, a, GroundField.Wmm).Ratio);
        Assert.Null(GroundResultsVM.Compare(a, b, GroundField.ContactKpa).Ratio);
    }

    [Fact]
    public void LayerOnlyReport_DoesNotInventField()
    {
        var r = GroundResultsVM.Read([new() { Id = 4, ResultJson = "{\"Options\":{},\"Layers\":[{\"Z\":1,\"H\":1,\"SiMm\":3}]}" }], 4);
        Assert.Single(r.Layers);
        Assert.Empty(GroundResultsVM.Fields(r));
    }

    [Fact]
    public void MissingContact_IsNotZeroInTable()
    {
        var row = GroundResultsVM.NodeRow(new(1, 2, 3, null, 45, 0, 0, 0), 3);
        Assert.Null(row.InContact);
        Assert.Null(row.GapMm);
        Assert.Equal(4, row.Number);
    }

    [Fact]
    public void Depth_UsesSavedContributions()
    {
        StressRow Row(double z, double s) => new(z, 1, 1, 2, 3, 4, .3, s, 2);
        Assert.Equal(new[] { 1.0, 3.0 }, GroundResultsVM.Cumulative([Row(1, 1), Row(2, 2)]));
    }
}
