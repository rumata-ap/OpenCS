using System.Text.Json.Nodes;
using CScore;
using CScore.Sp63Shear;

namespace OpenCS.Tasks;

/// <summary>
/// Rsw пересчёта требуемого qsw в Asw/sw: источник — материал или ручное Rsw поперечной арматуры задачи (даже при
/// выключенной арматуре), иначе класс по умолчанию из настроек проекта.
/// </summary>
/// <param name="Rsw">Rsw, кПа.</param>
/// <param name="Label">Обозначение: имя материала проекта, класс по умолчанию («A240») или пусто у ручного Rsw.</param>
/// <param name="Source"><c>material</c> | <c>manual</c> | <c>default</c>.</param>
public sealed record PunchingRswConv(double Rsw, string Label, string Source);

/// <summary>Пересчёт qsw (кН/м) в Asw/sw (см²/м) по (8.92) СП 63: Asw/sw = qsw / Rsw.</summary>
public static class PunchingSwConversion
{
    /// <summary>Класс по умолчанию, если в настройках не задан или не распознан.</summary>
    public const string FallbackClass = "A240";

    /// <summary>Rsw класса «A240» / «A400» / «A500» по табл. 6.15, кПа; нераспознанный — как A240.</summary>
    public static double ClassRsw(string? cls) =>
        StirrupResolver.RswOfClass(ClassNumber(cls)) ?? StirrupResolver.RswOfClass(240)!.Value;

    /// <summary>Нормализованный класс по умолчанию («A400»); нераспознанный — <see cref="FallbackClass"/>.</summary>
    public static string NormalizeClass(string? cls) =>
        StirrupResolver.RswOfClass(ClassNumber(cls)) is null ? FallbackClass : "A" + ClassNumber(cls);

    static int ClassNumber(string? cls)
    {
        var digits = new string((cls ?? "").Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out int n) ? n : 0;
    }

    /// <summary>Rsw пересчёта для задачи: ручное Rsw, материал арматуры (хотя бы выбранный при выключенной), класс по умолчанию.</summary>
    public static PunchingRswConv Resolve(PunchingReinforcementParams? r, IEnumerable<Material> materials, CalcType calc,
        string? defaultClass)
    {
        if (r?.RswOverride is double manual && manual > 0) return new(StirrupResolver.LimitRsw(manual), "", "manual");
        if (r is { MaterialId: > 0 })
        {
            var rebar = materials.FirstOrDefault(m => m.Id == r.MaterialId);
            if (rebar?.GetChars(calc) is { } chars)
                return new(StirrupResolver.RswFromChars(chars, out _), rebar.Tag, "material");
        }
        return Default(defaultClass);
    }

    /// <summary>Rsw класса по умолчанию из настроек.</summary>
    public static PunchingRswConv Default(string? defaultClass)
    {
        string cls = NormalizeClass(defaultClass);
        return new(ClassRsw(cls), cls, "default");
    }

    /// <summary>Asw/sw, см²/м, по qsw, кН/м, и Rsw, кПа; null — нет qsw или Rsw, ∞ сохраняется.</summary>
    public static double? AswPerSw(double? qsw, double rsw) =>
        qsw is double q && !double.IsNaN(q) && rsw > 0 ? q / rsw * 1e4 : null;

    /// <summary>Дописывает Rsw пересчёта в объект подбора (<c>design</c>) результата.</summary>
    public static void Write(JsonObject design, PunchingRswConv conv)
    {
        design["rsw_conv"] = conv.Rsw;
        design["rsw_conv_label"] = conv.Label;
        design["rsw_conv_src"] = conv.Source;
    }
}
