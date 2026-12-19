using CSground.Domain;
using Xunit;

namespace CSground.Tests;

public class PileGridGeneratorTests
{
    [Fact]
    public void Generate_2x3CenteredAndRotated90_ProducesExpectedCoordinates()
    {
        var tpl = new GroundPile { PileType = GroundPileType.Driven, SizeA = 0.3, SizeB = 0.3, LengthM = 12.0 };
        var piles = PileGridGenerator.Generate(10.0, 20.0, countX: 2, countY: 3, spacingX: 1.0, spacingY: 2.0, angleDeg: 90.0, tpl);
        Assert.Equal(6, piles.Count);
        Assert.Equal(10.0, piles.Average(p => p.X), 6);
        Assert.Equal(20.0, piles.Average(p => p.Y), 6);
        // После поворота на 90° разброс по X равен (3-1)*2 = 4 м, по Y равен (2-1)*1 = 1 м.
        Assert.Equal(4.0, piles.Max(p => p.X) - piles.Min(p => p.X), 6);
        Assert.Equal(1.0, piles.Max(p => p.Y) - piles.Min(p => p.Y), 6);
    }
}
