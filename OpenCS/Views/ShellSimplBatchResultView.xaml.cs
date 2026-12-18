using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CScore;
using CsvHelper;
using System.Globalization;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS.Views;

public partial class ShellSimplBatchResultView : System.Windows.Controls.UserControl
{
    private readonly AppViewModel _app;
    private readonly CalcTask _task;

    public ShellSimplBatchResultView(CalcResult result, CalcTask task, AppViewModel app)
    {
        _app = app;
        _task = task;
        InitializeComponent();
        var vm = new ShellSimplBatchResultVM(result, task);
        DataContext = vm;
        // Колонки DataGrid не наследуют DataContext — колонка Кисп,Q задаётся здесь.
        if (vm.HasShear) EtaQColumn.Visibility = Visibility.Visible;
        RowsGrid.SelectionChanged += (_, _) =>
        {
            CreateTaskBtn.IsEnabled = RowsGrid.SelectedItem != null;
        };
    }

    private ShellSimplBatchRow? SelectedRow
        => RowsGrid.SelectedItem as ShellSimplBatchRow;

    private void RowsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SelectedRow != null)
            CreateTask();
    }

    private void CreateTask_Click(object sender, RoutedEventArgs e)
        => CreateTask();

    private void CreateTask()
    {
        if (SelectedRow is { } row)
            BatchRowTask.CreateAndRun(_app, _task, row.Num);
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var vm = DataContext as ShellSimplBatchResultVM;
        if (vm == null || vm.Rows.Count == 0) return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = Loc.S("ExportCsv") + "|*.csv",
            DefaultExt = ".csv",
            FileName = $"{_task.Tag}_batch.csv"
        };
        if (dlg.ShowDialog() != true) return;

        using var writer = new StreamWriter(dlg.FileName, false, System.Text.Encoding.UTF8);
        var cfg = new CsvHelper.Configuration.CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true
        };
        using var csv = new CsvWriter(writer, cfg);

        csv.WriteField("#"); csv.WriteField("Label"); csv.WriteField(Loc.S("ShellSimplColEtaMax")); csv.WriteField(Loc.S("PlateShearColEtaQ")); csv.WriteField("Status");
        csv.NextRecord();

        foreach (var r in vm.Rows)
        {
            csv.WriteField(r.Num); csv.WriteField(r.Label); csv.WriteField(r.EtaMaxDisplay); csv.WriteField(r.EtaQDisplay); csv.WriteField(r.Status);
            csv.NextRecord();
        }
    }
}

public class ShellSimplBatchRow : ViewModelBase, IBatchVerdictRow
{
    /// <summary>Причина строки.</summary>
    public BatchVerdictView Reason { get; set; } = BatchVerdictView.Empty;
    public int Num { get; set; }
    public string Label { get; set; } = "";
    public double EtaMax { get; set; }
    public string EtaMaxDisplay => EtaMax >= 1e9 ? "∞" : Math.Round(EtaMax, 2).ToString("F2");
    /// <summary>Кисп,Q по поперечной силе; null — Qx = Qy = 0 или ПС2.</summary>
    public double? EtaQ { get; set; }
    public string EtaQDisplay => EtaQ is not double q ? "—" : q >= 1e9 ? "∞" : Math.Round(q, 2).ToString("F2");
    public string Status { get; set; } = "";
    public bool Ok { get; set; }
}

public class ShellSimplBatchResultVM : ViewModelBase
{
    public string Title { get; }
    public string Summary { get; }
    public Brush StatusBrush { get; }
    public ObservableCollection<ShellSimplBatchRow> Rows { get; } = [];
    /// <summary>Хотя бы в одной строке проверена поперечная сила.</summary>
    public bool ShearExcluded { get; }
    public bool HasShear => Rows.Any(r => r.EtaQ.HasValue);

    public ShellSimplBatchResultVM(CalcResult result, CalcTask task)
    {
        Title = task.Tag;
        var doc = JsonSerializer.Deserialize<JsonElement>(result.DataJson);
        ShearExcluded = doc.TryGetProperty("ignore_shear", out var skip) && skip.ValueKind == JsonValueKind.True;

        int total = doc.GetProperty("total").GetInt32();
        int okCount = doc.GetProperty("converged_count").GetInt32();
        bool allOk = okCount == total;

        StatusBrush = allOk
            ? new SolidColorBrush(Color.FromArgb(70, 80, 180, 80))
            : new SolidColorBrush(Color.FromArgb(60, 192, 57, 43));

        int idx = 0;
        foreach (var r in doc.GetProperty("rows").EnumerateArray())
        {
            idx++;
            var row = new ShellSimplBatchRow
            {
                Num = r.TryGetProperty("num", out var nv) && nv.ValueKind == JsonValueKind.Number
                    ? nv.GetInt32() : idx,
                Label = r.GetProperty("label").GetString() ?? "",
                Ok = r.GetProperty("status").GetString() == "ok",
                Reason = new BatchVerdictView(CScore.Batch.BatchRowVerdictReader.Read(result.TaskKind, r)),
            };
            row.Status = row.Reason.StatusText;
            if (r.TryGetProperty("eta_max", out var em) && em.ValueKind == System.Text.Json.JsonValueKind.Number)
                row.EtaMax = em.GetDouble();
            if (r.TryGetProperty("eta_q", out var eq) && eq.ValueKind == JsonValueKind.Number)
                row.EtaQ = eq.GetDouble();
            Rows.Add(row);
        }

        Summary = string.Format(CultureInfo.CurrentCulture, Loc.S("ShellSimplBatchSummary"), total, okCount, total - okCount);
    }
}
