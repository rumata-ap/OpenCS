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

        var g = vm.AddColumnGroup(PlateColumnSource.Steps);
        Assert.Equal(4, g.Count);                                  // по умолчанию — в углах габарита
        g.X0 = 1.5; g.Y0 = 1.5; g.StepsX = "3"; g.StepsY = "3";
        Assert.Empty(vm.Errors);
        Assert.False(vm.SketchStale);
        Assert.Null(vm.EdgesError);
        Assert.Equal(4, vm.Sketch!.Items.OfType<SketchColumn>().Count());
        Assert.All(vm.Sketch!.Items.OfType<SketchColumn>(), c => Assert.Equal(4, c.Outline!.Count));   // след 400 × 400

        g.StepsX = "3;abc";
        Assert.Contains("Пролёты", g.StepsXError);
        Assert.NotNull(g.Error);
        g.StepsX = "3";
        g.X0 = 4.5;                                                // вторая колонна ряда — вне плиты: пропуск, не ошибка
        Assert.Empty(vm.Errors);
        Assert.Equal(2, g.Count);
        Assert.Contains("вне плиты", vm.ColumnsWarning);
        g.X0 = 10;
        Assert.Contains("Ни одной", vm.ColumnsError);
        Assert.Contains("Ни одной", g.SourceError);
    }

    [Fact]
    public void Column_groups_round_trip_kinds_and_remove()
    {
        var vm = New();
        var t = vm.AddColumnGroup(PlateColumnSource.Table);
        Assert.Single(t.Points);
        Assert.True(t.PastePoints("1\t1\t30\n5\t1\n5;5;0"));
        Assert.Equal(3, t.Points.Count);
        Assert.Equal(30, t.Points[0].Angle);
        t.Kind = PlateColumnKind.Bar;
        t.Section.Kind = FemWizardSectionKind.RcCircle;
        t.Section.DMm = 500;
        t.Above = true;
        t.HeightAbove = 2.8;
        var p = vm.ToParams();
        var g = Assert.Single(p.ColumnGroups);
        Assert.Equal((FemWizardSectionKind.RcCircle, 0.5, true, 2.8), (g.Section.Kind, g.Section.D, g.Above, g.HeightAbove));
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(New(p).ToParams()));

        t.Section.DMm = 150;
        Assert.NotNull(t.Section.DError);
        vm.SelectedColumnGroup = t;
        vm.RemoveColumnGroupCommand.Execute(null);
        Assert.Empty(vm.ColumnGroups);
        Assert.DoesNotContain(vm.Errors, e => e.Path.StartsWith("columnGroups", StringComparison.Ordinal));
    }

    [Fact]
    public void Grid_group_uses_project_grids_and_reports_missing()
    {
        var grid = new CScore.Grids.CoordinateGrid
        {
            Name = "Оси", Axes =
            [
                new(Guid.NewGuid(), "1", 1, -1, 1, 7), new(Guid.NewGuid(), "2", 5, -1, 5, 7),
                new(Guid.NewGuid(), "А", -1, 1, 7, 1), new(Guid.NewGuid(), "Б", -1, 5, 7, 5),
            ],
        };
        var vm = new PlateWizardVM(["П-1"], CScore.Combinations.Sp20GammaDefaults.Standard, null, [], null, [grid]);
        vm.Load(FemWizardDefaults.Plate());
        Assert.True(vm.HasGrids);
        var g = vm.AddColumnGroup(PlateColumnSource.Grid);
        Assert.Equal("Оси", g.GridName);
        Assert.Equal(4, g.Count);
        Assert.Equal(4, vm.Sketch!.Items.OfType<SketchGridAxis>().Count());
        g.Axes1 = "1–9";
        Assert.Contains("«9»", g.Axes1Error);
        g.Axes1 = "";
        g.GridName = "Нет";
        Assert.NotNull(g.GridError);

        var noGrids = New();
        Assert.False(noGrids.HasGrids);
        Assert.True(noGrids.AddColumnGroup(PlateColumnSource.Grid).ShowNoGrids);
    }

    [Fact]
    public void Dxf_import_replaces_only_dxf_groups()
    {
        var vm = New();
        vm.AddColumnGroup(PlateColumnSource.Table).Name = "Ручная";
        var contour = vm.Contour.ToParams();
        PlateColumnGroupParams Dxf(string name) => new()
        {
            Name = name, Source = PlateColumnSource.Table, FromDxf = true, Points = [new() { X = 2, Y = 2 }],
        };
        vm.Contour.DxfPicker = () => new PlateContourImport(contour, null, [Dxf("Колонна 400×400")]);
        vm.Contour.FromDxfCommand.Execute(null);
        vm.Contour.DxfPicker = () => new PlateContourImport(contour, null, [Dxf("Колонна 500×500"), Dxf("Колонна Ø400")]);
        vm.Contour.FromDxfCommand.Execute(null);
        Assert.Equal(["Ручная", "Колонна 500×500", "Колонна Ø400"], vm.ColumnGroups.Select(g => g.Name));
        Assert.Contains(vm.Errors, e => e.Path == "columnGroups[2]");   // точки двух DXF-групп совпали
    }

    [Fact]
    public void Walls_and_beams_round_trip_count_and_sketch()
    {
        var vm = New();
        var w = vm.AddWall();
        w.Name = "Стены 200";
        w.Kind = PlateWallKind.Plate;
        w.Height = 3.3;
        w.Support = PlateWallSupport.Fixed;
        var b = vm.AddBeam();
        b.EndSupport = PlateBeamEndSupport.Pinned;
        Assert.Same(b, vm.SelectedBeam);
        Assert.Null(vm.SelectedWall);                                   // выбор одной группы снимает выбор другой
        Assert.DoesNotContain(vm.Errors, e => e.Path.StartsWith("walls", StringComparison.Ordinal) || e.Path.StartsWith("beams", StringComparison.Ordinal));
        Assert.Equal(1, w.Count);
        Assert.Equal(1, b.Count);
        Assert.Contains("1 уч.", w.Title);
        var lines = vm.Sketch!.Items.OfType<SketchPlanLine>().ToList();
        Assert.Contains(lines, l => l.Kind == SketchPlanLineKind.WallPlate);
        Assert.Contains(lines, l => l.Kind == SketchPlanLineKind.Beam);

        var p = vm.ToParams();
        var back = New(p);
        var bw = Assert.Single(back.Walls);
        Assert.Equal(("Стены 200", PlateWallKind.Plate, 3.3, PlateWallSupport.Fixed), (bw.Name, bw.Kind, bw.Height, bw.Support));
        Assert.Equal(p.Walls[0].Lines[0].Points, bw.Lines.ToParams()[0].Points);
        var bb = Assert.Single(back.Beams);
        Assert.Equal(PlateBeamEndSupport.Pinned, bb.EndSupport);
        Assert.Equal(0.6, bb.Section.ToChoice().H);
    }

    [Fact]
    public void Wall_line_errors_under_group_and_tab()
    {
        var vm = New();
        var w = vm.AddWall();
        w.Lines.SelectedLine!.Points.RemoveAt(1);                       // одна вершина — линия неверна
        Assert.Contains(vm.Errors, e => e.Path == "walls[0].lines[0]");
        Assert.NotNull(w.Error);
        Assert.NotNull(w.Lines.Lines[0].Error);
        Assert.NotNull(vm.WallsError);
        Assert.Contains("Стены", vm.WallsError);
        Assert.True(vm.SketchStale);
        w.Lines.SelectedLine!.Points.Add(new PlateLineVertexRowVM(3, 6));
        Assert.Null(vm.WallsError);
        Assert.False(vm.SketchStale);
    }

    [Fact]
    public void Wall_outside_slab_warns_not_errors()
    {
        var vm = New();
        var w = vm.AddWall();
        var (x0, y0, x1, y1) = PlateContourGeometry.Bounds(vm.Contour.ToParams());
        string F(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // одна линия в плите, другая вне её — замечание; вся группа вне плиты — ошибка
        Assert.True(w.Lines.Paste($"{F((x0 + x1) / 2)} {F(y0)}\n{F((x0 + x1) / 2)} {F(y1)}\n\n{F(x1 + 1)} {F(y0)}\n{F(x1 + 1)} {F(y1)}"));
        Assert.Equal(1, w.Count);
        Assert.NotNull(vm.WallsWarning);
        Assert.DoesNotContain(vm.Errors, e => e.Path.StartsWith("walls", StringComparison.Ordinal));
        Assert.True(w.Lines.Paste($"{F(x1 + 1)} {F(y0)}\n{F(x1 + 1)} {F(y1)}"));
        Assert.Contains(vm.Errors, e => e.Path == "walls[0]");
    }

    [Fact]
    public void Lines_paste_blank_row_starts_new_line()
    {
        var lines = new PlateLinesVM();
        int edits = 0;
        lines.Edited += _ => edits++;
        Assert.True(lines.Paste("0\t0\r\n1,5\t0\r\n2\t1\r\n\r\n4;4\r\n5;4\r\n\r\n7 7"));   // одиночная точка отброшена
        Assert.Equal([3, 2], lines.Lines.Select(l => l.Points.Count));
        Assert.Equal(1.5, lines.Lines[0].Points[1].X);
        Assert.Equal("Линия 2 — 2 верш.", lines.Lines[1].Title);
        Assert.True(edits > 0);
        Assert.False(lines.Paste("a b"));
        Assert.Equal(2, lines.Lines.Count);                              // ошибка разбора — линии прежние
        lines.AddLine();
        Assert.Equal([5.0, 4.0], [lines.Lines[2].Points[0].X, lines.Lines[2].Points[0].Y]);   // продолжение последней
    }

    [Fact]
    public void Dxf_import_replaces_only_dxf_walls_and_beams()
    {
        var vm = New();
        vm.AddWall().Name = "Ручная";
        var contour = vm.Contour.ToParams();
        PlateWallGroupParams W(string n) => new() { Name = n, FromDxf = true, Lines = [new() { Points = [[1, 1], [1, 5]] }] };
        PlateBeamGroupParams B(string n) => new()
        {
            Name = n, FromDxf = true, Lines = [new() { Points = [[0, 3], [6, 3]] }],
            Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.3, H = 0.6, Concrete = "B25" },
        };
        vm.Contour.DxfPicker = () => new PlateContourImport(contour, null, null, [W("Стены 200")], [B("Балки 300")]);
        vm.Contour.FromDxfCommand.Execute(null);
        vm.Contour.DxfPicker = () => new PlateContourImport(contour, null, null, [W("Стены 250")], [B("Балки 400")]);
        vm.Contour.FromDxfCommand.Execute(null);
        Assert.Equal(["Ручная", "Стены 250"], vm.Walls.Select(g => g.Name));
        Assert.Equal(["Балки 400"], vm.Beams.Select(g => g.Name));
        Assert.True(vm.Walls[1].FromDxf);
    }

    [Fact]
    public void Dxf_round_column_keeps_circle_trace_on_sketch()
    {
        var vm = New();
        var contour = vm.Contour.ToParams();
        var round = new PlateColumnGroupParams
        {
            Name = "Колонна Ø400", Source = PlateColumnSource.Table, FromDxf = true, Points = [new() { X = 3, Y = 3 }],
            Section = new() { Kind = FemWizardSectionKind.RcCircle, D = 0.4, Concrete = "B25" },
        };
        vm.Contour.DxfPicker = () => new PlateContourImport(contour, null, [round]);
        vm.Contour.FromDxfCommand.Execute(null);
        var g = Assert.Single(vm.ColumnGroups);
        Assert.Equal(FemWizardSectionKind.RcCircle, g.Section.Kind);
        Assert.Equal(24, Assert.Single(vm.Sketch!.Items.OfType<SketchColumn>()).Outline!.Count);
    }

    [Fact]
    public void Point_and_bar_keep_own_support()
    {
        var vm = New();
        var g = vm.AddColumnGroup(PlateColumnSource.Table);
        Assert.Equal(PlateColumnSupport.Fixed, g.Support);          // стержень — защемлённый низ
        g.Kind = PlateColumnKind.Point;
        Assert.Equal(PlateColumnSupport.Pinned, g.Support);         // точка — шарнир по умолчанию
        g.Support = PlateColumnSupport.Fixed;
        g.Kind = PlateColumnKind.Bar;
        g.Support = PlateColumnSupport.Pinned;
        g.Kind = PlateColumnKind.Point;
        Assert.Equal(PlateColumnSupport.Fixed, g.Support);
        Assert.Equal(PlateColumnSupport.Fixed, vm.ToParams().ColumnGroups[0].Support);
        g.Kind = PlateColumnKind.Bar;
        Assert.Equal(PlateColumnSupport.Pinned, vm.ToParams().ColumnGroups[0].Support);
    }

    [Fact]
    public void Legacy_columns_open_as_point_group()
    {
        var p = FemWizardDefaults.Plate();
        p.Columns = new() { CountX = 2, CountY = 2, StepX = 6, StepY = 6, Support = PlateColumnSupport.Fixed };
        var vm = New(p);
        var g = Assert.Single(vm.ColumnGroups);
        Assert.Equal((PlateColumnSource.Steps, PlateColumnKind.Point, "1×6"), (g.Source, g.Kind, g.StepsX));
        Assert.Equal(4, g.Count);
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
