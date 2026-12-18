using CScore;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using System;
using System.Collections.Generic;
using System.Windows;

namespace OpenCS.Views;

/// <summary>
/// Диалог построения диаграммы бетона с косвенным армированием
/// по Приложению И СП 63.13330.2018.
/// </summary>
public partial class Sp63IndirectReinforcementDialog : Window
{
    readonly Sp63IndirectReinforcementDialogVM _vm;

    public Diagramm? BuiltDiagram { get; private set; }
    public string BuiltTag { get; private set; } = "";
    public CalcType BuiltCalcType { get; private set; }

    public Sp63IndirectReinforcementDialog(IEnumerable<Material> materials, CalcType initialCalcType = CalcType.N)
    {
        InitializeComponent();
        _vm = new Sp63IndirectReinforcementDialogVM(materials, initialCalcType);
        DataContext = _vm;
    }

    void Build_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            (BuiltDiagram, BuiltTag, BuiltCalcType) = _vm.BuildDiagram();
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Loc.S("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
