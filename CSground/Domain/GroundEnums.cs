namespace CSground.Domain;

/// <summary>Тип фундамента.</summary>
public enum GroundFoundationKind
{
    /// <summary>Столбчатый (отдельный) фундамент.</summary>
    Column,

    /// <summary>Ленточный фундамент.</summary>
    Strip,

    /// <summary>Плитный фундамент.</summary>
    Raft,

    /// <summary>Свайный фундамент (ростверк со сваями).</summary>
    Pile
}

/// <summary>Вид отметок вертикальной планировки.</summary>
public enum GroundPlanningKind
{
    /// <summary>Проектные (красные) отметки.</summary>
    Red,

    /// <summary>Существующие (чёрные) отметки.</summary>
    Black
}

/// <summary>Стратегия пространственной интерполяции геологии.</summary>
public enum GroundInterpStrategy
{
    /// <summary>Послойная IDW-интерполяция с нулевой мощностью выклинившихся слоёв.</summary>
    S2 = 2,

    /// <summary>Литологическое поле с вертикальной дискретизацией и голосованием по шагу dz.</summary>
    S3 = 3,
    /// <summary>S2 с продолжением профиля от ближайшей точки границы скважин.</summary>
    S2Boundary = 12,
    /// <summary>S3 с продолжением профиля от ближайшей точки границы скважин.</summary>
    S3Boundary = 13
}

/// <summary>Технологический тип сваи по СП 24.13330.</summary>
public enum GroundPileType
{
    /// <summary>Забивная или вдавливаемая свая.</summary>
    Driven,

    /// <summary>Буровая (буронабивная) свая.</summary>
    Bored,

    /// <summary>Свая-оболочка.</summary>
    Shell,

    /// <summary>Винтовая свая.</summary>
    Screw
}

/// <summary>Форма поперечного сечения сваи.</summary>
public enum GroundPileSectionShape
{
    /// <summary>Квадратное или прямоугольное сплошное сечение.</summary>
    Square,

    /// <summary>Круглое сплошное сечение.</summary>
    Round,

    /// <summary>Круглое полое сечение (оболочка/труба).</summary>
    HollowRound
}

/// <summary>Характер работы сваи в грунте.</summary>
public enum GroundPileWorkingMode
{
    /// <summary>Висячая свая (трение по боковой поверхности и сопротивление под нижним концом).</summary>
    Friction,

    /// <summary>Свая-стойка.</summary>
    EndBearing
}

/// <summary>Режим табличного ввода слоёв скважины.</summary>
public enum GroundBoreLayerInputMode
{
    /// <summary>Глубины кровли и подошвы от устья скважины.</summary>
    DepthFromTo,

    /// <summary>Мощности слоёв сверху вниз.</summary>
    Thickness,

    /// <summary>Абсолютные отметки подошвы слоёв.</summary>
    Elevation
}

/// <summary>Тип целевого объекта расчёта в таблице ground_calc_results.</summary>
public enum GroundCalcTargetType
{
    /// <summary>Фундамент.</summary>
    Foundation,

    /// <summary>Площадка целиком.</summary>
    Site,

    /// <summary>Отдельная скважина.</summary>
    Bore
}

/// <summary>Вид геотехнического расчёта.</summary>
public enum GroundCalcKind
{
    /// <summary>Несущая способность R и проверка давлений p по СП 22.13330.</summary>
    Sp22RP,

    /// <summary>Послойная осадка Sp, сжимаемая толща Hc и крен по СП 22.13330.</summary>
    Sp22Settlement,

    /// <summary>Пространственное поле коэффициентов постели C1(x,y), C2(x,y).</summary>
    SubgradeField,

    /// <summary>Одиночная свая на сжатие по грунту (п. 7.2 СП 24.13330).</summary>
    Sp24Single,

    /// <summary>Выдёргивание и горизонтальная нагрузка / момент (Приложение В СП 24.13330).</summary>
    Sp24Horizontal,

    /// <summary>Распределение усилий в кусте / свайном поле под жёстким ростверком.</summary>
    Sp24Group,

    /// <summary>Осадка одиночной сваи, куста или свайного поля / КСП (п. 7.4 СП 24.13330).</summary>
    Sp24Settlement,

    /// <summary>Жёсткости пружин свай Kz, Kx, Ky, Kφx, Kφy.</summary>
    Sp24Stiffness,
    /// <summary>Совместный расчёт плиты и основания Пастернака.</summary>
    Pasternak
}

/// <summary>Уровень диагностического сообщения валидации.</summary>
public enum ValidationSeverity
{
    /// <summary>Предупреждение (расчёт допускается).</summary>
    Warning,

    /// <summary>Ошибка (расчёт блокируется).</summary>
    Error
}

/// <summary>Преобразование строковых кодов перечислений для хранения в SQLite.</summary>
public static class GroundEnumCodes
{
    /// <summary>Строковый код типа фундамента для колонки kind.</summary>
    public static string ToDbCode(this GroundFoundationKind kind) => kind switch
    {
        GroundFoundationKind.Column => "column",
        GroundFoundationKind.Strip => "strip",
        GroundFoundationKind.Raft => "raft",
        GroundFoundationKind.Pile => "pile",
        _ => "column"
    };

