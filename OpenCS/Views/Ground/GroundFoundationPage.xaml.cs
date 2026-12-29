using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Interpolation;
using CSground.Loads;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Карточка фундамента (4 вкладки): геометрия/колонка, нагрузки (кН/тс), сваи/ростверк, расчёты.</summary>
public partial class GroundFoundationPage : UserControl
{
    public sealed class LoadDisplayRow
    {
        public int Id { get; set; }
        public int Num { get; set; }
        public string Name { get; set; } = "";
        public double N { get; set; }
        public double Mx { get; set; }
        public double My { get; set; }
        public double Qx { get; set; }
        public double Qy { get; set; }
        public double Q { get; set; }
        public bool InFoot { get; set; }
        public bool IsGoverning { get; set; }

        internal bool HasCanonical { get; set; }
        internal double CanonN, CanonMx, CanonMy, CanonQx, CanonQy, CanonQ;
        internal double ShownN, ShownMx, ShownMy, ShownQx, ShownQy, ShownQ;
    }

    public sealed record EnumChoice<T>(T Value, string Display);

    readonly AppViewModel _vm;
    readonly int _siteId;
    readonly int _foundationId;
    GroundFoundation? _f;
    readonly ObservableCollection<GroundFoundationLoad> _loadsKn = [];
    readonly ObservableCollection<LoadDisplayRow> _loadRows = [];
    readonly ObservableCollection<GroundPile> _piles = [];
    bool _displayInTf;
    bool _loadingFieldSettings;

