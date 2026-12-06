using System.Globalization;

namespace CScore.Fem.Loads;

/// <summary>Линия плана, которую надо вшить в сетку пластины: вершины в глобальных X, Y, м; замкнутая — граница зоны.</summary>
public sealed record FemLoadPlanLine(IReadOnlyList<(double X, double Y)> Points, bool Closed);

/// <summary>Линии нагрузок в плане, вшиваемые в сетку пластинчатого КонЭ: границы зон и ломаные погонных нагрузок.</summary>
public static class FemLoadPlanLines
{
    /// <summary>
    /// Линии нагрузок <paramref name="loads"/> с целью-КонЭ <paramref name="memberTag"/>: граница зоны
    /// (<see cref="FemLoadTargetKinds.Region"/>) и ломаная погонной (<see cref="FemElementLoadKinds.Line"/>). Повторы
    /// (одна зона в нескольких загружениях) — один раз; порядок — по первому появлению.
    /// </summary>
    public static List<FemLoadPlanLine> For(string memberTag, IEnumerable<FemElementLoad> loads)
    {
        var result = new List<FemLoadPlanLine>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var load in loads)
        {
            bool zone = load.TargetKind == FemLoadTargetKinds.Region && load.Geometry.Count >= 3;
            bool line = load.LoadKind == FemElementLoadKinds.Line && load.Geometry.Count >= 2
                        && load.TargetKind is FemLoadTargetKinds.Members or FemLoadTargetKinds.Region;
            if (!(zone || line) || !load.TargetTags.Contains(memberTag)) continue;
            var key = (zone ? "z:" : "l:") + string.Join(";", load.Geometry.Select(p =>
                p.X.ToString("G17", CultureInfo.InvariantCulture) + "," + p.Y.ToString("G17", CultureInfo.InvariantCulture)));
            if (seen.Add(key)) result.Add(new FemLoadPlanLine(load.Geometry, zone));
        }
        return result;
    }

    /// <summary>Линии нагрузок по тегу КонЭ для всех КонЭ, у которых они есть.</summary>
    public static Dictionary<string, List<FemLoadPlanLine>> ByMember(IReadOnlyList<FemElementLoad> loads)
    {
        var tags = loads.Where(l => l.Geometry.Count >= 2).SelectMany(l => l.TargetTags).Distinct(StringComparer.Ordinal);
        return tags.Select(t => (t, For(t, loads))).Where(p => p.Item2.Count > 0)
            .ToDictionary(p => p.t, p => p.Item2, StringComparer.Ordinal);
    }
}
