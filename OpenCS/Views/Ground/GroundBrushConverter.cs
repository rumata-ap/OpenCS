using OpenCS.ViewModels.Ground;
using CSground.Domain;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace OpenCS.Views.Ground;

/// <summary>Преобразует hex-строку цвета #RRGGBB в <see cref="SolidColorBrush"/> для свотчей ИГЭ и бейджей.</summary>
public sealed class GroundHexToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string s && !string.IsNullOrWhiteSpace(s))
        {
            try
            {
                return (SolidColorBrush)new BrushConverter().ConvertFromString(s)!;
            }
            catch
            {
                return Brushes.Tan;
            }
        }
        return Brushes.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Пиктограммы дерева площадки в палитре МКЭ.</summary>
public sealed class GroundNodeIconConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            GroundSiteTreeNode => "GroundIconSite",
            GroundIgesFolderNode => "GroundIconIge",
            GroundIgeTreeNode => "GroundIconIge",
            GroundBoresFolderNode => "GroundIconBore",
            GroundBoreTreeNode => "GroundIconBore",
            GroundSectionsFolderNode or GroundSectionTreeNode => "GroundIconSection",
            GroundStructuresFolderNode => "FemIcon_Schemas",
            GroundStructureTreeNode => "GroundIconStructure",
            GroundTerrainNode or GroundParametersNode => "GroundIconPlanning",
            GroundFoundationsFolderNode => "FemIcon_Foundation",
            GroundFoundationTreeNode f => f.Foundation.Kind switch
            {
                GroundFoundationKind.Pile => "GroundIconPile",
                GroundFoundationKind.Raft => "GroundIconRaft",
                GroundFoundationKind.Strip => "GroundIconStrip",
                _ => "GroundIconColumn"
            },
            GroundPilesFolderNode => "GroundIconPile",
            GroundLoadsFolderNode => "FemIcon_LoadCases",
            GroundCalcsFolderNode => "FemIcon_Analyses",
            GroundCalcResultTreeNode => "FemIcon_Analysis",
            _ => "CmdIcon_Table"
        };
        return System.Windows.Application.Current.FindResource(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
