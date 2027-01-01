namespace CSfea.Materials;

/// <summary>Способ вычисления характеристической длины полосы локализации по геометрии плоского элемента.</summary>
public enum BandLengthRule
{
    /// <summary>Эквивалентная ширина по хорде через центр тяжести (<c>A / L_cut</c> для четырёхугольников,
    /// <c>(4/3)(A / L_cut)</c> для треугольников с учётом порядка элемента). Устойчива к скосу ячеек.</summary>
    CentroidChord,
    /// <summary>Размах проекции вершин элемента на нормаль трещины (Jirásek–Bauer / OOFEM) с учётом порядка элемента.</summary>
    Projection,
    /// <summary>Изотропный корень из площади элемента <c>√A</c> с учётом порядка элемента (зависит от вытянутости ячеек).</summary>
    AreaSqrt
}

/// <summary>Геометрия выпуклого плоского элемента (треугольника или четырёхугольника) для вычисления
/// характеристической длины полосы локализации. Хранится на стеке без выделений памяти.</summary>
public readonly struct ElementBand
{
    private readonly double x0, y0, x1, y1, x2, y2, x3, y3;
    private readonly double cx, cy;

    /// <summary>Число угловых вершин многоугольника (3 или 4).</summary>
    public int VertexCount { get; }

    /// <summary>Площадь элемента в единицах длины².</summary>
    public double Area { get; }

    /// <summary>Масштаб порядка элемента (1 для линейных Q4/T3, 0.5 для квадратичных T6, 0.25 для T15).</summary>
    public double OrderScale { get; }

    /// <summary>Изотропная ширина <c>OrderScale · √Area</c>.</summary>
    public double AreaWidth => OrderScale * Math.Sqrt(Area);

    private ElementBand(int count, double x0, double y0, double x1, double y1,
        double x2, double y2, double x3, double y3, double area, double orderScale)
    {
        if (!(area > 0 && double.IsFinite(area))) throw new ArgumentOutOfRangeException(nameof(area));
        if (!(orderScale > 0 && double.IsFinite(orderScale))) throw new ArgumentOutOfRangeException(nameof(orderScale));
        VertexCount = count;
        (this.x0, this.y0, this.x1, this.y1, this.x2, this.y2, this.x3, this.y3) = (x0, y0, x1, y1, x2, y2, x3, y3);
        Area = area;
        OrderScale = orderScale;
        if (count == 3)
        {
            cx = (x0 + x1 + x2) / 3;
            cy = (y0 + y1 + y2) / 3;
        }
        else
        {
            // Точный центр тяжести четырёхугольника через разбиение на два треугольника.
            double a1 = Math.Abs((x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0));
            double a2 = Math.Abs((x2 - x0) * (y3 - y0) - (y2 - y0) * (x3 - x0));
            double sum = a1 + a2;
            if (sum > 0)
            {
                cx = (a1 * (x0 + x1 + x2) + a2 * (x0 + x2 + x3)) / (3 * sum);
                cy = (a1 * (y0 + y1 + y2) + a2 * (y0 + y2 + y3)) / (3 * sum);
            }
            else
            {
                cx = (x0 + x1 + x2 + x3) * .25;
                cy = (y0 + y1 + y2 + y3) * .25;
            }
        }
    }

    /// <summary>Создать геометрию полосы для выпуклого четырёхугольника (вершины по обходу).</summary>
    public static ElementBand FromQuad((double X, double Y) a, (double X, double Y) b,
        (double X, double Y) c, (double X, double Y) d, double area, double orderScale = 1)
        => new(4, a.X, a.Y, b.X, b.Y, c.X, c.Y, d.X, d.Y, area, orderScale);

    /// <summary>Создать геометрию полосы для треугольника (угловые вершины по обходу).</summary>
    public static ElementBand FromTriangle((double X, double Y) a, (double X, double Y) b,
        (double X, double Y) c, double area, double orderScale = 1)
        => new(3, a.X, a.Y, b.X, b.Y, c.X, c.Y, 0, 0, area, orderScale);

    /// <summary>Вычислить характеристическую длину <c>h</c> по единичной нормали трещины <c>(nx, ny)</c>
    /// и её угловую производную <c>dh/dθ</c> (0 в точках излома и для <see cref="BandLengthRule.AreaSqrt"/>).</summary>
    public double Width(double nx, double ny, BandLengthRule rule, out double dWidthDTheta)
    {
        dWidthDTheta = 0;
        if (VertexCount < 3 || rule == BandLengthRule.AreaSqrt)
            return AreaWidth;
        if (rule == BandLengthRule.Projection)
            return ProjectionWidth(nx, ny, out dWidthDTheta);
        if (rule == BandLengthRule.CentroidChord)
            return ChordWidth(nx, ny, out dWidthDTheta);
        throw new ArgumentOutOfRangeException(nameof(rule));
    }

    private (double X, double Y) Vertex(int i) => i switch
    {
        0 => (x0, y0),
        1 => (x1, y1),
        2 => (x2, y2),
        _ => (x3, y3)
    };

    private double ProjectionWidth(double nx, double ny, out double dWidthDTheta)
    {
        double minP = double.PositiveInfinity, maxP = double.NegativeInfinity;
        int iMin = 0, iMax = 0;
        for (int i = 0; i < VertexCount; i++)
        {
            var (vx, vy) = Vertex(i);
            double p = vx * nx + vy * ny;
            if (p < minP) { minP = p; iMin = i; }
            if (p > maxP) { maxP = p; iMax = i; }
        }
        double span = maxP - minP;
        double tol = 1e-11 * Math.Sqrt(Area);
        // Проверяем уникальность экстремальных вершин; при равенстве (излом на осях) производная 0.
        bool uniqueMin = true, uniqueMax = true;
        for (int i = 0; i < VertexCount; i++)
        {
            var (vx, vy) = Vertex(i);
            double p = vx * nx + vy * ny;
            if (i != iMin && p - minP <= tol) uniqueMin = false;
            if (i != iMax && maxP - p <= tol) uniqueMax = false;
        }
        if (uniqueMin && uniqueMax)
        {
            var vmax = Vertex(iMax);
            var vmin = Vertex(iMin);
            dWidthDTheta = OrderScale * (-(vmax.X - vmin.X) * ny + (vmax.Y - vmin.Y) * nx);
        }
        else dWidthDTheta = 0;
        return OrderScale * span;
    }

    private double ChordWidth(double nx, double ny, out double dWidthDTheta)
    {
        // Прямая через центр тяжести (cx, cy) с касательной t = (-ny, nx) и нормалью n = (nx, ny).
        double tx = -ny, ty = nx;
        double minT = double.PositiveInfinity, maxT = double.NegativeInfinity;
        double dMinT = 0, dMaxT = 0;
        bool cornerMin = false, cornerMax = false;
        double tol = 1e-11;

        for (int i = 0; i < VertexCount; i++)
        {
            var a = Vertex(i);
            var b = Vertex((i + 1) % VertexCount);
            double da = (a.X - cx) * nx + (a.Y - cy) * ny;
            double db = (b.X - cx) * nx + (b.Y - cy) * ny;
            double diff = da - db;
            if (Math.Abs(diff) <= 1e-14 * Math.Sqrt(Area)) continue;
            // Пересечение прямой с ребром AB: s = da / (da - db) ∈ [0, 1].
            double s = da / diff;
            if (s < -tol || s > 1 + tol) continue;
            double sc = Math.Clamp(s, 0, 1);
            double px = a.X + sc * (b.X - a.X) - cx;
            double py = a.Y + sc * (b.Y - a.Y) - cy;
            double t = px * tx + py * ty;
            bool atCorner = s <= 1e-9 || s >= 1 - 1e-9;
            double ex = b.X - a.X, ey = b.Y - a.Y;
            double en = ex * nx + ey * ny;
            double dt = (!atCorner && Math.Abs(en) > 1e-14 * Math.Sqrt(Area))
                ? -t * (ex * tx + ey * ty) / en : 0;
            if (t < minT) { minT = t; dMinT = dt; cornerMin = atCorner; }
            if (t > maxT) { maxT = t; dMaxT = dt; cornerMax = atCorner; }
        }

        double chord = maxT - minT;
        if (!(chord > 1e-12 * Math.Sqrt(Area)))
        {
            dWidthDTheta = 0;
            return AreaWidth;
        }
        // Для треугольника высота H = (4/3)·A/L_cut; для четырёхугольника H = A/L_cut.
        double shapeFactor = VertexCount == 3 ? 4.0 / 3 : 1;
        double h = OrderScale * shapeFactor * (Area / chord);
        if (!cornerMin && !cornerMax)
            dWidthDTheta = -h * (dMaxT - dMinT) / chord;
        else
            dWidthDTheta = 0;
        return h;
    }
}

