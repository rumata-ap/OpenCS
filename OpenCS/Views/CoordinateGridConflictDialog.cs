using System.Windows;
using System.Windows.Controls;
using CScore.Grids;
using OpenCS.Utilites;

namespace OpenCS.Views;

/// <summary>Имя сетки занято: заменить, добавить копией или пропустить.</summary>
public sealed class CoordinateGridConflictDialog : Window
{
    public GridImportMode Mode { get; private set; } = GridImportMode.Skip;
    public bool ApplyToAll { get; private set; }

    public CoordinateGridConflictDialog(string gridName)
    {
        Title = Loc.S("GridImportTitle");
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var all = new CheckBox { Content = Loc.S("GridConflictAll"), Margin = new Thickness(0, 8, 0, 8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (key, mode) in new[]
                 {
                     ("GridConflictReplace", GridImportMode.Replace),
                     ("GridConflictCopy", GridImportMode.Rename),
                     ("GridConflictSkip", GridImportMode.Skip),
                 })
        {
            var button = new Button { Content = Loc.S(key), Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) };
            button.Click += (_, _) =>
            {
                Mode = mode;
                ApplyToAll = all.IsChecked == true;
                DialogResult = true;
            };
            buttons.Children.Add(button);
        }

        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = string.Format(Loc.S("GridConflictText"), gridName) });
        panel.Children.Add(all);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
