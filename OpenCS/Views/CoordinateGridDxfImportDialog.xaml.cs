using System.Windows;
using System.Windows.Controls;
using CScore.Grids;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS.Views;

/// <summary>Импорт сетки осей и отметок из DXF.</summary>
public partial class CoordinateGridDxfImportDialog : Window
{
    readonly CoordinateGridDxfImportVM _vm;

    /// <summary>Результат после «OK».</summary>
    public CoordinateGrid? Result { get; private set; }

    public CoordinateGridDxfImportDialog(CoordinateGridDxfImportVM vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        AxisNameColumn.Header = Loc.S("GridColName");
        LevelNameColumn.Header = Loc.S("GridColName");
        ZColumn.Header = Loc.S("GridColZ");
        vm.PreviewChanged += Redraw;
        Redraw();
    }

    void Redraw() => Plan.Axes = _vm.PreviewAxes();

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        AxesTable.CommitEdit(DataGridEditingUnit.Row, true);
        LevelsTable.CommitEdit(DataGridEditingUnit.Row, true);
        if ((Result = _vm.ToGrid()) is not null) DialogResult = true;
    }
}
