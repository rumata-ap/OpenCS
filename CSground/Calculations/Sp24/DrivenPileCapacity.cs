using CSground.Domain;

namespace CSground.Calculations.Sp24;

/// <summary>Однородный слой в расчётной вертикали сваи. Глубины в метрах от природного рельефа.</summary>
public sealed record PileLayer(int IgeId, double TopM, double BottomM, PileSoil Soil);

/// <summary>Осадка грунта после возведения и загрузки фундамента, глубина от планировки.</summary>
public readonly record struct GroundSettlement(double DepthM, double Mm);

/// <summary>Планировка относительно природного рельефа (+ подсыпка), профиль по СП 22.</summary>
public sealed record PilePlanning(double RiseM = 0, double StepM = 2, PileLayer? Fill = null,
    bool OtherDrag = false, double LimitMm = 0, IReadOnlyList<GroundSettlement>? Settlements = null,
    bool UseFirstRow = false, double EquivalentFillM = 0)
{
    public double DatumM => RiseM - Math.Clamp(RiseM, -3, 3);

    internal double DragDepth(double length)
    {
        if (RiseM <= 1 && !OtherDrag && EquivalentFillM == 0) return 0;
        if (!(LimitMm > 0 && double.IsFinite(LimitMm)) || Settlements is not { Count: >= 2 } points ||
            points[0].DepthM != 0 || points[^1].DepthM < length - 1e-8)
            throw new ArgumentException(null, "settlement");
        double boundary = length, half = LimitMm / 2;
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (!double.IsFinite(p.DepthM) || !double.IsFinite(p.Mm) || p.Mm < 0 ||
                i > 0 && (p.DepthM <= points[i-1].DepthM || p.Mm > points[i-1].Mm))
                throw new ArgumentException(null, "settlement");
            if (i == 0 && p.Mm <= half) boundary = 0;
            if (i == 0 || p.Mm > half || points[i-1].Mm <= half) continue;
            var a = points[i-1];
            boundary = Math.Min(length, a.DepthM + (p.DepthM - a.DepthM) * ((a.Mm - half) / (a.Mm - p.Mm)));
        }
        return boundary;
    }
}

/// <summary>Вклад участка ствола по таблице 7.3 в сумму (7.9).</summary>
public sealed record PileShaftSlice(int IgeId, double TopM, double BottomM, PileResistance Fi, double ForceKn)
{
    public double ThicknessM => BottomM - TopM;
    public double MidDepthM => (TopM + BottomM) / 2;
}

/// <summary>Несущая способность по грунту (7.9) и обе части проверки (7.2), силы в кН.</summary>
public sealed record DrivenPileResult(double AreaM2, double PerimeterM, double TipDepthM,
    int TipIgeId, double PenetrationM, PileResistance R, double TipKn,
    IReadOnlyList<PileShaftSlice> Slices, double LoadKn, double GammaN, double GammaCg)
{
    public double DatumM { get; init; }
    public double TableTipM => TipDepthM + DatumM;
    public double DragDepthM { get; init; }
    public bool PeatRule { get; init; }
    public double AllowableKn { get; init; }
    public double AllowableTf => AllowableKn / 9.80665;
    public double RequiredPenetrationM { get; init; }
    public double ShaftKn => Slices.Sum(x => x.ForceKn);
    public double FdKn => TipKn + ShaftKn;
    public double DemandKn => GammaN * LoadKn;
    public double ResistanceKn => FdKn / GammaCg;
    public double Utilization => ResistanceKn > 0 ? DemandKn / ResistanceKn : double.PositiveInfinity;
    public bool Passed => ResistanceKn > 0 && DemandKn <= ResistanceKn;
}

