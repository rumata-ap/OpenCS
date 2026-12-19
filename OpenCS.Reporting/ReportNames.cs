using CScore;

namespace OpenCS.Reporting;

/// <summary>
/// Локализованные названия перечислений и кодов для текста отчёта: имена членов перечислений
/// и служебные коды (ReSteelF, RebarGroup, partial) в отчёт не выводятся.
/// </summary>
public static class ReportNames
{
    /// <summary>Вид расчёта: группа предельных состояний и длительность действия нагрузки.</summary>
    public static string Calc(CalcType calc, Func<string, string>? localize = null) => calc switch
    {
        CalcType.C => ReportStrings.Get("NormalReport_NameCalcTypeC", localize),
        CalcType.CL => ReportStrings.Get("NormalReport_NameCalcTypeCL", localize),
        CalcType.N => ReportStrings.Get("NormalReport_NameCalcTypeN", localize),
        CalcType.NL => ReportStrings.Get("NormalReport_NameCalcTypeNL", localize),
        _ => ReportStrings.Get("NormalReport_Unset", localize),
    };

    /// <summary>Тип материала.</summary>
    public static string Material(MatType type, Func<string, string>? localize = null) => type switch
    {
        MatType.Concrete => ReportStrings.Get("NormalReport_NameMatTypeConcrete", localize),
        MatType.ReSteelF => ReportStrings.Get("NormalReport_NameMatTypeReSteelF", localize),
        MatType.ReSteelU => ReportStrings.Get("NormalReport_NameMatTypeReSteelU", localize),
        MatType.Steel => ReportStrings.Get("NormalReport_NameMatTypeSteel", localize),
        MatType.Custom => ReportStrings.Get("NormalReport_NameMatTypeCustom", localize),
        _ => ReportStrings.Get("NormalReport_Unset", localize),
    };

    /// <summary>Категория части сечения.</summary>
    public static string Category(AreaCategory category, Func<string, string>? localize = null) => category switch
    {
        AreaCategory.Region => ReportStrings.Get("NormalReport_NameAreaCategoryRegion", localize),
        AreaCategory.RebarGroup => ReportStrings.Get("NormalReport_NameAreaCategoryRebarGroup", localize),
        AreaCategory.Stirrups => ReportStrings.Get("NormalReport_NameAreaCategoryStirrups", localize),
        _ => "—",
    };

    /// <summary>Вид диаграммы материала.</summary>
    public static string Diagram(DiagrammType type, Func<string, string>? localize = null) => type switch
    {
        DiagrammType.L2 => ReportStrings.Get("NormalReport_NameDiagrammTypeL2", localize),
        DiagrammType.L3 => ReportStrings.Get("NormalReport_NameDiagrammTypeL3", localize),
        DiagrammType.EKB => ReportStrings.Get("NormalReport_NameDiagrammTypeEKB", localize),
        DiagrammType.SP63 => ReportStrings.Get("NormalReport_NameDiagrammTypeSP63", localize),
        DiagrammType.SP35 => ReportStrings.Get("NormalReport_NameDiagrammTypeSP35", localize),
        DiagrammType.SP16 => ReportStrings.Get("NormalReport_NameDiagrammTypeSP16", localize),
        DiagrammType.Custom => ReportStrings.Get("NormalReport_NameDiagrammTypeCustom", localize),
        _ => "—",
    };

    /// <summary>Статус результата расчёта.</summary>
    public static string Status(string? status, Func<string, string>? localize = null) => status switch
    {
        "ok" => ReportStrings.Get("NormalReport_Nameok", localize),
        "partial" => ReportStrings.Get("NormalReport_Namepartial", localize),
        "not_converged" => ReportStrings.Get("NormalReport_Namenotconverged", localize),
        "not_passed" => ReportStrings.Get("NormalReport_Namenotpassed", localize),
        "incomplete" => ReportStrings.Get("NormalReport_Nameincomplete", localize),
        "not_applicable" => ReportStrings.Get("NormalReport_Namenotapplicable", localize),
        "error" => ReportStrings.Get("NormalReport_Nameerror", localize),
        "cancelled" => ReportStrings.Get("NormalReport_Namecancelled", localize),
        "running" => ReportStrings.Get("NormalReport_Namerunning", localize),
        null or "" => "—",
        _ => status,
    };
}