/// <summary>Принятое состояние материальной точки CDPM2 с зафиксированной нормалью и длиной полосы.</summary>
public readonly record struct Cdpm2MaterialState(Cdpm2DamageState Damage, double Nx = 0, double Ny = 0, double Length = 0);

/// <summary>Производственная модель бетона CDPM2 (Grassl и др., 2013, §2–3) с геометрической регуляризацией
/// полосы трещины (Crack Band). Потокобезопасна, 0 управляемых аллокаций в <see cref="Evaluate"/>.
/// При первом растягивающем повреждении (<c>ωt &gt; 0</c>) фиксирует направление нормали максимальной
/// главной полной деформации в плоскости и характеристическую длину полосы <c>h</c>.
/// Границы применимости: глобальный отклик и энергия разрушения объективны по сетке при <c>h &lt; MaxElementLength</c>;
/// ширина зоны локализации составляет ~1 элемент; сжатие не регуляризуется по <c>h</c>.</summary>
public sealed class Cdpm2Material : ILocalizedMaterial3D<Cdpm2MaterialState>
{
    private readonly Cdpm2Damage damage;
    private readonly double wf, defaultLength;
    private readonly BandLengthRule rule;
    private readonly bool differentiateBand;

    /// <summary>Базовая модель эффективной пластичности.</summary>
    public Cdpm2Plasticity Plasticity { get; }

