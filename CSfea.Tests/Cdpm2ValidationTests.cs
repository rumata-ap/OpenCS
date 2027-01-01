using CSfea.Core;
using CSfea.Materials;
using Xunit.Abstractions;

namespace CSfea.Tests;

public class Cdpm2ValidationTests(ITestOutputHelper output)
{
    private static readonly Cdpm2Plasticity DefaultModel = new(30000, .2, 30, 3);

    // -------------------------------------------------------------------------
    // 1. Геометрия ElementBand, касательная Cdpm2Material, 0 аллокаций, высокий κp
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(BandLengthRule.CentroidChord, 0.35)]
    [InlineData(BandLengthRule.CentroidChord, -0.52)]
    [InlineData(BandLengthRule.Projection, 0.35)]
    [InlineData(BandLengthRule.Projection, -0.52)]
    [InlineData(BandLengthRule.AreaSqrt, 0.35)]
    public void ElementBandWidthAndDerivativeMatchFiniteDifferences(BandLengthRule rule, double angle)
    {
        // Параллелограмм со скосом 20°, произвольная трапеция и треугольник.
        double s = 10 * Math.Tan(20 * Math.PI / 180);
        var bands = new[]
        {
            ElementBand.FromQuad((0, 0), (10, 0), (10 + s, 10), (s, 10), 100),
            ElementBand.FromQuad((1, 2), (11, 1), (10, 8), (2, 7), 56.5),
            ElementBand.FromTriangle((0, 0), (12, 1), (4, 9), 52, 0.5)
        };
        const double h = 1e-7;
        foreach (var band in bands)
        {
            double nx = Math.Cos(angle), ny = Math.Sin(angle);
            double w = band.Width(nx, ny, rule, out double dw);
            Assert.True(w > 0 && double.IsFinite(w));
            double wp = band.Width(Math.Cos(angle + h), Math.Sin(angle + h), rule, out _);
            double wm = band.Width(Math.Cos(angle - h), Math.Sin(angle - h), rule, out _);
            double fd = (wp - wm) / (2 * h);
            Assert.InRange(Math.Abs(dw - fd), 0, 1e-6 * Math.Max(1, Math.Abs(fd)));

            // Инвариантность относительно поворота и сдвига координат.
            double phi = 0.7;
            double c = Math.Cos(phi), sn = Math.Sin(phi);
            double nxR = c * nx - sn * ny, nyR = sn * nx + c * ny;
            if (band.VertexCount == 4)
            {
                (double X, double Y) Rot((double X, double Y) p) => (7 + c * p.X - sn * p.Y, -3 + sn * p.X + c * p.Y);
                var quad = ElementBand.FromQuad(Rot((0, 0)), Rot((10, 0)), Rot((10 + s, 10)), Rot((s, 10)), 100);
                if (Math.Abs(band.Area - 100) < 1e-9)
                    Assert.Equal(w, quad.Width(nxR, nyR, rule, out _), 10);
            }
        }
    }

    [Fact]
    public void CentroidChordInvariantToParallelogramSkew()
    {
        foreach (double deg in new[] { 0.0, 15.0, 30.0 })
        {
            double s = 10 * Math.Tan(deg * Math.PI / 180);
            var band = ElementBand.FromQuad((0, 0), (12, 0), (12 + s, 10), (s, 10), 120);
            double h = band.Width(1, 0, BandLengthRule.CentroidChord, out double dh);
            Assert.Equal(12, h, 12);
            // Для прямоугольника на оси (deg=0) производная 0; при скосе угол не на изломе.
            if (deg == 0) Assert.Equal(0, dh, 12);
        }
    }

    [Theory]
    [InlineData(BandLengthRule.CentroidChord, 0.00016)]
    [InlineData(BandLengthRule.CentroidChord, -0.00016)]
    [InlineData(BandLengthRule.Projection, 0.00016)]
    [InlineData(BandLengthRule.AreaSqrt, 0.00016)]
    public void Cdpm2MaterialTangentColumnsMatchFiniteDifferences(BandLengthRule rule, double shear)
    {
        var material = Cdpm2Material.FromFractureEnergy(DefaultModel, 0.0675, rule: rule);
        Assert.Equal(0.1, material.UltimateOpening, 12);
        Assert.Equal(30000.0 * 0.015 / 2.1, material.MaxElementLength, 8);

        double skew = 10 * Math.Tan(15 * Math.PI / 180);
        var band = ElementBand.FromQuad((0, 0), (10, 0), (10 + skew, 15), (skew, 15), 150);
        var e = new Strain6(.00018, -.00004, 0, shear);
        var start = material.Evaluate(e * .05, material.Initial, band).State;
        Assert.Equal(0, start.Length);

        var first = material.Evaluate(e, start, band);
        Assert.Equal(Status.Success, first.Status);
        Assert.True(first.State.Length > 0);
        Assert.True(first.State.Damage.Tension.Omega > 0);

        // Проверяем шаг первичной фиксации нормали (с dLogH) и последующий шаг с фиксированной h.
        CheckAllColumns(material, band, start, e);
        CheckAllColumns(material, band, first.State, e * 1.3);
    }

    private void CheckAllColumns(Cdpm2Material material, in ElementBand band,
        Cdpm2MaterialState state, Strain6 center)
    {
        var matrix = new double[36];
        var r = material.Evaluate(center, state, band, matrix);
        Assert.Equal(Status.Success, r.Status);
        for (int j = 0; j < 6; j++)
        {
            int hits = 0;
            foreach (double h in new[] { 1e-7, 1e-8, 1e-9 })
            {
                var delta = Strain6.Unit(j) * h;
                var plus = material.Evaluate(center - delta * -1, state, band);
                var minus = material.Evaluate(center - delta, state, band);
                Assert.Equal(Status.Success, plus.Status);
                Assert.Equal(Status.Success, minus.Status);
                double error = 0, scale = 1;
                for (int k = 0; k < 6; k++)
                {
                    double exact = matrix[6 * k + j];
                    scale = Math.Max(scale, Math.Abs(exact));
                    error = Math.Max(error, Math.Abs(exact - (plus.Stress[k] - minus.Stress[k]) / (2 * h)));
                }
                if (error <= scale * 1e-7) hits++;
            }
            Assert.True(hits >= 2, $"Столбец {j} не сошёлся к ЦР (rule={material.LengthRule}, L={state.Length})");
        }
    }

    [Fact]
    public void Cdpm2MaterialZeroAllocationsInHotPath()
    {
        var material = Cdpm2Material.FromFractureEnergy(DefaultModel, 0.0675);
        var band = ElementBand.FromQuad((0, 0), (10, 0), (10, 10), (0, 10), 100);
        var d = new double[36];
        var e1 = new Strain6(0.00005, 0, 0);
        var e2 = new Strain6(0.0003, -0.00005, 0, 0.0001);
        var eBad = new Strain6(double.NaN, 0, 0);

        // Прогрев JIT.
        var s = material.Evaluate(e1, material.Initial, band, d).State;
        var s2 = material.Evaluate(e2, s, band, d).State;
        _ = material.Evaluate(eBad, s2, band, d);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            var r1 = material.Evaluate(e1, material.Initial, band, d);
            var r2 = material.Evaluate(e2, r1.State, band, d);
            var r3 = material.Evaluate(e2 * 1.2, r2.State, band, d);
            var r4 = material.Evaluate(eBad, r3.State, band, d);
            if (r4.Status == Status.Success) throw new InvalidOperationException();
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Cdpm2PlasticityConvergesAtExtremeTensionHardening()
    {
        // Регрессия на отказ InvalidReturn при κp > 20000 (полное раскрытие трещины ωt -> 1).
        var model = new Cdpm2Plasticity(20000, 0.2, 24, 2.4);
        var mat = Cdpm2Material.FromFractureEnergy(model, 0.1, efc: 1e-4, aSoft: 15);
        var band = ElementBand.FromQuad((0, 0), (2.5, 0), (2.5, 5), (0, 5), 12.5);
        var state = mat.Initial;
        var d = new double[36];

        // Доводим одноосную плоскую деформацию до εxx = 0.12 (открытие 0.3 мм > wf = 0.185 мм).
        for (int i = 1; i <= 120; i++)
        {
            var r = mat.Evaluate(new(i * 0.001, -0.0001 * i, 0, 0.00005 * i), state, band, d);
            Assert.Equal(Status.Success, r.Status);
            state = r.State;
        }
        Assert.True(state.Damage.Plasticity.Kp > 50000);
        Assert.Equal(1.0, state.Damage.Tension.Omega, 10);
        // Проверяем согласованность касательной и нормированной функции текучести при κp > 50000.
        var last = model.Evaluate(new(0.125, -0.012, 0, 0.006), state.Damage.Plasticity);
        Assert.Equal(Status.Success, last.Status);
        double h = model.Hardening(last.State.Kp).Qh2;
        Assert.True(Math.Abs(model.Yield(last.Effective, last.State.Kp)) <= 1e-10 * h * h);
    }

    // -------------------------------------------------------------------------
    // 2. Валидация материальной точки по Grassl и др. (2013), §5 (Fig. 7–12)
    // -------------------------------------------------------------------------

    private static (double AxialStress, Cdpm2DamageState State) UniaxialStep(
        Cdpm2Plasticity model, Cdpm2Damage damage, double axialStrain,
        Cdpm2DamageState history, ref double lateralStrain)
    {
        var cols = new Cdpm2Derivative[6];
        for (int k = 0; ; k++)
        {
            Assert.True(k < 20, "Поперечное условие σyy=σzz=0 не сошлось");
            var p = model.Evaluate(new(axialStrain, lateralStrain, lateralStrain), history.Plasticity, cols);
            Assert.Equal(Status.Success, p.Status);
            if (Math.Abs(p.Effective.Yy) < 1e-10) break;
            lateralStrain -= p.Effective.Yy / (cols[1].Effective.Yy + cols[2].Effective.Yy);
        }
        var r = damage.Evaluate(new(axialStrain, lateralStrain, lateralStrain), history);
        Assert.Equal(Status.Success, r.Status);
        return (r.Nominal.Xx, r.State);
    }

    [Fact]
    public void PointValidation_GopalaratnamShah1985_UniaxialTensionCyclic()
    {
        // Grassl (2013) §5, Fig. 7: E=28 ГПа, ν=0.2, fc=40, ft=3.5 МПа, G_Ft=55 Н/м, h=100 мм.
        var model = new Cdpm2Plasticity(28000, 0.2, 40, 3.5);
        double gf = 0.055, wf = gf / (0.225 * 3.5), h = 100.0;
        var damage = new Cdpm2Damage(model, wf, h, 1e-4);
        Cdpm2DamageState state = default;
        double lat = 0, peak = 0, area = 0, prevW = 0, prevS = 0;

        // Нагружение до пика и далее с проверкой цикла разгрузки при ε = 0.00022.
        double sAt22 = 0, sAtZeroLoad = 0, reloadSlope = 0;
        for (int i = 1; i <= 1000; i++)
        {
            double eps = i * 1e-6;
            (double s, state) = UniaxialStep(model, damage, eps, state, ref lat);
            peak = Math.Max(peak, s);
            double w = h * (state.Tension.K1 + state.Tension.Omega * state.Tension.K2);
            if (w > 0) area += 0.5 * (prevS + s) * (w - prevW);
            (prevW, prevS) = (w, s);

            if (i == 220)
            {
                sAt22 = s;
                // Пробная разгрузка без повреждения истории.
                var uState = state;
                double uLat = lat;
                double eUnload = eps;
                double sPrev = s;
                for (int k = 1; k <= 20; k++)
                {
                    eUnload -= 5e-6;
                    (double su, uState) = UniaxialStep(model, damage, eUnload, uState, ref uLat);
                    if (k == 1) reloadSlope = (sPrev - su) / 5e-6;
                    if (su <= 0) { sAtZeroLoad = su; break; }
                    sPrev = su;
                }
            }
            if (w >= wf) break;
        }
        output.WriteLine($"Gopalaratnam-Shah: peak={peak:F4} МПа, σ(0.22‰)={sAt22:F4}, E_unload={reloadSlope:F1}, G={area:F6}");
        Assert.InRange(peak, 3.49, 3.51);
        // Разгрузочная жёсткость строго между секущей и начальной упругой (характеристика CDPM2 Fig. 7).
        Assert.InRange(reloadSlope, sAt22 / 0.00022, 28000);
        Assert.True(sAtZeroLoad <= 0);
        Assert.InRange(Math.Abs(area - gf), 0, 1e-4);
    }

    [Fact]
    public void PointValidation_KarsanJirsa1969_UniaxialCompressionCyclic()
    {
        // Grassl (2013) §5, Fig. 8: E=30 ГПа, ν=0.2, fc=28, ft=2.8 МПа, As=5, εfc=1e-4.
        var model = new Cdpm2Plasticity(30000, 0.2, 28, 2.8);
        var damage = new Cdpm2Damage(model, 0.1, 100, 1e-4, aSoft: 5);
        Cdpm2DamageState state = default;
        double lat = 0, minStress = 0, epsAtPeak = 0, sAt4 = 0;

        for (int i = 1; i <= 400; i++)
        {
            double eps = -i * 1e-5;
            (double s, state) = UniaxialStep(model, damage, eps, state, ref lat);
            if (s < minStress) { minStress = s; epsAtPeak = eps; }
            if (i == 400) sAt4 = s;
        }
        // Разгрузка от ε = -0.004 до σ = 0: проверяем остаточную деформацию и сниженный модуль (1 - ωc)E.
        var uState = state;
        double uLat = lat;
        (double sUnload1, _) = UniaxialStep(model, damage, -0.00399, uState, ref uLat);
        double unloadModulus = (sUnload1 - sAt4) / 1e-5;
        output.WriteLine($"Karsan-Jirsa: peak={minStress:F3} МПа @ {epsAtPeak * 1000:F2}‰, σ(-4‰)={sAt4:F3}, ωc={state.Compression.Omega:F4}, E_un={unloadModulus:F1}");

        Assert.InRange(minStress, -28.2, -27.8);
        Assert.InRange(epsAtPeak, -0.0024, -0.0017);
        Assert.InRange(sAt4, -20.0, -14.0);
        Assert.True(state.Compression.Omega > 0.3 && state.Compression.Omega < 0.7);
        Assert.InRange(unloadModulus, 30000 * (1 - state.Compression.Omega) * 0.95, 30000 * (1 - state.Compression.Omega) * 1.05);
    }

    [Fact]
    public void PointValidation_Kupfer1969_BiaxialCompression()
    {
        // Grassl (2013) §5, Fig. 9: E=32 ГПа, ν=0.2, fc=32.8, ft=3.3 МПа, As=1.5, εfc=1e-4.
        // Три отношения напряжений σ2/σ1 = 0, 0.5, 1.0 при σ3 = 0.
        var model = new Cdpm2Plasticity(32000, 0.2, 32.8, 3.3);
        var damage = new Cdpm2Damage(model, 0.1, 100, 1e-4, aSoft: 1.5);

        double PeakForRatio(double ratio)
        {
            Cdpm2DamageState state = default;
            double e2 = 0, e3 = 0, minS1 = 0;
            var cols = new Cdpm2Derivative[6];
            for (int i = 1; i <= 350; i++)
            {
                double e1 = -i * 1e-5;
                for (int k = 0; ; k++)
                {
                    Assert.True(k < 25);
                    var p = model.Evaluate(new(e1, e2, e3), state.Plasticity, cols);
                    Assert.Equal(Status.Success, p.Status);
                    double r1 = p.Effective.Yy - ratio * p.Effective.Xx;
                    double r2 = p.Effective.Zz;
                    if (Math.Max(Math.Abs(r1), Math.Abs(r2)) < 1e-9) break;
                    double j11 = cols[1].Effective.Yy - ratio * cols[1].Effective.Xx;
                    double j12 = cols[2].Effective.Yy - ratio * cols[2].Effective.Xx;
                    double j21 = cols[1].Effective.Zz;
                    double j22 = cols[2].Effective.Zz;
                    double det = j11 * j22 - j12 * j21;
                    e2 -= (j22 * r1 - j12 * r2) / det;
                    e3 -= (-j21 * r1 + j11 * r2) / det;
                }
                var r = damage.Evaluate(new(e1, e2, e3), state);
                Assert.Equal(Status.Success, r.Status);
                state = r.State;
                if (r.Nominal.Xx < minS1) minS1 = r.Nominal.Xx;
            }
            return -minS1;
        }

        double p10 = PeakForRatio(0.0);
        double p15 = PeakForRatio(0.5);
        double p11 = PeakForRatio(1.0);
        output.WriteLine($"Kupfer: -1/0 = {p10:F2}, -1/-0.5 = {p15:F2}, -1/-1 = {p11:F2} МПа (fc=32.8)");

        Assert.InRange(p10, 32.6, 33.1);
        // Двухосное сжатие: при -1/-1 равно 1.16*fc ≈ 38.05 МПа, при -1/-0.5 выше ~40-42 МПа (Fig. 9).
        Assert.InRange(p11 / 32.8, 1.15, 1.18);
        Assert.InRange(p15 / 32.8, 1.22, 1.32);
        Assert.True(p15 > p11 && p11 > p10);
    }

    [Fact]
    public void PointValidation_CanerBazant2000_TriaxialAndHydrostatic()
    {
        // Grassl (2013) §5, Fig. 10 & Fig. 12: E=25 ГПа, ν=0.2, fc=45.7, ft=4.57 МПа, As=15, εfc=1e-4.
        var model = new Cdpm2Plasticity(25000, 0.2, 45.7, 4.57);
        var damage = new Cdpm2Damage(model, 0.1, 100, 1e-4, aSoft: 15);

        // 1. Гидростатическое сжатие (Fig. 12): при κp < 1 замкнутый шатёр даёт объёмное
        //    пластическое упрочнение без повреждения (ωc = 0). По Fig. 12 при -20‰ около -170 МПа.
        var hydro = damage.Evaluate(new(-0.02, -0.02, -0.02), default);
        Assert.Equal(Status.Success, hydro.Status);
        Assert.InRange(hydro.Nominal.Xx, -185, -155);
        Assert.Equal(0, hydro.State.Compression.Omega);
        Assert.True(hydro.State.Plasticity.Kp > 0);

        // 2. Трёхосное сжатие при боковом давлении σ2 = σ3 = -pConf (20, 100 МПа, Fig. 10).
        double TriaxialAt5Pct(double pConf)
        {
            double e0 = -pConf * (1 - 2 * 0.2) / 25000.0;
            Cdpm2DamageState state = damage.Evaluate(new(e0, e0, e0), default).State;
            double lat = e0, minAxial = 0;
            var cols = new Cdpm2Derivative[6];
            for (int i = 1; i <= 250; i++)
            {
                double axial = e0 - i * 0.0002;
                for (int k = 0; ; k++)
                {
                    Assert.True(k < 25);
                    var p = model.Evaluate(new(axial, lat, lat), state.Plasticity, cols);
                    Assert.Equal(Status.Success, p.Status);
                    double res = p.Effective.Yy + pConf;
                    if (Math.Abs(res) < 1e-9) break;
                    lat -= res / (cols[1].Effective.Yy + cols[2].Effective.Yy);
                }
                var r = damage.Evaluate(new(axial, lat, lat), state);
                Assert.Equal(Status.Success, r.Status);
                state = r.State;
                minAxial = Math.Min(minAxial, r.Nominal.Xx);
            }
            return -minAxial;
        }

        double s20 = TriaxialAt5Pct(20);
        double s100 = TriaxialAt5Pct(100);
        output.WriteLine($"Caner-Bazant triaxial: p=20 -> {s20:F1} МПа, p=100 -> {s100:F1} МПа");
        // По Fig. 10: при p=20 МПа пик ~120-140 МПа, при p=100 МПа ~280-330 МПа.
        Assert.InRange(s20, 110, 150);
        Assert.InRange(s100, 270, 340);
    }

    // -------------------------------------------------------------------------
    // 3. Физическое несовершенство и энергия на скошенных элементах
    // -------------------------------------------------------------------------

    [Fact]
    public void PhysicalImperfectionGivesExactMirrorPairWithoutArtificialShift()
    {
        var material = Cdpm2Material.FromFractureEnergy(DefaultModel, 0.0675, rule: BandLengthRule.Projection);

        (double EndF, double Work, double[] Omega, double AreaL, double AreaR) Run(double da)
        {
            const double dx = 10, dy = 5;
            var nodes = new List<(double X, double Y)>();
            var ids = new Dictionary<(double, double), int>();
            var cells = new List<int[]>();
            var cellXs = new List<double>();
            var bc = new Dictionary<int, double>();
            int Node(double x, double y)
            {
                if (ids.TryGetValue((x, y), out int id)) return id;
                id = nodes.Count;
                double sx = x <= 20 ? 1 : x >= 40 ? -1 : (30 - x) / 10;
                double wy = y <= 20 ? y / 20 : (40 - y) / 20;
                nodes.Add((x, y + da * sx * wy));
                ids.Add((x, y), id);
                if (x == 0 || x == 60) bc.Add(2 * id, x / 60);
                if (x == 0 && y == 0) bc.Add(2 * id + 1, 0);
                return id;
            }
            for (double y = 0; y < 40; y += dy)
                for (double x = 0; x < 60; x += dx)
                    if (y >= 20 || x < 20 || x >= 40)
                    {
                        cells.Add([Node(x, y), Node(x + dx, y), Node(x + dx, y + dy), Node(x, y + dy)]);
                        cellXs.Add(x + dx / 2);
                    }
            var mesh = new PlaneStrainMesh<Cdpm2MaterialState>(material, nodes.ToArray(), cells.ToArray(),
                new double[2 * nodes.Count], bc, threads: 2,
                opening: (2 * ids[(20, 0)], 2 * ids[(40, 0)]));
            double lastF = 0, work = 0;
            for (int i = 1; i <= 160; i++)
            {
                double oldU = mesh.BoundaryFactor;
                Assert.True(mesh.Advance(i * 0.000125, retrySecant: true, retryChord: true, maxCuts: 6, forceScale: 60));
                double f = bc.Where(p => p.Value == 1).Sum(p => mesh.InternalForces[p.Key]);
                work += 0.5 * (mesh.BoundaryFactor - oldU) * (f + lastF);
                lastF = f;
            }
            var om = mesh.States.ToArray().Select(s => s.Damage.Tension.Omega).ToArray();
            double aL = 0, aR = 0;
            for (int i = 0; i < om.Length; i++)
                if (om[i] > 0.5) { if (cellXs[i / 4] < 30) aL += 12.5; else aR += 12.5; }
            return (lastF, work, om, aL, aR);
        }

        var plus = Run(0.1);
        var minus = Run(-0.1);
        Assert.InRange(Math.Abs(plus.EndF - minus.EndF), 0, 1e-7);
        Assert.InRange(Math.Abs(plus.Work - minus.Work), 0, 1e-8);
        Assert.Equal(200, plus.AreaL);
        Assert.Equal(0, plus.AreaR);
        Assert.Equal(0, minus.AreaL);
        Assert.Equal(200, minus.AreaR);

        // Поточечное зеркало полей ωt.
        var cellGrid = new List<(double x, double y)>();
        var lookup = new Dictionary<(double, double), int>();
        for (double y = 0; y < 40; y += 5)
            for (double x = 0; x < 60; x += 10)
                if (y >= 20 || x < 20 || x >= 40) { lookup[(x, y)] = cellGrid.Count; cellGrid.Add((x, y)); }
        double maxDiff = 0;
        for (int e = 0; e < cellGrid.Count; e++)
        {
            int me = lookup[(60 - 10 - cellGrid[e].x, cellGrid[e].y)];
            for (int q = 0; q < 4; q++)
                maxDiff = Math.Max(maxDiff, Math.Abs(plus.Omega[4 * e + q] - minus.Omega[4 * me + (q ^ 1)]));
        }
        output.WriteLine($"Mirror max|Δωt| = {maxDiff:G4}");
        Assert.InRange(maxDiff, 0, 1e-7);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(20.0)]
    public void SkewedQuadBarPreservesFractureEnergy(double skewDeg)
    {
        const double gf = 0.0675, L = 100, H = 20;
        const int nx = 10, ny = 2;
        double dx = L / nx, tanS = Math.Tan(skewDeg * Math.PI / 180);
        var nodes = new List<(double X, double Y)>();
        var cells = new List<int[]>();
        var bc = new Dictionary<int, double>();
        int[,] nid = new int[nx + 1, ny + 1];
        for (int j = 0; j <= ny; j++)
        {
            double fracY = (double)j / ny;
            for (int i = 0; i <= nx; i++)
            {
                double x = i * dx + (fracY - 0.5) * H * tanS;
                double hx = H * (1 - 0.02 * Math.Exp(-Math.Pow((x - 50) / 8, 2)));
                nid[i, j] = nodes.Count;
                nodes.Add((x, (fracY - 0.5) * hx));
                if (i == 0) bc[2 * nid[i, j]] = 0;
                if (i == nx) bc[2 * nid[i, j]] = 1;
                if (i == 0 && j == ny / 2) bc[2 * nid[i, j] + 1] = 0;
            }
        }
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
                cells.Add([nid[i, j], nid[i + 1, j], nid[i + 1, j + 1], nid[i, j + 1]]);

        var material = Cdpm2Material.FromFractureEnergy(DefaultModel, gf, rule: BandLengthRule.CentroidChord);
        var mesh = new PlaneStrainMesh<Cdpm2MaterialState>(material, nodes.ToArray(), cells.ToArray(),
            new double[2 * nodes.Count], bc, threads: 2);
        double lastF = 0, work = 0;
        for (int s = 1; s <= 155; s++)
        {
            double oldU = mesh.BoundaryFactor;
            if (!mesh.Advance(s * 0.001, retrySecant: true, retryChord: true, maxCuts: 6, forceScale: 60)) break;
            double f = bc.Where(p => p.Value == 1).Sum(p => mesh.InternalForces[p.Key]);
            work += 0.5 * (mesh.BoundaryFactor - oldU) * (f + lastF);
            lastF = f;
        }
        double gEff = work / (H * 0.98);
        output.WriteLine($"Skew {skewDeg}°: G_eff={gEff:F6} (target={gf}), F_end={lastF:F4}");
        Assert.True(lastF < 0.15);
        Assert.InRange(Math.Abs(gEff - gf) / gf, 0, 0.04);
    }

    // -------------------------------------------------------------------------
    // 4. Контрольная балка Kormeling & Reinhardt (1982) — Grassl 2013 §6.1 Fig. 13–15
    // -------------------------------------------------------------------------

    private static (PlaneStrainMesh<Cdpm2MaterialState> Mesh, int[] LoadDofs, int LeftM, int RightM)
        BuildKormelingBeam(Cdpm2Material mat, double hx, int nyHalf, double skewDeg = 0,
            bool useCmod = false, int threads = 2)
    {
        double halfW = hx / 2;
        var xs = new List<double> { 0, 30, 60, 90, 120, 150, 175, 195, 210 };
        double xCur = 210;
        while (xCur < 225 - halfW - 1e-9)
        {
            double rem = (225 - halfW) - xCur;
            double step = rem > 12 ? 5.0 : rem > 6 ? Math.Max(hx, 2.5) : hx;
            if (rem <= step * 1.4) break;
            xCur += step;
            xs.Add(xCur);
        }
        xs.Add(225 - halfW);
        xs.Add(225 + halfW);
        int leftCount = xs.Count - 2;
        for (int i = leftCount - 1; i >= 0; i--) xs.Add(450 - xs[i]);

        var ys = Enumerable.Range(0, 2 * nyHalf + 1).Select(j => j * (50.0 / nyHalf)).ToList();
        int ixCenter = xs.FindIndex(v => Math.Abs(v - (225 - halfW)) < 1e-9);
        int iyTop = nyHalf;

        var nodes = new List<(double X, double Y)>();
        var map = new Dictionary<(int, int), int>();
        var cells = new List<int[]>();
        double tanS = Math.Tan(skewDeg * Math.PI / 180);

        int GetNode(int ix, int iy)
        {
            if (map.TryGetValue((ix, iy), out int id)) return id;
            double x = xs[ix], y = ys[iy];
            if (skewDeg != 0 && y > 50 && y < 100 && Math.Abs(x - 225) < 20)
            {
                double envX = 1 - Math.Abs(x - 225) / 20;
                double envY = Math.Sin(Math.PI * (y - 50) / 50);
                x += Math.Clamp(12 * tanS * envX * envY, -0.35 * hx, 0.35 * hx);
            }
            id = nodes.Count;
            nodes.Add((x, y));
            map[(ix, iy)] = id;
            return id;
        }

        for (int iy = 0; iy < ys.Count - 1; iy++)
            for (int ix = 0; ix < xs.Count - 1; ix++)
            {
                if (iy < iyTop)
                {
                    if (ix == ixCenter) continue;
                    double xm = 0.5 * (xs[ix] + xs[ix + 1]);
                    if (iy < iyTop - 1 && Math.Abs(xm - 225) < 2.5 - 1e-6) continue;
                }
                cells.Add([GetNode(ix, iy), GetNode(ix + 1, iy), GetNode(ix + 1, iy + 1), GetNode(ix, iy + 1)]);
            }

        var bc = new Dictionary<int, double>
        {
            [2 * map[(0, 0)]] = 0,
            [2 * map[(0, 0)] + 1] = 0,
            [2 * map[(xs.Count - 1, 0)] + 1] = 0
        };
        var loadDofs = new List<int>();
        for (int ix = 0; ix < xs.Count; ix++)
            if (Math.Abs(xs[ix] - 225) <= Math.Max(2.5, halfW) + 1e-6)
            {
                int id = map[(ix, ys.Count - 1)];
                bc[2 * id + 1] = -1;
                loadDofs.Add(2 * id + 1);
            }
        int ixML = ixCenter, ixMR = ixCenter + 1;
        while (!map.ContainsKey((ixML, 0))) ixML--;
        while (!map.ContainsKey((ixMR, 0))) ixMR++;
        int leftM = 2 * map[(ixML, 0)], rightM = 2 * map[(ixMR, 0)];

        var mesh = new PlaneStrainMesh<Cdpm2MaterialState>(mat, nodes.ToArray(), cells.ToArray(),
            new double[2 * nodes.Count], bc, threads: threads,
            opening: useCmod ? (leftM, rightM) : null);
        return (mesh, loadDofs.ToArray(), leftM, rightM);
    }

    private (double Peak, double Work, double P20, double P40, double P60, double P80, double[] Displacements)
        RunKormelingBeam(double hx, int nyHalf, BandLengthRule rule = BandLengthRule.CentroidChord,
            double skewDeg = 0, bool useCmod = false, int threads = 2, double maxDefl = 0.85)
    {
        var plasticity = new Cdpm2Plasticity(20000, 0.2, 24, 2.4);
        var mat = Cdpm2Material.FromFractureEnergy(plasticity, 0.1, efc: 1e-4, aSoft: 15, rule: rule);
        var (mesh, loadDofs, _, _) = BuildKormelingBeam(mat, hx, nyHalf, skewDeg, useCmod, threads);

        double LoadKn() => -0.1 * loadDofs.Sum(d => mesh.InternalForces[d]);
        double peak = 0, lastP = 0, work = 0;
        double[] marks = [0.2, 0.4, 0.6, 0.8];
        var pMarks = new double[marks.Length];
        Array.Fill(pMarks, double.NaN);

        bool Step(double target, int depth)
        {
            double oldD = mesh.BoundaryFactor;
            bool ok = mesh.Advance(target, retrySecant: true, retryChord: true, maxCuts: 0, forceScale: 10);
            if (!ok)
            {
                double mid = (mesh.Factor + target) / 2;
                return depth < 8 && Step(mid, depth + 1) && Step(target, depth + 1);
            }
            Assert.True(mesh.Attempts[^1].Residual < 1e-9);
            double p = LoadKn();
            double d = mesh.BoundaryFactor;
            peak = Math.Max(peak, p);
            work += 0.5 * (d - oldD) * (p + lastP);
            for (int i = 0; i < marks.Length; i++)
                if (double.IsNaN(pMarks[i]) && d >= marks[i] - 1e-12)
                    pMarks[i] = lastP + (marks[i] - oldD) / (d - oldD) * (p - lastP);
            lastP = p;
            return true;
        }

        var targets = new List<double>();
        for (int i = 1; i <= 40; i++) targets.Add(i * 0.0025);
        for (int i = 1; i <= 40; i++) targets.Add(0.10 + i * 0.005);
        for (int i = 1; i <= 60; i++) targets.Add(0.30 + i * 0.01);

        foreach (double t in targets)
        {
            if (mesh.BoundaryFactor >= maxDefl - 1e-9) break;
            Assert.True(Step(t, 0));
        }
        Assert.True(mesh.BoundaryFactor >= maxDefl - 1e-9);
        return (peak, work, pMarks[0], pMarks[1], pMarks[2], pMarks[3], mesh.Displacements.ToArray());
    }

    [Fact]
    public void NotchedBeam_KormelingReinhardt1982_MeshAndOrientationObjective()
    {
        var coarse = RunKormelingBeam(5.0, 5);
        var medium = RunKormelingBeam(2.5, 10);
        var skewed = RunKormelingBeam(2.5, 10, skewDeg: 15);
        var sqrtA = RunKormelingBeam(2.5, 10, BandLengthRule.AreaSqrt);

        output.WriteLine($"Coarse 5x10:  Pmax={coarse.Peak:F4} W={coarse.Work:F4} P(.2/.4/.6/.8)={coarse.P20:F3}/{coarse.P40:F3}/{coarse.P60:F3}/{coarse.P80:F3}");
        output.WriteLine($"Medium 2.5x5: Pmax={medium.Peak:F4} W={medium.Work:F4} P(.2/.4/.6/.8)={medium.P20:F3}/{medium.P40:F3}/{medium.P60:F3}/{medium.P80:F3}");
        output.WriteLine($"Skew15 2.5x5: Pmax={skewed.Peak:F4} W={skewed.Work:F4} P(.2/.4/.6/.8)={skewed.P20:F3}/{skewed.P40:F3}/{skewed.P60:F3}/{skewed.P80:F3}");
        output.WriteLine($"SqrtA  2.5x5: Pmax={sqrtA.Peak:F4} W={sqrtA.Work:F4} P(.2/.4/.6/.8)={sqrtA.P20:F3}/{sqrtA.P40:F3}/{sqrtA.P60:F3}/{sqrtA.P80:F3}");

        // 1. Попадание всех трёх расчётов CentroidChord в экспериментальный коридор Kormeling & Reinhardt (1982)
        //    (Grassl 2013 Fig. 14: Pmax ∈ [1.24, 1.56], P(0.2) ∈ [0.70, 0.87], P(0.4) ∈ [0.27, 0.43], P(0.6) ∈ [0.11, 0.21], P(0.8) ∈ [0.08, 0.15]).
        foreach (var r in new[] { coarse, medium, skewed })
        {
            Assert.InRange(r.Peak, 1.24, 1.56);
            Assert.InRange(r.P20, 0.70, 0.88);
            Assert.InRange(r.P40, 0.27, 0.43);
            Assert.InRange(r.P60, 0.11, 0.21);
            Assert.InRange(r.P80, 0.08, 0.15);
            Assert.InRange(r.Work, 0.39, 0.44);
        }

        // 2. Сеточная и ориентационная объективность (< 2% по пику и работе между Coarse, Medium и Skew15).
        Assert.InRange(Math.Abs(coarse.Peak - medium.Peak) / medium.Peak, 0, 0.02);
        Assert.InRange(Math.Abs(skewed.Peak - medium.Peak) / medium.Peak, 0, 0.02);
        Assert.InRange(Math.Abs(coarse.Work - medium.Work) / medium.Work, 0, 0.02);
        Assert.InRange(Math.Abs(skewed.Work - medium.Work) / medium.Work, 0, 0.02);

        // 3. Отрицательный контроль: правило √A на вытянутых 1:2 элементах занижает работу более чем на 20%.
        Assert.True(sqrtA.Work < medium.Work * 0.80);
    }

    [Fact]
    public void NotchedBeam_CmodControlRollbackAndParallelDeterminism()
    {
        // Сравнение 1 поток vs 2 потока на Coarse балке до d = 0.30 мм и проверка строгого отката.
        var plasticity = new Cdpm2Plasticity(20000, 0.2, 24, 2.4);
        var mat = Cdpm2Material.FromFractureEnergy(plasticity, 0.1, efc: 1e-4, aSoft: 15);
        var (m1, load1, _, _) = BuildKormelingBeam(mat, 5.0, 5, useCmod: true, threads: 1);
        var (m2, load2, _, _) = BuildKormelingBeam(mat, 5.0, 5, useCmod: true, threads: 2);

        for (int i = 1; i <= 40; i++)
        {
            double cmod = i * 0.005;
            if (i == 25)
            {
                // Провоцируем IterationLimit и проверяем побайтный откат.
                var uSnap = m1.Displacements.ToArray();
                var fSnap = m1.InternalForces.ToArray();
                var sSnap = m1.States.ToArray();
                double factorSnap = m1.Factor;
                Assert.False(m1.Advance(cmod, maxIterations: 1, maxCuts: 0, forceScale: 10));
                Assert.Equal(NewtonStatus.IterationLimit, m1.Attempts[^1].Result);
                Assert.Equal(factorSnap, m1.Factor);
                Assert.True(m1.Displacements.SequenceEqual(uSnap));
                Assert.True(m1.InternalForces.SequenceEqual(fSnap));
                Assert.True(m1.States.SequenceEqual(sSnap));
            }
            Assert.True(m1.Advance(cmod, retrySecant: true, retryChord: true, maxCuts: 6, forceScale: 10));
            Assert.True(m2.Advance(cmod, retrySecant: true, retryChord: true, maxCuts: 6, forceScale: 10));
        }

        // Проверка точного детерминизма 1 поток vs 2 потока.
        Assert.True(m1.Displacements.SequenceEqual(m2.Displacements));
        Assert.True(m1.States.SequenceEqual(m2.States));
        double p1 = -0.1 * load1.Sum(d => m1.InternalForces[d]);
        double p2 = -0.1 * load2.Sum(d => m2.InternalForces[d]);
        Assert.Equal(p1, p2, 12);
        // Вертикальный баланс реакций (сумма всех вертикальных узловых сил == 0).
        double vSum = 0;
        for (int d = 1; d < m1.InternalForces.Length; d += 2) vSum += m1.InternalForces[d];
        Assert.InRange(Math.Abs(vSum), 0, 1e-7);
    }
}
