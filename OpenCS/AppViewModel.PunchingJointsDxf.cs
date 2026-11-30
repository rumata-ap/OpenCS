using System.Windows;
using OpenCS.Services;
using OpenCS.Services.Cad;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using OpenCS.Views;

namespace OpenCS
{
   /// <summary>Импорт узлов продавливания из DXF: пакетный (меню «Узлы продавливания») и одиночный (окно узла).</summary>
   public partial class AppViewModel
   {
      /// <summary>Выбор и чтение файла DXF; null — отмена или ошибка (сообщение показано).</summary>
      internal PunchingJointDxfSource? OpenPunchingJointDxf(Window? owner)
      {
         string? path = FileDialogService.OpenFile(Loc.S("DxfFileFilter"), Loc.S("PjDxf_Title"));
         if (path is null) return null;
         try { return PunchingJointDxfSource.Load(path); }
         catch (DxfFileException ex)
         {
            MessageBox.Show(owner ?? Application.Current.MainWindow, ex.Message, Loc.S("PjDxf_Title"), MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
         }
      }

      /// <summary>«Импорт из DXF…» узла «Узлы продавливания»: окно импорта, запись отмеченных строк.</summary>
      public void ImportPunchingJointsDxf()
      {
         var owner = Application.Current.MainWindow;
         if (OpenPunchingJointDxf(owner) is not { } source) return;
         var vm = new PunchingJointDxfImportVM(db, source, AcadImportSettings, Materials ?? [], PlateSections ?? []);
         var dialog = new PunchingJointDxfImportDialog(vm, this) { Owner = owner };
         if (dialog.ShowDialog() != true || dialog.Result is not { } r) return;
         db.SaveAcadImportSettings(AcadImportSettings);
         ProjectPunchingJoints?.Reload();
         if (r.ResultsDeleted > 0)
         {
            // Показанный результат удалён — страницу закрыть, как при правке узла.
            if (CurrentPage is CalcResultView view && db.CalcResults.All(x => x.Id != view.Result.Id)) CurrentPage = null!;
            CalcTaskModified?.Invoke();
         }
         LogService.Info(string.Format(Loc.S("PjDxf_Done"), r.Created, r.Replaced, r.Skipped, r.ResultsDeleted));
      }
   }
}
