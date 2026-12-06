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