    /// <summary>Разбор типа фундамента из строкового кода БД.</summary>
    public static GroundFoundationKind ParseFoundationKind(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "strip" => GroundFoundationKind.Strip,
        "raft" => GroundFoundationKind.Raft,
        "pile" => GroundFoundationKind.Pile,
        _ => GroundFoundationKind.Column
    };

    /// <summary>Строковый код вида отметки планировки для колонки kind.</summary>
    public static string ToDbCode(this GroundPlanningKind kind) =>
        kind == GroundPlanningKind.Black ? "black" : "red";

    /// <summary>Разбор вида отметки планировки из строкового кода БД.</summary>
    public static GroundPlanningKind ParsePlanningKind(string? code) =>
        string.Equals(code?.Trim(), "black", StringComparison.OrdinalIgnoreCase)
            ? GroundPlanningKind.Black
            : GroundPlanningKind.Red;

    /// <summary>Строковый код типа сваи.</summary>
    public static string ToDbCode(this GroundPileType type) => type switch
    {
        GroundPileType.Bored => "bored",
        GroundPileType.Shell => "shell",
        GroundPileType.Screw => "screw",
        _ => "driven"
    };

    /// <summary>Разбор типа сваи из строкового кода БД.</summary>
    public static GroundPileType ParsePileType(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "bored" => GroundPileType.Bored,
        "shell" => GroundPileType.Shell,
        "screw" => GroundPileType.Screw,
        _ => GroundPileType.Driven
    };

    /// <summary>Строковый код формы сечения сваи.</summary>
    public static string ToDbCode(this GroundPileSectionShape shape) => shape switch
    {
        GroundPileSectionShape.Round => "round",
        GroundPileSectionShape.HollowRound => "hollow_round",
        _ => "square"
    };

    /// <summary>Разбор формы сечения сваи из строкового кода БД.</summary>
    public static GroundPileSectionShape ParsePileSectionShape(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "round" => GroundPileSectionShape.Round,
        "hollow_round" => GroundPileSectionShape.HollowRound,
        _ => GroundPileSectionShape.Square
    };

    /// <summary>Строковый код характера работы сваи.</summary>
    public static string ToDbCode(this GroundPileWorkingMode mode) =>
        mode == GroundPileWorkingMode.EndBearing ? "end_bearing" : "friction";

    /// <summary>Разбор характера работы сваи из строкового кода БД.</summary>
    public static GroundPileWorkingMode ParsePileWorkingMode(string? code) =>
        string.Equals(code?.Trim(), "end_bearing", StringComparison.OrdinalIgnoreCase)
            ? GroundPileWorkingMode.EndBearing
            : GroundPileWorkingMode.Friction;

    /// <summary>Строковый код типа цели расчёта.</summary>
    public static string ToDbCode(this GroundCalcTargetType targetType) => targetType switch
    {
        GroundCalcTargetType.Site => "site",
        GroundCalcTargetType.Bore => "bore",
        _ => "foundation"
    };

    /// <summary>Разбор типа цели расчёта из строкового кода БД.</summary>
    public static GroundCalcTargetType ParseCalcTargetType(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "site" => GroundCalcTargetType.Site,
        "bore" => GroundCalcTargetType.Bore,
        _ => GroundCalcTargetType.Foundation
    };

    /// <summary>Строковый код вида расчёта.</summary>
    public static string ToDbCode(this GroundCalcKind kind) => kind switch
    {
        GroundCalcKind.Sp22RP => "sp22_r_p",
        GroundCalcKind.Sp22Settlement => "sp22_settlement",
        GroundCalcKind.SubgradeField => "subgrade_field",
        GroundCalcKind.Pasternak => "pasternak",
        GroundCalcKind.Sp24Single => "sp24_single",
        GroundCalcKind.Sp24Horizontal => "sp24_horizontal",
        GroundCalcKind.Sp24Group => "sp24_group",
        GroundCalcKind.Sp24Settlement => "sp24_settlement",
        GroundCalcKind.Sp24Stiffness => "sp24_stiffness",
        _ => "sp22_r_p"
    };

    /// <summary>Разбор вида расчёта из строкового кода БД.</summary>
    public static GroundCalcKind ParseCalcKind(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "sp22_settlement" => GroundCalcKind.Sp22Settlement,
        "subgrade_field" => GroundCalcKind.SubgradeField,
        "pasternak" => GroundCalcKind.Pasternak,
        "sp24_single" => GroundCalcKind.Sp24Single,
        "sp24_horizontal" => GroundCalcKind.Sp24Horizontal,
        "sp24_group" => GroundCalcKind.Sp24Group,
        "sp24_settlement" => GroundCalcKind.Sp24Settlement,
        "sp24_stiffness" => GroundCalcKind.Sp24Stiffness,
        _ => GroundCalcKind.Sp22RP
    };
}
