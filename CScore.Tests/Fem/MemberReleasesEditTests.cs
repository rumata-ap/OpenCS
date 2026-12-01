using CScore.Fem;
using CScore.Fem.Editing;
using Xunit;

namespace CScore.Tests.Fem;

/// <summary>Сводка шарниров концов для набора КонЭ (окно «Шарниры концов…») и правка с неопределёнными битами.</summary>
public sealed class MemberReleasesEditTests
{
    static FemMember Bar(string tag, int? ri = null, int? rj = null) =>
        new() { ElemTag = tag, ElemType = "beam", NodeIdsJson = "[1,2]", ReleaseI = ri, ReleaseJ = rj };

    static FemSchemaEditSession Session(params FemMember[] members)
    {
        var s = new FemSchemaEditSession(new FemSchema { Tag = "S" });
        s.Members.AddRange(members);
        return s;
    }

    [Fact]
    public void Of_CommonAndMixedBits()
    {
        var sum = MemberReleasesSummary.Of([Bar("1", 0b110000), Bar("2", 0b010000)]);
        Assert.Null(sum.I[5]);           // Mz — у одного есть, у другого нет
        Assert.Equal(true, sum.I[4]);    // My — у обоих
        Assert.Equal(false, sum.I[0]);   // N — ни у кого
        Assert.All(sum.J, b => Assert.Equal(false, b));
    }

    [Fact]
    public void BuildCommand_SetsDefinedBitsKeepsUndefined_UndoRestores()
    {
        var a = Bar("1", 0b110000);
        var b = Bar("2", 0b010000);
        var session = Session(a, b);
        bool?[] i = [false, false, false, false, null, false]; // My — не трогать, Mz — снять
        bool?[] j = [false, false, false, false, true, true];  // шарнир на J
        var cmd = MemberReleasesSummary.BuildCommand([a, b], i, j)!;

        session.Execute(cmd);
        Assert.Equal(0b010000, a.ReleaseI);
        Assert.Equal(0b010000, b.ReleaseI);
        Assert.Equal(0b110000, a.ReleaseJ);
        Assert.Equal(0b110000, b.ReleaseJ);

        session.Undo();
        Assert.Equal(0b110000, a.ReleaseI);
        Assert.Null(a.ReleaseJ);
        Assert.Equal(0b010000, b.ReleaseI);
    }

    [Fact]
    public void BuildCommand_AllCleared_StoresNull_NoChange_ReturnsNull()
    {
        bool?[] none = [false, false, false, false, false, false];
        Assert.Null(MemberReleasesSummary.BuildCommand([Bar("2")], none, none));

        var a = Bar("1", 0b110000);
        var session = Session(a);
        session.Execute(MemberReleasesSummary.BuildCommand([a], none, none)!);
        Assert.Null(a.ReleaseI);
        Assert.False(a.HasReleases);
    }
}
