using OpenCS.Tasks;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Вид опоры узла продавливания для значка дерева (правило пилона — как в ядре: cmax > 2·cmin + h0).</summary>
public class PunchingJointIconKindTests
{
    static PunchingJointGeometry G(string shape = "rectangle", double bx = 0.4, double by = 0.4, string wall = "none", bool capital = false) => new()
    {
        Area = new PunchingAreaParams { Shape = shape, Bx = bx, By = by },
        Wall = new PunchingWallParams { Kind = wall },
        Capital = new PunchingCapitalParams { Enabled = capital },
        Slab = new PunchingSlabParams { H = 0.2, Ax = 0.035, Ay = 0.045 },
    };

    [Fact]
    public void Вид_опоры()
    {
        Assert.Equal("column", PunchingJointItem.KindOf(G()));
        Assert.Equal("capital", PunchingJointItem.KindOf(G(capital: true)));
        Assert.Equal("round", PunchingJointItem.KindOf(G("circle")));
        Assert.Equal("round", PunchingJointItem.KindOf(G("ring")));
        Assert.Equal("polygon", PunchingJointItem.KindOf(G("polygon")));
        Assert.Equal("pylon", PunchingJointItem.KindOf(G(bx: 0.4, by: 1.4)));      // 1,4 > 2·0,4 + 0,16
        Assert.Equal("column", PunchingJointItem.KindOf(G(bx: 0.4, by: 0.9)));     // 0,9 < 0,96
        Assert.Equal("end", PunchingJointItem.KindOf(G(wall: "end")));
        Assert.Equal("end", PunchingJointItem.KindOf(G(wall: "hanging")));
        Assert.Equal("corner", PunchingJointItem.KindOf(G(wall: "corner")));
    }
}
