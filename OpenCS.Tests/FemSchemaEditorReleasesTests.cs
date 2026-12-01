using CScore.Fem;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Шарниры концов КонЭ в редакторе схемы: правка одной отменой и разбиение стержня пополам.</summary>
[Collection("FEM schema editor VM")]
public sealed class FemSchemaEditorReleasesTests(FemSchemaEditorVMFixture fixture)
{
    FemSchemaEditorVM Editor()
    {
        var editor = new FemSchemaEditorVM(new FemSchema { Id = 0, Tag = "Р" }, fixture.App);
        editor.Session.Nodes.Add(new FemNode { NodeTag = "1", X = 0 });
        editor.Session.Nodes.Add(new FemNode { NodeTag = "2", X = 6 });
        editor.Session.Members.Add(new FemMember { ElemTag = "1", ElemType = "beam", NodeIdsJson = "[1,2]", RotationDeg = 15, TargetMeshLengthM = 0.5 });
        return editor;
    }

    [Fact]
    public void SetMembersReleases_OneUndo()
    {
        var vm = Editor();
        bool?[] hinge = [false, false, false, false, true, true];
        vm.SetMembersReleases(["1"], hinge, hinge);
        var m = vm.Session.Members.Single();
        Assert.Equal(0b110000, m.ReleaseI);
        Assert.Equal(0b110000, m.ReleaseJ);

        vm.Session.Undo();
        Assert.False(m.HasReleases);
    }

    [Fact]
    public void Split_KeepsOuterEndReleasesAndProperties()
    {
        var vm = Editor();
        var m = vm.Session.Members.Single();
        m.ReleaseI = 0b110000;
        m.ReleaseJ = 0b111000;

        vm.SplitMemberByTag("1");

        var parts = vm.Session.Members.OrderBy(x => x.NodeIdsJson.StartsWith("[1,") ? 0 : 1).ToList();
        Assert.Equal(2, parts.Count);
        Assert.Equal(0b110000, parts[0].ReleaseI);
        Assert.Null(parts[0].ReleaseJ);
        Assert.Null(parts[1].ReleaseI);
        Assert.Equal(0b111000, parts[1].ReleaseJ);
        Assert.All(parts, p => { Assert.Equal(15, p.RotationDeg); Assert.Equal(0.5, p.TargetMeshLengthM); });
    }
}
