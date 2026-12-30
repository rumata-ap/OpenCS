using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CSground.Calculations;
using CSground.Calculations.Sp22;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class SelectionWindow
{
    readonly DatabaseService? database;
    DeformationReport? verification;
    sealed record VerificationRow(SelectionLine Line, string Name, string Check, string Status,
        string Value, string Limit, string Source);

    // Индекс 0 зарезервирован для природной геологии. Удалённый вариант требует нового выбора.
    internal static int VariantIndex(GroundSiteBundle site, Guid? id)
    {
        if (id == null) return 0;
        int index = site.Variants.FindIndex(v => v.Id == id);
        return index < 0 ? -1 : index + 1;
    }

    void InitVerification(DatabaseService db)
    {
        SetResourceReference(TitleProperty, "DefTitle");
        Start.SetResourceReference(ContentControl.ContentProperty, "DefRun");
        SelScopeLabel.SetResourceReference(TextBlock.TextProperty, "DefScope");
        SelLoadRuleLabel.SetResourceReference(TextBlock.TextProperty, "DefLoads");
        SelPairHelpLabel.SetResourceReference(TextBlock.TextProperty, "DefPairHelp");
        SelSourcesLabel.SetResourceReference(TextBlock.TextProperty, "DefBasis");
        GroupTab.SetResourceReference(HeaderedContentControl.HeaderProperty, "DefGroup");
        GroupHelp.SetResourceReference(TextBlock.TextProperty, "DefGroupHelp");
        ((FrameworkElement)Catalog.Parent).Visibility = Estimate.Visibility = Results.Visibility = ((FrameworkElement)Budget.Parent).Visibility =
            ((FrameworkElement)Gap.Parent).Visibility = Visibility.Collapsed;
        Sources.Visibility = Verification.Visibility = Visibility.Visible;
        Tabs.SelectedItem = GroupTab;
        try
        {
            if (db.GetDeformationCheck(site.Site.Id) is not string json) return;
            var saved = JsonSerializer.Deserialize<DeformationReport>(json)!;
            var data = saved.Input;
            var cfg = data.Settings;
            var o = cfg.Options;
            var included = data.Members?.ToHashSet();
            foreach (var m in members) m.Included = included?.Contains(m.Id) ?? true;
            Members.Items.Refresh();
            var map = data.Loads.ToDictionary(l => (l.Id, l.LoadId));
            foreach (var row in loads)
            {
                map.TryGetValue((row.Id, row.Load?.Id), out var old);
                row.Situation = old?.Situation ?? "";
                row.Derived = old?.Derived == true;
            }
            Loads.Items.Refresh();
            Variant.SelectedIndex = VariantIndex(site, o.VariantId);
            foreach (var box in Pits.Children.OfType<CheckBox>())
                box.IsChecked = o.PitIds?.Contains((int)box.Tag) == true;
            Tabulated.IsChecked = o.TabulatedStrength;
            Ee.Text = o.EeRatio.ToString("R");
            MarginBox.Text = o.PitMargin.ToString("R");
            Step.Text = o.BackfillStep?.ToString("R") ?? "";
            Gamma.Text = o.SideGamma?.ToString("R") ?? "";
            Survey.Text = cfg.SurveyStep.ToString("R");
            if (cfg.Materials.Count > 0)
            {
                Material.SelectedIndex = cfg.Materials.Values.First() == PreparationMaterial.Concrete ? 0 : 1;
                Weight.Text = cfg.PadWeights.Values.First().ToString("R");
            }
            Settlement.Text = cfg.SettlementMm.ToString("R");
            Tilt.Text = cfg.Tilt.ToString("R");
            SettlementSource.Text = data.SettlementSource;
            TiltSource.Text = data.TiltSource;
            Basis.Text = data.CaseSource;
            Pairs.Text = string.Join(Environment.NewLine, data.Pairs.Select(p =>
                $"{p.A};{p.B};{p.Limit?.ToString("R") ?? "-"};{p.Source}"));
            if (Variant.SelectedIndex >= 0 && saved.Current(site))
            {
                Confirm.IsChecked = true;
                ShowVerification(saved);
            }
            else
            {
                Status.Foreground = Brushes.Firebrick;
                Status.Text = T(Variant.SelectedIndex < 0 ? "GeoMissing" : "DefStale");
            }
        }
        catch (Exception ex)
        {
            Invalidate();
            Status.Text = F("SelError", ex.Message);
        }
    }

    async Task Verify(DatabaseService db)
    {
        foreach (var grid in new[] { Members, Loads }) { grid.CommitEdit(); grid.CommitEdit(); }
        var selected = members.Where(m => m.Included).Select(m => m.Id).ToArray();
        if (selected.Length == 0)
        {
            Tabs.SelectedItem = GroupTab;
            throw new FormatException(T("DefGroupHelp"));
        }
        Tabs.SelectedItem = CheckTab;
        Verification.IsEnabled = false;
        if (Variant.SelectedIndex < 0)
        {
            Variant.Focus();
            throw new FormatException(T("GeoMissing"));
        }
        if (Confirm.IsChecked != true) throw new FormatException(T("SelConfirmNeeded"));
        var pairs = new List<DeformationPair>();
        foreach (var line in Pairs.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split(';', 4, StringSplitOptions.TrimEntries);
            double value = 0;
            if (fields.Length != 4 || !int.TryParse(fields[0], out int a) || !int.TryParse(fields[1], out int b)
                || !all.ContainsKey(a) || !all.ContainsKey(b) || a == b || fields[3].Length == 0
                || pairs.Any(p => p.A == a && p.B == b || p.A == b && p.B == a)
                || fields[2] != "-" && (!double.TryParse(fields[2].Replace(',', '.'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out value) || !double.IsFinite(value) || value <= 0))
            {
                Pairs.Focus();
                Pairs.Select(Pairs.Text.IndexOf(line, StringComparison.Ordinal), line.Length);
                throw new FormatException(F("SelBad", line, T("DefPairHelp")));
            }
            pairs.Add(new(a, b, value == 0 ? null : value, fields[3]));
        }
        var input = new DeformationInput(ReadSettings([]), loads.Select(l =>
            new DeformationLoad(l.Id, l.Load?.Id, l.Situation.Trim(), l.Derived)).ToArray(),
            [.. pairs], SettlementSource.Text.Trim(), TiltSource.Text.Trim(), Basis.Text.Trim(), selected);
        using var cancel = new CancellationTokenSource();
        active = cancel;
        Tabs.IsEnabled = Start.IsEnabled = false;
        Stop.IsEnabled = true;
        Status.Text = T("DefTitle") + "…";
        var report = await Task.Run(() => GroundDeformation.Run(site, input, cancel.Token));
        cancel.Token.ThrowIfCancellationRequested();
        db.SaveDeformationCheck(site.Site.Id, JsonSerializer.Serialize(report));
        ShowVerification(report);
    }

    VerificationRow Display(SelectionLine l) => new(l, Label(l.Id) + (l.Other is int id ? " / " + Label(id) : ""),
        T(l.Key) + (l.Work.HasValue ? " · " + T("Geo" + l.Work) : "") + (string.IsNullOrEmpty(l.Material) ? "" : " · " + l.Material),
        State(l.Status), Number(l.Value), Number(l.Limit), verification!.Source(l));

    void ShowVerification(DeformationReport report)
    {
        verification = report;
        Status.Foreground = report.Status == LayoutStatus.Passed ? Brushes.DarkGreen : Brushes.Firebrick;
        Status.Text = F("DefSaved", State(report.Status));
        Coverage.Text = F("DefCoverage", report.SkippedLoads, report.Input.Settings.Pairs.Length,
            report.Input.Pairs.Count(p => p.Limit == null), report.MissingPairs);
        Governing.ItemsSource = report.Governing.Select(Display).ToArray();
        DetailsGrid.ItemsSource = report.Lines.OrderByDescending(l => l.Status != LayoutStatus.Passed).Select(Display).ToArray();
        Verification.IsEnabled = Export.IsEnabled = true;
        Tabs.SelectedItem = Verification;
        VerificationTabs.SelectedIndex = report.Status == LayoutStatus.Passed ? 0 : 1;
    }

    void ExportVerification(Action<object?[]> row)
    {
        if (!Export.IsEnabled || verification is not { } report) throw new InvalidOperationException(T("DefStale"));
        row([T("DefTitle"), State(report.Status), T("DefScope")]);
        row([Coverage.Text]);
        row([T("DefGroup"), string.Join(", ", report.Input.Members!.Select(Label))]);
        row([T("DefBasis"), report.Input.CaseSource]);
        row([T("DefSettlement"), report.Input.Settings.SettlementMm, report.Input.SettlementSource]);
        row([T("DefTilt"), report.Input.Settings.Tilt, report.Input.TiltSource]);
        row([report.Snapshot, JsonSerializer.Serialize(report.Input.Settings)]);
        row([T("SelSituation"), T("SelName"), T("SelLoadId"), T("SelLoadName"), T("SelFoot"), T("SelDerived"), "N", "Mx", "My", "Qx", "Qy", "q"]);
        foreach (var l in loads)
            row([l.Situation, Label(l.Id), l.Load?.Id, l.Load?.Name, l.Load?.InFoot, l.Derived, l.Load?.N,
                l.Load?.Mx, l.Load?.My, l.Load?.Qx, l.Load?.Qy, l.Load?.Q]);
        foreach (var p in report.Input.Pairs)
            row([T("SelDiff"), Label(p.A), Label(p.B), p.Limit, p.Source, p.Limit == null ? T("DefExcluded") : ""]);
        foreach (var (title, items) in new[] { ("DefGov", report.Governing), ("SelChecks", report.Lines) })
        {
            row([T(title)]);
            row([T("SelSituation"), T("SelName"), T("SelCheck"), T("SelValue"), T("SelCap"), T("SelStatus"), "h", T("SelSources")]);
            foreach (var d in items.Select(Display))
                row([d.Line.Situation, d.Name, d.Check, d.Line.Value, d.Line.Limit, d.Status, d.Line.Step, d.Source]);
        }
    }
}