    /// <summary>Предельное раскрытие трещины <c>wf</c> (в единицах длины элемента, мм).</summary>
    public double UltimateOpening => wf;

    /// <summary>Энергия разрушения при растяжении <c>G_Ft = 0.225 · ft · wf</c> (Н/мм).</summary>
    public double FractureEnergy => 0.225 * Plasticity.TensileStrength * wf;

    /// <summary>Предельная длина элемента без локального возврата (snap-back) на первой ветви спада:
    /// <c>h_max = E · 0.15 · wf / (0.7 · ft)</c>.</summary>
    public double MaxElementLength => (0.15 / 0.7) * wf / Plasticity.PeakStrain;

    /// <summary>Правило вычисления характеристической длины элемента.</summary>
    public BandLengthRule LengthRule => rule;

    /// <summary>Создать модель CDPM2 по предельному раскрытию <paramref name="wf"/> (мм).
    /// Для задания по энергии разрушения <c>G_Ft</c> (Н/мм) использовать <see cref="FromFractureEnergy"/>.</summary>
    public Cdpm2Material(Cdpm2Plasticity plasticity, double wf, double efc = 1e-4, double aSoft = 15,
        BandLengthRule rule = BandLengthRule.CentroidChord, double defaultLength = 100,
        bool differentiateBand = true, Cdpm2DamageNorm norm = Cdpm2DamageNorm.Tensor)
    {
        ArgumentNullException.ThrowIfNull(plasticity);
        if (!Enum.IsDefined(rule)) throw new ArgumentOutOfRangeException(nameof(rule));
        if (!(wf > 0 && double.IsFinite(wf))) throw new ArgumentOutOfRangeException(nameof(wf));
        if (!(defaultLength > 0 && double.IsFinite(defaultLength))) throw new ArgumentOutOfRangeException(nameof(defaultLength));
        Plasticity = plasticity;
        this.wf = wf;
        this.rule = rule;
        this.defaultLength = defaultLength;
        this.differentiateBand = differentiateBand;
        damage = new Cdpm2Damage(plasticity, wf, defaultLength, efc, aSoft, norm);
    }

