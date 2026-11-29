using System.Windows;
using System.Windows.Controls;
using CScore.Grids;
using OpenCS.Services;

namespace OpenCS.Views;

/// <summary>Выбор сеток других узлов, сгруппированных по владельцам.</summary>
public partial class CoordinateGridImportDialog : Window
{
    readonly List<(CheckBox Box, CoordinateGrid Grid)> _boxes = [];

    public List<CoordinateGrid> Picked { get; } = [];

    public CoordinateGridImportDialog(IReadOnlyList<GridImportSource> sources)
    {
        InitializeComponent();
        foreach (var group in sources.GroupBy(s => (s.Grid.OwnerSchemaId, s.OwnerName)))
        {
            // TextBlock, а не строка: подчёркивание в имени иначе принимается за клавишу доступа.
            var owner = new CheckBox { Content = new TextBlock { Text = group.Key.OwnerName }, FontWeight = FontWeights.SemiBold };
            var node = new TreeViewItem { Header = owner, IsExpanded = true };
            var children = new List<CheckBox>();
            foreach (var source in group)
            {
                var box = new CheckBox { Content = new TextBlock { Text = source.Grid.Name } };
                node.Items.Add(new TreeViewItem { Header = box });
                _boxes.Add((box, source.Grid));
                children.Add(box);
            }
            owner.Click += (_, _) => children.ForEach(c => c.IsChecked = owner.IsChecked);
            Tree.Items.Add(node);
        }
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        Picked.AddRange(_boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Grid));
        if (Picked.Count > 0) DialogResult = true;
    }
}
