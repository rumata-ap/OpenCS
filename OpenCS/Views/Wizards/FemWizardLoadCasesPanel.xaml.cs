using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.Views.Wizards;

/// <summary>Загружения мастера и нагрузки выбранного загружения (строки нагрузок — по типу строки мастера).</summary>
public partial class FemWizardLoadCasesPanel : UserControl
{
    public FemWizardLoadCasesPanel() => InitializeComponent();

    /// <summary>Строка с появившимся предупреждением «не учитывается в плоской схеме» прокручивается в видимую часть,
    /// чтобы подпись под строкой не ушла за край прокрутки.</summary>
    void LoadRow_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FemWizardLoadRowVM row } fe)
        {
            fe.Tag = new PropertyChangedEventHandler((_, a) =>
            {
                if (a.PropertyName == nameof(FemWizardLoadRowVM.IgnoredInPlane) && row.IgnoredInPlane)
                    fe.Dispatcher.BeginInvoke(() => fe.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
            });
            row.PropertyChanged += (PropertyChangedEventHandler)fe.Tag;
        }
    }

    void LoadRow_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FemWizardLoadRowVM row, Tag: PropertyChangedEventHandler h } fe)
        {
            row.PropertyChanged -= h;
            fe.Tag = null;
        }
    }
}
