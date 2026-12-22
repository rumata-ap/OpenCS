using CSground.Domain;

namespace CSground.Calculations.Sp24;

/// <summary>Однородный слой в расчётной вертикали сваи. Глубины в метрах от природного рельефа.</summary>
public sealed record PileLayer(int IgeId, double TopM, double BottomM, PileSoil Soil);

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
    public double RequiredPenetrationM { get; init; }
    public double ShaftKn => Slices.Sum(x => x.ForceKn);
    public double FdKn => TipKn + ShaftKn;
    public double DemandKn => GammaN * LoadKn;
    public double ResistanceKn => FdKn / GammaCg;
    public double Utilization => DemandKn / ResistanceKn;
    public bool Passed => DemandKn <= ResistanceKn;
}

/// <summary>
/// Одиночная висячая забивная свая сплошного сечения на сжатие по СП 24.13330.2021.
/// Обычное здание, без планировки, размыва, отрицательного трения и особых грунтов.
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
        Func<GroundBoreLayer, PileSoil> resolveSoil, double loadKn, double gammaN, bool underColumn)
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
        return Calculate(pile, depth, profile, loadKn, gammaN, underColumn);
    }

    /// <summary>
    /// Расчёт по пп. 7.2.4, 7.1.11 с проверкой заглубления по п. 8.14.
    /// headDepthM — глубина головы от природного рельефа (отрицательная над поверхностью).
    /// Абсолютные отметки GroundPile не используются для отсчёта глубин.
    /// loadKn — расчётное сжатие N по п. 7.1.12 до умножения на γn.
    /// </summary>
    public static DrivenPileResult Calculate(GroundPile pile, double headDepthM,
        IReadOnlyList<PileLayer> profile, double loadKn, double gammaN, bool underColumn)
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
        double contact = Math.Max(0, headDepthM);
        if (!double.IsFinite(tip) || tip > 40 || tip - contact < 3)
            throw new ArgumentOutOfRangeException(nameof(headDepthM));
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
        double previous = 0;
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
        var r = DrivenPileResistance.Lookup(soil, tip, tip: true);

        var slices = new List<PileShaftSlice>();
        foreach (var layer in profile)
        {
            double bottom = Math.Min(tip, layer.BottomM);
            double top = Math.Max(contact, layer.TopM);
            while (top < bottom)
            {
                double next = Math.Min(top + 2, bottom);
                var fi = DrivenPileResistance.Lookup(layer.Soil, (top + next) / 2, tip: false);
                slices.Add(new(layer.IgeId, top, next, fi, perimeter * fi.Kpa * (next - top)));
                top = next;
            }
        }

        bool square = pile.SectionShape == GroundPileSectionShape.Square && a == b;
        double gammaCg = underColumn && square && loadKn > 600 ? 1.6 : 1.4;
        var result = new DrivenPileResult(area, perimeter, tip, bearing.IgeId, penetration,
            r, area * r.Kpa, slices.AsReadOnly(), loadKn, gammaN, gammaCg)
            { RequiredPenetrationM = minimum };
        if (!double.IsFinite(result.FdKn) || area <= 0 || !double.IsFinite(result.Utilization))
            throw new ArgumentOutOfRangeException(nameof(pile));
        return result;
    }
}
