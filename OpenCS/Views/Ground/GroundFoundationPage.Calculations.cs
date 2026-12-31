using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Calculations.Sp22;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class GroundFoundationPage
{
    GroundReport? report;
    double? stressElevation;

    bool hasBackfill, hasOwnPreparation;

    void VariantChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Contact == null) return;
        Contact.IsChecked = false;
        PreparationChoice.SelectedIndex = 0;
        var id = (Variants.SelectedItem as ComboBoxItem)?.Tag as Guid?;
        var works = id == null ? null : _vm.GroundDb.GetGeologyVariants(_siteId).FirstOrDefault(v => v.Id == id)?.Works;
        hasOwnPreparation = works?.Any(w => w.Kind == GroundWorkKind.Preparation && w.FoundationId == _foundationId) == true;
        hasBackfill = works?.Any(w => w.Kind == GroundWorkKind.Backfill) == true;
        OmitBackfill.IsChecked = false;
        Contact.Visibility = works?.Any(w => w.Kind == GroundWorkKind.Preparation) == true
            ? Visibility.Visible : Visibility.Collapsed;
        SideBox.Clear();
        AutoFill.IsChecked = hasBackfill;
        FillConfirmed.IsChecked = false;
        BackfillBox.Clear();
        UniformBox.Clear();
        UpdateSurchargePanel();
        PitHint.SetResourceReference(TextBlock.TextProperty, id == null ? "GroundPitSelect" : "GeoPitSelect");
    }

    void FillModeChanged(object sender, RoutedEventArgs e)
    {
        FillConfirmed.IsChecked = false;
        UpdateSurchargePanel();
    }

    void SavedFill_Click(object sender, RoutedEventArgs e)
    {
        if (report?.Schedule is { } plan)
            new BackfillWindow(plan, true) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    void UpdateSurchargePanel()
    {
        if (VariantNote == null) return;
        var id = (Variants.SelectedItem as ComboBoxItem)?.Tag as Guid?;
        bool fill = hasBackfill;
        OmitBackfill.Visibility = fill && CalcKindBox.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        bool resistance = CalcKindBox.SelectedIndex == 0;
        bool stress = CalcKindBox.SelectedIndex is 1 or 2;
        PreparationPanel.Visibility = hasOwnPreparation && CalcKindBox.SelectedIndex is 0 or 1
            ? Visibility.Visible : Visibility.Collapsed;
        SidePanel.Visibility = id != null && (resistance || CalcKindBox.SelectedIndex == 1) ? Visibility.Visible : Visibility.Collapsed;
        SurchargePanel.Visibility = id != null && stress ? Visibility.Visible : Visibility.Collapsed;
        BackfillPanel.Visibility = fill ? Visibility.Visible : Visibility.Collapsed;
        bool auto = fill && AutoFill.IsChecked == true;
        CompareFill.Visibility = PreviewFill.Visibility = FillStep.Visibility = auto ? Visibility.Visible : Visibility.Collapsed;
        FillConfirmed.Visibility = auto && stress ? Visibility.Visible : Visibility.Collapsed;
        BackfillBox.Visibility = auto ? Visibility.Collapsed : Visibility.Visible;
        FillLabel.SetResourceReference(ContentControl.ContentProperty, auto ? "GeoStep" : "GeoFillLabel");
        UniformBox.IsEnabled = !auto || !string.IsNullOrWhiteSpace(UniformBox.Text);
        VariantNote.Visibility = id == null ? Visibility.Collapsed : Visibility.Visible;
        VariantNote.SetResourceReference(TextBlock.TextProperty, resistance
            ? fill || hasOwnPreparation ? "GeoSideRequired" : "GeoSideHint"
            : stress ? auto ? "GeoAutoNote" : fill ? "GeoFillHint" : "GeoUniformHint"
            : fill ? "GeoBackfillBed" : "GeoCalcNote");
    }

    void PitSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePitPanel();

    void UpdatePitPanel()
    {
        if (CalcPits == null) return;
        bool enabled = CalcPits.HasItems && CalcKindBox.SelectedIndex is 1 or 2;
        PitPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        PitBox.IsEnabled = !enabled || CalcPits.SelectedItems.Count == 0;
    }

    void KindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PasternakPanel == null) return;
        PasternakPanel.Visibility = CalcKindBox.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        UpdatePitPanel();
        UpdateSurchargePanel();
        MethodBox.IsEnabled = CalcKindBox.SelectedIndex == 2;
        TabStrength.IsEnabled = CalcKindBox.SelectedIndex is 0 or 1;
    }

    void IterateOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (IterateParamsPanel == null || CoupledNeighborsCheck == null) return;
        bool on = IterateReactionsCheck.IsChecked == true;
        CoupledNeighborsCheck.IsEnabled = on;
        if (!on) CoupledNeighborsCheck.IsChecked = false;
        IterateParamsPanel.IsEnabled = on;
    }

    async void Calculate_Click(object sender, RoutedEventArgs e)
    {
        CompareFill.IsEnabled = PreviewFill.IsEnabled = RunGroundCalc.IsEnabled = false;
        FromReactions.IsEnabled = false;
        CalcMessage.Text = Loc.S("GroundCalcBusy");
        try
        {
            var b = GroundSiteBundle.Load(_vm.GroundDb, _siteId)!;
            var kind = CalcKindBox.SelectedIndex switch
            {
                0 => GroundCalcKind.Sp22RP,
                1 => GroundCalcKind.Sp22Settlement,
                3 => GroundCalcKind.Pasternak,
                _ => GroundCalcKind.SubgradeField
            };
            var sModel = SettlementModelBox.SelectedIndex == 1 ? SettlementModel.FedorovskyBezvolev : SettlementModel.Sp22;
            var bFormula = BedFormulaBox.SelectedIndex == 1 ? SubgradeFormula.Shashkin : SubgradeFormula.Pasternak;
            var settings = new Sp22Options(MethodBox.SelectedIndex + 1, TabStrength.IsChecked == true,
                ParseOpt(EeBox.Text) ?? -1, ParseOpt(PitBox.Text) ?? -1,
                SettlementModel: sModel, BedFormula: bFormula)
            {
                VariantId = (Variants.SelectedItem as ComboBoxItem)?.Tag as Guid?,
                ContactAtPreparation = Contact.IsChecked == true
            };
            if (Variants.SelectedIndex < 0) throw new GroundInputException("GeoMissing");
            if (sender == FromReactions && CalcsGrid.SelectedItem is GroundCalcResult saved)
            {
                kind = GroundCalcKind.SubgradeField;
                settings = settings with { Method = 1, ReactionsFrom = saved.Id };
            }
            double? Additional(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : ParseOpt(box.Text) ?? -1;
            if (settings.VariantId.HasValue)
            {
                if (kind is GroundCalcKind.Sp22RP or GroundCalcKind.Sp22Settlement)
                    settings = settings with
                    {
                        SideGamma = Additional(SideBox),
                        Preparation = hasOwnPreparation ? (PreparationMaterial)PreparationChoice.SelectedIndex : default
                    };
                if (kind == GroundCalcKind.Pasternak && hasBackfill && OmitBackfill.IsChecked == true)
                    settings = settings with { BackfillKpa = 0 };
                else if (kind is GroundCalcKind.Sp22Settlement or GroundCalcKind.SubgradeField)
                    settings = settings with
                    {
                        BackfillStep = hasBackfill && AutoFill.IsChecked == true ? Additional(FillStep) ?? -1 : null,
                        BackfillKpa = hasBackfill && AutoFill.IsChecked != true ? Additional(BackfillBox) : null,
                        UniformKpa = Additional(UniformBox)
                    };
            }
            if (kind is GroundCalcKind.Sp22Settlement or GroundCalcKind.SubgradeField &&
                CalcPits.SelectedItems.Count > 0 && PitPanel.Visibility == Visibility.Visible)
                settings = settings with { PitMargin = 0,
                    PitIds = CalcPits.SelectedItems.Cast<ListBoxItem>().Select(i => (int)i.Tag).Order().ToArray() };
            if (sender == PreviewFill)
            {
                var plan = await Task.Run(() => GroundCalculationService.PreviewBackfill(b, _foundationId, settings));
                if (!IsLoaded) return;
                CalcMessage.Text = GroundCalculationService.BackfillSummary(plan);
                new BackfillWindow(plan, false) { Owner = Window.GetWindow(this) }.ShowDialog();
                return;
            }
            if (settings.BackfillStep.HasValue && FillConfirmed.IsChecked != true)
                throw new GroundInputException("GeoConfirmRequired");
            if (sender == CompareFill)
            {
                CalcMessage.Text = "";
                var dialog = new BackfillComparisonWindow(b, _foundationId, settings) { Owner = Window.GetWindow(this) };
                if (dialog.ShowDialog() == true && IsLoaded)
                {
                    var latest = GroundSiteBundle.Load(_vm.GroundDb, _siteId)!;
                    if (GroundCalculationService.Snapshot(latest, settings) != GroundCalculationService.Snapshot(b, settings))
                        throw new GroundInputException("GroundCalcStale");
                    FillStep.Text = (settings.BackfillStep!.Value / 2).ToString(CultureInfo.CurrentCulture);
                    CalcMessage.Text = Loc.S("GeoStepApplied");
                }
                return;
            }
            if (kind == GroundCalcKind.Pasternak)
            {
                double? Read(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null :
                    ParseOpt(box.Text) is double d && double.IsFinite(d) ? d : throw new GroundInputException("GroundCalcGeometry");
                bool allowLiftOff = AllowLiftOffCheck.IsChecked == true;
                bool iterate = IterateReactionsCheck.IsChecked == true;
                bool coupled = iterate && CoupledNeighborsCheck.IsChecked == true;
                int bedMode = !iterate ? 2 : BedModeBox.SelectedIndex switch { 1 => 3, 2 => 4, _ => 2 };
                int maxIter = ParseI(MaxIterBox.Text, -1);
                double tol = Read(TolBox) ?? -1;
                double relax = Read(RelaxBox) ?? -1;
                settings = settings with
                {
                    Grid = ParseI(SoilGrid.Text, -1),
                    Pasternak = new(
                        Read(Bed1), Read(Bed2), Read(PlateE), Read(PlateNu) ?? .2, Read(PlateH), Read(SoilPad) ?? 6,
                        AllowLiftOff: allowLiftOff,
                        IterateReactions: iterate,
                        CoupledNeighbors: coupled,
                        BedMode: bedMode,
                        MaxIterations: iterate ? maxIter : 15,
                        Tolerance: iterate ? tol : 1e-3,
                        Relaxation: iterate ? relax : 0.6)
                };
            }
            var (result, calculated) = await Task.Run(() => GroundCalculationService.Calculate(b, _foundationId, kind, settings));
            if (!IsLoaded) return;
            var current = GroundSiteBundle.Load(_vm.GroundDb, _siteId)!;
            if (result.InputSnapshotJson != GroundCalculationService.Snapshot(current, calculated.Options))
                throw new GroundInputException("GroundCalcStale");
            _vm.GroundDb.InsertGroundCalcResult(result);
            var list = _vm.GroundDb.GetGroundCalcResults(_siteId)
                .Where(r => r.TargetId == _foundationId && r.TargetType == GroundCalcTargetType.Foundation).ToList();
            CalcsGrid.ItemsSource = list;
            CalcsGrid.SelectedItem = list.First(r => r.Id == result.Id);
            CalcsGrid.ScrollIntoView(CalcsGrid.SelectedItem);
            _vm.RefreshGroundTree();
        }
        catch (GroundInputException ex) { CalcMessage.Text = GroundCalculationService.FormatError(ex); }
        catch (Exception ex) { CalcMessage.Text = ex.Message; }
        finally { CompareFill.IsEnabled = PreviewFill.IsEnabled = RunGroundCalc.IsEnabled = true; FromReactions.IsEnabled = true; }
    }

    void AnalyzeCalc_Click(object sender, RoutedEventArgs e)
    {
        if (CalcsGrid.SelectedItem is GroundCalcResult saved)
            new GroundResultsWindow(_vm, _siteId, saved) { Owner = Window.GetWindow(this) }.Show();
    }

    void Collapse_Click(object sender, RoutedEventArgs e)
    {
        if (report?.CollapseProfile == null || CalcsGrid.SelectedItem is not GroundCalcResult saved) return;
        var site = GroundSiteBundle.Load(_vm.GroundDb, _siteId);
        if (site == null || GroundCalculationService.Snapshot(site, report.Options) != saved.InputSnapshotJson)
        {
            CalcMessage.Text = Loc.S("GroundCalcStale");
            return;
        }
        new CollapseWindow(report, saved.Id) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    void CalcSelected(object sender, SelectionChangedEventArgs e)
    {
        CollapseButton.Visibility = Visibility.Collapsed;
        SavedFill.Visibility = Visibility.Collapsed;
        report = null;
        StressPlot.Visibility = ExpandStress.Visibility = Visibility.Collapsed;
        FromReactions.Visibility = Visibility.Collapsed;
        ExportCalc.IsEnabled = false;
        CalcRows.ItemsSource = null;
        CalcSummary.Text = CalcMessage.Text = Legend.Text = "";
        Plot.Children.Clear();
        // При повторном выборе того же вида эпюры WPF сохраняет индекс и не вызывает PlotChanged.
        PlotKind.SelectedIndex = -1;
        PlotKind.Visibility = Visibility.Collapsed;
        if (CalcsGrid.SelectedItem is not GroundCalcResult r) return;
        try
        {
            var data = ViewModels.Ground.GroundResultsVM.Read([r], r.Id);
            var b = GroundSiteBundle.Load(_vm.GroundDb, _siteId)!;
            bool current = GroundCalculationService.Snapshot(b, data.Options) == r.InputSnapshotJson;
            stressElevation = data.AtBase?.Fl ?? (current ? b.AllFoundations.SingleOrDefault(f => f.Id == r.TargetId)?.Fl : null);
            if (!current)
                CalcMessage.Text = Loc.S("GroundCalcStale");
            report = data;
            if (current && data.CollapseProfile != null && r.CalcKind == GroundCalcKind.Sp22Settlement)
                CollapseButton.Visibility = Visibility.Visible;
            CalcSummary.Text = GroundCalculationService.Summary(data);
            ExportCalc.IsEnabled = true;
            Variants.SelectedItem = Variants.Items.Cast<ComboBoxItem>().FirstOrDefault(i =>
                (i.Tag as Guid?) == data.Options.VariantId);
            Contact.IsChecked = current && data.Options.ContactAtPreparation;
            PreparationChoice.SelectedIndex = current ? (int)data.Options.Preparation : 0;
            SideBox.Text = current ? data.Options.SideGamma?.ToString() ?? "" : "";
            OmitBackfill.IsChecked = data.Coupled != null && data.Options.BackfillKpa == 0;
            BackfillBox.Text = data.Coupled == null ? data.Options.BackfillKpa?.ToString() ?? "" : "";
            UniformBox.Text = data.Options.UniformKpa?.ToString() ?? "";
            AutoFill.IsChecked = data.Options.BackfillStep.HasValue;
            FillStep.Text = (data.Options.BackfillStep ?? 1).ToString();
            FillConfirmed.IsChecked = false;
            SavedFill.Visibility = data.Schedule != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateSurchargePanel();
            MethodBox.SelectedIndex = data.Options.Method - 1;
            TabStrength.IsChecked = data.Options.TabulatedStrength;
            foreach (ListBoxItem item in CalcPits.Items)
                item.IsSelected = data.Options.PitIds?.Contains((int)item.Tag) == true;
            PitBox.Text = data.Options.PitMargin.ToString(CultureInfo.CurrentCulture);
            EeBox.Text = data.Options.EeRatio.ToString(CultureInfo.CurrentCulture);
            SettlementModelBox.SelectedIndex = data.Options.SettlementModel == SettlementModel.FedorovskyBezvolev ? 1 : 0;
            BedFormulaBox.SelectedIndex = data.Options.BedFormula == SubgradeFormula.Shashkin ? 1 : 0;
            CalcKindBox.SelectedIndex = data.Coupled != null ? 3 : r.CalcKind == GroundCalcKind.Sp22RP ? 0 : r.CalcKind == GroundCalcKind.Sp22Settlement ? 1 : 2;
            if (data.Coupled != null && data.Options.Pasternak is { } p)
            {
                FromReactions.Visibility = Visibility.Visible;
                Bed1.Text = p.C1?.ToString() ?? ""; Bed2.Text = p.C2?.ToString() ?? "";
                PlateE.Text = p.PlateEMPa?.ToString() ?? ""; PlateH.Text = p.Thickness?.ToString() ?? "";
                PlateNu.Text = p.PlateNu.ToString(); SoilGrid.Text = data.Options.Grid.ToString(); SoilPad.Text = p.Padding.ToString();
                AllowLiftOffCheck.IsChecked = p.AllowLiftOff;
                IterateReactionsCheck.IsChecked = p.IterateReactions;
                CoupledNeighborsCheck.IsChecked = p.CoupledNeighbors;
                BedModeBox.SelectedIndex = p.BedMode switch { 3 => 1, 4 => 2, _ => 0 };
                MaxIterBox.Text = p.MaxIterations.ToString(CultureInfo.InvariantCulture);
                TolBox.Text = p.Tolerance.ToString(CultureInfo.InvariantCulture);
                RelaxBox.Text = p.Relaxation.ToString(CultureInfo.InvariantCulture);
                IterateOptionsChanged(this, new RoutedEventArgs());
                var plotKeys = new List<string> { "Wmm", "ContactKpa", "BackgroundMm", "GapMm", "C1", "C2", "MeshView" };
                if (data.Coupled.DepthProfile is { Length: > 0 }) plotKeys.Add("DepthProfile");
                PlotKind.ItemsSource = plotKeys.Select(k => Loc.S("GroundCalc" + k)).ToArray();
                PlotKind.Visibility = Visibility.Visible;
                PlotKind.SelectedIndex = 0;
                return;
            }
            if (data.Resistance != null) return;
            PlotKind.ItemsSource = (data.Points.Length > 0 ? new[] { "Layer", "Smm", "Hc", "C1", "C2", "Q" } : new[] { "Layer" })
                .Select(k => Loc.S("GroundCalc" + k)).ToArray();
            PlotKind.Visibility = Visibility.Visible;
            PlotKind.SelectedIndex = data.Points.Length > 0 ? 3 : 0;
        }
        catch (JsonException) { CalcMessage.Text = Loc.S("GroundCalcStale"); }
    }

    void CalcHeader(object sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        e.Column.Header = Loc.S("GroundCalc" + e.PropertyName);
        if (e.Column is DataGridTextColumn c) c.Binding = new Binding(e.PropertyName) { StringFormat = "G6" };
    }

    void ExportCalc_Click(object sender, RoutedEventArgs e)
    {
        if (report == null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = Loc.S(report.Resistance == null ? "GroundCalcFormat" : "GroundCalcCsv") };
        if (dialog.ShowDialog() != true) return;
        try { GroundCalculationService.Export(report, dialog.FileName, PlotKind.SelectedIndex == 0, report.Coupled != null && PlotKind.SelectedIndex == 7); }
        catch (Exception ex) { CalcMessage.Text = ex.Message; }
    }

    void PlotChanged(object sender, SelectionChangedEventArgs e)
    {
        if (report == null || PlotKind.SelectedIndex < 0) return;
        bool stress = report.Coupled == null && PlotKind.SelectedIndex == 0 && report.Layers.Length > 0;
        StressPlot.Visibility = ExpandStress.Visibility = stress ? Visibility.Visible : Visibility.Collapsed;
        Legend.Text = "";
        if (stress) StressPlot.Set(report, stressElevation, SelectStressRow);
        CalcRows.ItemsSource = report.Coupled is { } c
            ? (PlotKind.SelectedIndex == 7 && c.DepthProfile is { Length: > 0 } dp ? dp : c.Nodes)
            : PlotKind.SelectedIndex == 0 ? report.Layers : report.Points;
        DrawCalculation();
    }

    void PlotResized(object sender, SizeChangedEventArgs e) => DrawCalculation();

    void SelectStressRow(StressRow? row)
    {
        CalcRows.SelectedItem = row;
        if (row != null) CalcRows.ScrollIntoView(row);
    }

    void StressRowChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StressPlot.Visibility == Visibility.Visible)
            StressPlot.Select(CalcRows.SelectedItem as StressRow);
    }

    void ExpandStress_Click(object sender, RoutedEventArgs e)
    {
        if (report == null) return;
        var diagram = new StressDiagram { Margin = new Thickness(14) };
        diagram.Set(report, stressElevation, SelectStressRow);
        diagram.Select(CalcRows.SelectedItem as StressRow);
        var window = new Window
        {
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 900, Height = 680, MinWidth = 480, MinHeight = 340, Content = diagram
        };
        window.SetResourceReference(Window.TitleProperty, "GroundStressTitle");
        window.ShowDialog();
    }

    void DrawBed(PasternakReport mesh, double width, double height)
    {
        int mode = PlotKind.SelectedIndex;
        if (mode == 7 && mesh.DepthProfile is { Length: > 0 } dp)
        {
            double maxZ = Math.Max(1e-6, dp[^1].Z);
            double maxSig = Math.Max(1e-6, dp.Max(r => Math.Max(Math.Abs(r.SigmaZpKpa), Math.Abs(r.SigmaXKpa))));
            double maxW = Math.Max(1e-6, dp.Max(r => Math.Abs(r.WMm)));
            void AddCurve(Brush brush, Func<SoilDepthProfileRow, double> val, double scaleMax)
            {
                var poly = new Polyline { Stroke = brush, StrokeThickness = 2 };
                foreach (var row in dp)
                    poly.Points.Add(new(Math.Max(0, val(row)) * width / scaleMax, row.Z * height / maxZ));
                Plot.Children.Add(poly);
            }
            AddCurve(Brushes.SteelBlue, r => r.SigmaZpKpa, maxSig);
            AddCurve(Brushes.SeaGreen, r => r.SigmaXKpa, maxSig);
            AddCurve(Brushes.DarkOrange, r => r.WMm, maxW);
            Legend.Text = string.Format(Loc.S("GroundCalcDepthLegend"), maxSig, maxW, maxZ);
            return;
        }
        bool plateOnly = mode is 1 or 3;
        var nodes = mesh.Nodes;
        var cells = mesh.Cells.Where(t => !plateOnly || t.Plate).ToArray();
        var visible = nodes.Where(t => !plateOnly || t.Area > 0).ToArray();
        double x = visible.Min(p => p.X), y = visible.Max(p => p.Y);
        double scale = Math.Min((width - 4) / (visible.Max(p => p.X) - x), (height - 4) / (y - visible.Min(p => p.Y)));
        Point P(int i) => new((nodes[i].X - x) * scale, (y - nodes[i].Y) * scale);
        double Value(int i) => mode switch { 1 => nodes[i].ContactKpa ?? 0, 2 => nodes[i].BackgroundMm, 3 => nodes[i].GapMm, _ => nodes[i].Wmm };
        double min = mode == 4 ? cells.Min(t => t.C1) : mode == 5 ? cells.Min(t => t.C2) : nodes.Select((_, i) => i).Where(i => !plateOnly || nodes[i].Area > 0).Min(Value);
        double max = mode == 4 ? cells.Max(t => t.C1) : mode == 5 ? cells.Max(t => t.C2) : nodes.Select((_, i) => i).Where(i => !plateOnly || nodes[i].Area > 0).Max(Value);
        var drawing = new DrawingGroup();
        var edges = new HashSet<(int, int)>();
        void Edge(int a, int b)
        {
            var pair = a < b ? (a, b) : (b, a);
            if (!edges.Add(pair)) edges.Remove(pair);
        }
        var palette = Enumerable.Range(0, 101).Select(i => new SolidColorBrush(Color.FromRgb(
            (byte)(30 + 2.1 * i), (byte)(80 + 100 - Math.Abs(2 * i - 100)), (byte)(220 - 1.8 * i)))).ToArray();
        using (var dc = drawing.Open())
        {
            foreach (var t in cells)
            {
                if (t.Plate) { Edge(t.A, t.B); Edge(t.B, t.C); Edge(t.C, t.A); }
                double v = mode switch { 4 => t.C1, 5 => t.C2, _ => (Value(t.A) + Value(t.B) + Value(t.C)) / 3 };
                var brush = mode == 6 ? (t.Plate ? Brushes.SkyBlue : Brushes.LightGray) :
                    palette[max > min ? Math.Clamp((int)(100 * (v - min) / (max - min)), 0, 100) : 50];
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    ctx.BeginFigure(P(t.A), true, true);
                    ctx.LineTo(P(t.B), true, false); ctx.LineTo(P(t.C), true, false);
                }
                dc.DrawGeometry(brush, new Pen(mode == 6 ? Brushes.SlateGray : brush, .55), path);
            }
            var border = new Pen(Brushes.Black, 1.3);
            foreach (var (a, b) in edges) dc.DrawLine(border, P(a), P(b));
        }
        drawing.Freeze();
        Plot.Children.Add(new Image { Source = new DrawingImage(drawing) });
        Legend.Text = mode == 6 ? Loc.S("GroundCalcMeshView") : string.Format(Loc.S("GroundCalcScale"), PlotKind.SelectedItem, min, max);
    }

    void DrawCalculation()
    {
        Plot.Children.Clear();
        double w = Plot.ActualWidth, h = Plot.ActualHeight;
        if (report == null || w < 10 || h < 10) return;
        if (report.Coupled is { } mesh) { DrawBed(mesh, w, h); return; }
        if (report.Layers.Length == 0) return;
        if (PlotKind.SelectedIndex <= 0) return;
        var pts = report.Points;
        if (pts.Length == 0) return;
        int index = PlotKind.SelectedIndex;
        double Value(FieldPoint p) => index switch { 1 => p.Smm, 2 => p.Hc, 3 => p.C1, 4 => p.C2, _ => p.Q };
        double x = pts.Min(p => p.X), y = pts.Min(p => p.Y), dx = pts.Max(p => p.X) - x, dy = pts.Max(p => p.Y) - y;
        double min = pts.Min(Value), maxV = pts.Max(Value);
        double size = Math.Clamp(Math.Min(w, h) / Math.Sqrt(pts.Length), 2, 32);
        double scale = Math.Min((w - size) / Math.Max(dx, .001), (h - size) / Math.Max(dy, .001));
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
            foreach (var p in pts)
            {
                double t = maxV > min ? (Value(p) - min) / (maxV - min) : .5;
                var brush = new SolidColorBrush(Color.FromRgb((byte)(30 + 210 * t), (byte)(80 + 100 * (1 - Math.Abs(2 * t - 1))), (byte)(220 - 180 * t)));
                dc.DrawRectangle(brush, null, new Rect((p.X - x) * scale, (dy - p.Y + y) * scale, size, size));
            }
        drawing.Freeze();
        var img = new Image { Source = new DrawingImage(drawing), Width = dx * scale + size, Height = dy * scale + size };
        Plot.Children.Add(img);
        Legend.Text = string.Format(Loc.S("GroundCalcScale"), PlotKind.SelectedItem, min, maxV);
    }
}
