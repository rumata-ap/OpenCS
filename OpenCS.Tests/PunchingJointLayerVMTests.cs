using System.Globalization;
using CScore.Fem;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

public sealed class PunchingJointLayerVMTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs-pjlayer-{Guid.NewGuid():N}.db");

    // Выбор режима запоминается на сеанс (статически) — каждый тест начинает с умолчаний.
    public PunchingJointLayerVMTests() => PunchingJointLayerVM.ResetSession();

    /// <summary>Флажок «Подписи значений» общий с 3D-видом (Fem3DVM.ShowValueLabels): новый слой берёт выбор сеанса.</summary>
    [Fact]
    public void SessionShowValues_SharedWithNewLayer()
    {
        PunchingJointLayerVM.SessionShowValues = false;
        Assert.False(new PunchingJointLayerVM(() => PunchingJointGlyphSet.Empty).ShowValues);
    }

    public void Dispose()
    {
        PunchingJointLayerVM.ResetSession();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { if (File.Exists(_path)) File.Delete(_path); } catch (IOException) { }
    }

    /// <summary>Тело в STA-потоке (кисти WPF) с русской культурой (десятичная запятая подписей).</summary>
    static void OnSta(Action body)
    {
        Exception? error = null;
        var thread = StaThread.New(() =>
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            try { body(); } catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    /// <param name="asw">Требуемая Asw/sw, см²/м (режим «Требуемая поперечная арматура»).</param>
    static PunchingJointGlyph Glyph(int id, double? util, double? asw, string? gov = "closed") => new(id, $"У{id}",
        [new(PunchingGlyphLineKind.Support, [new(0, 0, 0), new(1, 0, 0)]),
         new(PunchingGlyphLineKind.Contour, [new(0, 0, 0), new(2, 0, 0)], "closed"),
         new(PunchingGlyphLineKind.Contour, [new(0, 0, 0), new(3, 0, 0)], "open_edge_0")],
        new(0, 0, 0), new(util, gov, asw, gov, util is null && asw is null ? 0 : 1, asw));

    static PunchingJointGlyphSet Set(params PunchingJointGlyph[] g) => new(g, g.Length + 3, 2, 1, 0);

    [Fact]
    public void DefaultMode_ContoursWhenJointsShown_HiddenOtherwise()
    {
        OnSta(() =>
        {
            Assert.Equal(PunchingJointDisplayMode.Contours, new PunchingJointLayerVM(() => Set(Glyph(1, null, null))).Mode);
            Assert.Equal(PunchingJointDisplayMode.Hidden, new PunchingJointLayerVM(() => PunchingJointGlyphSet.Empty).Mode);
            Assert.False(new PunchingJointLayerVM(() => PunchingJointGlyphSet.Empty).HasJoints);
        });
    }

    [Fact]
    public void ShowAll_ReturnsLastShownMode()
    {
        OnSta(() =>
        {
            var vm = new PunchingJointLayerVM(() => Set(Glyph(1, 0.5, 0)));
            vm.Mode = PunchingJointDisplayMode.Qsw;
            vm.SetShown(false);
            Assert.Equal(PunchingJointDisplayMode.Hidden, vm.Mode);
            vm.SetShown(true);
            Assert.Equal(PunchingJointDisplayMode.Qsw, vm.Mode);
            vm.Mode = PunchingJointDisplayMode.Hidden;
            vm.SetShown(true);
            Assert.Equal(PunchingJointDisplayMode.Qsw, vm.Mode);
            Assert.True(vm.ModeQsw);
        });
    }

    [Fact]
    public void ModeAndValues_SurviveReopeningView_WithoutGlyphsDoesNot()
    {
        OnSta(() =>
        {
            var first = new PunchingJointLayerVM(() => Set(Glyph(1, 0.5, 0)));
            first.Mode = PunchingJointDisplayMode.Utilization;
            first.ShowValues = false;
            first.Disable();                                   // страница КонЭ — выбор сеанса не трогает
            var reopened = new PunchingJointLayerVM(() => Set(Glyph(1, 0.5, 0)));
            Assert.Equal(PunchingJointDisplayMode.Utilization, reopened.Mode);
            Assert.False(reopened.ShowValues);
            reopened.SetShown(false);
            reopened.SetShown(true);
            Assert.Equal(PunchingJointDisplayMode.Utilization, reopened.Mode);
        });
    }

    [Fact]
    public void Utilization_ColorsGoverningVariant_LegendCountsJoints()
    {
        OnSta(() =>
        {
            var a = Glyph(1, 0.5, 0); var b = Glyph(2, 1.3, 200); var none = Glyph(3, null, null);
            var vm = new PunchingJointLayerVM(() => Set(a, b, none)) { Mode = PunchingJointDisplayMode.Utilization };
            Assert.True(vm.IsEmphasized(b, b.Lines[1]));
            Assert.False(vm.IsEmphasized(b, b.Lines[2]));
            Assert.NotEqual(vm.LineColor(b, b.Lines[1]), vm.LineColor(a, a.Lines[1]));
            Assert.Equal(PunchingJointLayerVM.NeutralColor, vm.LineColor(a, a.Lines[0]));
            Assert.Equal(PunchingJointLayerVM.NoDataColor, vm.LineColor(none, none.Lines[1]));
            Assert.Equal(3, vm.Legend.Sum(i => i.Count));
            Assert.Contains(vm.Legend, i => i.Label == Loc.S("Fem3DPunchingNoData") && i.Count == 1);
            Assert.Equal("> 2", vm.Legend.Last(i => i.Label != Loc.S("Fem3DPunchingNoData")).Label);
            Assert.Equal("0,5", vm.Label(a).Split('\n')[0]);
            vm.ShowValues = false;
            Assert.Equal("У1", vm.Label(a));
        });
    }

    [Fact]
    public void Qsw_ZeroInfinityAndNoData()
    {
        OnSta(() =>
        {
            var zero = Glyph(1, 0.5, 0); var inf = Glyph(2, double.PositiveInfinity, double.PositiveInfinity); var q = Glyph(3, 1.2, 125);
            var vm = new PunchingJointLayerVM(() => Set(zero, inf, q)) { Mode = PunchingJointDisplayMode.Qsw };
            Assert.Equal(PlateRebarMosaicVM.FailureColor, vm.LineColor(inf, inf.Lines[1]));
            Assert.Equal(PunchingJointLayerVM.ZeroBandColor, vm.LineColor(zero, zero.Lines[1]));
            Assert.StartsWith("∞", vm.Label(inf));
            Assert.Contains(vm.Legend, i => i.Label == Loc.S("Fem3DPunchingQswNotRequired") && i.Count == 1);
            Assert.Contains(vm.Legend, i => i.Label == Loc.S("Fem3DPunchingQswNotEnsured") && i.Count == 1);
            Assert.StartsWith(string.Format(Loc.S("Fem3DPunchingQswLabel"), "125"), vm.Label(q));
        });
    }

    [Fact]
    public void MenuTip_ListsSkippedReasons()
    {
        OnSta(() =>
        {
            var vm = new PunchingJointLayerVM(() => Set(Glyph(1, null, null)));
            Assert.Contains(string.Format(Loc.S("Fem3DPunchingSkippedNoPosition"), 2), vm.MenuTip);
            Assert.Contains(string.Format(Loc.S("Fem3DPunchingSkippedLost"), 1), vm.MenuTip);
            Assert.DoesNotContain(string.Format(Loc.S("Fem3DPunchingSkippedGeometry"), 0), vm.MenuTip);
        });
    }

    [Fact]
    public void Fem3DVM_HideAllAndWithoutGlyphs_TurnLayerOff_ShowAllReturnsMode()
    {
        OnSta(() =>
        {
            using var db = new DatabaseService(_path);
            var vm = new Fem3DVM(new FemSchema { Id = 1 }, db);
            vm.PunchingJoints.Mode = PunchingJointDisplayMode.Utilization;
            vm.SetAllGlyphs(false);
            Assert.Equal(PunchingJointDisplayMode.Hidden, vm.PunchingJoints.Mode);
            vm.SetAllGlyphs(true);
            Assert.Equal(PunchingJointDisplayMode.Utilization, vm.PunchingJoints.Mode);
            var page = new Fem3DVM(new FemSchema { Id = 1 }, db).WithoutGlyphs();
            Assert.Equal(PunchingJointDisplayMode.Hidden, page.PunchingJoints.Mode);
        });
    }
}
