using System.Collections.ObjectModel;
using CSground.Domain;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Ground;

/// <summary>Базовый узел дерева вкладки «Грунт».</summary>
public abstract class GroundTreeNode
{
    public required string Key { get; init; }
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public int SiteId { get; init; }
    public string? SwatchColor { get; set; }
    public string? BadgeText { get; set; }
    public string BadgeColor { get; set; } = "#2563EB";
    public bool IsBold { get; set; }
    public bool IsExpanded { get; set; }
    public ObservableCollection<GroundTreeNode> Children { get; } = [];
}

/// <summary>Корневой узел площадки.</summary>
public sealed class GroundSiteTreeNode : GroundTreeNode
{
    public required GroundSite Site { get; init; }
}

/// <summary>Общий вид рельефа или одна из двух поверхностей площадки.</summary>
public sealed class GroundTerrainNode : GroundTreeNode
{
    public bool Design { get; init; }
}

/// <summary>Папка ИГЭ площадки.</summary>
public sealed class GroundIgesFolderNode : GroundTreeNode { }

/// <summary>Узел отдельного ИГЭ.</summary>
public sealed class GroundIgeTreeNode : GroundTreeNode
{
    public required GroundIge Ige { get; init; }
}

/// <summary>Папка скважин площадки.</summary>
public sealed class GroundBoresFolderNode : GroundTreeNode { }

/// <summary>Узел отдельной скважины.</summary>
public sealed class GroundBoreTreeNode : GroundTreeNode
{
    public required GroundBore Bore { get; init; }
}

/// <summary>Папка геологических разрезов площадки.</summary>
public sealed class GroundSectionsFolderNode : GroundTreeNode { }

/// <summary>Узел сохранённого геологического разреза.</summary>
public sealed class GroundSectionTreeNode : GroundTreeNode
{
    public required GroundSection Section { get; init; }
}

/// <summary>Папка сооружений площадки.</summary>
public sealed class GroundStructuresFolderNode : GroundTreeNode { }

/// <summary>Узел сооружения площадки.</summary>
public sealed class GroundStructureTreeNode : GroundTreeNode
{
    public required GroundStructure Structure { get; init; }
}

/// <summary>Параметры сооружения, включая контуры и ручные отметки.</summary>
public sealed class GroundParametersNode : GroundTreeNode
{
    public required GroundStructure Structure { get; init; }
}

/// <summary>Папка фундаментов сооружения.</summary>
public sealed class GroundFoundationsFolderNode : GroundTreeNode
{
    public required GroundStructure Structure { get; init; }
}

/// <summary>Узел фундамента (столбчатого, ленточного, плитного или свайного).</summary>
public sealed class GroundFoundationTreeNode : GroundTreeNode
{
    public required GroundFoundation Foundation { get; init; }

    /// <summary>Локализованная подпись типа фундамента.</summary>
    public static string KindLabel(GroundFoundationKind kind) => kind switch
    {
        GroundFoundationKind.Strip => Loc.S("GroundKindStrip"),
        GroundFoundationKind.Raft => Loc.S("GroundKindRaft"),
        GroundFoundationKind.Pile => Loc.S("GroundKindPile"),
        _ => Loc.S("GroundKindColumn")
    };

    /// <summary>Краткий цветовой код типа фундамента.</summary>
    public static string KindColor(GroundFoundationKind kind) => kind switch
    {
        GroundFoundationKind.Strip => "#15803D",
        GroundFoundationKind.Raft => "#7C3AED",
        GroundFoundationKind.Pile => "#EA580C",
        _ => "#2563EB"
    };
}

/// <summary>Дочерний узел «Сваи / Ростверк» свайного фундамента.</summary>
public sealed class GroundPilesFolderNode : GroundTreeNode
{
    public required GroundFoundation Foundation { get; init; }
}

/// <summary>Дочерний узел «Нагрузки» фундамента.</summary>
public sealed class GroundLoadsFolderNode : GroundTreeNode
{
    public required GroundFoundation Foundation { get; init; }
}

/// <summary>Узел-заглушка при усечении большого списка фундаментов в дереве (открывает полную таблицу).</summary>
public sealed class GroundFoundationsOverflowNode : GroundTreeNode
{
    public required GroundStructure Structure { get; init; }
}

/// <summary>Папка результатов расчётов площадки.</summary>
public sealed class GroundCalcsFolderNode : GroundTreeNode { }

/// <summary>Узел сохранённого результата расчёта.</summary>
public sealed class GroundCalcResultTreeNode : GroundTreeNode
{
    public required GroundCalcResult Result { get; init; }
}
