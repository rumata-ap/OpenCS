using System.Windows;
using CScore.Grids;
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

      public void EditCoordinateGrid(CoordinateGrid grid)
         => ShowCoordinateGridDialog(grid,
            db.GetCoordinateGrids(grid.OwnerSchemaId).Where(g => g.Id != grid.Id).Select(g => g.Name));

      void ShowCoordinateGridDialog(CoordinateGrid grid, IEnumerable<string> otherNames)
      {
         var dialog = new CoordinateGridDialog(new CoordinateGridEditVM(grid, otherNames))
         { Owner = Application.Current.MainWindow };
         if (dialog.ShowDialog() == true) db.SaveCoordinateGrid(dialog.Result!);
      }

      public void DuplicateCoordinateGrid(CoordinateGrid grid)
      {
         var copy = GridMerge.CopyFor(grid, grid.OwnerSchemaId);
         copy.Name = GridMerge.UniqueName(grid.Name, db.GetCoordinateGrids(grid.OwnerSchemaId).Select(g => g.Name));
         db.SaveCoordinateGrid(copy);
      }

      public void DeleteCoordinateGrid(CoordinateGrid grid)
      {
         if (MessageBox.Show(string.Format(Loc.S("GridDeleteConfirm"), grid.Name), Loc.S("GridsNode"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            db.DeleteCoordinateGrid(grid);
      }
   }
}
