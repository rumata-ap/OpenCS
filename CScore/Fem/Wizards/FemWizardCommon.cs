namespace CScore.Fem.Wizards;

/// <summary>Откуда берётся сечение роли мастера.</summary>
public enum FemWizardSectionKind
{
    /// <summary>Сечение проекта по имени.</summary>
    Existing,
    /// <summary>Новое (или равное существующее) прямоугольное ЖБ-сечение b × h.</summary>
    RcRectangle,
    /// <summary>Новое (или равное существующее) стальное сечение по сортаменту.</summary>
    SteelCatalog,
    /// <summary>Новое (или равное существующее) круглое ЖБ-сечение Ø d.</summary>
    RcCircle,
}

/// <summary>Выбор сечения роли мастера (балка, колонна, пояс…). Поля других видов не используются.</summary>
public sealed class FemWizardSectionChoice
{
    /// <summary>Вид выбора: existing — сечение проекта, rcRectangle — ЖБ b × h, steelCatalog — сталь по сортаменту.</summary>
    public FemWizardSectionKind Kind { get; set; } = FemWizardSectionKind.RcRectangle;
    /// <summary>Имя сечения проекта (existing).</summary>
    public string? Tag { get; set; }
    /// <summary>Ширина b, м (rcRectangle).</summary>
    public double B { get; set; } = 0.3;
    /// <summary>Высота h, м (rcRectangle).</summary>
    public double H { get; set; } = 0.6;
    /// <summary>Диаметр, м (rcCircle).</summary>
    public double D { get; set; } = 0.4;
    /// <summary>Класс бетона, например «B25» (rcRectangle).</summary>
    public string Concrete { get; set; } = "B25";
    /// <summary>Класс продольной арматуры, например «A500» (rcRectangle).</summary>
    public string Rebar { get; set; } = "A500";
    /// <summary>Имя профиля сортамента, например «30Б1» (steelCatalog).</summary>
    public string? Profile { get; set; }
    /// <summary>Стандарт сортамента (часть названия) или номер подтипа — уточняет неоднозначное имя профиля; null — любой.</summary>
    public string? Standard { get; set; }
    /// <summary>Марка стали по СП 16, например «С255» (steelCatalog).</summary>
    public string Steel { get; set; } = "С255";
}

/// <summary>Вид загружения мастера: нормативный тип СП 20 и род нагрузки.</summary>
public enum FemWizardLoadCaseKind { Permanent, LongTerm, ShortTerm, Snow, Wind }

/// <summary>Загружение мастера: имя, вид, γf и собственный вес. Нагрузки — у наследника конкретного мастера.</summary>
public class FemWizardLoadCaseParams
{
    /// <summary>Имя загружения (уникально в мастере).</summary>
    public string Tag { get; set; } = "";
    /// <summary>Вид по СП 20: permanent, longTerm, shortTerm, snow, wind.</summary>
    public FemWizardLoadCaseKind Kind { get; set; } = FemWizardLoadCaseKind.Permanent;
    /// <summary>Коэффициент надёжности по нагрузке γf; null — по умолчанию проекта для вида.</summary>
    public double? GammaF { get; set; }
    /// <summary>Учесть собственный вес схемы (коэффициент 1).</summary>
    public bool SelfWeight { get; set; }

    /// <summary>Тип СП 20 (<see cref="FemLoadCase.Sp20Type"/>) и род (<see cref="FemLoadCase.LoadType"/>) вида.</summary>
    public static (string Sp20Type, string LoadType) Map(FemWizardLoadCaseKind kind) => kind switch
    {
        FemWizardLoadCaseKind.Permanent => (FemSp20Types.Permanent, "permanent"),
        FemWizardLoadCaseKind.LongTerm => (FemSp20Types.LongTerm, "live"),
        FemWizardLoadCaseKind.Snow => (FemSp20Types.ShortTerm, "snow"),
        FemWizardLoadCaseKind.Wind => (FemSp20Types.ShortTerm, "wind"),
        _ => (FemSp20Types.ShortTerm, "live"),
    };
}
