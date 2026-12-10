using OpenCS.ViewModels;
using System.Windows.Controls;

namespace OpenCS.Views;

/// <summary>
/// Результат проверки по КЭ «подбор продольной арматуры» (<c>rebar_design</c>): строки по КЭ,
/// сводка по сечениям с рекомендацией и применение рекомендации к параметрическим сечениям.
/// </summary>
public partial class RebarDesignFemResultView : UserControl
{
    /// <summary>Создаёт представление по JSON результата проверки.</summary>
    /// <param name="dataJson">JSON <c>DataJson</c> результата (<c>RebarDesignFemCheckRunner</c>).</param>
    /// <param name="app">Проект — для применения рекомендации к сечениям; null — только просмотр.</param>
    public RebarDesignFemResultView(string dataJson, AppViewModel? app = null)
    {
        InitializeComponent();
        DataContext = new RebarDesignFemResultVM(dataJson, app);
    }
}
