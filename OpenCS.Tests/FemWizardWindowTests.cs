using System.Windows;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;
using OpenCS.Views.Helpers;
using OpenCS.Views.Wizards;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Окно «Мастер схемы» создаётся в STA без Application: разметка, привязки, эскиз на месте.</summary>
[Collection("Loc language")]
public sealed class FemWizardWindowTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_wizwnd_{Guid.NewGuid():N}");
    string DbPath => Path.Combine(_dir, "p.db");

    public FemWizardWindowTests()
    {
        Directory.CreateDirectory(_dir);
        Loc.SetLanguage("ru-RU");
    }

    public void Dispose()
    {
        Loc.SetLanguage(null);
        TestProjectDb.Delete(DbPath);
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    /// <summary>Отложенные привязки и раскладка — в очереди диспетчера.</summary>
    static void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
        System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => { }));

    [Fact]
    public void Window_BuildsWithSketch_AndSpatialLoadsVisible()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Exception? error = null;
        var thread = StaThread.New(() =>
        {
            try
            {
                using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
                var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
                Assert.True(vm.Beam.Sketch != null, string.Join("; ", vm.Beam.Errors.Select(e => e.Path + ": " + e.Message)));
                var window = new FemWizardWindow(vm);
                window.Measure(new Size(1180, 760));
                window.Arrange(new Rect(0, 0, 1180, 760));
                window.UpdateLayout();
                Pump();
                var canvas = Assert.IsType<WizardSketchCanvas>(window.FindName("SketchCanvas"));
                Assert.NotNull(canvas.Sketch);
                Assert.Single(canvas.Sketch!.Items.OfType<SketchDistributed>());

                vm.Beam.Spatial = true;
                vm.Beam.SketchView = SketchView.XY;
                Pump();
                Assert.Same(vm.Beam.Sketch, canvas.Sketch);
                window.Close();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            // диспетчер потока — остановить: иначе его окна и таймеры переживают поток
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    /// <summary>Не показанное окно не раскладывает содержимое: раскладка вручную от узла.</summary>
    static void Layout(FrameworkElement e)
    {
        e.ApplyTemplate();
        e.Measure(new Size(470, 700));
        e.Arrange(new Rect(0, 0, 470, 700));
        e.UpdateLayout();
    }

    static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (Find<T>(c) is T found) return found;
        }
        return null;
    }

    [Fact]
    public void Window_SwitchToFrame_ShowsFramePage_AndPlaneSketch()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Exception? error = null;
        var thread = StaThread.New(() =>
        {
            try
            {
                using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
                var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
                var window = new FemWizardWindow(vm);
                window.Measure(new Size(1180, 760));
                window.Arrange(new Rect(0, 0, 1180, 760));
                window.UpdateLayout();
                Pump();
                var host = Assert.IsType<System.Windows.Controls.ContentControl>(window.FindName("PageHost"));
                Layout(host);
                Assert.NotNull(Find<BeamWizardPage>(host));
                vm.Kind = "frame";
                window.UpdateLayout();
                Pump();
                Layout(host);
                Assert.NotNull(Find<FrameWizardPage>(host));
                Assert.Null(Find<BeamWizardPage>(host));
                var canvas = Assert.IsType<WizardSketchCanvas>(window.FindName("SketchCanvas"));
                Assert.True(canvas.Sketch!.IsPlane);
                window.Close();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            // диспетчер потока — остановить: иначе его окна и таймеры переживают поток
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    [Fact]
    public void Window_SwitchToTruss_ShowsTrussPage_LabelsToggle()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Exception? error = null;
        var thread = StaThread.New(() =>
        {
            try
            {
                using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
                var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
                var window = new FemWizardWindow(vm);
                window.Measure(new Size(1180, 760));
                window.Arrange(new Rect(0, 0, 1180, 760));
                window.UpdateLayout();
                Pump();
                var host = Assert.IsType<System.Windows.Controls.ContentControl>(window.FindName("PageHost"));
                vm.Kind = "truss";
                window.UpdateLayout();
                Pump();
                Layout(host);
                Assert.NotNull(Find<TrussWizardPage>(host));
                var canvas = Assert.IsType<WizardSketchCanvas>(window.FindName("SketchCanvas"));
                Assert.True(canvas.Sketch!.IsPlane);
                Assert.Contains(canvas.Sketch.Items.OfType<SketchLabel>(), l => l.Text == "BC1");
                Assert.True(canvas.ShowNodeLabels);
                vm.Truss.ShowNodeLabels = false;
                Pump();
                Assert.False(canvas.ShowNodeLabels);
                Assert.True(canvas.ShowMemberLabels);
                window.Close();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            // диспетчер потока — остановить: иначе его окна и таймеры переживают поток
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    /// <summary>Плита: страница, эскиз плана, сохранение PNG окна при <c>OPENCS_WIZARD_PNG</c> (папка) — для просмотра.</summary>
    [Fact]
    public void Window_SwitchToPlate_ShowsPlatePage_PlanSketch()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Exception? error = null;
        var thread = StaThread.New(() =>
        {
            try
            {
                using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
                var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
                var p = FemWizardDefaults.Plate();
                p.Contour = CScore.Fem.Wizards.PlateContourPresets.Build(new() { Kind = CScore.Fem.Wizards.PlateContourPresetKind.Rect, A = 9, B = 6 }, 0.25);
                p.Sides = CScore.Fem.Wizards.PlateContourPresets.RectSides(9, 6, CScore.Fem.Wizards.PlateEdgeSupport.Fixed,
                    CScore.Fem.Wizards.PlateEdgeSupport.Pinned, CScore.Fem.Wizards.PlateEdgeSupport.Free, CScore.Fem.Wizards.PlateEdgeSupport.Pinned);
                p.Columns = new() { CountX = 2, CountY = 1, StepX = 3, X0 = 3, Y0 = 6 };
                p.LoadCases[1].Loads.Add(new() { Kind = CScore.Fem.Wizards.PlateLoadKind.Point, X = 4.5, Y = 3, F = 20 });
                vm.Plate.Load(p);
                vm.Kind = "plate";
                var window = new FemWizardWindow(vm);
                window.Measure(new Size(1180, 760));
                window.Arrange(new Rect(0, 0, 1180, 760));
                window.UpdateLayout();
                Pump();
                var host = Assert.IsType<System.Windows.Controls.ContentControl>(window.FindName("PageHost"));
                Layout(host);
                Assert.NotNull(Find<PlateWizardPage>(host));
                var canvas = Assert.IsType<WizardSketchCanvas>(window.FindName("SketchCanvas"));
                Assert.True(canvas.Sketch!.IsPlan);
                Assert.Equal(2, canvas.Sketch.Items.OfType<SketchColumn>().Count());
                vm.Plate.LoadCases.SelectedCase = vm.Plate.LoadCases.Cases[1];
                Pump();
                Assert.Single(canvas.Sketch!.Items.OfType<SketchNormalForce>());
                if (Environment.GetEnvironmentVariable("OPENCS_WIZARD_PNG") is { Length: > 0 } dir)
                {
                    window.UpdateLayout();
                    Pump();
                    var root = (FrameworkElement)window.Content;
                    root.Measure(new Size(1160, 740));
                    root.Arrange(new Rect(0, 0, 1160, 740));
                    root.UpdateLayout();
                    Pump();
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96,
                        System.Windows.Media.PixelFormats.Pbgra32);
                    var visual = new System.Windows.Media.DrawingVisual();
                    using (var dc = visual.RenderOpen())
                    {
                        dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                        dc.DrawRectangle(new System.Windows.Media.VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                    }
                    bmp.Render(visual);
                    var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var fs = File.Create(Path.Combine(dir, "wizard-plate.png"));
                    png.Save(fs);
                }
                window.Close();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            // диспетчер потока — остановить: иначе его окна и таймеры переживают поток
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    /// <summary>Подсрез 2: вкладка «Колонны» — разметка разбирается, редактор группы со сечением, следы колонн на эскизе.</summary>
    [Fact]
    public void PlatePage_ColumnsTab_ShowsGroupEditor_TracesOnSketch()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        StaThread.Run(() =>
        {
            using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
            var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
            vm.Plate.Load(FemWizardDefaults.Plate());
            var g = vm.Plate.AddColumnGroup(CScore.Fem.Wizards.PlateColumnSource.Steps);
            g.X0 = 1.5; g.Y0 = 1.5; g.StepsX = "3"; g.StepsY = "3"; g.Angle = 30;
            vm.Plate.AddColumnGroup(CScore.Fem.Wizards.PlateColumnSource.Table).Kind = CScore.Fem.Wizards.PlateColumnKind.Point;
            vm.Plate.SelectedColumnGroup = g;
            vm.Kind = "plate";
            var window = new FemWizardWindow(vm);
            window.Measure(new Size(1180, 760));
            window.Arrange(new Rect(0, 0, 1180, 760));
            window.UpdateLayout();
            Pump();
            var host = Assert.IsType<System.Windows.Controls.ContentControl>(window.FindName("PageHost"));
            Layout(host);
            var page = Assert.IsType<PlateWizardPage>(Find<PlateWizardPage>(host));
            var tabs = Assert.IsType<System.Windows.Controls.TabControl>(Find<System.Windows.Controls.TabControl>(page));
            // без Application заголовки (DynamicResource) пусты — вкладка по месту: «Контур», «Опоры», «Колонны», «Стены и балки»,
            // «Зоны нагрузок», «Смещения», «Сечение»
            Assert.Equal(7, tabs.Items.Count);
            tabs.SelectedIndex = 2;
            Layout(host);
            Pump();
            Assert.NotNull(Find<FemWizardSectionPanel>(page));
            var list = Assert.IsType<System.Windows.Controls.ListBox>(Find<System.Windows.Controls.ListBox>(page));
            Assert.Equal(2, list.Items.Count);
            var canvas = Assert.IsType<WizardSketchCanvas>(window.FindName("SketchCanvas"));
            var cols = canvas.Sketch!.Items.OfType<SketchColumn>().ToList();
            Assert.Equal(5, cols.Count);                               // 4 шагами + 1 точка в центре
            Assert.Equal(4, cols.Count(c => c.Outline != null));
            window.Close();
        });
    }

    /// <summary>
    /// Enter в любом поле мастера (не только в TextBox: список, флажок) — к следующему полю, «Создать» не нажимается;
    /// кнопки, таблицы и открытый список Enter обрабатывают сами; Ctrl+Enter — «Создать» из любого места.
    /// </summary>
    [Fact]
    public void EnterInFields_DoesNotCreate_CtrlEnterCreates()
    {
        StaThread.Run(() =>
        {
            var text = new System.Windows.Controls.TextBox();
            var multi = new System.Windows.Controls.TextBox { AcceptsReturn = true };
            var combo = new System.Windows.Controls.ComboBox();
            var check = new System.Windows.Controls.CheckBox();
            var button = new System.Windows.Controls.Button();
            var grid = new System.Windows.Controls.DataGrid();
            var none = System.Windows.Input.ModifierKeys.None;
            var ctrl = System.Windows.Input.ModifierKeys.Control;
            Assert.Equal(FemWizardWindow.EnterAction.NextField, FemWizardWindow.ClassifyEnter(text, none));
            Assert.Equal(FemWizardWindow.EnterAction.NextField, FemWizardWindow.ClassifyEnter(combo, none));
            Assert.Equal(FemWizardWindow.EnterAction.NextField, FemWizardWindow.ClassifyEnter(check, none));
            Assert.Equal(FemWizardWindow.EnterAction.Pass, FemWizardWindow.ClassifyEnter(multi, none));
            Assert.Equal(FemWizardWindow.EnterAction.Pass, FemWizardWindow.ClassifyEnter(button, none));
            Assert.Equal(FemWizardWindow.EnterAction.Pass, FemWizardWindow.ClassifyEnter(grid, none));
            Assert.Equal(FemWizardWindow.EnterAction.Create, FemWizardWindow.ClassifyEnter(text, ctrl));
            Assert.Equal(FemWizardWindow.EnterAction.Create, FemWizardWindow.ClassifyEnter(grid, ctrl));
        });
    }

    /// <summary>Подсрез 3: вкладка «Стены и балки» — разметка разбирается, редакторы стены и балки, линии на эскизе.</summary>
    [Fact]
    public void PlatePage_WallsBeamsTab_ShowsEditors_LinesOnSketch()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        StaThread.Run(() =>
        {
            using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
            var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
            vm.Plate.Load(FemWizardDefaults.Plate());
            vm.Plate.AddWall().Kind = CScore.Fem.Wizards.PlateWallKind.Plate;
            vm.Plate.AddBeam();
            vm.Plate.SelectedWall = vm.Plate.Walls[0];
            vm.Kind = "plate";
            var window = new FemWizardWindow(vm);
            window.Measure(new Size(1180, 760));
            window.Arrange(new Rect(0, 0, 1180, 760));
            window.UpdateLayout();
            Pump();
            var host = Assert.IsType<System.Windows.Controls.ContentControl>(window.FindName("PageHost"));
            Layout(host);
            var page = Assert.IsType<PlateWizardPage>(Find<PlateWizardPage>(host));
            var tabs = Assert.IsType<System.Windows.Controls.TabControl>(Find<System.Windows.Controls.TabControl>(page));
            tabs.SelectedIndex = 3;
            Layout(host);
            Pump();
            var wallEditor = Assert.IsType<System.Windows.Controls.StackPanel>(page.FindName("WallEditor"));
            var beamEditor = Assert.IsType<System.Windows.Controls.StackPanel>(page.FindName("BeamEditor"));
            Assert.Equal(Visibility.Visible, wallEditor.Visibility);
            Assert.Equal(Visibility.Collapsed, beamEditor.Visibility);
            vm.Plate.SelectedBeam = vm.Plate.Beams[0];
            Layout(host);
            Pump();
            Assert.Equal(Visibility.Collapsed, wallEditor.Visibility);
            Assert.Equal(Visibility.Visible, beamEditor.Visibility);
            Assert.NotNull(Find<FemWizardSectionPanel>(beamEditor));
            var canvas = Assert.IsType<WizardSketchCanvas>(window.FindName("SketchCanvas"));
            var lines = canvas.Sketch!.Items.OfType<CScore.Fem.Wizards.Sketch.SketchPlanLine>().ToList();
            Assert.Contains(lines, l => l.Kind == CScore.Fem.Wizards.Sketch.SketchPlanLineKind.WallPlate);
            Assert.Contains(lines, l => l.Kind == CScore.Fem.Wizards.Sketch.SketchPlanLineKind.Beam);
            // Enter в таблице вершин, не обработанный ею, гасится окном — «Создать» (IsDefault) не срабатывает
            var grid = Assert.IsType<System.Windows.Controls.DataGrid>(Find<System.Windows.Controls.DataGrid>(beamEditor));
            Assert.True(FemWizardWindow.IsInDataGrid(grid));
            Assert.False(FemWizardWindow.IsInDataGrid(beamEditor));
            var enter = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(grid) ?? new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters()), 0,
                System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent };
            window.RaiseEvent(enter);
            Assert.False(enter.Handled);                                // вне таблицы — не трогаем
            enter.Handled = false;
            enter.Source = null;
            var inGrid = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, enter.InputSource, 0,
                System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent };
            grid.RaiseEvent(inGrid);
            Assert.True(inGrid.Handled);
            Assert.Single(vm.Plate.Beams);
            window.Close();
        });
    }

    /// <summary>
    /// Подсрез 5: вкладка «Смещения» — новое поле берёт выбранное загружение и первую колонну, точки на эскизе (только в
    /// своём загружении), ошибка загружения у поля, вставка из буфера, «Совместить с опорами», параметры туда и обратно.
    /// </summary>
    [Fact]
    public void PlatePage_DisplacementsTab_EditorSketchErrorsFitRoundTrip()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        StaThread.Run(() =>
        {
            using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
            var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
            vm.Plate.Load(FemWizardDefaults.Plate());
            var g = vm.Plate.AddColumnGroup(CScore.Fem.Wizards.PlateColumnSource.Steps);
            g.X0 = 1.5; g.Y0 = 1.5; g.StepsX = "3"; g.StepsY = "3";
            vm.Plate.LoadCases.SelectedCase = vm.Plate.LoadCases.Cases[^1];
            string lc = vm.Plate.LoadCases.Cases[^1].Tag;
            var d = vm.Plate.AddDisplacement();
            Assert.Equal(lc, d.LoadCase);
            Assert.Equal((1.5, 1.5, -10.0), (d.Points[0].X, d.Points[0].Y, d.Points[0].Uz));
            Assert.Contains(lc, d.LoadCaseOptions);
            vm.Kind = "plate";
            var window = new FemWizardWindow(vm);
            window.Measure(new Size(1180, 760));
            window.Arrange(new Rect(0, 0, 1180, 760));
            window.UpdateLayout();
            Pump();
            var host = Assert.IsType<System.Windows.Controls.ContentControl>(window.FindName("PageHost"));
            Layout(host);
            var page = Assert.IsType<PlateWizardPage>(Find<PlateWizardPage>(host));
            var tabs = Assert.IsType<System.Windows.Controls.TabControl>(Find<System.Windows.Controls.TabControl>(page));
            tabs.SelectedIndex = 5;
            Layout(host);
            Pump();
            Assert.Equal(Visibility.Visible, Assert.IsType<System.Windows.Controls.StackPanel>(page.FindName("DisplacementEditor")).Visibility);
            Assert.NotNull(vm.Plate.ResultSource);
            Assert.NotNull(vm.Plate.ResultPicker);
            var canvas = Assert.IsType<WizardSketchCanvas>(window.FindName("SketchCanvas"));
            var marks = canvas.Sketch!.Items.OfType<CScore.Fem.Wizards.Sketch.SketchDisplacement>().ToList();
            Assert.Equal("Δz −10", Assert.Single(marks).Text);
            vm.Plate.LoadCases.SelectedCase = vm.Plate.LoadCases.Cases[0];
            Pump();
            if (vm.Plate.LoadCases.Cases.Count > 1)
                Assert.Empty(vm.Plate.Sketch!.Items.OfType<CScore.Fem.Wizards.Sketch.SketchDisplacement>());

            // ошибка загружения — у поля и в списке; эскиз помечен устаревшим
            d.LoadCase = "Нет такого";
            Assert.NotNull(d.LoadCaseError);
            Assert.NotNull(d.Error);
            Assert.True(vm.Plate.SketchStale);
            d.LoadCase = lc;
            Assert.Null(d.Error);

            // переименование загружения и возврат имени: выбор в списке «Загружение» возвращается сам
            var editor = Assert.IsType<System.Windows.Controls.StackPanel>(page.FindName("DisplacementEditor"));
            var caseBox = FindAll<System.Windows.Controls.ComboBox>(editor).First();
            Assert.Equal(lc, caseBox.SelectedItem);
            var row = vm.Plate.LoadCases.Cases[^1];
            row.Tag = lc + "2";
            Pump();
            Assert.NotNull(d.LoadCaseError);
            tabs.SelectedIndex = 0;
            Layout(host);
            Pump();
            foreach (var t in new[] { lc + "2", lc[..^1], lc })
            {
                row.Tag = t;
                Pump();
            }
            tabs.SelectedIndex = 5;
            Pump();
            Layout(host);
            Pump();
            Assert.Null(d.LoadCaseError);
            Assert.Equal(lc, d.LoadCase);
            Assert.Equal(lc, caseBox.SelectedItem);
            Assert.Equal(caseBox.Items.IndexOf(lc), caseBox.SelectedIndex);
            // выбор, снятый списком при верной ссылке поля, возвращается сам
            caseBox.SelectedItem = null;
            Pump();
            Assert.Equal(lc, d.LoadCase);
            Assert.Equal(lc, caseBox.SelectedItem);

            Assert.True(d.Paste("1,6\t1,4\t-5\n4.5;4.5;-3"));
            Assert.Equal(2, d.Points.Count);
            Assert.Equal(-5, d.Points[0].Uz);
            vm.Plate.FitDisplacement();
            Assert.NotNull(d.FitSummary);
            Assert.True(double.IsFinite(d.ShiftX) && double.IsFinite(d.ShiftY));

            var back = vm.Plate.ToParams().Displacements.Single();
            Assert.Equal((lc, 2, d.ShiftX), (back.LoadCase, back.Points.Count, back.ShiftX));
            vm.Plate.Load(vm.Plate.ToParams());
            Assert.Equal(2, vm.Plate.Displacements.Single().Points.Count);
            window.Close();
        });
    }

    static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var f in FindAll<T>(c)) yield return f;
        }
    }

    /// <summary>Подсрез 4: повторный импорт DXF заменяет зоны «слой-N» — списки «Зона/линия» в строках нагрузок снова
    /// показывают выбранную зону (выбор не теряется при замене списка).</summary>
    [Fact]
    public void PlatePage_DxfReimport_KeepsZoneSelectionInLoadRows()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        StaThread.Run(() =>
        {
            using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
            var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
            var p = FemWizardDefaults.Plate();
            List<CScore.Fem.Wizards.PlateZoneParams> Dxf() =>
            [
                new() { Name = "ЗОНЫ-1", Kind = CScore.Fem.Wizards.PlateZoneKind.Area, FromDxf = true,
                        Points = [[0, 0], [2, 0], [2, 2], [0, 2]] },
                new() { Name = "ЗОНЫ-2", Kind = CScore.Fem.Wizards.PlateZoneKind.Area, FromDxf = true,
                        Points = [[2, 2], [4, 2], [4, 4], [2, 4]] },
                new() { Name = "ЗОНЫ-3", Kind = CScore.Fem.Wizards.PlateZoneKind.Line, FromDxf = true,
                        Points = [[0, 3], [5, 3]] },
            ];
            p.Zones = [new() { Name = "Ручная", Kind = CScore.Fem.Wizards.PlateZoneKind.Area, Points = [[4, 0], [5, 0], [5, 1], [4, 1]] },
                       .. Dxf()];
            var loads = p.LoadCases[1].Loads;
            loads.Clear();
            loads.Add(new() { Kind = CScore.Fem.Wizards.PlateLoadKind.Zone, Zone = "ЗОНЫ-1", Q = 5 });
            loads.Add(new() { Kind = CScore.Fem.Wizards.PlateLoadKind.Zone, Zone = "ЗОНЫ-2", Q = 3 });
            loads.Add(new() { Kind = CScore.Fem.Wizards.PlateLoadKind.Line, Zone = "ЗОНЫ-3", Q = 4 });
            vm.Plate.Load(p);
            vm.Kind = "plate";
            vm.Plate.LoadCases.SelectedCase = vm.Plate.LoadCases.Cases[1];
            var window = new FemWizardWindow(vm);
            void Lay()
            {
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1180, 1400));
                root.Arrange(new Rect(0, 0, 1180, 1400));
                root.UpdateLayout();
                Pump();
            }
            string[] Shown() => [.. FindAll<System.Windows.Controls.ComboBox>((FrameworkElement)window.Content)
                .Where(c => c.DataContext is PlateLoadRowVM { HasZone: true })
                .Select(c => c.SelectedItem as string ?? "<пусто>")];
            Lay();
            Assert.Equal(["ЗОНЫ-1", "ЗОНЫ-2", "ЗОНЫ-3"], Shown());

            // списки выбора строк при тех же именах не подменяются: замена зон пачкой, а не по одной (по одной список
            // на время теряет имя, и ComboBox показанного окна сбрасывает выбор — ячейка пуста при верной ссылке)
            var rows = vm.Plate.LoadCases.Cases[1].Loads.OfType<PlateLoadRowVM>().ToList();
            var options = rows.Select(r => r.ZoneOptions).ToList();
            vm.Plate.Contour.DxfPicker = () => new PlateContourImport(p.Contour, null, Zones: Dxf());
            vm.Plate.Contour.FromDxfCommand.Execute(null);
            for (int i = 0; i < rows.Count; i++) Assert.Same(options[i], rows[i].ZoneOptions);
            Lay();
            Assert.Equal(4, vm.Plate.Zones.Count);
            Assert.Equal(["ЗОНЫ-1", "ЗОНЫ-2", "ЗОНЫ-3"], vm.Plate.LoadCases.Cases[1].Loads.OfType<PlateLoadRowVM>().Select(r => r.Zone));
            Assert.Equal(["ЗОНЫ-1", "ЗОНЫ-2", "ЗОНЫ-3"], Shown());
            window.Close();
        });
    }
}