/// <summary>
/// Одиночная висячая забивная свая сплошного сечения на сжатие по СП 24.13330.2021.
/// Обычное здание, без размыва и просадочных грунтов.
/// Забивка по строке 1 таблицы 7.4. Проверка материала и осадок сюда не входит.
/// </summary>
public static class DrivenPileCapacity
{
    /// <summary>
    /// Расчёт по скважине в точке сваи. Устье с поправкой Dz соответствует природному рельефу.
    /// Для каждого слоя вызывающая сторона задаёт вид и расчётное состояние грунта по СП 24
    /// с учётом локальных свойств слоя. Индекс группы СП 22 для этого недостаточен.
    /// </summary>
    public static DrivenPileResult CalculateAtBore(GroundPile pile, GroundBore bore,
        Func<GroundBoreLayer, PileSoil> resolveSoil, double loadKn, double gammaN, bool underColumn, PilePlanning? planning = null)
    {
        ArgumentNullException.ThrowIfNull(pile);
        ArgumentNullException.ThrowIfNull(bore);
        ArgumentNullException.ThrowIfNull(resolveSoil);
        double head = pile.ZHead ?? (pile.ZTip + pile.LengthM)
            ?? throw new ArgumentException(nameof(pile.ZHead));
        double depth = bore.ZTop + bore.Dz - head;
        var profile = bore.Layers.OrderBy(x => x.DepthFrom)
            .Select(x => new PileLayer(x.IgeId, x.DepthFrom, x.DepthTo, resolveSoil(x)))
            .ToArray();
        return Calculate(pile, depth, profile, loadKn, gammaN, underColumn, planning);
    }