    public GroundFoundationPage(AppViewModel vm, int siteId, int foundationId, int initialTab = 0, int? resultId = null)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        _foundationId = foundationId;
        var structures = vm.GroundDb.GetGroundStructures(siteId).ToDictionary(s => s.Id);
        foreach (var pit in vm.GroundDb.GetGroundPits(siteId))
            CalcPits.Items.Add(new ListBoxItem { Tag = pit.Id,
                Content = $"{pit.Name} · {structures[pit.StructureId].Name} · {pit.Bottom:G}" });
        GeologyWindow.Populate(Variants, vm.GroundDb.GetGeologyVariants(siteId).Where(v => !v.Draft));
        UpdatePitPanel();
        LoadsGrid.ItemsSource = _loadRows;
        PilesGrid.ItemsSource = _piles;
        RefreshPileEnumChoices();
        LoadAll();
        if (resultId.HasValue)
            CalcsGrid.SelectedItem = CalcsGrid.Items.OfType<GroundCalcResult>().FirstOrDefault(r=>r.Id==resultId);
        MainTabs.SelectedIndex = Math.Clamp(initialTab, 0, MainTabs.Items.Count - 1);
        _vm.PropertyChanged += OnVmPropertyChanged;
        Unloaded += (_, _) => _vm.PropertyChanged -= OnVmPropertyChanged;
    }

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.LangID))
        {
            DrawOutline();
            UpdateMeshSummary();
            RefreshLoadFieldSummary();
            RefreshPileEnumChoices();
            GroundGridHelper.SafeRefresh(PilesGrid);
        }
    }

    void RefreshPileEnumChoices()
    {
        PileTypeCol.ItemsSource = new[]
        {
            new EnumChoice<GroundPileType>(GroundPileType.Driven, Loc.S("GroundPileType_Driven")),
            new EnumChoice<GroundPileType>(GroundPileType.Bored, Loc.S("GroundPileType_Bored")),
            new EnumChoice<GroundPileType>(GroundPileType.Shell, Loc.S("GroundPileType_Shell")),
            new EnumChoice<GroundPileType>(GroundPileType.Screw, Loc.S("GroundPileType_Screw"))
        };
        WorkingModeCol.ItemsSource = new[]
        {
            new EnumChoice<GroundPileWorkingMode>(GroundPileWorkingMode.Friction, Loc.S("GroundPileMode_Friction")),
            new EnumChoice<GroundPileWorkingMode>(GroundPileWorkingMode.EndBearing, Loc.S("GroundPileMode_EndBearing"))
        };
    }

    static double? ParseOpt(string? s) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    static double ParseD(string? s, double def = 0) => ParseOpt(s) ?? def;
    static int ParseI(string? s, int def = 1) => int.TryParse((s ?? "").Trim(), out var v) ? v : def;

    void LoadAll()
    {
        _f = _vm.GroundDb.GetGroundFoundationsBySite(_siteId).FirstOrDefault(f => f.Id == _foundationId);
        if (_f is null) return;

        NameBox.Text = _f.Name;
        KindCombo.SelectedIndex = (int)_f.Kind;
        XBox.Text = _f.X?.ToString(CultureInfo.InvariantCulture) ?? "";
        YBox.Text = _f.Y?.ToString(CultureInfo.InvariantCulture) ?? "";
        BBox.Text = _f.B?.ToString(CultureInfo.InvariantCulture) ?? "";
        LBox.Text = _f.L?.ToString(CultureInfo.InvariantCulture) ?? "";
        D1Box.Text = _f.D1?.ToString(CultureInfo.InvariantCulture) ?? "";
        FlBox.Text = _f.Fl?.ToString(CultureInfo.InvariantCulture) ?? "";
        HBox.Text = _f.H?.ToString(CultureInfo.InvariantCulture) ?? "";
        AlfaBox.Text = _f.AlfaDeg?.ToString(CultureInfo.InvariantCulture) ?? "";
        BasementCheck.IsChecked = _f.Basement;
        DbBox.Text = _f.Db?.ToString(CultureInfo.InvariantCulture) ?? "";
        HsBox.Text = _f.Hs?.ToString(CultureInfo.InvariantCulture) ?? "";
        HcfBox.Text = _f.Hcf?.ToString(CultureInfo.InvariantCulture) ?? "";
        YcfBox.Text = (_f.Ycf ?? 22.0).ToString(CultureInfo.InvariantCulture);
        var plateParams = _f.GetPlateParams();
        PlateEPropBox.Text = plateParams?.PlateEMPa?.ToString(CultureInfo.InvariantCulture) ?? "";
        PlateNuPropBox.Text = (plateParams?.PlateNu ?? 0.2).ToString(CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(PlateE.Text) && plateParams?.PlateEMPa is double pe)
        {
            PlateE.Text = pe.ToString(CultureInfo.InvariantCulture);
            PlateNu.Text = plateParams.PlateNu.ToString(CultureInfo.InvariantCulture);
        }
        LoadOutline();

        _loadsKn.Clear();
        foreach (var l in _vm.GroundDb.GetGroundFoundationLoads(_foundationId))
            _loadsKn.Add(l);
        RebuildLoadRows();
        LoadFieldSettings();

        _piles.Clear();
        foreach (var p in _vm.GroundDb.GetGroundPiles(_foundationId))
            _piles.Add(p);

        var gridParams = _f.GetPileGridParams();
        if (gridParams is not null)
        {
            POriginXBox.Text = gridParams.OriginX.ToString(CultureInfo.InvariantCulture);
            POriginYBox.Text = gridParams.OriginY.ToString(CultureInfo.InvariantCulture);
            PNxBox.Text = gridParams.Nx.ToString(CultureInfo.InvariantCulture);
            PNyBox.Text = gridParams.Ny.ToString(CultureInfo.InvariantCulture);
            PSxBox.Text = gridParams.StepX.ToString(CultureInfo.InvariantCulture);
            PSyBox.Text = gridParams.StepY.ToString(CultureInfo.InvariantCulture);
            PAngleBox.Text = gridParams.AngleDeg.ToString(CultureInfo.InvariantCulture);
            PLenBox.Text = gridParams.LengthM.ToString(CultureInfo.InvariantCulture);
            PSizeABox.Text = gridParams.SizeA.ToString(CultureInfo.InvariantCulture);
            PSizeBBox.Text = gridParams.SizeB.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            POriginXBox.Text = (_f.X ?? 0).ToString(CultureInfo.InvariantCulture);
            POriginYBox.Text = (_f.Y ?? 0).ToString(CultureInfo.InvariantCulture);
            PNxBox.Text = "2";
            PNyBox.Text = "2";
            PSxBox.Text = "1.0";
            PSyBox.Text = "1.0";
            PAngleBox.Text = "0";
            PLenBox.Text = "10";
            PSizeABox.Text = "0.3";
            PSizeBBox.Text = "0.3";
        }

        UpdatePileTabAvailability();
        RefreshCentroidColumn();
        RedrawPileSketch();
        RefreshLoadFieldSummary();

        CalcsGrid.ItemsSource = _vm.GroundDb.GetGroundCalcResults(_siteId)
            .Where(r => r.TargetType == GroundCalcTargetType.Foundation && r.TargetId == _foundationId)
            .ToList();
    }

    void UpdatePileTabAvailability()
    {
        var isPile = _f?.Kind == GroundFoundationKind.Pile;
        NotPileNotice.Visibility = isPile ? Visibility.Collapsed : Visibility.Visible;
        PileEditorPanel.IsEnabled = isPile;
    }

    void RefreshCentroidColumn()
    {
        CoverageNotice.Visibility = Visibility.Collapsed;
        if (_f is null) return;
        try
        {
            var c = FoundationCentroid.Get(_f);
            var vb = new GroundInterpolationService(_vm.GroundDb).InterpolatePoint(_siteId, c.X, c.Y);
            vb.Id = $"{_f.Name} ({c.X:F2}, {c.Y:F2})";
            double? tipElev = _piles.Count > 0 ? _piles.Min(p => p.ZTip ?? ((_f.Fl ?? vb.ZTop) - p.LengthM)) : null;
            CentroidColumnView.SetVirtualBorehole(vb, footingElev: _f.Fl, pileTipElev: tipElev);
            var coverage = FoundationCentroid.Extrapolation(_f, _vm.GroundDb.GetGroundBores(_siteId));
            if (coverage is null || coverage.Value.Center > 1e-5 || coverage.Value.Extent > 1e-5)
            {
                var key = coverage is null ? "GroundNoBoreArea" :
                    coverage.Value.Center > 1e-5 ? "GroundOutsideCenter" : "GroundOutsideEdge";
                CoverageLabel.SetResourceReference(System.Windows.Documents.Run.TextProperty, key);
                CoverageDistance.Text = coverage is { } d ? $" {(d.Center > 1e-5 ? d.Center : d.Extent):0.###} " : "";
                CoverageUnit.Text = "";
                if (coverage != null)
                    CoverageUnit.SetResourceReference(System.Windows.Documents.Run.TextProperty, "GroundUnitM");
                CoverageNotice.Visibility = Visibility.Visible;
            }
        }
        catch
        {
            CentroidColumnView.SetVirtualBorehole(null);
        }
    }

    static double ResolveCanonical(bool hasCanon, double canon, double shown, double current, double k) =>
        hasCanon && Math.Abs(current - shown) < 1e-12
            ? canon
            : GroundUnits.RoundLoadDisplay(current * k);

    void RebuildLoadRows()
    {
        _loadRows.Clear();
        double k = _displayInTf ? 1.0 / GroundUnits.TonForceToKn : 1.0;
        foreach (var l in _loadsKn)
        {
            var n = GroundUnits.RoundLoadDisplay(l.N * k);
            var mx = GroundUnits.RoundLoadDisplay(l.Mx * k);
            var my = GroundUnits.RoundLoadDisplay(l.My * k);
            var qx = GroundUnits.RoundLoadDisplay(l.Qx * k);
            var qy = GroundUnits.RoundLoadDisplay(l.Qy * k);
            var q = GroundUnits.RoundLoadDisplay(l.Q * k);
            _loadRows.Add(new LoadDisplayRow
            {
                Id = l.Id,
                Num = l.Num,
                Name = l.Name,
                N = n,
                Mx = mx,
                My = my,
                Qx = qx,
                Qy = qy,
                Q = q,
                InFoot = l.InFoot,
                IsGoverning = l.IsGoverning,
                HasCanonical = true,
                CanonN = l.N,
                CanonMx = l.Mx,
                CanonMy = l.My,
                CanonQx = l.Qx,
                CanonQy = l.Qy,
                CanonQ = l.Q,
                ShownN = n,
                ShownMx = mx,
                ShownMy = my,
                ShownQx = qx,
                ShownQy = qy,
                ShownQ = q
            });
        }
    }

    void SyncRowsToCanonical()
    {
        double k = _displayInTf ? GroundUnits.TonForceToKn : 1.0;
        _loadsKn.Clear();
        foreach (var r in _loadRows)
        {
            _loadsKn.Add(new GroundFoundationLoad
            {
                Id = r.Id,
                FoundationId = _foundationId,
                Num = r.Num,
                Name = r.Name ?? "",
                N = ResolveCanonical(r.HasCanonical, r.CanonN, r.ShownN, r.N, k),
                Mx = ResolveCanonical(r.HasCanonical, r.CanonMx, r.ShownMx, r.Mx, k),
                My = ResolveCanonical(r.HasCanonical, r.CanonMy, r.ShownMy, r.My, k),
                Qx = ResolveCanonical(r.HasCanonical, r.CanonQx, r.ShownQx, r.Qx, k),
                Qy = ResolveCanonical(r.HasCanonical, r.CanonQy, r.ShownQy, r.Qy, k),
                Q = ResolveCanonical(r.HasCanonical, r.CanonQ, r.ShownQ, r.Q, k),
                InFoot = r.InFoot,
                IsGoverning = r.IsGoverning
            });
        }
    }

    void LoadFieldSettings()
    {
        if (_f is null) return;
        _loadingFieldSettings = true;
        var fp = _f.GetLoadFieldParams();
        IncludeInInteractionCheck.IsChecked = !fp.ExcludeFromInteraction;
        FieldSourcePanel.Visibility = SldMesh.IsImported(_f) ? Visibility.Visible : Visibility.Collapsed;
        FieldSourceCombo.SelectedIndex = fp.SourcePreference switch
        {
            LoadFieldSourcePreference.GoverningLoad => 1,
            LoadFieldSourcePreference.SldMeshElements => 2,
            _ => 0
        };
        _loadingFieldSettings = false;
    }

    void FieldSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingFieldSettings || _f is null) return;
        ApplyFieldSettingsAndSave();
    }

    void FieldSourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingFieldSettings || _f is null) return;
        ApplyFieldSettingsAndSave();
    }

    void ApplyFieldSettingsAndSave()
    {
        if (_f is null) return;
        var fp = new GroundFoundationFieldParams
        {
            ExcludeFromInteraction = IncludeInInteractionCheck.IsChecked != true,
            SourcePreference = FieldSourceCombo.SelectedIndex switch
            {
                1 => LoadFieldSourcePreference.GoverningLoad,
                2 => LoadFieldSourcePreference.SldMeshElements,
                _ => LoadFieldSourcePreference.Auto
            }
        };
        _f.SetLoadFieldParams(fp);
        _vm.GroundDb.UpdateGroundFoundation(_f);
        _vm.MarkDirty();
        RefreshLoadFieldSummary();
    }

    void LoadsGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        GroundGridHelper.FlushEditingElement(e.EditingElement);
        if (e.Row.Item is LoadDisplayRow editedRow && editedRow.IsGoverning)
        {
            foreach (var r in _loadRows)
            {
                if (!ReferenceEquals(r, editedRow) && r.IsGoverning)
                    r.IsGoverning = false;
            }
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                GroundGridHelper.SafeRefresh(LoadsGrid);
                SyncRowsToCanonical();
                RefreshLoadFieldSummary();
            });
        }
        else
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                SyncRowsToCanonical();
                RefreshLoadFieldSummary();
            });
        }
    }

    void RefreshLoadFieldSummary()
    {
        if (_f is null || LoadFieldSummaryText is null) return;
        var field = SiteLoadFieldBuilder.BuildFoundation(_f, "", _loadsKn, _piles, new SiteLoadFieldOptions());

        if (field.ExcludedFromInteraction)
        {
            LoadFieldSummaryText.Text = Loc.S("GroundLoadFieldSummaryExcluded");
            LoadFieldConvPileText.Visibility = Visibility.Collapsed;
            LoadFieldWarningsText.Visibility = Visibility.Collapsed;
            return;
        }

        if (field.Summary.PatchCount == 0)
        {
            LoadFieldSummaryText.Text = Loc.S("GroundLoadFieldSummaryEmpty");
        }
        else
        {
            var srcName = GroundLoadFieldService.SourceDisplayName(field.SourceKind);
            var z = field.Summary.BaseElevationZ ?? 0.0;
            LoadFieldSummaryText.Text = field.Summary.HasPartialLiftOff
                ? string.Format(Loc.S("GroundLoadFieldSummaryLiftOff"),
                    srcName, field.Summary.PatchCount, z,
                    field.Summary.ActiveArea, field.Summary.TotalForceN,
                    field.Summary.AvgPressureQ, field.Summary.MinPressureQ, field.Summary.MaxPressureQ,
                    field.Summary.FootprintArea)
                : string.Format(Loc.S("GroundLoadFieldSummary"),
                    srcName, field.Summary.PatchCount, z,
                    field.Summary.ActiveArea, field.Summary.TotalForceN,
                    field.Summary.AvgPressureQ, field.Summary.MinPressureQ, field.Summary.MaxPressureQ);
        }

        if (field.ConventionalPile is { } cp)
        {
            LoadFieldConvPileText.Text = string.Format(Loc.S("GroundLoadFieldConvPileInfo"),
                cp.PileCount, cp.CharacteristicSpacingM, cp.CharacteristicSizeM,
                cp.MarginM, cp.TipElevationZ, cp.FootprintAreaM2);
            LoadFieldConvPileText.Visibility = Visibility.Visible;
        }
        else
        {
            LoadFieldConvPileText.Visibility = Visibility.Collapsed;
        }

        var diags = GroundLoadFieldService.FormatDiagnostics(field.Diagnostics);
        if (diags.Count > 0)
        {
            LoadFieldWarningsText.Text = string.Join(" ", diags);
            LoadFieldWarningsText.Visibility = Visibility.Visible;
        }
        else
        {
            LoadFieldWarningsText.Visibility = Visibility.Collapsed;
        }
    }

    void LoadUnit_Changed(object sender, RoutedEventArgs e)
    {
        if (LoadsGrid is null) return;
        GroundGridHelper.CommitEdits(LoadsGrid);
        SyncRowsToCanonical();
        _displayInTf = UnitTfRadio.IsChecked == true;
        RebuildLoadRows();
    }

    void SaveGeometry_Click(object sender, RoutedEventArgs e)
    {
        if (_f is null) return;
        if (!CommitOutline()) return;
        _f.Name = NameBox.Text.Trim();
        _f.Kind = KindCombo.SelectedIndex switch { 1 => GroundFoundationKind.Strip, 2 => GroundFoundationKind.Raft, 3 => GroundFoundationKind.Pile, _ => GroundFoundationKind.Column };
        _f.X = ParseOpt(XBox.Text);
        _f.Y = ParseOpt(YBox.Text);
        _f.B = ParseOpt(BBox.Text);
        _f.L = ParseOpt(LBox.Text);
        _f.D1 = ParseOpt(D1Box.Text);
        _f.Fl = ParseOpt(FlBox.Text);
        _f.H = ParseOpt(HBox.Text);
        _f.AlfaDeg = ParseOpt(AlfaBox.Text);
        _f.Basement = BasementCheck.IsChecked == true;
        _f.Db = ParseOpt(DbBox.Text);
        _f.Hs = ParseOpt(HsBox.Text);
        _f.Hcf = ParseOpt(HcfBox.Text);
        _f.Ycf = ParseOpt(YcfBox.Text) ?? 22.0;
        if (string.IsNullOrWhiteSpace(PlateEPropBox.Text))
        {
            _f.SetPlateParams(null);
        }
        else
        {
            double? pe = ParseOpt(PlateEPropBox.Text);
            double? pnu = ParseOpt(PlateNuPropBox.Text) ?? 0.2;
            if (!(pe > 0 && pnu >= 0 && pnu < 0.5 && double.IsFinite(pe.Value + pnu.Value)))
            {
                _vm.LogService.Error(Loc.S("GroundCalcPlate"));
                return;
            }
            _f.SetPlateParams(new GroundFoundationPlateParams { PlateEMPa = pe, PlateNu = pnu.Value });
            PlateE.Text = pe.Value.ToString(CultureInfo.InvariantCulture);
            PlateNu.Text = pnu.Value.ToString(CultureInfo.InvariantCulture);
        }
        _outlineEdited = false;

        _vm.GroundDb.UpdateGroundFoundation(_f);
        UpdatePileTabAvailability();
        RefreshCentroidColumn();
        RedrawPileSketch();
        RefreshLoadFieldSummary();
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }

    void AddLoad_Click(object sender, RoutedEventArgs e)
    {
        var next = _loadRows.Count == 0 ? 1 : _loadRows.Max(r => r.Num) + 1;
        var makeGoverning = _loadRows.All(r => !r.IsGoverning);
        _loadRows.Add(new LoadDisplayRow { Num = next, Name = $"РСН-{next}", InFoot = true, IsGoverning = makeGoverning });
        SyncRowsToCanonical();
        RefreshLoadFieldSummary();
    }

    void DeleteLoad_Click(object sender, RoutedEventArgs e)
    {
        if (LoadsGrid.SelectedItem is LoadDisplayRow row)
        {
            if (row.Id > 0) _vm.GroundDb.DeleteGroundFoundationLoad(row.Id);
            _loadRows.Remove(row);
            SyncRowsToCanonical();
            RefreshLoadFieldSummary();
            _vm.MarkDirty();
            _vm.RefreshGroundTree();
        }
    }

    void SaveLoads_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(LoadsGrid);
        bool seenGov = false;
        foreach (var r in _loadRows)
        {
            if (r.IsGoverning)
            {
                if (seenGov) r.IsGoverning = false;
                else seenGov = true;
            }
        }
        SyncRowsToCanonical();
        for (var i = 0; i < _loadsKn.Count; i++)
        {
            var l = _loadsKn[i];
            if (l.Id > 0) _vm.GroundDb.UpdateGroundFoundationLoad(l);
            else _vm.GroundDb.InsertGroundFoundationLoad(l);
        }
        RebuildLoadRows();
        RefreshLoadFieldSummary();
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }

    GroundPileGridParams ReadPileGridParams() => new()
    {
        OriginX = ParseD(POriginXBox.Text, _f?.X ?? 0),
        OriginY = ParseD(POriginYBox.Text, _f?.Y ?? 0),
        Nx = Math.Max(1, ParseI(PNxBox.Text, 2)),
        Ny = Math.Max(1, ParseI(PNyBox.Text, 2)),
        StepX = Math.Max(0.3, ParseD(PSxBox.Text, 1.0)),
        StepY = Math.Max(0.3, ParseD(PSyBox.Text, 1.0)),
        AngleDeg = ParseD(PAngleBox.Text, 0.0),
        LengthM = Math.Max(1.0, ParseD(PLenBox.Text, 10.0)),
        SizeA = Math.Max(0.1, ParseD(PSizeABox.Text, 0.3)),
        SizeB = Math.Max(0.1, ParseD(PSizeBBox.Text, 0.3))
    };

    void GeneratePiles_Click(object sender, RoutedEventArgs e)
    {
        var gp = ReadPileGridParams();
        _f?.SetPileGridParams(gp);

        var tpl = new GroundPile
        {
            FoundationId = _foundationId,
            PileType = GroundPileType.Driven,
            SectionShape = GroundPileSectionShape.Square,
            SizeA = gp.SizeA,
            SizeB = gp.SizeB,
            LengthM = gp.LengthM,
            WorkingMode = GroundPileWorkingMode.Friction
        };
        var generated = PileGridGenerator.Generate(
            gp.OriginX,
            gp.OriginY,
            gp.Nx,
            gp.Ny,
            gp.StepX,
            gp.StepY,
            gp.AngleDeg,
            tpl);

        _piles.Clear();
        foreach (var p in generated) _piles.Add(p);
        RedrawPileSketch();
    }

    void SavePiles_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(PilesGrid);
        if (_f is not null)
        {
            _f.SetPileGridParams(ReadPileGridParams());
            _vm.GroundDb.UpdateGroundFoundation(_f);
        }
        _vm.GroundDb.ReplaceGroundPiles(_foundationId, _piles.ToList());
        RefreshCentroidColumn();
        RefreshLoadFieldSummary();
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }

    void PilesGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit)
            return;
        GroundGridHelper.FlushEditingElement(e.EditingElement);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, RedrawPileSketch);
    }

    void PileSketchCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawPileSketch();

    void RedrawPileSketch()
    {
        PileSketchCanvas.Children.Clear();
        double w = PileSketchCanvas.ActualWidth;
        double h = PileSketchCanvas.ActualHeight;
        if (w < 60 || h < 60 || _f == null) return;

        var outline = Footprint();
        var conv = _f.Kind == GroundFoundationKind.Pile && _piles.Count > 0
            ? ConventionalPileFootprintBuilder.Build(_f, _piles)
            : null;
        var xs = outline.Select(p => p.X)
            .Concat(conv?.Outline.Select(p => p.X) ?? [])
            .Concat(_piles.SelectMany(p => new[] { p.X - p.SizeA / 2, p.X + p.SizeA / 2 }))
            .ToArray();
        var ys = outline.Select(p => p.Y)
            .Concat(conv?.Outline.Select(p => p.Y) ?? [])
            .Concat(_piles.SelectMany(p => new[] { p.Y - p.SizeB / 2, p.Y + p.SizeB / 2 }))
            .ToArray();
        if (xs.Length == 0 || !xs.All(double.IsFinite) || !ys.All(double.IsFinite)) return;
        double minX = xs.Min(), maxX = xs.Max();
        double minY = ys.Min(), maxY = ys.Max();
        double spanX = Math.Max(1.0, maxX - minX);
        double spanY = Math.Max(1.0, maxY - minY);
        double scale = Math.Min((w - 50) / spanX, (h - 50) / spanY);
        double cx = (minX + maxX) * 0.5;
        double cy = (minY + maxY) * 0.5;
        double X(double x) => w * 0.5 + (x - cx) * scale;
        double Y(double y) => h * 0.5 - (y - cy) * scale;

        // Граница условного фундамента по п. 7.4.9 СП 24.13330 (пунктир).
        if (conv is { Outline.Length: >= 3 })
        {
            var convPoly = new Polygon
            {
                Points = new PointCollection(conv.Outline.Select(p => new Point(X(p.X), Y(p.Y)))),
                Stroke = Brushes.SeaGreen,
                StrokeThickness = 1.4,
                StrokeDashArray = [5, 3],
                Fill = new SolidColorBrush(Color.FromArgb(18, 16, 185, 129))
            };
            PileSketchCanvas.Children.Add(convPoly);
        }

        // Контур ростверка в тех же координатах, что и сваи.
        if (outline.Count >= 3)
        {
            var cap = new Polygon
            {
                Points = new PointCollection(outline.Select(p => new Point(X(p.X), Y(p.Y)))),
                Stroke = Brushes.DimGray,
                StrokeThickness = 1.4,
                Fill = new SolidColorBrush(Color.FromArgb(24, 234, 88, 12))
            };
            PileSketchCanvas.Children.Add(cap);
        }

        foreach (var p in _piles)
        {
            double pw = Math.Max(8, p.SizeA * scale);
            double ph = Math.Max(8, p.SizeB * scale);
            Shape sh = p.SectionShape == GroundPileSectionShape.Square
                ? new Rectangle { Width = pw, Height = ph, Fill = Brushes.SandyBrown, Stroke = Brushes.SaddleBrown, StrokeThickness = 1.0 }
                : new Ellipse { Width = pw, Height = pw, Fill = Brushes.SandyBrown, Stroke = Brushes.SaddleBrown, StrokeThickness = 1.0 };
            Canvas.SetLeft(sh, X(p.X) - pw * 0.5);
            Canvas.SetTop(sh, Y(p.Y) - ph * 0.5);
            PileSketchCanvas.Children.Add(sh);

            var tb = new TextBlock { Text = p.Num.ToString(), FontSize = 9.5, Foreground = Brushes.Black };
            Canvas.SetLeft(tb, X(p.X) + pw * 0.5 + 2);
            Canvas.SetTop(tb, Y(p.Y) - 7);
            PileSketchCanvas.Children.Add(tb);
        }
    }
}
