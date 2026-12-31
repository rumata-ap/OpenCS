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
        for (int i = 1; i < nodes.Length; i++)
        {
            var a = nodes[i-1];
            var b = nodes[i];
            Check(a.Z < b.Z && a.Gravity >= 0 && b.Gravity >= 0 && a.Total >= 0 && b.Total >= 0 &&
                double.IsFinite(b.Z + a.Gravity + a.Total + b.Gravity + b.Total), "SlDepth");
            if (a.Z >= depth) continue;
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
            double k = !active ? 0 : upper
                ? 1 + Math.Clamp((12-width)/9,0,1) * (1.5*(pressure-c.Initial)/100 - .5)
                : 1 + .25*Math.Clamp((thickness-15)/5,0,1);
            Check(k > 0 || !active, "SlCoefficient");
            // Внутри линейного участка εsl интегрируется по середине точно.
            // Отсечку 0,01 применяем отдельно по обе стороны пересечения.
            double start = a.Z;
            foreach (double end in Cuts(a,b,c,upper,active))
            {
                double count = Math.Ceiling(Math.Max((end-start)/2, Math.Abs(b.Total-a.Total)*((end-start)/(b.Z-a.Z))/200));
                Check(count >= 1 && count + rows.Count <= 100000, "SlDepth");
                for (int j = 0; j < count; j++)
                {
                    double top = start+(end-start)*(j/count), bottom = start+(end-start)*((j+1)/count);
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
                start = end;
            }
        }
        double load = rows.Where(x => x.Zone == "p").Sum(x => x.Mm);
        double full = rows.Where(x => x.Zone == "g").Sum(x => x.Mm);
        double ratio = Math.Min(1,(wetWidth ?? thickness)/thickness);
        double gravity = full*Math.Sqrt((2-ratio)*ratio);
        Check(double.IsFinite(load + full + settlementMm + (underlyingMm ?? 0)));
        return new(rows.ToArray(),load,full,gravity,settlementMm+load+gravity+underlyingMm,full > 50 + 1e-10);
    }

    static IEnumerable<double> Cuts(CollapseNode a, CollapseNode b, CollapseCurve curve, bool upper, bool active)
    {
        double left = upper ? a.Total : a.Gravity, right = upper ? b.Total : b.Gravity;
        if (active && left != right)
        {
            var cuts = new SortedSet<double>();
            void Split(double pressure)
            {
                if (pressure <= Math.Min(left,right) || pressure >= Math.Max(left,right)) return;
                double z = a.Z + (b.Z-a.Z)*((pressure-left)/(right-left));
                if (z > a.Z && z < b.Z) cuts.Add(z);
            }
            for (int i = 1; i < curve.Tests.Length; i++)
            {
                var (p0,e0) = curve.Tests[i-1];
                var (p1,e1) = curve.Tests[i];
                Split(p0);
                if (i == curve.Tests.Length-1) Split(p1);
                if (Math.Min(e0,e1) < .01 && Math.Max(e0,e1) > .01)
                    Split(p0+(p1-p0)*((.01-e0)/(e1-e0)));
            }
            foreach (double cut in cuts) yield return cut;
        }
        yield return b.Z;
    }

    /// <summary>Слагаемые (6.8) в мм. Напряжения в кПа, модули в МПа, мощность в м. Индексы по записи формулы.</summary>
    public static (double WeightMm, double AdditionalMm) Underlying(double h, double sigma, double sigmaPrime,
        double additional, double eOmega, double eZero)
    {
        Check(h > 0 && sigma >= 0 && sigmaPrime >= 0 && additional >= 0 && eOmega > 0 && eZero > 0);
        double weight = .8*h*(sigma/eOmega-sigmaPrime/eZero);
        double extra = .8*h*additional/eOmega;
        Check(double.IsFinite(h+sigma+sigmaPrime+additional+eOmega+eZero) && double.IsFinite(weight+extra));
        return (weight,extra);
    }

    /// <summary>Разность по (6.3), текущая вертикаль минус вторая, мм.</summary>
    public static double Difference(CollapseResult current, double otherSettlement,
        double otherLoad, double otherGravity, double otherUnderlying)
    {
        Check(current.TotalMm.HasValue && otherSettlement >= 0 && otherLoad >= 0 && otherGravity >= 0 &&
            otherUnderlying >= 0 && double.IsFinite(otherSettlement+otherLoad+otherGravity+otherUnderlying));
        return current.TotalMm!.Value - (otherSettlement+otherLoad+otherGravity+otherUnderlying);
    }

    /// <summary>П. 6.1.13б, полное водонасыщение, без подвала. Боковая пригрузка d1·γ′II в кПа.</summary>
    public static double SaturatedResistance(double width, double phi, double cohesion, double il,
        double gamma, double surcharge, double k, double? rigidLengthHeight)
    {
        Check(width > 0 && phi is >= 0 and <= 45 && cohesion >= 0 && gamma > 0 && surcharge >= 0 &&
            k is 1 or 1.1 && rigidLengthHeight is null or > 0 && double.IsFinite(il) &&
            double.IsFinite(width+cohesion+gamma+surcharge+(rigidLengthHeight ?? 0)));
        var (g1,g2) = Sp22Tables.Conditions(Math.Max(.5,il) <= .5 ? 7 : 8,rigidLengthHeight);
        var (mg,mq,mc) = Sp22Tables.M(phi);
        double kz = width < 10 ? 1 : 8/width+.2;
        double r = g1*g2/k*(mg*kz*width*gamma+mq*surcharge+mc*cohesion);
        Check(r > 0 && double.IsFinite(r));
        return r;
    }
}
