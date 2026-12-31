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

    static (double WeightMm, double AdditionalMm) Layer(string[] f) =>
        Collapse.Underlying(Number(f[0]),Number(f[1]),Number(f[2]),Number(f[3]),Number(f[4]),Number(f[5]));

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
            var extra = Optional(Extra);
            string details = "";
            if (!string.IsNullOrWhiteSpace(Underlying.Text))
            {
                if (extra.HasValue) throw new GroundInputException("SlConflict");
                double weight = 0, additional = 0;
                foreach (var f in Lines(Underlying.Text,6,6))
                {
                    var row = Layer(f);
                    weight += row.WeightMm;
                    additional += row.AdditionalMm;
                }
                extra = weight + additional;
                details = Environment.NewLine + string.Format(Loc.S("SlTerms"),weight,additional,extra);
            }
            var r = Collapse.Calculate(report.CollapseWidth!.Value,report.CollapsePressure!.Value,
                Number(Thickness.Text),Number(Bottom.Text),Wetting.SelectedIndex == 0 ? Number(WetWidth.Text) : null,
                report.Smm,extra,nodes,curves);
            if (!string.IsNullOrWhiteSpace(Pair.Text))
            {
                if (!extra.HasValue) throw new GroundInputException("SlMissing");
                var f = Lines(Pair.Text,4,4).ToArray();
                if (f.Length != 1) throw new GroundInputException("SlData");
                var v = f[0].Select(Number).ToArray();
                double delta = Collapse.Difference(r,v[0],v[1],v[2],v[3]);
                details += Environment.NewLine + string.Format(Loc.S("SlDelta"),report.Smm-v[0],
                    r.LoadMm-v[1],r.GravityMm-v[2],extra.Value-v[3],delta);
            }
            if (!string.IsNullOrWhiteSpace(WetR.Text))
            {
                double resistance;
                bool reduction = WetR.Text.Trim() == "1";
                if (reduction) resistance = r.Rows[0].Initial;
                else
                {
                    var lines = Lines(WetR.Text,7,7).ToArray();
                    if (lines.Length != 1) throw new GroundInputException("SlData");
                    var v = lines[0].Select(Number).ToArray();
                    resistance = Collapse.SaturatedResistance(report.CollapseWidth.Value,v[0],v[1],v[2],v[3],
                        v[4],v[5],v[6] == 0 ? null : v[6]);
                }
                double p = report.CollapsePressure.Value;
                details += Environment.NewLine + string.Format(Loc.S(reduction ? "SlRa" : "SlRb"),
                    p,p <= resistance ? "≤" : ">",resistance);
            }
            Result.Text = string.Format(Loc.S("SlResult"),r.LoadMm,r.FullGravityMm,r.GravityMm,r.TypeII ? "II" : "I") + Environment.NewLine +
                (r.TotalMm is double total ? string.Format(Loc.S("SlTotal"),total) +
                    (limit.HasValue ? $"  {total:R} {(total <= limit ? "≤" : ">")} {limit:R}" : "") : Loc.S("SlMissing")) + details;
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
        string Limit,string Source,string Profile,string Tests,string Layers = "",string Pair = "",string Resistance = "");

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
                Wetting.SelectedIndex,WetWidth.Text,Extra.Text,Limit.Text,SourceBox.Text,Profile.Text,Tests.Text,Underlying.Text,Pair.Text,WetR.Text)));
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
        Underlying.Text = input.Layers;
        Pair.Text = input.Pair;
        WetR.Text = input.Resistance;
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
        if (!string.IsNullOrWhiteSpace(Underlying.Text))
        {
            Line(Loc.S("SlLayers"));
            Line(Loc.S("SlLayerHeaders").Split('|'));
            foreach (var f in Lines(Underlying.Text,6,6))
            {
                var row = Layer(f);
                Line(f[0],f[1],f[2],f[3],f[4],f[5],row.WeightMm,row.AdditionalMm);
            }
        }
        if (!string.IsNullOrWhiteSpace(Pair.Text)) Line(Loc.S("SlPair"),Pair.Text);
        if (!string.IsNullOrWhiteSpace(WetR.Text)) Line(Loc.S("SlResistance"),WetR.Text);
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
