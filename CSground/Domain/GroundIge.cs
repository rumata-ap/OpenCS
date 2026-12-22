using CSground.Calculations.Sp24;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CSground.Domain;

/// <summary>Расширяемые свойства ИГЭ для расчётов свайных фундаментов по СП 24.13330 и структурной прочности (Федоровский–Безволев).</summary>
public sealed class GroundIgeSp24Props
{
    public PileSoilKind? SoilKind { get; set; }
    public PileSandDensity? SandDensity { get; set; }
    public double? PlasticityPercent { get; set; }
    /// <summary>Коэффициент пропорциональности K (кН/м⁴) по Приложению В СП 24.</summary>
    public double? ProportionalityK { get; set; }

    /// <summary>Коэффициент пористости e0.</summary>
    public double? VoidRatioE0 { get; set; }

    /// <summary>Признак просадочного грунта.</summary>
    public bool IsCollapsible { get; set; }

    /// <summary>Признак органоминерального / заторфованного грунта.</summary>
    public bool IsOrganic { get; set; }

    /// <summary>Пользовательское переопределение сопротивления R под нижним концом сваи (кПа).</summary>
    public double? OverrideR { get; set; }

    /// <summary>Пользовательское переопределение сопротивления fi по боковой поверхности сваи (кПа).</summary>
    public double? OverrideFi { get; set; }

    /// <summary>Давление переуплотнения / структурной прочности Δpc (кПа) по Федоровскому–Безволеву (ф. 8). Null — авто (50 кПа для глинистых, 0 для песков).</summary>
    public double? DeltaPcKpa { get; set; }

    /// <summary>Коэффициент возраста депозита R в формуле pc = R·σzg + Δpc (по умолчанию 1.0).</summary>
    public double? StructuralR { get; set; }
}

/// <summary>Инженерно-геологический элемент (ИГЭ) площадки. Все величины — в канонических единицах СИ.</summary>
public sealed class GroundIge
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public int Num { get; set; }

    /// <summary>Шифр ИГЭ (например, «ИГЭ-1»).</summary>
    public string Code { get; set; } = "";

    /// <summary>Текстовое наименование вида грунта по таблице 5.4 СП 22.</summary>
    public string GroundType { get; set; } = "";

    /// <summary>Индекс вида грунта (1..8).</summary>
    public int GroundTypeIdx { get; set; }

    /// <summary>Удельный вес грунта γII (кН/м³).</summary>
    public double? RoII { get; set; }

    /// <summary>Угол внутреннего трения φII (град).</summary>
    public double? FiII { get; set; }

    /// <summary>Удельное сцепление cII (кПа).</summary>
    public double? CII { get; set; }

    /// <summary>Модуль деформации E (МПа).</summary>
    public double? E { get; set; }

    /// <summary>Коэффициент Пуассона ν.</summary>
    public double? Nu { get; set; }

    /// <summary>Удельный вес частиц грунта γs (кН/м³).</summary>
    public double? Ys { get; set; }

    /// <summary>Коэффициент пористости ke (e).</summary>
    public double? Ke { get; set; }

    /// <summary>Показатель текучести IL (для глинистых грунтов).</summary>
    public double? IL { get; set; }

    /// <summary>Условное расчётное сопротивление R0 (кПа).</summary>
    public double? R0 { get; set; }

    /// <summary>Признак водонасыщения.</summary>
    public bool WSaturation { get; set; }

    /// <summary>Цвет заливки в формате #RRGGBB.</summary>
    public string Color { get; set; } = IgePalette.Default;

    /// <summary>Описание ИГЭ.</summary>
    public string Description { get; set; } = "";

    /// <summary>Сериализованные дополнительные параметры СП 24 и структурной прочности (<see cref="GroundIgeSp24Props"/>).</summary>
    public string Sp24PropsJson { get; set; } = "{}";

    /// <summary>Читает расширяемые параметры из <see cref="Sp24PropsJson"/>.</summary>
    public GroundIgeSp24Props GetSp24Props()
    {
        if (string.IsNullOrWhiteSpace(Sp24PropsJson)) return new GroundIgeSp24Props();
        try { return JsonSerializer.Deserialize<GroundIgeSp24Props>(Sp24PropsJson) ?? new GroundIgeSp24Props(); }
        catch (JsonException) { return new GroundIgeSp24Props(); }
    }

    /// <summary>Записывает параметры структурной прочности Δpc (кПа) и R в <see cref="Sp24PropsJson"/> без затирания остальных полей.</summary>
    public void SetStructuralProps(double? deltaPcKpa, double? structuralR)
    {
        var props = GetSp24Props();
        props.DeltaPcKpa = deltaPcKpa;
        props.StructuralR = structuralR;
        Sp24PropsJson = JsonSerializer.Serialize(props);
    }

    /// <summary>Возвращает эффективное давление переуплотнения Δpc (кПа): явное или авто по Федоровскому–Безволеву (50 для глинистых 6..8, 0 для песков 1..5).</summary>
    public double EffectiveDeltaPcKpa() =>
        GetSp24Props().DeltaPcKpa ?? (GroundTypeIdx is >= 6 and <= 8 ? 50.0 : 0.0);

    /// <summary>Возвращает эффективный коэффициент R в формуле структурной прочности pc = R·σzg + Δpc.</summary>
    public double EffectiveStructuralR() => GetSp24Props().StructuralR ?? 1.0;
}

/// <summary>Форматирование подписей ИГЭ для дерева и таблиц.</summary>
public static class IgeNaming
{
    /// <summary>Формирует подпись узла ИГЭ в дереве проекта.</summary>
    public static string TreeTitle(GroundIge ige, int fallbackIndex)
    {
        var code = string.IsNullOrWhiteSpace(ige.Code) ? $"ИГЭ-{fallbackIndex}" : ige.Code.Trim();
        return string.IsNullOrWhiteSpace(ige.Description) ? code : $"{code} — {ige.Description.Trim()}";
    }
}
