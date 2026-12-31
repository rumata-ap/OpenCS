namespace CSground.Calculations.Sp22;

/// <summary>Узел профиля под подошвой. Грунт указан для интервала ниже узла, м и кПа.</summary>
public sealed record CollapseNode(double Z, double Gravity, double Total, string Soil);
/// <summary>Испытания одного горизонта. Давление в кПа, относительная просадочность в долях.</summary>
public sealed record CollapseCurve(string Soil, double Initial, (double Pressure, double Strain)[] Tests);
/// <summary>Строка расчёта по (6.4). Зоны p, g и нейтральная.</summary>
public sealed record CollapseRow(string Soil, double Top, double Bottom, string Zone, double Gravity,
    double Total, double Initial, double Strain, double K, double Mm);
/// <summary>Просадка по центральной вертикали в мм. Тип по полной просадке от собственного веса.</summary>
public sealed record CollapseResult(CollapseRow[] Rows, double LoadMm, double FullGravityMm, double GravityMm,
    double? TotalMm, bool TypeII);

/// <summary>СП 22, пп. 6.1.12, 6.1.16–22. Линейные эпюры между узлами расчётной вертикали.</summary>
public static class Collapse
{
    static void Check(bool ok, string key = "SlData")
    {
        if (!ok) throw new GroundInputException(key);
    }

    public static CollapseResult Calculate(double width, double pressure, double thickness, double depth,
        double? wetWidth, double settlementMm, double? underlyingMm, CollapseNode[] nodes, CollapseCurve[] curves)
    {
        Check(width > 0 && pressure > 0 && thickness >= depth && depth > 0 && wetWidth is null or > 0 &&
            underlyingMm is null or >= 0 && settlementMm >= 0 &&
            double.IsFinite(width + pressure + thickness + settlementMm + (underlyingMm ?? 0) + (wetWidth ?? 0)));
        Check(nodes.Length >= 2 && nodes[0].Z == 0 && nodes[^1].Z >= depth, "SlDepth");
        var soils = new Dictionary<string, CollapseCurve>();
        foreach (var c in curves)
        {
            Check(!string.IsNullOrWhiteSpace(c.Soil) && soils.TryAdd(c.Soil, c) &&
                c.Initial > 0 && double.IsFinite(c.Initial) && c.Tests.Length >= 2, "SlCurve");
            double prev = -1;
            foreach (var (p, e) in c.Tests)
            {
                Check(p >= 0 && p > prev && double.IsFinite(p) && e is >= 0 and < 1, "SlCurve");
                prev = p;
            }
        }
        // Сначала разделяем интервалы на пересечениях σz и psl, в том числе при скачке psl.
        var parts = new List<(CollapseNode A, CollapseNode B, CollapseCurve C, bool Active)>();
        static CollapseNode At(CollapseNode a, CollapseNode b, double z)
        {
            double t = (z - a.Z) / (b.Z - a.Z);
            return new(z, a.Gravity + t * (b.Gravity - a.Gravity), a.Total + t * (b.Total - a.Total), a.Soil);
        }
        for (int i = 1; i < nodes.Length && nodes[i-1].Z < depth; i++)
        {
            var a = nodes[i-1];
            var b = nodes[i];
            Check(a.Z < b.Z && a.Gravity >= 0 && b.Gravity >= 0 && a.Total >= 0 && b.Total >= 0 &&
                double.IsFinite(b.Z + a.Gravity + a.Total + b.Gravity + b.Total), "SlDepth");
            if (!soils.TryGetValue(a.Soil, out var c)) throw new GroundInputException("SlCurve");
            if (b.Z > depth) b = At(a, b, depth);
            double p = c.Initial;
            if (Math.Min(a.Total,b.Total) < p && p < Math.Max(a.Total,b.Total))
            {
                var m = At(a,b,a.Z + (b.Z-a.Z)*((p-a.Total)/(b.Total-a.Total))) with { Total = p };
                if (m.Z > a.Z) parts.Add((a,m,c,a.Total > p));
                a = m;
            }
            if (b.Z > a.Z) parts.Add((a,b,c,Math.Min(a.Total,b.Total) >= p));
        }
        int first = parts.FindIndex(x => !x.Active), last = parts.FindLastIndex(x => !x.Active);
        if (first < 0)
        {
            // Сомкнутые зоны. Минимум на подошве даёт только нижнюю зону, на границе толщи — только верхнюю.
            var values = parts.Select(x => x.A.Total).Append(parts[^1].B.Total).ToArray();
            first = Array.IndexOf(values, values.Min());
            Check(Array.LastIndexOf(values, values[first]) == first, "SlZones");
            last = first - 1;
        }
        else
            Check(!parts.GetRange(first,last-first+1).Any(x => x.Active), "SlZones");

        var rows = new List<CollapseRow>();
        for (int i = 0; i < parts.Count; i++)
        {
            var (a,b,c,active) = parts[i];
            bool upper = i < first;
            double count = Math.Ceiling(Math.Max((b.Z-a.Z)/2, Math.Abs(b.Total-a.Total)/200));
            Check(count >= 1 && count + rows.Count <= 100000, "SlDepth");
            double k = !active ? 0 : upper
                ? 1 + Math.Clamp((12-width)/9,0,1) * (1.5*(pressure-c.Initial)/100 - .5)
                : 1 + .25*Math.Clamp((thickness-15)/5,0,1);
            Check(k > 0 || !active, "SlCoefficient");
            for (int j = 0; j < count; j++)
            {
                double top = a.Z+(b.Z-a.Z)*(j/count), bottom = a.Z+(b.Z-a.Z)*((j+1)/count);
                var m = At(a,b,(top+bottom)/2);
                double strain = 0;
                if (active)
                {
                    double p = upper ? m.Total : m.Gravity;
                    var tests = c.Tests;
                    if (p < tests[0].Pressure || p > tests[^1].Pressure)
                    {
                        var error = new GroundInputException("SlRange");
                        error.Data["SlPoint"] = $"  [{c.Soil}]  z = {m.Z:G7}   p = {p:G7}   [{tests[0].Pressure:G7} … {tests[^1].Pressure:G7}]";
                        throw error;
                    }
                    int n = 1;
                    while (tests[n].Pressure < p) n++;
                    var (p0,e0) = tests[n-1];
                    var (p1,e1) = tests[n];
                    strain = p == p1 ? e1 : e0+(e1-e0)*((p-p0)/(p1-p0));
                }
                double mm = strain >= .01 ? 1000*(bottom-top)*strain*k : 0;
                rows.Add(new(c.Soil,top,bottom,!active ? "–" : upper ? "p" : "g",m.Gravity,m.Total,c.Initial,strain,k,mm));
            }
        }
        double load = rows.Where(x => x.Zone == "p").Sum(x => x.Mm);
        double full = rows.Where(x => x.Zone == "g").Sum(x => x.Mm);
        double ratio = Math.Min(1,(wetWidth ?? thickness)/thickness);
        double gravity = full*Math.Sqrt((2-ratio)*ratio);
        Check(double.IsFinite(load + full + settlementMm + (underlyingMm ?? 0)));
        return new(rows.ToArray(),load,full,gravity,settlementMm+load+gravity+underlyingMm,full > 50 + 1e-10);
    }
}
