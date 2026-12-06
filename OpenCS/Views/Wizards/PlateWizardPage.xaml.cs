using System.Windows;
using System.Windows.Controls;
using OpenCS.Services.Cad;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.Views.Wizards;

/// <summary>
/// Параметры мастера плиты: вкладки «Контур», «Опоры», «Сечение». Окна выбора контура из DXF и из пула контуров проекта
/// открывает страница (функции <see cref="PlateContourVM.DxfPicker"/>, <see cref="PlateContourVM.PoolPicker"/>).
/// </summary>
public partial class PlateWizardPage : UserControl
{
    public PlateWizardPage()
    {
        InitializeComponent();
        KeepSelection(DisplacementLoadCaseBox);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not PlateWizardVM vm) return;
            vm.Contour.DxfPicker = PickDxf;
            vm.Contour.PoolPicker = vm.PoolContours.Count > 0 ? () => PickPool(vm) : null;
            vm.ResultPicker = PickResult;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        };
    }

    PlateContourImport? PickDxf()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Loc.S("DxfFileFilter"), Title = Loc.S("WizardPlateDxfTitle") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return null;
        PlateDxfImportVM dxf;
        string concrete = DataContext is PlateWizardVM { IsNewPlate: true } vm && !string.IsNullOrWhiteSpace(vm.Concrete) ? vm.Concrete : "B25";
        try { dxf = new PlateDxfImportVM(dlg.FileName, concrete); }
        catch (DxfFileException ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, Loc.S("WizardPlateDxfTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        var w = new PlateDxfImportWindow(dxf) { Owner = Window.GetWindow(this) };
        return w.ShowDialog() == true ? dxf.Import() : null;
    }

    /// <summary>
    /// Когда выбранное имя исчезает из списка (загружение переименовали), ComboBox оставляет SelectedItem прежним при
    /// SelectedIndex = −1 и показывает пусто; когда имя возвращается, SelectedItem «не меняется» и индекс не
    /// пересчитывается — поле остаётся пустым при верной ссылке. Выбор без индекса при имени поля из списка ставится по
    /// индексу (привязка остаётся) — после смены списка, сброса выбора и показа вкладки.
    /// </summary>
    static void KeepSelection(ComboBox box)
    {
        void Restore() => box.Dispatcher.BeginInvoke(() =>
        {
            if (box.SelectedIndex >= 0 || box.DataContext is not PlateDisplacementVM { LoadCase: { Length: > 0 } name }) return;
            int i = box.Items.IndexOf(name);
            if (i >= 0) box.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty, i);
        }, System.Windows.Threading.DispatcherPriority.Background);
        ((System.Collections.Specialized.INotifyCollectionChanged)box.Items).CollectionChanged += (_, _) => Restore();
        box.SelectionChanged += (_, _) => Restore();
        box.IsVisibleChanged += (_, _) => Restore();
        box.DataContextChanged += (_, _) => Restore();
    }

    OpenCS.Services.FemDisplacementTable? PickResult(PlateDisplacementResultVM source)
    {
        var w = new PlateDisplacementResultWindow(source) { Owner = Window.GetWindow(this) };
        return w.ShowDialog() == true ? w.Table : null;
    }

    PlateContourImport? PickPool(PlateWizardVM vm)
    {
        var pool = new PlateContourPoolVM(vm.PoolContours);
        var w = new PlateContourPoolWindow(pool) { Owner = Window.GetWindow(this) };
        return w.ShowDialog() == true ? pool.Import() : null;
    }
}
