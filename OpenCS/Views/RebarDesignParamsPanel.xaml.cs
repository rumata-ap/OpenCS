using System.Windows.Controls;

namespace OpenCS.Views;

/// <summary>
/// Панель параметров подбора продольной арматуры; DataContext — <see cref="OpenCS.ViewModels.RebarDesignParamsVM"/>
/// (см. RebarDesignParamsPanel.xaml).
/// </summary>
public partial class RebarDesignParamsPanel : UserControl
{
    public RebarDesignParamsPanel() => InitializeComponent();
}
