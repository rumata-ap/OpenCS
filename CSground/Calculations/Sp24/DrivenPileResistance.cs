namespace CSground.Calculations.Sp24;

/// <summary>Вид грунта по таблицам 7.2 и 7.3 СП 24, уточняемый независимо от групп СП 22.</summary>
public enum PileSoilKind { CoarseSand, MediumSand, FineSand, SiltySand, SandyLoam, Loam, Clay, Peat, Silt, Sapropel }

/// <summary>Плотность песка и способ её определения для примечания 4 к таблице 7.2.</summary>
public enum PileSandDensity { Medium, DenseBySounding, DenseByOtherTests }

/// <summary>Расчётное состояние ИГЭ. Для супеси Ip задаётся в процентах, e и IL — в долях единицы.</summary>
public sealed record PileSoil(PileSoilKind Kind, PileSandDensity? Density = null,
    double? IL = null, double? VoidRatio = null, double? PlasticityPercent = null)
{
    internal bool SoftOrganic => Kind is PileSoilKind.Peat or PileSoilKind.Silt or PileSoilKind.Sapropel;
    internal bool IsClayey => Kind is PileSoilKind.SandyLoam or PileSoilKind.Loam or PileSoilKind.Clay;

    internal PileSoil Effective()
    {
        if (!Enum.IsDefined(Kind)) throw new ArgumentOutOfRangeException(nameof(Kind));
        if (SoftOrganic) return this;
        if (!IsClayey)
        {
            if (Density is not { } density || !Enum.IsDefined(density))
                throw new ArgumentException(nameof(Density));
            return this;
        }

        if (VoidRatio is not double e || !double.IsFinite(e) || e <= 0)
            throw new ArgumentException(nameof(VoidRatio));
        if (Kind == PileSoilKind.SandyLoam)
        {
            if (PlasticityPercent is not double ip || !double.IsFinite(ip) || ip <= 0)
                throw new ArgumentException(nameof(PlasticityPercent));
            if (ip <= 4 && e < 0.8) // Примечание 7 к таблице 7.2.
                return new(PileSoilKind.SiltySand, PileSandDensity.Medium);
        }
        if (IL is not double il || !double.IsFinite(il))
            throw new ArgumentException(nameof(IL));
        return this;
    }
}

/// <summary>Узлы таблицы и доли интерполяции по показателю текучести и глубине.</summary>
public readonly record struct TableInterpolation(double Z1, double Z2, double Left1, double Right1,
    double Left2, double Right2, double ColumnFraction, double DepthFraction)
{
    public double Row1 => Left1 + ColumnFraction * (Right1 - Left1);
    public double Row2 => Left2 + ColumnFraction * (Right2 - Left2);
    public double Value => Row1 + DepthFraction * (Row2 - Row1);
}

/// <summary>Табличное сопротивление до и после поправок, кПа.</summary>
public readonly record struct PileResistance(double TableKpa, double Factor)
{
    public TableInterpolation Interpolation { get; init; }
    public double Kpa => TableKpa * Factor;
}

/// <summary>СП 24.13330.2021 с Изм. № 1. Забивка молотом без подмыва и лидерной скважины.</summary>
internal static class DrivenPileResistance
{
    // Таблица 7.2. После глубины — крупный, средний, мелкий и пылеватый пески,
    // затем глинистые грунты IL = 0 ... 0,6. В дробных ячейках для глин взят знаменатель.
    static readonly double[,] Tip =
    {
        { 3, 6600,3100,2000,1100, 7500,4000,3000,2000,1200,1100,600 },
        { 4, 6800,3200,2100,1250, 8300,5100,3800,2500,1600,1250,700 },
        { 5, 7000,3400,2200,1300, 8800,6200,4000,2800,2000,1300,800 },
        { 7, 7300,3700,2400,1400, 9700,6900,4300,3300,2200,1400,850 },
        {10, 7700,4000,2600,1500,10500,7300,5000,3500,2400,1500,900 },
        {15, 8200,4400,2900,1650,11700,7500,5600,4000,2900,1650,1000},
        {20, 8500,4800,3200,1800,12600,8500,6200,4500,3200,1800,1100},
        {25, 9000,5200,3500,1950,13400,9000,6800,5200,3500,1950,1200},
        {30, 9500,5600,3800,2100,14200,9500,7400,5600,3800,2100,1300},
        {35,10000,6000,4100,2250,15000,10000,8000,6000,4100,2250,1400},
        {40,10500,6400,4400,2400,15800,10500,8600,6400,4400,2400,1500}
    };

