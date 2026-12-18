using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using CScore;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS.Views;

/// <summary>Результат пакетного подбора сеток Капри-Мори (<c>shell_simpl_capri_design_uls_batch/sls_batch</c>).</summary>
public partial class CapraMauryDesignBatchResultView : System.Windows.Controls.UserControl
{
    readonly AppViewModel _app;
    readonly CalcTask _task;

    public CapraMauryDesignBatchResultView(CalcResult result, CalcTask task, AppViewModel app)
    {
        _app = app;
        _task = task;
        InitializeComponent();
        var vm = new CapraMauryDesignBatchResultVM(result, task);
        DataContext = vm;
        // Колонки DataGrid не наследуют DataContext — колонка поперечной арматуры задаётся здесь.
        if (vm.HasShear) AswColumn.Visibility = Visibility.Visible;
        RowsGrid.SelectionChanged += (_, _) => CreateTaskBtn.IsEnabled = RowsGrid.SelectedItem != null;
    }

    void RowsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => CreateTask();

    void CreateTask_Click(object sender, RoutedEventArgs e) => CreateTask();

    /// <summary>Одиночная задача подбора по выбранной строке: параметры пакета и усилия строки (уже приведённые к кН/м).</summary>
    void CreateTask()
    {
        if (RowsGrid.SelectedItem is CapraMauryDesignBatchRowVM row)
            BatchRowTask.CreateAndRun(_app, _task, row.Source.Num);
    }
}

public sealed class CapraMauryDesignBatchRowVM : IBatchVerdictRow
{
    BatchVerdictView? _reason;

    public CapraMauryDesignBatchRow Source { get; init; } = new();
    /// <summary>Причина строки: неподобранная строка — «не проходит», текст — диагностика подбора.</summary>
    public BatchVerdictView Reason => _reason ??= new BatchVerdictView(Source.Feasible
        ? CScore.Batch.BatchRowVerdict.Converged()
        : new CScore.Batch.BatchRowVerdict(CScore.Batch.BatchRowStatus.NotPassed, null, "design_infeasible", "",
            Source.Diagnostics.Length > 0 ? Source.Diagnostics : "армирование не подобрано"));
    public int Num => Source.Num;
    public string Label => Source.Label;
    public bool Feasible => Source.Feasible;
    public string Diagnostics => Source.Diagnostics;
    public string TopX => Cm(Source.TopAsx);
    public string TopY => Cm(Source.TopAsy);
    public string BotX => Cm(Source.BotAsx);
    public string BotY => Cm(Source.BotAsy);
    /// <summary>Требуемая поперечная арматура Asw/sw, см²/м²; «—» — не требуется.</summary>
    public string Asw => Source.AswPerSw > 0.0 ? Cm(Source.AswPerSw) : "—";

    internal static string Cm(double m2) => (m2 * 1e4).ToString("F2", CultureInfo.CurrentCulture);
}

public sealed class CapraMauryDesignEnvelopeRowVM
{
    public string Component { get; init; } = "";
    public string As { get; init; } = "";
    public string Row { get; init; } = "";
}

public sealed class CapraMauryDesignBatchResultVM : ViewModelBase
{
    public string Title { get; }
    public string Summary { get; } = "";
    public string ModelNote { get; } = Loc.S("CapriDesignModelNote");
    public Brush StatusBrush { get; }
    public ObservableCollection<CapraMauryDesignBatchRowVM> Rows { get; } = [];
    public ObservableCollection<CapraMauryDesignEnvelopeRowVM> Envelope { get; } = [];
    /// <summary>В наборе есть строки с поперечной силой.</summary>
    public bool ShearExcluded { get; }
    public bool HasShear { get; }

    public CapraMauryDesignBatchResultVM(CalcResult result, CalcTask task)
    {
        Title = task.Tag;
        var node = JsonNode.Parse(result.DataJson);
        if (node?["error"] is JsonNode err)
        {
            Summary = err.GetValue<string>();
            StatusBrush = CapraMauryDesignResultVM.FailBrush;
            return;
        }
        var data = JsonSerializer.Deserialize<CapraMauryDesignBatchData>(result.DataJson) ?? new CapraMauryDesignBatchData();
        ShearExcluded = data.IgnoreShear;
        if (data.Limit == "sls")
            ModelNote = string.Format(CultureInfo.CurrentCulture, Loc.S("CapriDesignModelNoteSls"), data.AcrcLimMm);
        foreach (var r in data.Rows) Rows.Add(new CapraMauryDesignBatchRowVM { Source = r });
        foreach (var e in data.Envelope)
        {
            Envelope.Add(new CapraMauryDesignEnvelopeRowVM
            {
                Component = Loc.S(e.Component switch
                {
                    "top_x" => "CapriDesignTopX",
                    "top_y" => "CapriDesignTopY",
                    "bot_x" => "CapriDesignBotX",
                    _ => "CapriDesignBotY",
                }),
                As = CapraMauryDesignBatchRowVM.Cm(e.As),
                Row = e.Num > 0 || !string.IsNullOrEmpty(e.Label) ? $"{e.Num} — {e.Label}" : "—",
            });
        }
        HasShear = !ShearExcluded && data.Limit == "uls" && data.Rows.Any(r => r.Qx != 0.0 || r.Qy != 0.0);
        if (data.EnvelopeAsw is { } asw)
            Envelope.Add(new CapraMauryDesignEnvelopeRowVM
            {
                Component = Loc.S("PlateShearAswComponent"),
                As = CapraMauryDesignBatchRowVM.Cm(asw.As),
                Row = $"{asw.Num} — {asw.Label}",
            });
        Summary = string.Format(Loc.S("CapriDesignBatchSummary"), data.Total, data.Feasible, data.Total - data.Feasible);
        StatusBrush = data.Feasible == data.Total ? CapraMauryDesignResultVM.OkBrush : CapraMauryDesignResultVM.FailBrush;
    }
}
