using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CSground.Calculations.Sp22;
using Microsoft.Win32;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class CollapseWindow : Window
{
    readonly GroundReport report;
    readonly string identity;
    readonly string[] headers = Loc.S("SlHeaders").Split('|');
    CollapseResult? result;

    public CollapseWindow(GroundReport data, int id)
    {
        report = data;
        identity = JsonSerializer.Serialize(new { id, data.CollapseProfile, data.CollapseWidth, data.CollapsePressure, data.Smm, data.AtBase });
        InitializeComponent();
        Basis.Text = string.Format(Loc.S("SlBasis"),id,data.CollapseWidth,data.CollapsePressure,data.Smm,data.Hc,data.AtBase?.Fl);
        Profile.Text = string.Join(Environment.NewLine,data.CollapseProfile!.Select(x =>
            $"{x.Z:R}\t{x.Gravity:R}\t{x.Total:R}\t{x.Soil}"));
    }

    void Changed(object sender, TextChangedEventArgs e)
    {
        if (Confirm == null || e.OriginalSource is not TextBox box || box.IsReadOnly) return;
        Confirm.IsChecked = false;
        ClearResults();
    }

    void WettingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WetWidth == null) return;
        WetWidth.IsEnabled = Wetting.SelectedIndex == 0;
        Confirm.IsChecked = false;
        ClearResults();
    }

    void Reset(object sender, RoutedEventArgs e) => ClearResults();

    void ClearResults()
    {
        result = null;
        Rows.ItemsSource = null;
        Result.Text = "";
        Export.IsEnabled = false;
    }

    static double Number(string s) => double.TryParse(s.Trim().Replace(',','.'),NumberStyles.Float,
        CultureInfo.InvariantCulture,out double v) && double.IsFinite(v) ? v : throw new GroundInputException("SlData");

    static double? Optional(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : Number(box.Text);

    static IEnumerable<string[]> Lines(string s,int min,int max)
    {
        foreach (var line in s.Split('\n',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < min || fields.Length > max) throw new GroundInputException("SlData");
            yield return fields;
        }
    }

    void Calculate(object sender, RoutedEventArgs e)
    {
        ClearResults();
        try
        {
            if (Confirm.IsChecked != true || string.IsNullOrWhiteSpace(SourceBox.Text))
                throw new GroundInputException("SlVerify");
            var nodes = Lines(Profile.Text,3,4).Select(f => new CollapseNode(Number(f[0]),Number(f[1]),Number(f[2]),
                f.Length == 4 ? f[3] : "")).ToArray();
            var curves = Lines(Tests.Text,4,4).GroupBy(f => f[0]).Select(g =>
            {
                double initial = Number(g.First()[1]);
                if (g.Any(f => Number(f[1]) != initial)) throw new GroundInputException("SlCurve");
                return new CollapseCurve(g.Key,initial,g.Select(f => (Number(f[2]),Number(f[3]))).ToArray());
            }).ToArray();
            var limit = Optional(Limit);
            if (limit <= 0) throw new GroundInputException("SlData");
            var r = Collapse.Calculate(report.CollapseWidth!.Value,report.CollapsePressure!.Value,
                Number(Thickness.Text),Number(Bottom.Text),Wetting.SelectedIndex == 0 ? Number(WetWidth.Text) : null,
                report.Smm,Optional(Extra),nodes,curves);
            Result.Text = string.Format(Loc.S("SlResult"),r.LoadMm,r.FullGravityMm,r.GravityMm,r.TypeII ? "II" : "I") + Environment.NewLine +
                (r.TotalMm is double total ? string.Format(Loc.S("SlTotal"),total) +
                    (limit.HasValue ? $"  {total:R} {(total <= limit ? "≤" : ">")} {limit:R}" : "") : Loc.S("SlMissing"));
            result = r;
            Rows.ItemsSource = r.Rows;
            Export.IsEnabled = true;
        }
        catch (GroundInputException ex) { Result.Text = Loc.S(ex.Message) + (ex.Data["SlPoint"] as string ?? ""); }
    }

    void Header(object sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        e.Column.Header = headers[Rows.Columns.Count];
        if (e.PropertyType == typeof(double) && e.Column is DataGridTextColumn col)
            col.Binding = new Binding(e.PropertyName) { StringFormat = "G7" };
    }

    sealed record Input(string Identity,string Thickness,string Bottom,int Wetting,string Width,string Extra,
        string Limit,string Source,string Profile,string Tests);

    void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = Loc.S("SlFormat") };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            WriteInputs(dialog.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message); }
    }

    void WriteInputs(string path)
    {
        File.WriteAllText(path,JsonSerializer.Serialize(new Input(identity,Thickness.Text,Bottom.Text,
                Wetting.SelectedIndex,WetWidth.Text,Extra.Text,Limit.Text,SourceBox.Text,Profile.Text,Tests.Text)));
    }

    void LoadInputs(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Loc.S("SlFormat") };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ReadInputs(dialog.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message); }
    }

    void ReadInputs(string path)
    {
        var input = JsonSerializer.Deserialize<Input>(File.ReadAllText(path));
        if (input?.Identity != identity || input.Wetting is not (0 or 1))
        { MessageBox.Show(this,Loc.S("GroundCalcStale")); return; }
        Confirm.IsChecked = false;
        ClearResults();
        Thickness.Text = input.Thickness;
        Bottom.Text = input.Bottom;
        Wetting.SelectedIndex = input.Wetting;
        WetWidth.Text = input.Width;
        Extra.Text = input.Extra;
        Limit.Text = input.Limit;
        SourceBox.Text = input.Source;
        Profile.Text = input.Profile;
        Tests.Text = input.Tests;
    }

    void ExportCsv(object sender, RoutedEventArgs e)
    {
        if (result == null) return;
        var dialog = new SaveFileDialog { Filter = Loc.S("GroundCalcCsv") };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            WriteCsv(dialog.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message); }
    }

    void WriteCsv(string path)
    {
        if (result == null) return;
        using var file = new StreamWriter(path,false,new UTF8Encoding(true));
        void Line(params object[] values) => file.WriteLine(string.Join(";",values.Select(v =>
        {
            string s = v.ToString() ?? "";
            if (v is string && s.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') s = "'" + s;
            return "\"" + s.Replace("\"","\"\"") + "\"";
        })));
        Line(Basis.Text);
        Line(Loc.S("SlSource"),SourceBox.Text);
        Line(Loc.S("SlThickness"),Thickness.Text,Loc.S("SlBottom"),Bottom.Text);
        Line(Loc.S(Wetting.SelectedIndex == 0 ? "SlAbove" : "SlBelow"),WetWidth.IsEnabled ? WetWidth.Text : "");
        Line(Loc.S("SlExtra"),Extra.Text,Loc.S("SlLimit"),Limit.Text);
        Line(Result.Text);
        Line(Loc.S("SlNote"));
        Line(headers);
        foreach (var r in result.Rows)
            Line(r.Soil,r.Top,r.Bottom,r.Zone,r.Gravity,r.Total,r.Initial,r.Strain,r.K,r.Mm);
        Line(Loc.S("SlProfile"));
        foreach (var fields in Lines(Profile.Text,3,4)) Line(fields);
        Line(Loc.S("SlTests"));
        foreach (var fields in Lines(Tests.Text,4,4)) Line(fields);
    }
}
