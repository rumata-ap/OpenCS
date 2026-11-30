using System.Windows;
using System.Windows.Controls;
using CScore;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS.Views;

/// <summary>Импорт узлов продавливания из DXF: пакетный — запись отмеченных строк; одиночный — геометрия для окна узла.</summary>
public partial class PunchingJointDxfImportDialog : Window
{
    readonly PunchingJointDxfImportVM _vm;
    readonly AppViewModel? _app;

    /// <summary>Итог пакетного импорта после «Импортировать».</summary>
    public PunchingDxfApplyResult? Result { get; private set; }

    /// <summary>Итог одиночного режима после «Подставить».</summary>
    public (PunchingJointGeometry Geometry, PunchingJoint Position, bool DiameterFromMark)? Single { get; private set; }

    public PunchingJointDxfImportDialog(PunchingJointDxfImportVM vm, AppViewModel? app)
    {
        InitializeComponent();
        _app = app;
        DataContext = _vm = vm;
        // Пересчёт — после выхода из записи привязки ComboBox (иначе уведомление о свойстве теряется).
        vm.DeferUi = a => Dispatcher.BeginInvoke(a);
        OkButton.Content = Loc.S(vm.IsSingle ? "PjDxf_Apply" : "PjDxf_Import");
        LayerColumn.Header = Loc.S("PjDxf_ColLayer");
        RoleColumn.Header = Loc.S("PjDxf_ColRole");
        IncludeColumn.Header = "";
        IncludeColumn.Visibility = vm.IsBatch ? Visibility.Visible : Visibility.Collapsed;
        ExistingColumn.Visibility = vm.IsBatch ? Visibility.Visible : Visibility.Collapsed;
        PositionColumn.Header = Loc.S("PjDxf_ColPosition");
        KindColumn.Header = Loc.S("PjDxf_ColKind");
        RotationColumn.Header = Loc.S("PjDxf_ColRotation");
        EdgesColumn.Header = Loc.S("PjDxf_ColEdges");
        HolesColumn.Header = Loc.S("PjDxf_ColHoles");
        CapitalColumn.Header = Loc.S("PjDxf_ColCapital");
        RebarColumn.Header = Loc.S("PjDxf_ColRebar");
        ExistingColumn.Header = Loc.S("PjDxf_ColExisting");
        vm.PreviewChanged += Redraw;
        Loaded += (_, _) => Redraw(true);
        SizeChanged += (_, _) => Plan.InvalidateVisual();
    }

    void Redraw(bool fit)
    {
        Plan.SetData(_vm.Grid, _vm.Shapes(), _vm.Rows.ToList(), fit);
        if (_vm.SelectedRow is { } row) RowsTable.ScrollIntoView(row);
    }

    void TakeJoint_Click(object sender, RoutedEventArgs e)
    {
        if (TemplateJointBox.SelectedItem is KeyValuePair<string, PunchingJoint> item) _vm.TakeFromJoint(item.Value);
    }

    void TakePlate_Click(object sender, RoutedEventArgs e)
    {
        if (TemplatePlateBox.SelectedItem is PlateSection s) _vm.TakeFromPlateSection(s);
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        RowsTable.CommitEdit(DataGridEditingUnit.Row, true);
        if (_vm.IsSingle)
        {
            if ((Single = _vm.SingleResult()) is null) return;
            DialogResult = true;
            return;
        }
        var r = _vm.Apply(
            loss => MessageBox.Show(this, string.Format(Loc.S("PjDxf_GridLossConfirm"), loss), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes,
            (count, tasks) =>
            {
                string text = string.Format(Loc.S("PjDxf_ResultsStale"), count, tasks);
                var answer = _app?.AskYesNoCancel(text)
                    ?? MessageBox.Show(this, text, Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                return answer switch { MessageBoxResult.Yes => true, MessageBoxResult.No => false, _ => null };
            });
        if (r is null) return;
        Result = r;
        DialogResult = true;
    }
}
