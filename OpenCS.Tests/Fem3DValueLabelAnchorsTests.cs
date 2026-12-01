using System.Windows.Media.Media3D;
using CScore.Fem;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Якоря подписей мозаики: центр пластины по узлам, стержень — оба конца.</summary>
public class Fem3DValueLabelAnchorsTests
{
    [Fact]
    public void ShellCenter_AndBarEnds()
    {
        var nodes = new Dictionary<string, Point3D>
        {
            ["1"] = new(0, 0, 0), ["2"] = new(2, 0, 0), ["3"] = new(2, 2, 0), ["4"] = new(0, 2, 0), ["5"] = new(0, 0, 3),
        };
        var shell = new FemMember { ElemTag = " 7 ", ElemType = "shell", NodeIdsJson = "[1,2,4,3]" };
        var bar = new FemMember { ElemTag = "8", ElemType = "beam", NodeIdsJson = "[1,5]" };

        var anchors = Fem3DVM.BuildLabelAnchors(nodes, [shell], [bar]);

        var s = anchors.Single(a => a.Tag == "7");
        Assert.Equal(new Point3D(1, 1, 0), s.Point);
        Assert.Null(s.BarEnd);
        var b = anchors.Single(a => a.Tag == "8");
        Assert.Equal(new Point3D(0, 0, 0), b.Point);
        Assert.Equal(new Point3D(0, 0, 3), b.BarEnd);
    }

    [Fact]
    public void MissingNode_Skipped()
    {
        var nodes = new Dictionary<string, Point3D> { ["1"] = new(0, 0, 0) };
        var shell = new FemMember { ElemTag = "7", ElemType = "shell", NodeIdsJson = "[1,2,3]" };
        var bar = new FemMember { ElemTag = "8", ElemType = "beam", NodeIdsJson = "[1,9]" };
        Assert.Empty(Fem3DVM.BuildLabelAnchors(nodes, [shell], [bar]));
    }
}