    /// <summary>
    /// Расчёт по пп. 7.2.4, 7.1.11 с проверкой заглубления по п. 8.14.
    /// headDepthM — глубина головы от природного рельефа (отрицательная над поверхностью).
    /// Абсолютные отметки GroundPile не используются для отсчёта глубин.
    /// loadKn — расчётное сжатие N по п. 7.1.12 до умножения на γn.
    /// </summary>
    public static DrivenPileResult Calculate(GroundPile pile, double headDepthM,
        IReadOnlyList<PileLayer> profile, double loadKn, double gammaN, bool underColumn, PilePlanning? planning = null)
    {
        ArgumentNullException.ThrowIfNull(pile);
        ArgumentNullException.ThrowIfNull(profile);
        if (pile.PileType != GroundPileType.Driven || pile.WorkingMode != GroundPileWorkingMode.Friction ||
            pile.GammaC != 1 || pile.GammaCr != 1 || pile.GammaCf != 1)
            throw new NotSupportedException(nameof(pile));
        if (!double.IsFinite(loadKn) || loadKn < 0) throw new ArgumentOutOfRangeException(nameof(loadKn));
        if (!double.IsFinite(gammaN) || gammaN < 1 || !double.IsFinite(gammaN * loadKn))
            throw new ArgumentOutOfRangeException(nameof(gammaN));
        if (!double.IsFinite(pile.LengthM) || pile.LengthM <= 0)
            throw new ArgumentOutOfRangeException(nameof(pile.LengthM));
        double tip = headDepthM + pile.LengthM;
        var plan = planning ?? new();
        if (!double.IsFinite(plan.RiseM) || !double.IsFinite(plan.EquivalentFillM) || plan.EquivalentFillM < 0 ||
             !(plan.StepM > 0 && plan.StepM <= 2))
            throw new ArgumentException(null, "planning");
        double contact = Math.Max(-plan.RiseM, headDepthM);
        if (!double.IsFinite(tip) || tip + plan.DatumM > 40 || tip - contact < 3)
            throw new ArgumentOutOfRangeException(nameof(headDepthM));
        if ((tip - contact) / plan.StepM > 10000) throw new ArgumentException(null, "planning");
        if (pile.ZHead is double head && pile.ZTip is double end &&
            !(Math.Abs(head - end - pile.LengthM) <= 1e-7))
            throw new ArgumentException(nameof(pile.ZTip));

        double a = pile.SizeA, b = pile.SizeB;
        if (!double.IsFinite(a) || a <= 0) throw new ArgumentOutOfRangeException(nameof(pile.SizeA));
        (double area, double perimeter) = pile.SectionShape switch
        {
            GroundPileSectionShape.Round => (Math.PI * a * a / 4, Math.PI * a),
            GroundPileSectionShape.Square when double.IsFinite(b) && b > 0 => (a * b, 2 * (a + b)),
            GroundPileSectionShape.Square => throw new ArgumentOutOfRangeException(nameof(pile.SizeB)),
            _ => throw new NotSupportedException(nameof(pile.SectionShape))
        };

        // Граница ИГЭ в уровне острия не даёт заглубления в нижний слой.
        // Удалённые при срезке и расположенные выше головы слои допускается опустить.
        double previous = profile.Count > 0 ? profile[0].TopM : 0;
        if (!(previous >= 0 && previous <= Math.Max(0, contact)))
            throw new ArgumentException(null, nameof(profile));
        PileLayer? bearing = null;
        foreach (var layer in profile)
        {
            if (layer.Soil == null || !double.IsFinite(layer.BottomM) ||
                layer.TopM != previous || layer.BottomM <= previous)
                throw new ArgumentException(null, nameof(profile));
            if (layer.TopM <= tip && tip < layer.BottomM) bearing = layer;
            previous = layer.BottomM;
        }
        if (bearing == null) throw new ArgumentException(null, nameof(profile));
        var soil = bearing.Soil.Effective();
        double minimum = soil.Kind == PileSoilKind.CoarseSand || soil.IsClayey && soil.IL <= 0.1 ? 0.5 : 1;
        double penetration = tip - Math.Max(contact, bearing.TopM);
        if (penetration < minimum) throw new ArgumentException(null, nameof(penetration));
        var r = DrivenPileResistance.Lookup(soil, tip + plan.DatumM, tip: true);

        var peat = profile.Where(l => l.Soil.Kind == PileSoilKind.Peat &&
            l.TopM < tip && l.BottomM > contact).ToArray();
        double peatBase = peat.Any(l => l.BottomM - Math.Max(contact, l.TopM) > 0.30 + 1e-9)
            ? peat[^1].BottomM : 0;
        // Дополнительная пригрузка не сдвигает фактическую поверхность и табличный отсчёт.
        double surcharge = Math.Max(0, plan.RiseM) + plan.EquivalentFillM;
        bool peatRule = peatBase > 0 && surcharge > 0;
        double drag = peatRule ? peatBase + plan.RiseM : plan.DragDepth(tip + plan.RiseM);
        double split = peatRule ? peatBase : drag - plan.RiseM;
        IEnumerable<PileLayer> active = profile;
        if (contact < 0)
        {
            if (plan.Fill is not { Soil: { SoftOrganic: false } } fill)
                throw new ArgumentException(null, "fill");
            active = profile.Prepend(fill with { TopM = -plan.RiseM, BottomM = 0 });
        }

        var slices = new List<PileShaftSlice>();
        foreach (var layer in active)
        {
            double bottom = Math.Min(tip, layer.BottomM);
            double top = Math.Max(contact, layer.TopM);
            while (top < bottom)
            {
                bool upper = top < split - 1e-10;
                double stop = upper ? Math.Min(bottom, split) : bottom;
                double next = top + plan.StepM;
                if (next >= stop - 1e-10) next = stop;
                if (next <= top) throw new ArgumentException(null, "planning");
                double depth = (top + next) / 2 + plan.DatumM;
                double sign = !upper ? 1 : !peatRule ? -1 : surcharge < 2
                    ? (top < 0 || layer.Soil.Kind == PileSoilKind.Peat ? 0 : 1)
                    : surcharge <= 5 ? -0.4 : -1;
                PileResistance fi;
                if (sign == 0) fi = new(0, 0);
                else if (layer.Soil.SoftOrganic)
                {
                    if (sign > 0 || peatRule && layer.Soil.Kind != PileSoilKind.Peat)
                        throw new ArgumentException(null, "organic");
                    fi = new(5, -1);
                }
                else
                {
                    if (depth < 1 && !plan.UseFirstRow) throw new ArgumentException(null, "shallow");
                    fi = DrivenPileResistance.Lookup(layer.Soil, Math.Max(1, depth), tip: false);
                    fi = fi with { Factor = fi.Factor * sign };
                }
                slices.Add(new(layer.IgeId, top, next, fi, perimeter * fi.Kpa * (next - top)));
                top = next;
            }
        }

        bool square = pile.SectionShape == GroundPileSectionShape.Square && a == b;
        double gammaCg = underColumn && square && loadKn > 600 ? 1.6 : 1.4;
        double capacity = (area * r.Kpa + slices.Sum(x => x.ForceKn)) / gammaN;
        double limit = capacity / 1.4;
        if (underColumn && square && limit > 600) limit = Math.Max(600, capacity / 1.6);
        var result = new DrivenPileResult(area, perimeter, tip, bearing.IgeId, penetration,
            r, area * r.Kpa, slices.AsReadOnly(), loadKn, gammaN, gammaCg)
            {
                RequiredPenetrationM = minimum, DatumM = plan.DatumM, DragDepthM = drag,
                PeatRule = peatRule, AllowableKn = Math.Max(0, limit)
            };
        if (!double.IsFinite(result.FdKn) || area <= 0 || result.FdKn > 0 && !double.IsFinite(result.Utilization))
            throw new ArgumentOutOfRangeException(nameof(pile));
        return result;
    }
}
