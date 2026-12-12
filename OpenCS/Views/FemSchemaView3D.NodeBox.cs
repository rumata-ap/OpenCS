using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenCS.ViewModels;
using HelixToolkit.Wpf;
using OpenCS.Utilites;
using OpenCS.Views.Helpers;

namespace OpenCS.Views;

public partial class FemSchemaView3D
{
    Point? _boxStart;

    void StartNodeBox(object sender, MouseButtonEventArgs e)
    {
        if (nodeBox.IsChecked != true && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        if (VM is not { EditMode: true, IsLoading: false } || PickableResult != null || IsTransformActive
            || _edgePickMode || _createBarMode || _createNodeMode || _createPlateMode || _createWallMode || _createSpatialPlateMode) return;
        viewport.Focus();
        if (!viewport.CaptureMouse()) return;
        _boxStart = e.GetPosition(viewport);
        e.Handled = true;
    }

    void MoveNodeBox(object sender, MouseEventArgs e)
    {
        if (_boxStart is not Point start) return;
        var rect = new Rect(start, e.GetPosition(viewport));
        Canvas.SetLeft(nodeFrame, rect.Left);
        Canvas.SetTop(nodeFrame, rect.Top);
        nodeFrame.Width = rect.Width;
        nodeFrame.Height = rect.Height;
        nodeFrame.Visibility = Visibility.Visible;
        e.Handled = true;
    }

    void CancelNodeBox()
    {
        if (_boxStart == null) return;
        _boxStart = null;
        nodeFrame.Visibility = Visibility.Collapsed;
        if (viewport.IsMouseCaptured) viewport.ReleaseMouseCapture();
    }

    void FinishNodeBox(object sender, MouseButtonEventArgs e)
    {
        if (_boxStart is not Point start) return;
        var end = e.GetPosition(viewport);
        CancelNodeBox();
        e.Handled = true;
        if (VM is not { EditMode: true } vm) return;
        bool mesh = MeshPick || vm.MeshIsSchema;
        var rect = new Rect(start, end);
        bool click = rect.Width < SystemParameters.MinimumHorizontalDragDistance
            && rect.Height < SystemParameters.MinimumVerticalDragDistance;
        rect.Intersect(new Rect(viewport.RenderSize));
        var transform = Viewport3DHelper.GetTotalTransform(viewport.Viewport);
        var hits = FemNodeBox.Hits(mesh ? vm.MeshNodeProxies : vm.NodeProxies, transform, rect, end, click);
        SelectNodes(hits, mesh, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    void SelectNodes(IEnumerable<string> hits, bool mesh, bool toggle)
    {
        if (Editor is not { } editor) return;
        editor.Selection.SelectNodes(hits, mesh, toggle);
    }

    async void SelectedBoundary_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } editor) return;
        var tags = editor.Selection.SelectedMeshNodeTags.ToHashSet(StringComparer.Ordinal);
        if (tags.Count > 0 && Application.Current.MainWindow?.DataContext is AppViewModel app
            && app.SchemaTree(editor.Session.Schema.Id) is { } tree)
        {
            var rows = await tree.LoadMeshNodeRowsAsync();
            if (Editor != editor || !IsLoaded) return;
            if (FemMeshNodesView.EditBoundaries(this, tree, rows.Where(r => tags.Contains(r.NodeTag)).ToList())
                && VM is { } vm) await vm.ReloadBoundaryAsync();
        }
        else if (editor.Selection.SelectedNodeTags.FirstOrDefault() is { } tag) EditNodeBoundary(tag);
        else MessageBox.Show(Loc.S("FemNodeLoadSelectNodes"), Loc.S("FemNodeBoundaryCtx"));
    }

    void MeshNodeMenu(string tag, MouseButtonEventArgs e)
    {
        if (Editor?.Selection.SelectedMeshNodeTags.Contains(tag) != true) SelectNodes([tag], true, false);
        var menu = new ContextMenu { PlacementTarget = viewport };
        var boundary = CommandIcons.Item("FemNodeBoundaryCtx");
        boundary.Click += SelectedBoundary_Click;
        menu.Items.Add(boundary);
        var load = CommandIcons.Item("FemNodeLoadToolTip");
        load.Click += NodeLoadTool_Click;
        menu.Items.Add(load);
        menu.IsOpen = true;
        e.Handled = true;
    }
}
