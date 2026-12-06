using CScore.Fem;
using CScore.Planar;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Состав типа ГУ текстом («Узлы №» RFEM): диапазоны узлов, грани «КонЭ/сторона» и «КонЭ/о1/сторона».</summary>
[Collection("Loc language")]
public sealed class FemBoundaryObjectListTests
{
    [Fact]
    public void FormatTags_CollapsesRuns_KeepsPairs_AppendsNonNumeric()
    {
        Assert.Equal("1-4 7 8 12 A", FemBoundaryObjectList.FormatTags(["8", "A", "3", "1", "2", "4", "12", "7", "3"]));
        Assert.Equal("", FemBoundaryObjectList.FormatTags([]));
    }

    [Fact]
    public void ParseTags_ExpandsRanges_AnySeparators_RoundTrip()
    {
        var tags = FemBoundaryObjectList.ParseTags(" 1-3, 7;A\n 2 ", out var error);
        Assert.Null(error);
        Assert.Equal(["1", "2", "3", "7", "A"], tags!);
        Assert.Equal("1-3 7 A", FemBoundaryObjectList.FormatTags(tags!));
    }

    [Theory]
    [InlineData("5-2")]
    [InlineData("1-x")]
    public void ParseTags_BadRange_IsError(string text)
    {
        Assert.Null(FemBoundaryObjectList.ParseTags(text, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Edges_OuterAndHole_RoundTrip_SortedByMember()
    {
        FemPlateEdgeKey outer = new("12", BoundaryLoop.Outer, 0, 2), hole = new("12", BoundaryLoop.Hole, 0, 1), other = new("3", BoundaryLoop.Outer, 0, 0);
        string text = FemBoundaryObjectList.FormatEdges([hole, outer, other]);
        Assert.Equal("3/1 12/3 12/о1/2", text);
        Assert.Equal([other, outer, hole], FemBoundaryObjectList.ParseEdges(text, out _)!);
        // Латинская «o» в номере отверстия — то же.
        Assert.Equal([hole], FemBoundaryObjectList.ParseEdges("12/o1/2", out _)!);
    }

    [Fact]
    public void Edges_InnerLine_RoundTrip()
    {
        FemPlateEdgeKey line = new("P1", BoundaryLoop.Inner, 1, 0), outer = new("P1", BoundaryLoop.Outer, 0, 0);
        try
        {
            OpenCS.Utilites.Loc.SetLanguage(OpenCS.Utilites.Loc.Russian);
            string text = FemBoundaryObjectList.FormatEdges([line, outer]);
            Assert.Equal("P1/1 P1/л2/1", text);
            Assert.Equal([outer, line], FemBoundaryObjectList.ParseEdges(text, out _)!);
            Assert.Equal([line], FemBoundaryObjectList.ParseEdges("P1/l2/1", out _)!);
            OpenCS.Utilites.Loc.SetLanguage(OpenCS.Utilites.Loc.English);
            Assert.Equal("P1/l2/1", FemBoundaryObjectList.FormatEdges([line]));
        }
        finally { OpenCS.Utilites.Loc.SetLanguage(null); }
    }

    /// <summary>В английском интерфейсе отверстие — латинская «h1», а не кириллическая «о1»; разбор возвращает ту же грань.</summary>
    [Fact]
    public void Edges_Hole_EnglishLatinPrefix()
    {
        FemPlateEdgeKey hole = new("12", BoundaryLoop.Hole, 1, 0);
        try
        {
            OpenCS.Utilites.Loc.SetLanguage(OpenCS.Utilites.Loc.English);
            string text = FemBoundaryObjectList.FormatEdges([hole]);
            Assert.Equal("12/h2/1", text);
            Assert.Equal([hole], FemBoundaryObjectList.ParseEdges(text, out _)!);
            OpenCS.Utilites.Loc.SetLanguage(OpenCS.Utilites.Loc.Russian);
            Assert.Equal("12/о2/1", FemBoundaryObjectList.FormatEdges([hole]));
        }
        finally { OpenCS.Utilites.Loc.SetLanguage(null); }
    }

    [Theory]
    [InlineData("12")]
    [InlineData("12/0")]
    [InlineData("12/x1/2")]
    [InlineData("/2")]
    public void ParseEdges_Bad_IsError(string text)
    {
        Assert.Null(FemBoundaryObjectList.ParseEdges(text, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }
}
