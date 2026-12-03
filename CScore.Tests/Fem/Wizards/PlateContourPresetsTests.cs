using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class PlateContourPresetsTests
{
    [Fact]
    public void Rect_counterclockwise_from_origin()
    {
        var c = PlateContourPresets.Build(new PlateContourPreset { Kind = PlateContourPresetKind.Rect, A = 6, B = 4 }, 0.25);
        Assert.Equal(new[] { new[] { 0.0, 0 }, [6, 0], [6, 4], [0, 4] }, c.Hull);
        Assert.Empty(c.Holes);
        Assert.Equal(PlateContourPresetKind.Rect, c.Preset!.Kind);
    }

    [Fact]
    public void LShape_cuts_top_right_corner()
    {
        var c = PlateContourPresets.Build(new PlateContourPreset { Kind = PlateContourPresetKind.LShape, A = 6, B = 6, C = 2, D = 3 }, 0.25);
        Assert.Equal(new[] { new[] { 0.0, 0 }, [6, 0], [6, 3], [4, 3], [4, 6], [0, 6] }, c.Hull);
    }

    [Fact]
    public void UShape_opening_in_middle_of_top_side()
    {
        var c = PlateContourPresets.Build(new PlateContourPreset { Kind = PlateContourPresetKind.UShape, A = 9, B = 6, C = 3, D = 2 }, 0.25);
        Assert.Equal(new[] { new[] { 0.0, 0 }, [9, 0], [9, 6], [6, 6], [6, 4], [3, 4], [3, 6], [0, 6] }, c.Hull);
    }

    [Fact]
    public void Circle_auto_sides_keep_chord_near_mesh_step()
    {
        var c = PlateContourPresets.Build(new PlateContourPreset { Kind = PlateContourPresetKind.Circle, A = 6 }, 0.25);
        // хорда ≤ шага: N = ceil(π·D / шаг), не меньше 16
        Assert.Equal(76, c.Hull.Count);
        Assert.All(c.Hull, v => Assert.Equal(3, Math.Sqrt((v[0] - 3) * (v[0] - 3) + (v[1] - 3) * (v[1] - 3)), 9));
    }

    [Fact]
    public void Polygon_regular_n_sides_inscribed()
    {
        var c = PlateContourPresets.Build(new PlateContourPreset { Kind = PlateContourPresetKind.Polygon, A = 6, N = 6 }, 0.25);
        Assert.Equal(6, c.Hull.Count);
    }

    [Theory]
    [InlineData(PlateContourPresetKind.LShape, 6, 6, 6, 3)]   // вырез во всю ширину
    [InlineData(PlateContourPresetKind.UShape, 9, 6, 3, 6)]   // проём во всю высоту
    public void Degenerate_cut_throws(PlateContourPresetKind kind, double a, double b, double c, double d) =>
        Assert.Throws<ArgumentException>(() => PlateContourPresets.Build(new PlateContourPreset { Kind = kind, A = a, B = b, C = c, D = d }, 0.25));

    [Fact]
    public void RectSides_bottom_right_top_left()
    {
        var s = PlateContourPresets.RectSides(6, 4, PlateEdgeSupport.Fixed, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned);
        Assert.Equal(4, s.Count);
        Assert.Equal((0.0, 0.0, 6.0, 0.0, PlateEdgeSupport.Fixed), (s[0].X1, s[0].Y1, s[0].X2, s[0].Y2, s[0].Support));
        Assert.Equal((0.0, 4.0, 0.0, 0.0, PlateEdgeSupport.Pinned), (s[3].X1, s[3].Y1, s[3].X2, s[3].Y2, s[3].Support));
    }
}
