namespace CSground.Domain;

/// <summary>Конвертация между каноническими единицами СИ СП 22/СП 24 и единицами ЛИРА-ГРУНТ (тс, м).</summary>
public static class GroundUnits
{
    /// <summary>Коэффициент перевода тонна-силы в килоньютоны: 1 тс = 9.80665 кН.</summary>
    public const double TonForceToKn = 9.80665;

    /// <summary>Перевод силы из тс в кН.</summary>
    public static double TfToKn(double tf) => tf * TonForceToKn;

    /// <summary>Перевод силы из кН в тс.</summary>
    public static double KnToTf(double kn) => kn / TonForceToKn;

    /// <summary>Перевод давления/напряжения из тс/м² в кПа.</summary>
    public static double TfPerM2ToKpa(double tfPerM2) => tfPerM2 * TonForceToKn;

    /// <summary>Перевод давления/напряжения из кПа в тс/м².</summary>
    public static double KpaToTfPerM2(double kpa) => kpa / TonForceToKn;

    /// <summary>Перевод удельного веса / C1 из тс/м³ в кН/м³.</summary>
    public static double TfPerM3ToKnPerM3(double tfPerM3) => tfPerM3 * TonForceToKn;

    /// <summary>Перевод удельного веса / C1 из кН/м³ в тс/м³.</summary>
    public static double KnPerM3ToTfPerM3(double knPerM3) => knPerM3 / TonForceToKn;

    /// <summary>Перевод модуля деформации из тс/м² в МПа.</summary>
    public static double TfPerM2ToMpa(double tfPerM2) => tfPerM2 * TonForceToKn / 1000.0;

    /// <summary>Перевод модуля деформации из МПа в тс/м².</summary>
    public static double MpaToTfPerM2(double mpa) => mpa * 1000.0 / TonForceToKn;

    /// <summary>Округляет отображаемое значение нагрузки с точностью по умолчанию до 6 знаков (без потери 98.0665 кН ↔ 10 тс).</summary>
    public static double RoundLoadDisplay(double value, int decimals = 6) =>
        Math.Round(value, decimals, MidpointRounding.AwayFromZero);
}