    // Таблица 7.3, с. 19–20 оригинала. Первые три столбца общие для песков и глин.
    // После глубины — IL ≤ 0,2; 0,3; ...; 1,0.
    static readonly double[,] Shaft =
    {
        { 1, 35,23,15,12, 8, 4,4,3,2},
        { 2, 42,30,21,17,12, 7,5,4,4},
        { 3, 48,35,25,20,14, 8,7,6,5},
        { 4, 53,38,27,22,16, 9,8,7,5},
        { 5, 56,40,29,24,17,10,8,7,6},
        { 6, 58,42,31,25,18,10,8,7,6},
        { 8, 62,44,33,26,19,10,8,7,6},
        {10, 65,46,34,27,19,10,8,7,6},
        {15, 72,51,38,28,20,11,8,7,6},
        {20, 79,56,41,30,20,12,8,7,6},
        {25, 86,61,44,32,20,12,8,7,6},
        {30, 93,66,47,34,21,12,9,8,7},
        {35,100,70,50,36,22,13,9,8,7},
        {40,107,74,53,38,23,14,9,8,7}
    };

    internal static PileResistance Lookup(PileSoil soil, double depth, bool tip)
    {
        if (soil.SoftOrganic) throw new ArgumentException(null, "organic");
        soil = soil.Effective();
        double column;
        double factor = 1;
        if (soil.IsClayey)
        {
            double il = soil.IL!.Value;
            if (tip ? il is < 0 or > 0.6 : il > 1)
                throw new ArgumentOutOfRangeException(nameof(soil.IL));
            column = tip ? 5 + 10 * il : Math.Max(1, 10 * il - 1);
            if (!tip && soil.VoidRatio < (soil.Kind == PileSoilKind.Clay ? 0.6 : 0.5))
                factor = 1.15;
        }
        else
        {
            column = soil.Kind switch
            {
                PileSoilKind.CoarseSand => 1,
                PileSoilKind.MediumSand => tip ? 2 : 1,
                PileSoilKind.FineSand => tip ? 3 : 2,
                PileSoilKind.SiltySand => tip ? 4 : 3,
                _ => throw new ArgumentException(nameof(soil))
            };
            bool fine = soil.Kind is PileSoilKind.FineSand or PileSoilKind.SiltySand;
            factor = soil.Density switch
            {
                PileSandDensity.Medium => 1,
                _ when !tip => 1.3,
                PileSandDensity.DenseBySounding => fine ? 2.3 : 2,
                _ => fine ? 1.75 : 1.6
            };
        }
        var interpolation = Interpolate(tip ? Tip : Shaft, depth, column);
        return new(interpolation.Value, factor) { Interpolation = interpolation };
    }

    static TableInterpolation Interpolate(double[,] table, double depth, double column)
    {
        if (!double.IsFinite(depth) || depth < table[0, 0] || depth > table[table.GetLength(0) - 1, 0])
            throw new ArgumentOutOfRangeException(nameof(depth));
        int i = 1;
        while (table[i, 0] < depth) i++;
        int j = (int)column;
        int next = (int)Math.Ceiling(column);
        double t = (depth - table[i - 1, 0]) / (table[i, 0] - table[i - 1, 0]);
        return new(table[i - 1, 0], table[i, 0], table[i - 1, j], table[i - 1, next],
            table[i, j], table[i, next], column - j, t);
    }
}
