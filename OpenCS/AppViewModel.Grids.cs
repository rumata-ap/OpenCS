using System.Windows;
using CScore.Grids;
using OpenCS.Services;
using OpenCS.Services.Cad;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using OpenCS.Views;

namespace OpenCS
{
   /// <summary>Команды узлов «Сетки осей».</summary>
   public partial class AppViewModel
   {
      CoordinateGridsNode? projectGrids;

      /// <summary>Сетки осей проекта (основное дерево).</summary>
      public CoordinateGridsNode? ProjectGrids
      {
         get => projectGrids;
         private set { projectGrids = value; OnPropertyChanged(); }
      }

      public void NewCoordinateGrid(CoordinateGridsNode node)
      {
         var names = db.GetCoordinateGrids(node.OwnerSchemaId).Select(g => g.Name).ToList();
         var grid = new CoordinateGrid
         {
            OwnerSchemaId = node.OwnerSchemaId,
            Name = GridMerge.UniqueName(Loc.S("GridDefaultName", "Сетка"), names),
         };
         ShowCoordinateGridDialog(grid, names);
      }

      public void ImportCoordinateGrids(CoordinateGridsNode node)
      {
         var sources = CoordinateGridImportService.Sources(db, node.OwnerSchemaId, Loc.S("GridOwnerProject"));
         if (sources.Count == 0)
         {
            MessageBox.Show(Loc.S("GridImportEmpty"), Loc.S("GridImportTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
         }
         var dialog = new CoordinateGridImportDialog(sources) { Owner = Application.Current.MainWindow };
         if (dialog.ShowDialog() != true) return;
         GridImportMode? forAll = null;
         CoordinateGridImportService.Import(db, node.OwnerSchemaId, dialog.Picked, source =>
         {
            if (forAll is { } mode) return mode;
            var ask = new CoordinateGridConflictDialog(source.Name) { Owner = Application.Current.MainWindow };
            // Закрытие крестиком — пропустить эту сетку.
            ask.ShowDialog();
            if (ask.ApplyToAll) forAll = ask.Mode;
            return ask.Mode;
         }, confirmReplace: (old, replaced) => ConfirmJointRefLoss(PunchingJointService.GridRefLoss(db, old, replaced), old.Name));
      }

      /// <summary>Импорт из DXF: в новую сетку узла или дополнением <paramref name="target"/>.</summary>
      public void ImportCoordinateGridDxf(CoordinateGridsNode? node, CoordinateGrid? target)
      {
         string? path = FileDialogService.OpenFile(Loc.S("DxfFileFilter"), Loc.S("GridDxfTitle"));
         if (path is null) return;
         GridDxfDrawing drawing;
         try { drawing = DxfGridReader.Read(path); }
         catch (DxfFileException ex)
         {
            MessageBox.Show(ex.Message, Loc.S("GridDxfTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
         }
         int? owner = target?.OwnerSchemaId ?? node?.OwnerSchemaId;
         var names = db.GetCoordinateGrids(owner).Where(g => g.Id != target?.Id).Select(g => g.Name);
         var vm = new CoordinateGridDxfImportVM(drawing, System.IO.Path.GetFileNameWithoutExtension(path), target, names);
         var dialog = new CoordinateGridDxfImportDialog(vm) { Owner = Application.Current.MainWindow };
         if (dialog.ShowDialog() != true) return;
         if (target is null) dialog.Result!.OwnerSchemaId = owner;
         List<PunchingJointRefLoss> loss = target is null ? [] : PunchingJointService.GridRefLoss(db, target, dialog.Result!);
         if (!ConfirmJointRefLoss(loss, target?.Name ?? "")) return;
         db.SaveCoordinateGrid(dialog.Result!);
         PunchingJointService.ApplyGridRefLoss(db, loss);
      }

      public void EditCoordinateGrid(CoordinateGrid grid)
         => ShowCoordinateGridDialog(grid,
            db.GetCoordinateGrids(grid.OwnerSchemaId).Where(g => g.Id != grid.Id).Select(g => g.Name));

      void ShowCoordinateGridDialog(CoordinateGrid grid, IEnumerable<string> otherNames)
      {
         var dialog = new CoordinateGridDialog(new CoordinateGridEditVM(grid, otherNames))
         { Owner = Application.Current.MainWindow };
         if (dialog.ShowDialog() != true) return;
         // «Нет» в вопросе о потере привязки узлов продавливания — изменения сетки не сохраняются.
         List<PunchingJointRefLoss> loss = grid.Id == 0 ? [] : PunchingJointService.GridRefLoss(db, grid, dialog.Result!);
         if (!ConfirmJointRefLoss(loss, grid.Name)) return;
         db.SaveCoordinateGrid(dialog.Result!);
         PunchingJointService.ApplyGridRefLoss(db, loss);
      }

      /// <summary>Подтверждение потери привязки узлов продавливания; true — продолжать (потерь нет или «Да»).</summary>
      bool ConfirmJointRefLoss(IReadOnlyList<PunchingJointRefLoss> loss, string gridName)
      {
         if (loss.Count == 0) return true;
         string text = string.Format(Loc.S("PunchingJointRefLossConfirm"), gridName, PunchingJointService.DescribeLoss(db, loss));
         return MessageBox.Show(text, Loc.S("GridsNode"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
      }

      /// <summary>Видимость и отметка показа сетки в 3D.</summary>
      public void SetCoordinateGridDisplay(CoordinateGrid grid, bool visible, Guid? levelId)
      {
         var copy = grid.Clone();
         copy.Visible = visible;
         copy.DisplayLevelId = levelId;
         db.SaveCoordinateGrid(copy);
      }

      public void DuplicateCoordinateGrid(CoordinateGrid grid)
      {
         var copy = GridMerge.CopyFor(grid, grid.OwnerSchemaId);
         copy.Name = GridMerge.UniqueName(grid.Name, db.GetCoordinateGrids(grid.OwnerSchemaId).Select(g => g.Name));
         db.SaveCoordinateGrid(copy);
      }

      public void DeleteCoordinateGrid(CoordinateGrid grid)
      {
         var loss = PunchingJointService.GridRefLoss(db, grid, null);
         if (loss.Count > 0) { if (!ConfirmJointRefLoss(loss, grid.Name)) return; }
         else if (MessageBox.Show(string.Format(Loc.S("GridDeleteConfirm"), grid.Name), Loc.S("GridsNode"),
                     MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
         db.DeleteCoordinateGrid(grid);
         PunchingJointService.ApplyGridRefLoss(db, loss);
      }
   }
}
