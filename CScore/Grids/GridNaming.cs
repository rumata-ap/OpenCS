using System.Globalization;

namespace CScore.Grids;

/// <summary>Обозначения осей и отметок по ГОСТ Р 21.101-2026.</summary>
public static class GridNaming
{
    public const string Letters = "АБВГДЕЖИКЛМНПРСТУФШЭЮЯ";

    public static string Letter(int index)
        => new(Letters[index % Letters.Length], index / Letters.Length + 1);

    public static string Level(double z)
    {
        var s = Math.Abs(z).ToString("0.000", CultureInfo.InvariantCulture).Replace('.', ',');
        return s == "0,000" ? s : (z > 0 ? "+" : "-") + s;
    }
}
