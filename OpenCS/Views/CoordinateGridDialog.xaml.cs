using System.Windows;
using System.Windows.Controls;
using CScore.Grids;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS.Views;

/// <summary>Мастер сетки осей: создание и правка в любом узле.</summary>
public partial class CoordinateGridDialog : Window
{
    readonly CoordinateGridEditVM _vm;

    /// <summary>Результат после «OK».</summary>
    public CoordinateGrid? Result { get; private set; }

    public CoordinateGridDialog(CoordinateGridEditVM vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        AxisNameColumn.Header = Loc.S("GridColName");
        LevelNameColumn.Header = Loc.S("GridColName");
        X1Column.Header = Loc.S("GridColX1");
        Y1Column.Header = Loc.S("GridColY1");
        X2Column.Header = Loc.S("GridColX2");
        Y2Column.Header = Loc.S("GridColY2");
        ZColumn.Header = Loc.S("GridColZ");
        // Ввод в ячейку заменяет прежнее значение: щелчок ставил курсор перед «0» новой строки, и «9» становилось «90».
        AxesTable.PreparingCellForEdit += SelectAllOnEdit;
        LevelsTable.PreparingCellForEdit += SelectAllOnEdit;
        vm.AxesChanged += Redraw;
        Redraw();
    }

    void Redraw() => Plan.Axes = _vm.PreviewAxes();

    static void SelectAllOnEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        // Правка, начатая вводом символа, уже заменила значение этим символом: выделять его нельзя — следующий
        // символ его сотрёт («4,5» → «,5» = 0,5).
        if (e.EditingEventArgs is System.Windows.Input.TextCompositionEventArgs) return;
        if (e.EditingElement is TextBox box) box.Dispatcher.BeginInvoke(box.SelectAll);
    }

    void Build_Click(object sender, RoutedEventArgs e)
    {
        CommitTables();
        if (_vm.AxesEdited && MessageBox.Show(this, Loc.S("GridRebuildConfirm"), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _vm.BuildFromSteps();
    }

    void CommitTables()
    {
        AxesTable.CommitEdit(DataGridEditingUnit.Row, true);
        LevelsTable.CommitEdit(DataGridEditingUnit.Row, true);
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        CommitTables();
        if ((Result = _vm.ToGrid()) is not null) DialogResult = true;
    }
}
