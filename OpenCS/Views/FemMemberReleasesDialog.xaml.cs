using System.Windows;
using System.Windows.Controls;
using CScore.Fem.Editing;

namespace OpenCS.Views;

/// <summary>
/// «Шарниры концов…» стержневых КонЭ: освобождения шести местных DOF (N, Qy, Qz, T, My, Mz) на концах I и J, кнопки
/// «шарнир в I / J / в обоих» (My, Mz) и «жёстко». Разные значения у выбранных КонЭ — серый флажок; после OK такой бит
/// остаётся у каждого своим.
/// </summary>
public partial class FemMemberReleasesDialog : Window
{
    /// <summary>Биты конца I: освободить / закрепить / не менять (null). Заданы после OK.</summary>
    public bool?[] I { get; private set; } = new bool?[6];
    /// <summary>Биты конца J — как <see cref="I"/>.</summary>
    public bool?[] J { get; private set; } = new bool?[6];

    readonly CheckBox[] _i = new CheckBox[6], _j = new CheckBox[6];

    /// <param name="target">Что меняется: «Стержень С1», «Стержней: 3».</param>
    public FemMemberReleasesDialog(string target, MemberReleasesSummary summary)
    {
        InitializeComponent();
        targetText.Text = target;
        for (int b = 0; b < 6; b++)
        {
            _i[b] = Box(1, b, summary.I[b]);
            _j[b] = Box(2, b, summary.J[b]);
        }
    }

    CheckBox Box(int row, int bit, bool? value)
    {
        // Третье состояние — только там, где значения разные: снять его можно, вернуть — нет.
        var box = new CheckBox
        {
            IsThreeState = value is null, IsChecked = value,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
        };
        box.Click += (s, _) => ((CheckBox)s).IsThreeState = false;
        Grid.SetRow(box, row);
        Grid.SetColumn(box, bit + 1);
        checksGrid.Children.Add(box);
        return box;
    }

    static void Set(CheckBox[] row, int mask)
    {
        for (int b = 0; b < 6; b++)
        {
            row[b].IsThreeState = false;
            row[b].IsChecked = (mask & (1 << b)) != 0;
        }
    }

    void HingeI_Click(object sender, RoutedEventArgs e) => Set(_i, MemberReleasesSummary.Hinge);
    void HingeJ_Click(object sender, RoutedEventArgs e) => Set(_j, MemberReleasesSummary.Hinge);

    void HingeBoth_Click(object sender, RoutedEventArgs e)
    {
        Set(_i, MemberReleasesSummary.Hinge);
        Set(_j, MemberReleasesSummary.Hinge);
    }

    void Rigid_Click(object sender, RoutedEventArgs e)
    {
        Set(_i, 0);
        Set(_j, 0);
    }

    void Apply_Click(object sender, RoutedEventArgs e)
    {
        I = _i.Select(b => b.IsChecked).ToArray();
        J = _j.Select(b => b.IsChecked).ToArray();
        DialogResult = true;
    }
}