    /// <summary>Создать модель CDPM2 по энергии разрушения при растяжении <paramref name="fractureEnergy"/> (Н/мм;
    /// 100 Н/м = 0.1 Н/мм). По (59) Grassl (2013): <c>wf = G_Ft / (0.225 · ft)</c>.</summary>
    public static Cdpm2Material FromFractureEnergy(Cdpm2Plasticity plasticity, double fractureEnergy,
        double efc = 1e-4, double aSoft = 15, BandLengthRule rule = BandLengthRule.CentroidChord,
        double defaultLength = 100, bool differentiateBand = true, Cdpm2DamageNorm norm = Cdpm2DamageNorm.Tensor)
    {
        ArgumentNullException.ThrowIfNull(plasticity);
        if (!(fractureEnergy > 0 && double.IsFinite(fractureEnergy)))
            throw new ArgumentOutOfRangeException(nameof(fractureEnergy));
        double wf = fractureEnergy / (0.225 * plasticity.TensileStrength);
        return new(plasticity, wf, efc, aSoft, rule, defaultLength, differentiateBand, norm);
    }

    /// <inheritdoc/>
    public Cdpm2MaterialState Initial => default;

    /// <inheritdoc/>
    public MaterialTrial<Cdpm2MaterialState> Evaluate(in Strain6 strain, in Cdpm2MaterialState state,
        Span<double> tangent = default)
    {
        double h = state.Length > 0 ? state.Length : defaultLength;
        if (!(h > 0 && double.IsFinite(h))) return new(Status.InvalidInput, State: state);
        var r = damage.EvaluateWithEf(strain, state.Damage, wf / h, tangent, default);
        if (r.Status != Status.Success) return new(r.Status, State: state);
        var next = r.State.Tension.Omega > 0
            ? state with { Damage = r.State, Length = h }
            : state with { Damage = r.State };
        return new(Status.Success, BranchOf(r.State, state.Damage), r.Nominal, next);
    }

    /// <inheritdoc/>
    public MaterialTrial<Cdpm2MaterialState> Evaluate(in Strain6 strain, in Cdpm2MaterialState state,
        in ElementBand band, Span<double> tangent = default)
    {
        var point = state;
        Strain6 dLogH = default;
        if (point.Length == 0)
        {
            double d = strain.Xx - strain.Yy, g = strain.Xy;
            double gap = Math.Sqrt(d * d + g * g);
            if (gap > 1e-14 && strain.Xx + strain.Yy + gap > 2 * strain.Zz)
            {
                double angle = .5 * Math.Atan2(g, d);
                double nx = Math.Cos(angle), ny = Math.Sin(angle);
                double h = band.Width(nx, ny, rule, out double dhDTheta);
                point = new(default, nx, ny, h);
                if (differentiateBand && dhDTheta != 0 && !tangent.IsEmpty)
                {
                    double scale = .5 * dhDTheta / (h * gap * gap);
                    dLogH = new(-g * scale, g * scale, 0, d * scale);
                }
            }
            else
            {
                point = new(default, 0, 0, band.AreaWidth);
            }
        }
        if (!(point.Length > 0 && double.IsFinite(point.Length)))
            return new(Status.InvalidInput, State: state);
        var r = damage.EvaluateWithEf(strain, state.Damage, wf / point.Length, tangent, dLogH);
        if (r.Status != Status.Success) return new(r.Status, State: state);
        if (r.State.Tension.Omega == 0) point = state;
        return new(Status.Success, BranchOf(r.State, state.Damage), r.Nominal, point with { Damage = r.State });
    }

    private static Branch BranchOf(in Cdpm2DamageState next, in Cdpm2DamageState prev)
        => next.Plasticity.Kp > prev.Plasticity.Kp
            || next.Tension.Omega > prev.Tension.Omega
            || next.Compression.Omega > prev.Compression.Omega
            ? Branch.Smooth : Branch.Elastic;
}
