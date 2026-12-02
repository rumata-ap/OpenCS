using System.Windows;
using System.Windows.Controls;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.Views.Wizards;

/// <summary>Шапка эскиза по виду мастера: у балки — выбор плоскости, у рамы — подсказка, у фермы и плиты — флажки подписей (неявные шаблоны заняты страницами).</summary>
public sealed class WizardSketchHeadSelector : DataTemplateSelector
{
    public DataTemplate? Beam { get; set; }
    public DataTemplate? Frame { get; set; }
    public DataTemplate? Truss { get; set; }
    public DataTemplate? Plate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item switch
    {
        BeamWizardVM => Beam,
        FrameWizardVM => Frame,
        TrussWizardVM => Truss,
        PlateWizardVM => Plate,
        _ => null,
    };
}
