using System.Windows.Media.Media3D;
using CScore.Fem;
using CSlimit.Frames;
using OpenCS.Services.Limit;
using OpenCS.Utilites;
using OpenCS.ViewModels.FemResult;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Слой результата стержневого МПР: деформированные ломаные КЭ (амплитуда 5 % габарита),
/// точки шарниров на деформированной схеме, масштаб деформации ползунком, анимация по умолчанию.</summary>
[Collection("Loc language")]
public sealed class FrameLimitResultLayerTests
{
    public FrameLimitResultLayerTests() => Loc.SetLanguage("ru-RU");

    static FemFrameLimitSummary Summary(bool deformed = true) => new("fp", 1, 2,
        [new FemFrameLimitHinge("E1", "B1", 2, new(2, 0, 0), 0, 0.2, 0, new(0, -0.4, 0))], [], [],
        deformed
            ? [new FemFrameLimitDeformedElement("E1",
                [new(new(0, 0, 0), default), new(new(2, 0, 0), new(0, -0.4, 0)), new(new(4, 0, 0), default)])]
            : null);

    [Fact]
    public void DeformedPoints_ScaledToFivePercentOfExtent()
    {
        var layer = new FrameLimitResultLayer(new FemAnalysis { Tag = "МПР" }, Summary());

        Assert.True(layer.HasDeformation);
        Assert.True(layer.Animate);
        Assert.Equal(100, layer.DeformScalePercent);
        var full = layer.DeformedPoints(1);
        Assert.Equal(4, full.Count); // две пары точек на три станции
        Assert.Equal(-0.2, full[1].Y, 9); // 0,4 перемещения × масштаб 0,05·4/0,4
        Assert.Equal(-0.1, layer.DeformedPoints(0.5)[1].Y, 9);
        Assert.Equal(layer.Hinges[0].Point, layer.DeformedPoints(0)[1]);
        Assert.Equal(new Point3D(2, -0.2, 0), layer.HingePoints(1)[0]);
    }

    [Fact]
    public void DeformScalePercent_ScalesStaticAndAnimatedDeformation()
    {
        var layer = new FrameLimitResultLayer(new FemAnalysis { Tag = "МПР" }, Summary());

        layer.DeformScalePercent = 200;
        Assert.Equal(-0.4, layer.DeformedPoints(1)[1].Y, 9);
        Assert.Equal(-0.2, layer.DeformedPoints(0.5)[1].Y, 9);
        layer.DeformScalePercent = 0;
        Assert.Equal(0, layer.DeformedPoints(1)[1].Y, 9);
    }

    [Fact]
    public void WithoutDeformedData_NoDeformationButHingesRemain()
    {
        var layer = new FrameLimitResultLayer(new FemAnalysis { Tag = "МПР" }, Summary(deformed: false));

        Assert.False(layer.HasDeformation);
        Assert.Empty(layer.DeformedPoints(1));
        Assert.Single(layer.Hinges);
        Assert.Equal(new Point3D(2, 0, 0), layer.HingePoints(1)[0]);
    }
}
