using CScore.Fem.Wizards;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public sealed class FemWizardPreferencesTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_wiz_{Guid.NewGuid():N}", "wizards.json");
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_path)!, true); } catch (IOException) { } }

    [Fact]
    public void SaveLoad_RoundTrip_AndBrokenFileIsEmpty()
    {
        Assert.Null(FemWizardPreferences.Load(_path).Beam);
        var prefs = new FemWizardPreferences { Beam = new BeamWizardParams { Spans = [4, 5], ConsoleLeft = 1 } };
        Assert.True(prefs.Save(_path));
        var back = FemWizardPreferences.Load(_path).Beam!;
        Assert.Equal([4.0, 5], back.Spans);
        Assert.Equal(1, back.ConsoleLeft);

        File.WriteAllText(_path, """{ "beam": { "spans": [3], "removedField": 1 } }""");
        Assert.Equal([3.0], FemWizardPreferences.Load(_path).Beam!.Spans);   // лишнее поле не мешает
        File.WriteAllText(_path, "{ broken");
        Assert.Null(FemWizardPreferences.Load(_path).Beam);
    }

    [Fact]
    public void Update_KeepsOtherWizards()
    {
        Assert.True(FemWizardPreferences.Update(x => x.Beam = new BeamWizardParams { Spans = [4] }, _path));
        Assert.True(FemWizardPreferences.Update(x => x.Frame = new FrameWizardParams { Storeys = [3, 3] }, _path));
        var back = FemWizardPreferences.Load(_path);
        Assert.Equal([4.0], back.Beam!.Spans);
        Assert.Equal([3.0, 3], back.Frame!.Storeys);
    }

    [Fact]
    public void OldPlateSection_IsDropped_OtherWizardsRead()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, """{ "beam": { "spans": [5] }, "plate": { "a": 6, "b": 6, "edges": ["pinned"] } }""");
        var back = FemWizardPreferences.Load(_path);
        Assert.Null(back.Plate);
        Assert.Equal([5.0], back.Beam!.Spans);
        File.WriteAllText(_path, """{ "beam": { "spans": "сломано" }, "plate": { "contour": { "hull": [[0,0],[3,0],[3,3]] } } }""");
        back = FemWizardPreferences.Load(_path);
        Assert.Null(back.Beam);                                   // битый раздел — только он
        Assert.Equal(3, back.Plate!.Contour.Hull.Count);
    }

    [Fact]
    public void Update_Truss_KeepsBeam()
    {
        Assert.True(FemWizardPreferences.Update(x => x.Beam = OpenCS.Services.FemWizardDefaults.Beam(), _path));
        Assert.True(FemWizardPreferences.Update(x => x.Truss = OpenCS.Services.FemWizardDefaults.Truss(), _path));
        var back = FemWizardPreferences.Load(_path);
        Assert.NotNull(back.Beam);
        Assert.Equal(12, back.Truss!.Span);
    }
}
