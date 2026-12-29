using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CSground.Calculations.Sp22;
using CSground.Interpolation;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class BackfillComparisonWindow : Window
{
    readonly CancellationTokenSource cancellation = new();

    public BackfillComparisonWindow(GroundSiteBundle site, int target, Sp22Options options)
    {
        InitializeComponent();
        Closed += (_, _) => cancellation.Cancel();
        ContentRendered += Start;

        async void Start(object? sender, EventArgs e)
        {
            ContentRendered -= Start;
            var token = cancellation.Token;
            try
            {
                var pair = await Task.Run(() => GroundCalculationService.CompareBackfill(site, target, options, token), token);
                if (token.IsCancellationRequested) return;
                Display(pair.Coarse, pair.Fine, pair.CoarseMm, pair.FineMm);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                Status.Foreground = Brushes.Firebrick;
                Status.Text = ex is GroundInputException input ? GroundCalculationService.FormatError(input) : ex.Message;
            }
            finally
            {
                Busy.Visibility = Visibility.Collapsed;
                Dismiss.SetResourceReference(ContentControl.ContentProperty, "GeoCompareClose");
            }
        }
    }

    void Display(BackfillSchedule a, BackfillSchedule? b, double? first, double? second)
    {
        CoarsePlan.Tag = a;
        FinePlan.Tag = b;
        CoarsePlan.IsEnabled = true;
        FinePlan.IsEnabled = b != null;
        Apply.IsEnabled = second.HasValue;
        Status.Foreground = second.HasValue ? Brushes.DarkSlateGray : Brushes.Firebrick;
        Status.Text = Loc.S(b == null ? "GeoHalfLimit" : second.HasValue ? "GeoCompareNote" : "GeoOutsideAuto");

        var headers = Loc.S("GeoCompareHeaders").Split('|');
        for (int i = 0; i < headers.Length; i++)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, i == 0 ? TextAlignment.Left : TextAlignment.Right));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(6, 0, 6, 0)));
            style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            Values.Columns.Add(new DataGridTextColumn
            {
                Header = headers[i], Binding = new Binding($"[{i}]"), ElementStyle = style,
                Width = new DataGridLength(i == 0 ? 1.8 : 1, DataGridLengthUnitType.Star)
            });
        }
        var names = Loc.S("GeoCompareRows").Split('|');
        static string Number(double? x) => x?.ToString("G9") ?? "—";
        static string Change(double? x) => x is double d ? (d > 0 ? "+" : "") + d.ToString("G5") : "—";
        string[] Row(int i, double? x, double? y)
        {
            double? delta = y - x;
            // Не показываем шум суммирования одинаковых объёмов на разных сетках.
            if (delta is double d && x is double baseline && Math.Abs(d) <= Math.Abs(baseline) * 1e-12)
                delta = 0;
            return [names[i], Number(x), Number(y), Change(delta), Change(x == 0 ? null : delta / x * 100)];
        }
        Values.ItemsSource = new[]
        {
            Row(0, a.Step, a.Step / 2), Row(1, a.Cells.Length, b?.Cells.Length),
            Row(2, a.Volume, b?.Volume), Row(3, a.Force, b?.Force),
            Row(4, a.OutsideArea, b?.OutsideArea), Row(5, first, second)
        };
    }

    void ShowPlan(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BackfillSchedule plan })
            new BackfillWindow(plan, false) { Owner = this }.ShowDialog();
    }

    void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
