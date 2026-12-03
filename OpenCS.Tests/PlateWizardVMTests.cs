using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Модель мастера плиты в окне: параметры туда и обратно, «все кромки», колонны, ошибки по полям, эскиз плана.</summary>
[Collection("Loc language")]
public sealed class PlateWizardVMTests : IDisposable
{
    public PlateWizardVMTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    static PlateWizardVM New(PlateWizardParams? p = null, Func<PlateWizardParams, IEnumerable<FieldError>>? check = null)
    {
        var vm = new PlateWizardVM(["П-1"], CScore.Combinations.Sp20GammaDefaults.Standard, check);
        vm.Load(p ?? FemWizardDefaults.Plate());
        return vm;
    }

    [Fact]
    public void LoadToParams_RoundTrip()
    {
        var p = FemWizardDefaults.Plate();
        p.MeshStepM = 0.3;
        p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = 7.2, B = 4.8 }, 0.3);
        p.Plate = new() { Kind = FemWizardPlateKind.Existing, Tag = "П-1" };
        p.Sides = PlateContourPresets.RectSides(7.2, 4.8, PlateEdgeSupport.Fixed, PlateEdgeSupport.Pinned, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned);
        p.Columns = new() { CountX = 3, CountY = 1, StepX = 2.4, X0 = 1.2, Y0 = 2.4, Support = PlateColumnSupport.Fixed };
        p.LoadCases[1].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 3, Y = 2, F = 15 });
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(New(p).ToParams()));
        Assert.Equal(FemWizardJson.Write(FemWizardDefaults.Plate()), FemWizardJson.Write(New().ToParams()));
    }

    [Fact]
    public void AllSides_SetsAll_AndShowsNullWhenMixed()
    {
        var vm = New();
        Assert.Equal(4, vm.Sides.Count);
        Assert.Equal(PlateEdgeSupport.Pinned, vm.AllSides);
        vm.AllSides = PlateEdgeSupport.Fixed;
        Assert.All(vm.Sides, s => Assert.Equal(PlateEdgeSupport.Fixed, s.Support));
        Assert.Equal(4, vm.Sketch!.Items.OfType<SketchEdgeSupport>().Count(e => e.Kind == SketchPlanSupport.Fixed));
        vm.Sides[2].Support = PlateEdgeSupport.Free;
        Assert.Null(vm.AllSides);
        Assert.Equal(3, vm.Sketch!.Items.OfType<SketchEdgeSupport>().Count(e => e.Kind != SketchPlanSupport.Free));
    }

    [Fact]
    public void Mechanism_ErrorUnderSides_SketchStale_ColumnsFixIt()
    {
        var vm = New();
        var sketch = vm.Sketch;
        Assert.False(vm.SketchStale);
        vm.AllSides = PlateEdgeSupport.Free;
        Assert.NotNull(vm.EdgesError);
        Assert.Same(sketch, vm.Sketch);
        Assert.True(vm.SketchStale);
        Assert.Equal("Опирание кромок", vm.PathLabel(vm.Errors[0].Path));

        vm.HasColumns = true;
        vm.StepX = 3; vm.StepY = 3; vm.X0 = 1.5; vm.Y0 = 1.5;
        Assert.Empty(vm.Errors);
        Assert.False(vm.SketchStale);
        Assert.Null(vm.EdgesError);
        Assert.Equal(4, vm.Sketch!.Items.OfType<SketchColumn>().Count());

        vm.StepX = 10;
        Assert.Contains("Колонны выходят", vm.ColumnsError);
    }

    [Fact]
    public void ChangingPreset_RebuildsVerticesAndSides()
    {
        var vm = New();
        vm.Contour.PresetKind = PlateContourPresetKind.LShape;
        vm.Contour.PresetC = 2; vm.Contour.PresetD = 3;
        Assert.True(vm.Contour.IsPresetLive);
        Assert.Equal(6, vm.Contour.Hull.Count);
        Assert.Equal(6, vm.Sides.Count);
        Assert.Equal(PlateContourPresetKind.LShape, vm.ToParams().Contour.Preset!.Kind);
        vm.Contour.PresetC = 7;                                   // вырез шире плиты — пресет не строится
        Assert.NotNull(vm.Contour.PresetError);
        Assert.Equal(6, vm.Contour.Hull.Count);
    }

    [Fact]
    public void EditingVertex_StopsPreset_KeepsSideSupportsByVertices()
    {
        var vm = New();
        vm.Sides[0].Support = PlateEdgeSupport.Fixed;            // низ (0;0)–(6;0)
        vm.Sides[1].Support = PlateEdgeSupport.Free;             // право
        vm.Contour.Hull[2].X = 7;                                 // правый верх
        Assert.False(vm.Contour.IsPresetLive);
        Assert.Null(vm.ToParams().Contour.Preset);
        Assert.Equal([PlateEdgeSupport.Fixed, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned],
            vm.Sides.Select(s => s.Support));
        Assert.Null(vm.SidesWarning);
        Assert.Equal((7.0, 6.0), (vm.ToParams().Sides[1].X2, vm.ToParams().Sides[1].Y2));
    }

    [Fact]
    public void PasteHull_FromExcelText_DecimalComma_AndLostSidesWarned()
    {
        var vm = New();
        vm.Sides[0].Support = PlateEdgeSupport.Fixed;
        Assert.True(vm.Contour.PasteHullText("0\t0\r\n6\t0\r\n3\t4,5\r\n"));
        Assert.Equal(3, vm.Contour.Hull.Count);
        Assert.Equal(4.5, vm.Contour.Hull[2].Y);
        Assert.Equal(3, vm.Sides.Count);
        Assert.Equal(PlateEdgeSupport.Fixed, vm.Sides.Single(s => s.Side.Y1 == 0 && s.Side.Y2 == 0).Support);
        Assert.NotNull(vm.SidesWarning);                          // правая и верхняя шарнирные стороны потеряны
        Assert.False(vm.Contour.PasteHullText("x\ty"));
        Assert.Equal(3, vm.Contour.Hull.Count);
        Assert.Equal([(1.0, 2.5), (3.0, 4.0)], PlateContourVM.ParseTable("1,2.5\n3,4")!);
    }

    [Fact]
    public void LostSidesWarning_ClearedByEditingSides()
    {
        // ручная проверка 03.12: замечание оставалось, когда условия сторон уже заданы заново
        var vm = New();
        vm.Contour.PresetKind = PlateContourPresetKind.LShape;
        vm.Contour.PresetC = 2; vm.Contour.PresetD = 2;
        Assert.Equal(6, vm.Sides.Count);
        vm.AllSides = PlateEdgeSupport.Pinned;
        vm.Sides[0].Support = PlateEdgeSupport.Fixed;             // условия разные — переносятся по концам
        vm.Contour.PresetKind = PlateContourPresetKind.Rect;      // 6 сторон → 4: стороны выреза пропали
        Assert.NotNull(vm.SidesWarning);
        vm.AllSides = PlateEdgeSupport.Fixed;
        Assert.Null(vm.SidesWarning);

        var one = New();                                          // правка одной стороны тоже снимает замечание
        one.Contour.PresetKind = PlateContourPresetKind.LShape;
        one.Contour.PresetC = 2; one.Contour.PresetD = 2;
        one.AllSides = PlateEdgeSupport.Pinned;
        one.Sides[0].Support = PlateEdgeSupport.Fixed;
        one.Contour.PresetKind = PlateContourPresetKind.Rect;
        Assert.NotNull(one.SidesWarning);
        one.Sides[2].Support = PlateEdgeSupport.Fixed;
        Assert.Null(one.SidesWarning);
    }

    [Fact]
    public void UniformSupport_GoesToAllNewSides_OnPresetAndDxf()
    {
        // решение пользователя 03.12: одно условие у всех сторон — на все стороны нового контура, без замечания
        var vm = New();
        vm.AllSides = PlateEdgeSupport.Pinned;
        vm.Contour.PresetKind = PlateContourPresetKind.LShape;
        vm.Contour.PresetC = 2; vm.Contour.PresetD = 2;
        Assert.Equal(6, vm.Sides.Count);
        Assert.Equal(PlateEdgeSupport.Pinned, vm.AllSides);
        Assert.Null(vm.SidesWarning);
        vm.Contour.DxfPicker = () => new PlateContourImport(
            new PlateContourParams { Hull = [[0, 0], [12, 0], [12, 6], [9, 6], [9, 9], [0, 9]] },
            new PlatePlanSourceParams { Dxf = new() { Path = "plan.dxf" } });
        vm.Contour.FromDxfCommand.Execute(null);
        Assert.Equal(6, vm.Sides.Count);
        Assert.Equal(PlateEdgeSupport.Pinned, vm.AllSides);
        Assert.Null(vm.SidesWarning);
    }

    [Fact]
    public void Holes_KeepPresetLive_AndSurvivePresetRebuild()
    {
        // ручная проверка 03.12: «Добавить» отверстие переводило пресет в «Вершины»
        var vm = New();
        vm.Contour.PresetKind = PlateContourPresetKind.LShape;
        vm.Contour.PresetC = 2; vm.Contour.PresetD = 2;
        vm.Contour.AddHoleCommand.Execute(null);
        Assert.True(vm.Contour.IsPresetLive);
        vm.Contour.Holes[0].Vertices[0].X = 2.4;                  // правка вершины отверстия — пресет остаётся
        Assert.True(vm.Contour.IsPresetLive);
        vm.Contour.PresetA = 8;                                   // перестроение пресета — отверстие на месте
        Assert.Null(vm.Contour.PresetError);
        Assert.Equal(8, vm.Contour.Hull.Max(v => v.X));
        var hole = Assert.Single(vm.Contour.Holes);
        Assert.Equal(2.4, hole.Vertices[0].X);
        var p = vm.ToParams();
        Assert.NotNull(p.Contour.Preset);
        Assert.Single(p.Contour.Holes);
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(New(p).ToParams()));
        vm.Contour.Hull[0].X = 0.5;                               // правка внешнего контура — режим «Вершины»
        Assert.False(vm.Contour.IsPresetLive);
    }

    [Fact]
    public void AddHole_OnLShape_PlacesHolesInsideSlab_NotOverEachOther()
    {
        // ручная проверка 03.12: второе отверстие по умолчанию ложилось в центр габарита — вне Г-плиты / поверх первого
        foreach (var kind in new[] { PlateContourPresetKind.LShape, PlateContourPresetKind.UShape, PlateContourPresetKind.Rect })
        {
            var vm = New();
            vm.Contour.PresetKind = kind;
            for (int i = 0; i < 3; i++) vm.Contour.AddHoleCommand.Execute(null);
            Assert.Equal(3, vm.Contour.Holes.Count);
            Assert.Null(vm.ContourError);
            Assert.Empty(vm.Errors);
        }
    }

    [Fact]
    public void CoincidentVertices_AreContourError_SketchStale()
    {
        // ручная проверка 03.12: совпадающие соседние вершины молча сливали стороны
        var vm = New();
        var sketch = vm.Sketch;
        vm.Contour.IsVertexMode = true;
        (vm.Contour.Hull[1].X, vm.Contour.Hull[1].Y) = (vm.Contour.Hull[0].X, vm.Contour.Hull[0].Y);
        Assert.NotNull(vm.ContourError);
        Assert.True(vm.SketchStale);
        Assert.Same(sketch, vm.Sketch);
    }

    [Fact]
    public void InvalidContour_SketchStale_ErrorUnderContour()
    {
        var vm = New();
        var sketch = vm.Sketch;
        vm.Contour.PasteHullText("0\t0\n6\t6\n6\t0\n0\t6");
        Assert.True(vm.SketchStale);
        Assert.Same(sketch, vm.Sketch);
        Assert.NotNull(vm.ContourError);
        Assert.Equal(Loc.S("WizardPlateContour"), vm.PathLabel("contour.hull"));
    }

    [Fact]
    public void Holes_AddShiftRotate_ToOrigin_RoundTrip()
    {
        var vm = New();
        vm.Contour.AddHoleCommand.Execute(null);
        Assert.Single(vm.Contour.Holes);
        Assert.Empty(vm.Errors);
        Assert.Single(vm.Sketch!.Items.OfType<SketchPlate>().Single().Holes);
        vm.Contour.Shift(2, 1);
        Assert.Equal((2.0, 1.0), (vm.Contour.Hull[0].X, vm.Contour.Hull[0].Y));
        Assert.Equal(PlateEdgeSupport.Pinned, vm.AllSides);       // сдвиг не меняет номера вершин — условия на месте
        vm.Contour.Rotate(90);
        Assert.Equal((8.0, 1.0), (vm.Contour.Hull[0].X, vm.Contour.Hull[0].Y));
        vm.Contour.ToOrigin();
        Assert.Equal(0.0, vm.Contour.Hull.Min(v => v.X));
        var p = vm.ToParams();
        Assert.Single(p.Contour.Holes);
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(New(p).ToParams()));
        vm.Contour.RemoveHoleCommand.Execute(null);
        Assert.Empty(vm.Contour.Holes);
    }

    [Fact]
    public void Import_FromPicker_SetsContourAndSource()
    {
        var vm = New();
        var src = new PlatePlanSourceParams { Dxf = new() { Path = "plan.dxf" } };
        vm.Contour.DxfPicker = () => new PlateContourImport(
            new PlateContourParams { Hull = [[0, 0], [9, 0], [9, 3], [0, 3]] }, src);
        vm.Contour.FromDxfCommand.Execute(null);
        Assert.False(vm.Contour.IsPresetLive);
        Assert.Same(src, vm.ToParams().Source);
        Assert.Equal(9.0, vm.Contour.Hull[1].X);
        Assert.Equal(PlateEdgeSupport.Pinned, vm.Sides[0].Support);   // низ совпал концами с прежним — шарнир не потерян
        vm.Contour.Hull[0].Y = -1;
        Assert.Null(vm.ToParams().Source);                         // правка — источник сброшен
    }

    [Fact]
    public void SelectedSide_ByNumber()
    {
        var vm = New();
        vm.SelectedSideNumber = 3;
        Assert.Same(vm.Sides[2], vm.SelectedSide);
        vm.SelectedSideNumber = 0;
        Assert.Null(vm.SelectedSide);
    }


    [Fact]
    public void PlateCheck_OnlyOnTriggers_AndErrorUnderField()
    {
        int calls = 0;
        var vm = New(check: p =>
        {
            calls++;
            return p.Plate.Concrete == "B99" ? [new FieldError("plate.concrete", "нет класса")] : [];
        });
        int before = calls;
        vm.MeshStepM = 0.3;
        Assert.Equal(before, calls);
        vm.Concrete = "B99";
        Assert.Equal(before + 1, calls);
        Assert.Equal("нет класса", vm.ConcreteError);
        Assert.Equal(Loc.S("WizardConcrete"), vm.PathLabel("plate.concrete"));
    }

    [Fact]
    public void LoadRows_PointErrorOnRow_NewPointInCentre()
    {
        var vm = New();
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[1];
        vm.LoadCases.AddLoadCommand.Execute("point");
        var row = Assert.IsType<PlateLoadRowVM>(vm.LoadCases.Cases[1].Loads[^1]);
        Assert.Equal((3.0, 3.0, 10.0), (row.X, row.Y, row.F));
        Assert.Single(vm.Sketch!.Items.OfType<SketchNormalForce>());
        row.X = 8;
        Assert.Contains("Точка силы вне плиты", row.Error);
        Assert.True(vm.LoadCases.Cases[1].HasLoadErrors);
    }
}
