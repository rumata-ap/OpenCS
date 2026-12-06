using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

/// <summary>Раскладка осей стен по плите: куски внутри, по кромке, пропуски; точки разрыва контура.</summary>
public sealed class PlateWallLayoutTests
{
    /// <summary>Плита 6 × 6 с отверстием (2..3) × (2..3).</summary>
    static PlateContourParams Slab() => new()
    {
        Hull = [[0, 0], [6, 0], [6, 6], [0, 6]],
        Holes = [[[2, 2], [3, 2], [3, 3], [2, 3]]],
    };

    static (List<PlateWallPiece> Pieces, List<PlateWallSkip> Skipped) Layout(params double[][] line) =>
        PlateWallLayout.Pieces(Slab(), [new PlateWallGroupParams { Lines = [new() { Points = [.. line] }] }]);

    static void Piece(PlateWallPiece p, double x1, double y1, double x2, double y2, PlateWallPlace place, int loop = -1)
    {
        Assert.Equal((x1, y1, x2, y2, place, loop), (p.X1, p.Y1, p.X2, p.Y2, p.Place, p.Loop));
    }

    [Fact]
    public void Inside_whole()
    {
        var (pieces, skipped) = Layout([1, 1], [5, 1]);
        Piece(Assert.Single(pieces), 1, 1, 5, 1, PlateWallPlace.Inner);
        Assert.Empty(skipped);
    }

    [Fact]
    public void Crossing_hull_clipped_outside_skipped()
    {
        var (pieces, skipped) = Layout([-1, 4], [7, 4]);
        Piece(Assert.Single(pieces), 0, 4, 6, 4, PlateWallPlace.Inner);
        Assert.Equal(2, skipped.Count);
        Assert.All(skipped, s => Assert.Equal("outside", s.Reason));
    }

    [Fact]
    public void Crossing_hole_two_pieces_and_hole_skip()
    {
        var (pieces, skipped) = Layout([1, 2.5], [5, 2.5]);
        Assert.Equal(2, pieces.Count);
        Piece(pieces[0], 1, 2.5, 2, 2.5, PlateWallPlace.Inner);
        Piece(pieces[1], 3, 2.5, 5, 2.5, PlateWallPlace.Inner);
        Assert.Equal("hole", Assert.Single(skipped).Reason);
    }

    [Fact]
    public void Along_hull_side_is_boundary()
    {
        var (pieces, _) = Layout([0, 1], [0, 5]);
        Piece(Assert.Single(pieces), 0, 1, 0, 5, PlateWallPlace.Boundary);
    }

    [Fact]
    public void Along_hole_side_is_boundary_of_hole()
    {
        var (pieces, _) = Layout([2, 1], [2, 4]);
        Assert.Equal(3, pieces.Count);
        Piece(pieces[0], 2, 1, 2, 2, PlateWallPlace.Inner);
        Piece(pieces[1], 2, 2, 2, 3, PlateWallPlace.Boundary, 0);
        Piece(pieces[2], 2, 3, 2, 4, PlateWallPlace.Inner);
    }

    [Fact]
    public void Partly_along_side_partly_outside()
    {
        var (pieces, skipped) = Layout([-1, 0], [3, 0]);
        Piece(Assert.Single(pieces), 0, 0, 3, 0, PlateWallPlace.Boundary);
        Assert.Equal("outside", Assert.Single(skipped).Reason);
    }

    [Fact]
    public void Polyline_segments_numbered()
    {
        var (pieces, _) = Layout([1, 1], [5, 1], [5, 5]);
        Assert.Equal([0, 1], pieces.Select(p => p.Segment));
    }

    [Fact]
    public void From_side_to_side_inner_with_ends_on_hull()
    {
        var (pieces, skipped) = Layout([4, 0], [4, 6]);
        Piece(Assert.Single(pieces), 4, 0, 4, 6, PlateWallPlace.Inner);
        Assert.Empty(skipped);
    }

    [Fact]
    public void WithBreaks_inserts_points_on_sides_only()
    {
        var c = PlateWallLayout.WithBreaks(Slab(), [(0, 3), (0, 0), (1, 1), (2.5, 3)]);
        Assert.Equal(5, c.Hull.Count);
        Assert.Equal([0.0, 3.0], c.Hull[4]);
        Assert.Equal(5, c.Holes[0].Count);
        Assert.Equal(4, Slab().Hull.Count);
    }
}
