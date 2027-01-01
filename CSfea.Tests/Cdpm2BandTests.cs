using CSfea.Core;
using CSfea.Materials;
using Xunit.Abstractions;

namespace CSfea.Tests;

public class Cdpm2BandTests(ITestOutputHelper output)
{
    private static readonly Cdpm2Plasticity Model = new(30000, .2, 30, 3);

    // Исследовательский адаптер для сетки одинаково ориентированных прямоугольников.
    private readonly record struct Point(Cdpm2DamageState History, double Nx, double Ny, double H);

    private sealed class Band(double dx, double dy, bool mean = false, bool differentiate = true) : IMaterial3D<Point>
    {
        public Point Initial => default;

        public MaterialTrial<Point> Evaluate(in Strain6 strain, in Point state, Span<double> tangent = default)
        {
            var point = state;
            Strain6 dLogH = default;
            if (point.H == 0)
            {
                double d = strain.Xx - strain.Yy, g = strain.Xy;
                double gap = Math.Sqrt(d * d + g * g);
                if (gap > 1e-14 && strain.Xx + strain.Yy + gap > 2 * strain.Zz)
                {
                    double angle = .5 * Math.Atan2(g, d);
                    double x = Math.Cos(angle), y = Math.Sin(angle);
                    point = new(default, x, y, mean ? Math.Sqrt(dx * dy) : dx * Math.Abs(x) + dy * Math.Abs(y));
                    // На осях у |n| излом. Берём среднее двух угловых производных.
                    if (differentiate && !mean && g != 0)
                    {
                        double dh = -dx * y + dy * Math.Sign(y) * x;
                        double scale = .5 * dh / (point.H * gap * gap);
                        dLogH = new(-g * scale, g * scale, 0, d * scale);
                    }
                }
                else point = new(default, 0, 0, Math.Sqrt(dx * dy));
            }
            var law = new Cdpm2Damage(Model, .1, point.H, .0001);
            var r = law.Evaluate(strain, state.History, tangent, dLogH);
            if (r.Status != Status.Success) return new(r.Status, State: state);
            if (r.State.Tension.Omega == 0) point = state;
            return new(Status.Success, Stress: r.Nominal, State: point with { History = r.State });
        }
    }

    [Fact]
    public void NormalBelongsToAcceptedPoint()
    {
        var law = new Band(20, 10);
        var start = law.Evaluate(new(.00001, 0, 0), default).State;
        Assert.Equal(0, start.H);
        var x = law.Evaluate(new(.0002, 0, 0), start);
        var y = law.Evaluate(new(0, .0002, 0), start);
        Assert.Equal(20, x.State.H, 10);
        Assert.Equal(10, y.State.H, 10);
        var rotated = law.Evaluate(new(.000072, .000128, 0, .000192), start);
        Assert.Equal(20, rotated.State.H, 10);
        Assert.Equal(.6, rotated.State.Nx, 10);
        Assert.Equal(.8, rotated.State.Ny, 10);
        var tie = law.Evaluate(new(.0002, .0002, 0), start);
        Assert.Equal(Math.Sqrt(200), tie.State.H);
        Assert.Equal(0, tie.State.Nx);
        Assert.Equal(0, tie.State.Ny);
        var next = law.Evaluate(new(.0002, .0003, 0), x.State);
        Assert.Equal(Status.Success, next.Status);
        Assert.Equal(20, next.State.H);
        Assert.Equal(1, next.State.Nx);
        var failed = law.Evaluate(new(double.NaN, 0, 0), x.State);
        Assert.NotEqual(Status.Success, failed.Status);
        Assert.Equal(x.State, failed.State);
        Assert.Equal(y, law.Evaluate(new(0, .0002, 0), start));
    }

    [Theory]
    [InlineData(false, .00016)]
    [InlineData(false, -.00016)]
    [InlineData(true, .00016)]
    public void BandColumns(bool mean, double shear)
    {
        var law = new Band(10, 20, mean);
        var e = new Strain6(.00018, -.00004, 0, shear);
        var start = law.Evaluate(e * .05, default).State;
        Assert.Equal(0, start.H);
        var first = law.Evaluate(e, start);
        Assert.True(first.State.H > 0);
        // Одна и та же история, но во второй серии длина центральной пробы задана заранее.
        var fixedPoint = first.State with { History = start.History };
        var moving = Check(start, e);
        var frozen = Check(fixedPoint, e);
        double change = moving.Zip(frozen, (x, y) => Math.Abs(x - y)).Max();
        output.WriteLine($"max |D-Dfixed|={change:G8}");
        if (mean) Assert.Equal(0, change);
        else Assert.True(change > 1);
        Check(first.State, e * 1.3);

        double[] Check(Point state, Strain6 center)
        {
            var matrix = new double[36];
            var r = law.Evaluate(center, state, matrix);
            Assert.Equal(Status.Success, r.Status);
            Assert.True(r.State.History.Tension.Omega > state.History.Tension.Omega);
            for (int j = 0; j < 6; j++)
            {
                int hits = 0;
                foreach (double h in new[] { 1e-7, 1e-8, 1e-9 })
                {
                    var delta = Strain6.Unit(j) * h;
                    var plus = law.Evaluate(center - delta * -1, state);
                    var minus = law.Evaluate(center - delta, state);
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
                    output.WriteLine($"H={state.H} j={j} h={h} err={error / scale:G5}");
                }
                Assert.True(hits >= 2);
            }
            return matrix;
        }
    }

    [Fact]
    public void ProjectionHasCornerOnAxis()
    {
        var law = new Band(10, 20);
        var e = new Strain6(.0002, 0, 0);
        var d = new double[36];
        var center = law.Evaluate(e, default, d);
        double Slope(double h) => (law.Evaluate(e with { Xy = h }, default).Stress.Xx - center.Stress.Xx) / h;
        double right = Slope(1e-9), left = Slope(-1e-9);
        Assert.True(right < -1);
        Assert.Equal(-right, left, 6);
        Assert.Equal(0, d[3], 8);
    }

    private static (PlaneStrainMesh<Point>, Dictionary<int, double>, int, int) Panel(double dx, double dy, Band law, bool cmod = false, List<double>? xs = null)
    {
        var nodes = new List<(double X, double Y)>();
        var ids = new Dictionary<(double, double), int>();
        var cells = new List<int[]>();
        var bc = new Dictionary<int, double>();
        int Node(double x, double y)
        {
            if (ids.TryGetValue((x, y), out int id)) return id;
            id = nodes.Count;
            nodes.Add((x, y));
            xs?.Add(x);
            ids.Add((x, y), id);
            if (x == 0 || x == 60) bc.Add(2 * id, x / 60);
            if (x == 0 && y == 0) bc.Add(2 * id + 1, 0);
            return id;
        }
        for (double y = 0; y < 40; y += dy)
            for (double x = 0; x < 60; x += dx)
                if (y >= 20 || x < 20 || x >= 40)
                    cells.Add([Node(x, y), Node(x + dx, y), Node(x + dx, y + dy), Node(x, y + dy)]);
        var mesh = new PlaneStrainMesh<Point>(law, nodes.ToArray(), cells.ToArray(),
            new double[2 * nodes.Count], bc, threads: 2,
            opening: cmod ? (2 * ids[(20, 0)], 2 * ids[(40, 0)]) : null);
        return (mesh, bc, 2 * ids[(20, 0)], 2 * ids[(40, 0)]);
    }

    [Fact]
    public void RejectedSearchPreservesBaseForChord()
    {
        var (mesh, bc, _, _) = Panel(10, 20, new Band(10, 20, differentiate: false));
        for (int i = 1; i <= 36; i++)
            Assert.True(mesh.Advance(i * .000125, retrySecant: true, retryChord: true, maxCuts: 0, forceScale: 60));
        var u = mesh.Displacements.ToArray();
        var f = mesh.InternalForces.ToArray();
        var states = mesh.States.ToArray();
        var stresses = mesh.Stresses.ToArray();
        Assert.Equal(50.89743, bc.Where(p => p.Value == 1).Sum(p => f[p.Key]), 5);
        Assert.False(mesh.Advance(37 * .000125, retrySecant: true, maxCuts: 0, forceScale: 60));
        Assert.Equal(NewtonStatus.SearchFailed, mesh.Attempts.Last().Result);
        Assert.Equal(36, mesh.Steps);
        Assert.Equal(36 * .000125, mesh.Factor);
        Assert.True(mesh.Displacements.SequenceEqual(u));
        Assert.True(mesh.InternalForces.SequenceEqual(f));
        Assert.True(mesh.States.SequenceEqual(states));
        Assert.True(mesh.Stresses.SequenceEqual(stresses));
        Assert.True(mesh.Advance(37 * .000125, retrySecant: true, retryChord: true, maxCuts: 0, forceScale: 60));
        Assert.Equal(37, mesh.Steps);
        Assert.Equal(NewtonStatus.SearchFailed, mesh.Attempts[^2].Result);
        Assert.True(mesh.Attempts[^1].Residual < 1e-9);
        for (int i = 0; i < states.Length; i++)
            if (states[i].H > 0)
                Assert.Equal(states[i], mesh.States[i] with { History = states[i].History });
    }

    [Fact]
    public void OpeningReplaysBoundaryPathAndRollsBack()
    {
        var (direct, _, left, right) = Panel(20, 10, new Band(20, 10));
        var (inverse, _, _, _) = Panel(20, 10, new Band(20, 10), true);
        Assert.Throws<NotSupportedException>(() => inverse.CreatePath(left, false, 1, 1, 60));
        for (int i = 1; i <= 80; i++)
        {
            Assert.True(direct.Advance(i * .000125, maxCuts: 0, forceScale: 60));
            double gap = direct.Displacements[right] - direct.Displacements[left];
            if (i == 60)
            {
                var u = inverse.Displacements.ToArray();
                var f = inverse.InternalForces.ToArray();
                var states = inverse.States.ToArray();
                var stresses = inverse.Stresses.ToArray();
                double before = inverse.Factor;
                Assert.False(inverse.Advance(gap, maxIterations: 1, maxCuts: 0, forceScale: 60));
                Assert.Equal(NewtonStatus.IterationLimit, inverse.Attempts[^1].Result);
                Assert.Equal(before, inverse.Factor);
                Assert.Equal(i - 1, inverse.Steps);
                Assert.True(inverse.Displacements.SequenceEqual(u));
                Assert.True(inverse.InternalForces.SequenceEqual(f));
                Assert.True(inverse.States.SequenceEqual(states));
                Assert.True(inverse.Stresses.SequenceEqual(stresses));
            }
            Assert.True(inverse.Advance(gap, maxCuts: 0, forceScale: 60));
            Assert.InRange(Math.Abs(inverse.BoundaryFactor - direct.Factor), 0, 1e-10);
            for (int d = 0; d < direct.Displacements.Length; d++)
            {
                Assert.InRange(Math.Abs(inverse.Displacements[d] - direct.Displacements[d]), 0, 1e-10);
                Assert.InRange(Math.Abs(inverse.InternalForces[d] - direct.InternalForces[d]), 0, 2e-6);
            }
            for (int q = 0; q < direct.States.Length; q++)
                Assert.InRange(Math.Abs(inverse.States[q].History.Tension.Omega -
                    direct.States[q].History.Tension.Omega), 0, 1e-7);
        }
    }

    [Theory]
    [InlineData(20, 10, false, false)]
    [InlineData(20, 10, true, false)]
    [InlineData(10, 20, false, false)]
    [InlineData(10, 20, true, false)]
    [InlineData(10, 5, false, false)]
    [InlineData(10, 5, true, false)]
    [InlineData(5, 10, false, false)]
    [InlineData(5, 10, true, false)]
    [InlineData(5, 2.5, false, false)]
    [InlineData(5, 2.5, true, false)]
    [InlineData(2.5, 5, false, false)]
    [InlineData(2.5, 5, true, false)]
    [InlineData(20, 10, false, true)]
    [InlineData(20, 10, true, true)]
    [InlineData(10, 20, false, true)]
    [InlineData(10, 20, true, true)]
    [InlineData(10, 5, false, true)]
    [InlineData(10, 5, true, true)]
    [InlineData(5, 10, false, true)]
    [InlineData(5, 10, true, true)]
    [InlineData(5, 2.5, false, true)]
    [InlineData(5, 2.5, true, true)]
    [InlineData(2.5, 5, false, true)]
    [InlineData(2.5, 5, true, true)]
    public void NotchedPanel(double dx, double dy, bool mean, bool cmod)
    {
        var (mesh, bc, left, right) = Panel(dx, dy, new Band(dx, dy, mean), cmod);
        output.WriteLine($"mean={mean}");
        double peak = 0, at = 0, last = 0, work = 0;
        // Сдвиг старта по X нарушает зеркальную симметрию, закрепления не меняются.
        var shift = new double[mesh.Displacements.Length];
        for (int d = 0; d < shift.Length; d += 2) if (!bc.ContainsKey(d)) shift[d] = .1;
        double Reaction() => bc.Where(pair => pair.Value == 1).Sum(pair => mesh.InternalForces[pair.Key]);
        bool Step(double target, int depth)
        {
            double start = mesh.Factor, oldU = mesh.BoundaryFactor;
            int before = mesh.Attempts.Count;
            bool ok = mesh.Advance(target, retrySecant: true, retryChord: true, chordPerturbation: shift,
                maxCuts: 0, forceScale: 60);
            if (mesh.Attempts.Count - before > 1)
                output.WriteLine($"retry {target} {mesh.Attempts.Count - before} {mesh.Attempts.Last()}");
            if (!ok)
            {
                Assert.Equal(start, mesh.Factor);
                output.WriteLine($"cut {depth} {mesh.Attempts.Last()}");
                double mid = (start + target) / 2;
                return depth < 8 && Step(mid, depth + 1) && Step(target, depth + 1);
            }
            double reaction = Reaction();
            double gap = mesh.Displacements[right] - mesh.Displacements[left];
            if (cmod) Assert.InRange(Math.Abs(gap - target), 0, 1e-14);
            foreach (var (d, value) in bc)
                Assert.Equal(value * mesh.BoundaryFactor, mesh.Displacements[d]);
            Assert.True(mesh.Attempts[^1].Residual < 1e-9);
            double balance = reaction + bc.Where(b => b.Value == 0 && b.Key % 2 == 0).Sum(b => mesh.InternalForces[b.Key]);
            Assert.InRange(Math.Abs(balance), 0, 2e-6);
            output.WriteLine(FormattableString.Invariant($"ROW {cmod} {dx} {dy} {mean} {mesh.BoundaryFactor:R} {gap:R} {reaction:R} {mesh.Attempts[^1].Residual:R} {balance:R} {(cmod ? gap - target : mesh.BoundaryFactor - target):R}"));
            if (reaction > peak) (peak, at) = (reaction, mesh.BoundaryFactor);
            work += .5 * (mesh.BoundaryFactor - oldU) * (reaction + last);
            last = reaction;
            return true;
        }
        for (int i = 1; i <= 160; i++)
        {
            Assert.True(Step(i * .000125, 0));
            double force = last;
            var points = mesh.States.ToArray();
            double max = points.Max(p => p.History.Tension.Omega);
            int count = points.Count(p => p.History.Tension.Omega > .5);
            if (!cmod && i == 36)
            {
                Assert.InRange(force, 49, 52);
                Assert.InRange(work, .114, .121);
                Assert.InRange(max, .02, .2);
                Assert.Contains(points, p => p.H == 0);
                Assert.InRange(Math.Abs(force + bc.Where(b => b.Value == 0 && b.Key % 2 == 0)
                    .Sum(b => mesh.InternalForces[b.Key])), 0, 2e-6);
            }
            if (i == 36 || i == 37 || i % 20 == 0 || i <= 2)
                output.WriteLine($"{dx}x{dy} u={mesh.BoundaryFactor:G5} F={force:G7} W={work:G7} max={max:G6} A50={count * dx * dy / 4} peak={peak:G7}@{at}");
        }
        output.WriteLine($"END mean={mean} steps={mesh.Steps} attempts={mesh.Attempts.Count} {dx}x{dy} cmod={cmod} u={mesh.BoundaryFactor} F={last} W={work} peak={peak}@{at}");
        Assert.True(mesh.LuSolves > 0);
        Assert.Equal(.02, mesh.Factor);
        Assert.Equal(mesh.Steps, mesh.Attempts.Count(a => a.Result == NewtonStatus.Converged));
        Assert.InRange(peak, 56, 59);
        Assert.True(last < peak);
        if (!cmod && !mean && dx > dy && dx != 10)
        {
            var damaged = mesh.States.ToArray().Count(p => p.History.Tension.Omega > .5);
            Assert.Equal(dx == 20 ? 400 : 200, damaged * dx * dy / 4);
            Assert.InRange(last, dx == 20 ? 16 : 35, dx == 20 ? 18 : 37);
        }
        if (!cmod && !mean && dx > dy)
        {
            Assert.True(mesh.Factor >= .01);
            Assert.InRange(peak, 57, 59);
            Assert.True(last < peak);
        }
    }

    // Свободные боковые грани. Находим поперечную деформацию по эффективному
    // напряжению даже на конце диаграммы, когда номинальная жёсткость исчезает.
    [Theory]
    [InlineData(25)]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(250)]
    [InlineData(250, 10)]
    public void OpeningWork(double h, int refinement = 1)
    {
        var law = new Cdpm2Damage(Model, .1, h, .0001);
        Cdpm2DamageState history = default;
        double lateral = 0, stress = 0, w = 0, area = 0, first = 0;
        var columns = new Cdpm2Derivative[6];
        for (int i = 1; i <= 6000 * refinement; i++)
        {
            double axial = i * .000001 / refinement;
            for (int k = 0; ; k++)
            {
                Assert.True(k < 12);
                var p = Model.Evaluate(new(axial, lateral, lateral), history.Plasticity, columns);
                Assert.Equal(Status.Success, p.Status);
                if (Math.Abs(p.Effective.Yy) < 1e-10) break;
                lateral -= p.Effective.Yy / (columns[1].Effective.Yy + columns[2].Effective.Yy);
            }
            var r = law.Evaluate(new(axial, lateral, lateral), history);
            Assert.Equal(Status.Success, r.Status);
            history = r.State;
            var t = history.Tension;
            double next = h * (t.K1 + t.Omega * t.K2);
            if (next > 0 && first == 0) first = next;
            Assert.True(next >= w);
            if (next > 0)
            {
                double expected = next < .015 ? 3 - 140 * next : .9 * Math.Max(0, .1 - next) / .085;
                Assert.InRange(Math.Abs(expected - r.Nominal.Xx), 0, 1e-7);
                area += .5 * (stress + r.Nominal.Xx) * (next - w);
            }
            (w, stress) = (next, r.Nominal.Xx);
            if (w >= .1) break;
        }
        output.WriteLine($"h={h} first={first:G8} G={area:G10} w={w:G8}");
        Assert.True(w >= .1);
        Assert.Equal(0, stress, 8);
        // В начале спада dε/dw = 1/h − |dσ/dw|/E.
        if (h < 30000.0 / 140)
        {
            Assert.InRange(first, 0, .001);
            Assert.InRange(Math.Abs(area - .0675), 0, .00001);
        }
        else
        {
            Assert.True(first > .015);
            Assert.True(area > .0675);
        }
    }

    // Для выпуклого многоугольника. Вторая оценка ширины делит площадь
    // на полную проекцию вдоль трещины, а не на фактическую длину среза.
    private static (double Projection, double Mean, double Ratio) Width(
        (double X, double Y)[] vertices, double nx, double ny)
    {
        double Span(double x, double y) => vertices.Max(p => p.X * x + p.Y * y)
            - vertices.Min(p => p.X * x + p.Y * y);
        double area = 0;
        var a = vertices[^1];
        foreach (var b in vertices)
        {
            area += a.X * b.Y - a.Y * b.X;
            a = b;
        }
        area = Math.Abs(area) / 2;
        return (Span(nx, ny), Math.Sqrt(area), area / Span(-ny, nx));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(.6, .8)]
    [InlineData(0, -1)]
    public void RotatedCells(double c, double s)
    {
        void Check((double X, double Y)[] polygon, double projection, double area, double ratio)
        {
            var rotated = polygon.Select(p => (7 + c * p.X - s * p.Y, 3 + s * p.X + c * p.Y)).ToArray();
            var h = Width(rotated, c, s);
            Assert.Equal(projection, h.Projection, 11);
            Assert.Equal(Math.Sqrt(area), h.Mean, 11);
            Assert.Equal(ratio, h.Ratio, 11);
        }
        Check([(0, 0), (4, 0), (4, 2), (0, 2)], 4, 8, 4);
        var fixedCell = Width([(0, 0), (4, 0), (4, 2), (0, 2)], c, s);
        Assert.Equal(4 * Math.Abs(c) + 2 * Math.Abs(s), fixedCell.Projection, 11);
        Check([(0, 0), (4, 0), (0, 2)], 4, 4, 2);
        Check([(0, 0), (4, 0), (3, 2), (1, 2)], 4, 6, 3);
        Check([(0, 0), (4, 0), (5, 2), (1, 2)], 5, 8, 4);
    }

    [Theory]
    [InlineData(25)]
    [InlineData(50)]
    [InlineData(100)]
    public void PrescribedBand(double size)
    {
        // Один столбец прямоугольников, вертикальный разрез внутри столбца.
        // В варианте с диагональю он пересекает оба треугольника каждой пары.
        const double g = .0675, length = 200;
        foreach (bool horizontal in new[] { false, true })
        {
            double x = horizontal ? size : size / 2, y = horizontal ? size / 2 : size;
            foreach (bool split in new[] { false, true })
            {
                (double, double)[][] cells = split
                    ? [[(0, 0), (x, 0), (x, y)], [(0, 0), (x, y), (0, y)]]
                    : [[(0, 0), (x, 0), (x, y), (0, y)]];
                double projection = 0, mean = 0, ratio = 0;
                foreach (var cell in cells)
                {
                    var h = Width(cell, 1, 0);
                    double weight = (length / y) * (x * y / cells.Length) * g / length;
                    projection += weight / h.Projection;
                    mean += weight / h.Mean;
                    ratio += weight / h.Ratio;
                }
                Assert.Equal(g, projection, 12);
                Assert.Equal(g * Math.Sqrt(x / y * cells.Length), mean, 12);
                Assert.Equal(g * cells.Length, ratio, 12);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BoundaryArcFromAcceptedPanel(bool cmod)
    {
        var (mesh, bc, left, right) = Panel(20, 10, new Band(20, 10), cmod);
        var (direct, _, _, _) = Panel(20, 10, new Band(20, 10));
        for (int i = 1; i <= 40; i++)
        {
            Assert.True(direct.Advance(i * .000125, forceScale: 60));
            double gap = direct.Displacements[right] - direct.Displacements[left];
            Assert.True(mesh.Advance(cmod ? gap : direct.Factor, forceScale: 60));
        }
        var u = mesh.Displacements.ToArray();
        var f = mesh.InternalForces.ToArray();
        var states = mesh.States.ToArray();
        var stresses = mesh.Stresses.ToArray();
        var path = mesh.CreateBoundaryArc(1, 1, 60, areaWeighted: true);
        Assert.Equal(direct.Factor, path.Lambda, 10);
        Assert.Throws<InvalidOperationException>(() => mesh.Advance(.006));
        Assert.Throws<InvalidOperationException>(() => mesh.CreateBoundaryArc(1, 1, 60));
        var rejected = path.Advance(.000125, .000125, 0, 1, 1e-9);
        Assert.Equal(NewtonStatus.IterationLimit, rejected.Status);
        Assert.Equal(40, mesh.Steps);
        Assert.True(mesh.Displacements.SequenceEqual(u));
        Assert.True(mesh.InternalForces.SequenceEqual(f));
        Assert.True(mesh.States.SequenceEqual(states));
        Assert.True(mesh.Stresses.SequenceEqual(stresses));
        double peak = 0;
        for (int i = 0; i < 145; i++)
        {
            var step = path.Advance(.000125, .000125, 8, 30, 1e-9);
            Assert.Equal(NewtonStatus.Converged, step.Status);
            Assert.Equal(path.Lambda, mesh.BoundaryFactor);
            Assert.True(direct.Advance(path.Lambda, forceScale: 60));
            foreach (var (d, value) in bc) Assert.Equal(value * path.Lambda, mesh.Displacements[d]);
            double force = bc.Where(z => z.Value == 1).Sum(z => mesh.InternalForces[z.Key]);
            peak = Math.Max(peak, force);
            for (int d = 0; d < u.Length; d++)
            {
                Assert.InRange(Math.Abs(mesh.Displacements[d] - direct.Displacements[d]), 0, 1e-9);
                Assert.InRange(Math.Abs(mesh.InternalForces[d] - direct.InternalForces[d]), 0, 2e-5);
            }
        }
        Assert.InRange(peak, 57, 58);
        Assert.True(mesh.Displacements[right] - mesh.Displacements[left] > .02);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BoundaryArcAfterQuarterStepFailure(bool cmod)
    {
        const double delta = .000125 / 4;
        var xs = new List<double>();
        var (mesh, bc, left, right) = Panel(10, 5, new Band(10, 5), cmod, xs);
        var shift = new double[mesh.Displacements.Length];
        for (int d = 0; d < shift.Length; d += 2) if (!bc.ContainsKey(d)) shift[d] = .1;
        for (int i = 1; i <= 480; i++)
            if (!mesh.Advance(i * delta, retrySecant: true, retryChord: true, chordPerturbation: shift,
                maxCuts: 8, forceScale: 60)) break;
        Assert.Equal(NewtonStatus.SearchFailed, mesh.Attempts[^1].Result);
        Assert.Equal(cmod ? .01458447265625 : .014203125, mesh.Factor, 13);
        var states = mesh.States.ToArray();
        var u = mesh.Displacements.ToArray();
        var secant = mesh.BoundarySecant();
        var path = mesh.CreateBoundaryArc(1, 1, 60, areaWeighted: true);
        var failed = path.Advance(delta, delta, 8, 30, 1e-9);
        Assert.Equal(NewtonStatus.SearchFailed, failed.Status);
        Assert.True(mesh.Displacements.SequenceEqual(u));
        Assert.True(mesh.States.SequenceEqual(states));

        // Два диагностических старта, без автоматического выбора ветви.
        var symmetric = new double[path.U.Length];
        for (int d = 0; d < shift.Length; d += 2)
            if (!bc.ContainsKey(d)) symmetric[mesh.PathCoordinate(d)] = -.1 * Math.Sign(xs[d/2] - 30);
        foreach (double radius in new[] { delta, delta / 2, delta / 4 })
        {
            foreach (var seed in new double[]?[] { null, secant })
            {
                var cycle = path.ProbeBoundary(radius, seed, () => Activity(mesh));
                Assert.Equal(NewtonStatus.SearchFailed, cycle.Status);
                Assert.Equal(5, cycle.RedirectPeriod);
                Assert.Equal(6, cycle.Redirects);
                Assert.Equal(0, cycle.Probes);
                Assert.True(cycle.DirectionError > 1);
            }
            Assert.NotEqual(NewtonStatus.Converged, path.ProbeBoundary(radius, secant).Status);
            var probe = path.ProbeBoundary(radius, secant, shift: symmetric);
            CheckProbe(probe);
            Assert.True(probe.DirectionCosine > .999);
            Assert.True(mesh.TrialDisplacements[right] - mesh.TrialDisplacements[left] > u[right] - u[left]);
            Assert.True(mesh.Displacements.SequenceEqual(u));
            Assert.True(mesh.States.SequenceEqual(states));
        }

        var step = cmod ? path.AdvanceShifted(delta, symmetric, 60, 1e-9)
                        : path.Advance(4 * delta, 4 * delta, 0, 60, 1e-9);
        output.WriteLine($"{step}");
        Assert.Equal(NewtonStatus.Converged, step.Status);
        double force = bc.Where(z => z.Value == 1).Sum(z => mesh.InternalForces[z.Key]);
        Assert.InRange(force, 45, 45.2);
        Assert.True(mesh.BoundaryFactor > u[bc.First(z => z.Value == 1).Key]);
        Assert.True(mesh.Displacements[right] - mesh.Displacements[left] > u[right] - u[left]);
    }
    private static byte[] Activity(PlaneStrainMesh<Point> mesh)
    {
        var mask = new byte[mesh.States.Length];
        for (int i = 0; i < mask.Length; i++)
        {
            var a = mesh.States[i].History;
            var b = mesh.TrialStates[i].History;
            mask[i] = (byte)((b.Plasticity.Kp > a.Plasticity.Kp ? 1 : 0) |
                (b.Tension.K > a.Tension.K ? 2 : 0) | (b.Compression.K > a.Compression.K ? 4 : 0) |
                (b.Tension.Omega > a.Tension.Omega ? 8 : 0) | (b.Compression.Omega > a.Compression.Omega ? 16 : 0));
        }
        return mask;
    }

    private static void CheckProbe(PathStep step)
    {
        Assert.Equal(NewtonStatus.Converged, step.Status);
        Assert.True(step.ForceError < 1e-9 && step.ConstraintError < 1e-9 && step.ChordError < 1e-9);
        Assert.True(step.DirectionCosine >= .8);
    }

    [Theory]
    [InlineData(10, false, 51)]
    [InlineData(10, true, 45)]
    [InlineData(10, true, 46)]
    [InlineData(2.5, false, 43)]
    [InlineData(2.5, true, 48)]
    public void OneSidedBoundaryPredictor(double dx, bool cmod, int index)
    {
        const double delta = .000125;
        var xs = new List<double>();
        var (mesh, bc, _, _) = Panel(dx, 5, new Band(dx, 5, dx == 2.5), cmod, xs);
        var shift = new double[mesh.Displacements.Length];
        for (int d = 0; d < shift.Length; d += 2) if (!bc.ContainsKey(d)) shift[d] = .1;
        for (int i = 1; i <= index; i++)
            Assert.True(mesh.Advance(i * delta, retrySecant: true, retryChord: true,
                chordPerturbation: shift, maxCuts: 8, forceScale: 60));
        var states = mesh.States.ToArray();
        var u = mesh.Displacements.ToArray();
        var secant = mesh.BoundarySecant();
        var path = mesh.CreateBoundaryArc(1, 1, 60, areaWeighted: true);
        double previousError = double.PositiveInfinity;
        foreach (double radius in new[] { delta, delta / 2, delta / 4 })
        {
            var standard = path.ProbeBoundary(radius);
            var chord = path.ProbeBoundary(radius, secant);
            var side = path.ProbeBoundary(radius, activity: () => Activity(mesh));
            CheckProbe(standard);
            CheckProbe(chord);
            CheckProbe(side);
            Assert.Equal(index == 48 ? 2 : 1, side.Redirects);
            Assert.True(side.DirectionError < 5e-5);
            Assert.True(side.PredictorForceError < Math.Min(standard.PredictorForceError, chord.PredictorForceError));
            Assert.True(side.PredictorForceError < .4 * previousError);
            previousError = side.PredictorForceError;
        }
        CheckProbe(path.ProbeBoundary(delta / 256, activity: () => Activity(mesh)));
        if (index == 48)
        {
            // Даже после согласования стороны два старта на одной сфере дают разные поля.
            var plus = Branch(.5);
            var minus = Branch(-.5);
            Assert.True(Math.Abs(plus.F - minus.F) > .001);
            Assert.True(plus.W.Zip(minus.W, (a, b) => Math.Abs(a - b)).Max() > .01);
        }
        Assert.True(mesh.States.SequenceEqual(states));
        Assert.True(mesh.Displacements.SequenceEqual(u));

        (double F, double[] W) Branch(double sign)
        {
            var symmetric = new double[path.U.Length];
            for (int d = 0; d < shift.Length; d += 2)
                if (shift[d] != 0) symmetric[mesh.PathCoordinate(d)] = sign * Math.Sign(xs[d/2] - 30);
            CheckProbe(path.ProbeBoundary(delta, activity: () => Activity(mesh), shift: symmetric));
            return (bc.Where(z => z.Value == 1).Sum(z => mesh.TrialForces[z.Key]),
                mesh.TrialStates.ToArray().Select(p => p.History.Tension.Omega).ToArray());
        }
    }

    [Theory]
    [InlineData(false, 46, 4, 57.366355)]
    [InlineData(true, 50, 4, 57.357088)]
    [InlineData(true, 50, 2, 57.291094)]
    [InlineData(false, 0, 4, 44.322757)]
    [InlineData(true, 0, 4, 44.294380)]
    [InlineData(false, 0, 1, 41.471758)]
    public void ContinueAfterActivityCycle(bool cmod, int index, int divisor, double expectedForce)
    {
        const double delta = .000125;
        bool quarterFailure = index == 0;
        double radius = delta / divisor;
        var (mesh, bc, left, right, path, secant, modes) = CycleBase(cmod, index);
        var mode = modes["S+"]!;

        var states = mesh.States.ToArray();
        var u = mesh.Displacements.ToArray();
        var orientation = path.BoundaryChord();
        foreach (double epsilon in new[] { 1e-10, 1e-9, 1e-8, radius * 1e-4 })
        {
            var cycle = path.AdvanceBoundary(radius, secant, () => Activity(mesh), epsilon);
            Assert.Equal(NewtonStatus.SearchFailed, cycle.Status);
            Assert.Equal(quarterFailure ? 5 : 3, cycle.RedirectPeriod);
            Assert.Equal(0, cycle.Probes);
        }
        Assert.NotEqual(NewtonStatus.Converged, path.ContinueBoundary(radius, secant, new double[mode.Length], out _).Status);
        Assert.True(mesh.States.SequenceEqual(states));
        Assert.True(mesh.Displacements.SequenceEqual(u));
        Assert.Equal(orientation, path.BoundaryChord());

        for (int h = 1; h <= 16; h++)
        {
            double opening = mesh.Displacements[right] - mesh.Displacements[left];
            var step = path.ContinueBoundary(radius, secant, mode, out int attempt);
            CheckProbe(step);
            Assert.Equal(radius, step.Size);
            Assert.Equal(0, step.Cuts);
            Assert.Equal(path.Lambda, mesh.BoundaryFactor);
            Assert.True(mesh.Displacements[right] - mesh.Displacements[left] > opening);
            int expected = h == 1 ? (quarterFailure && divisor > 1 ? 3 : 2)
                : h == 2 && index == 50 && divisor == 2 ? 2 : 1;
            Assert.Equal(expected, attempt);
            secant = path.BoundaryChord();
        }
        double force = bc.Where(z => z.Value == 1).Sum(z => mesh.InternalForces[z.Key]);
        Assert.InRange(Math.Abs(force - expectedForce), 0, 1e-5);
    }

    private static (PlaneStrainMesh<Point>, Dictionary<int, double>, int, int,
        EquilibriumPath, double[], Dictionary<string, double[]?>) CycleBase(bool cmod, int index)
    {
        const double delta = .000125;
        bool quarterFailure = index == 0;
        double dx = quarterFailure ? 10 : 2.5;
        var xs = new List<double>();
        var (mesh, bc, left, right) = Panel(dx, 5, new Band(dx, 5, !quarterFailure), cmod, xs);
        var shift = new double[mesh.Displacements.Length];
        for (int d = 0; d < shift.Length; d += 2) if (!bc.ContainsKey(d)) shift[d] = .1;
        for (int i = 1; i <= (quarterFailure ? 480 : index); i++)
            if (!mesh.Advance(i * (quarterFailure ? delta / 4 : delta), retrySecant: true,
                retryChord: true, chordPerturbation: shift, maxCuts: 8, forceScale: 60)) break;
        Assert.Equal(quarterFailure ? (cmod ? .01458447265625 : .014203125) : index * delta, mesh.Factor, 13);
        var secant = mesh.BoundarySecant();
        var path = mesh.CreateBoundaryArc(1, 1, 60, areaWeighted: true);
        var modes = new Dictionary<string, double[]?> { ["0"] = null };
        foreach (string name in new[] { "S+", "S-", "L+", "L-", "T+", "T-" })
        {
            var mode = new double[path.U.Length];
            for (int d = 0; d < shift.Length; d += 2)
            {
                if (shift[d] == 0) continue;
                double x = xs[d / 2] - 30;
                double shape = name[0] switch { 'S' => Math.Sign(x), 'L' => x / 30, _ => 1 };
                mode[mesh.PathCoordinate(d)] = (name[1] == '+' ? .1 : -.1) * shape;
            }
            modes.Add(name, mode);
        }
        return (mesh, bc, left, right, path, secant, modes);
    }

    private readonly record struct Candidate(PathStep Step, Point[] States, double[] U);

    private static (Dictionary<string, Candidate> Hits, string Pick) Alternatives(
        PlaneStrainMesh<Point> mesh, EquilibriumPath path, double[] secant,
        Dictionary<string, double[]?> modes, double radius)
    {
        var states = mesh.States.ToArray();
        var u = mesh.Displacements.ToArray();
        var chord = path.BoundaryChord();
        var hits = new Dictionary<string, Candidate>();
        foreach (var (name, shift) in modes)
        {
            var step = path.ProbeBoundary(radius, secant, shift: shift);
            Assert.True(mesh.States.SequenceEqual(states));
            Assert.True(mesh.Displacements.SequenceEqual(u));
            Assert.Equal(chord, path.BoundaryChord());
            if (step.Status != NewtonStatus.Converged) continue;
            CheckProbe(step);
            hits.Add(name, new(step, mesh.TrialStates.ToArray(), mesh.TrialDisplacements.ToArray()));
        }

        // Сравниваем с несмещённой секущей. При точном равенстве приоритет у первого старта.
        Assert.NotEmpty(hits);
        string pick = hits.Keys.MaxBy(key => hits[key].Step.DirectionCosine)!;
        return (hits, pick);
    }

    private static double[] Accept(PlaneStrainMesh<Point> mesh, EquilibriumPath path,
        double[] secant, double radius, double[]? shift, Candidate best)
    {
        // Последняя проба могла дать другое решение. Повторяем только выбранный старт.
        var accepted = path.AdvanceBoundary(radius, secant, shift: shift);
        Assert.Equal(best.Step, accepted);
        Assert.True(mesh.States.SequenceEqual(best.States));
        Assert.True(mesh.Displacements.SequenceEqual(best.U));
        return path.BoundaryChord();
    }

    [Theory]
    [InlineData(false, 0, 1, 8, 43.36399)]
    [InlineData(true, 0, 1, 8, 43.33233)]
    [InlineData(false, 46, 8, 13, 57.158706)]
    [InlineData(true, 50, 1, 8, 57.28467)]
    public void CompareBeforeCommit(bool cmod, int index, int divisor, int count, double expectedForce)
    {
        var (mesh, bc, _, _, path, secant, modes) = CycleBase(cmod, index);
        double radius = .000125 / divisor;
        for (int h = 1; h <= count; h++)
        {
            var (hits, pick) = Alternatives(mesh, path, secant, modes, radius);
            var best = hits[pick];
            double Gap(string a, string b) => hits[a].States.Zip(hits[b].States,
                (x, y) => Math.Abs(x.History.Tension.Omega - y.History.Tension.Omega)).Max();
            if (index == 0 && h == 1)
            {
                Assert.Equal("L-", pick);
                Assert.InRange(Gap("S+", pick), .004, .005);
            }
            if (index == 50 && h == 1) Assert.True(Gap("S+", "S-") < 1e-9);
            if (index == 46 && h == 13)
            {
                Assert.Equal(7, hits.Count);
                Assert.InRange(Gap("S+", "S-"), 8e-5, 1e-4);
                Assert.True(Gap(pick, "S-") < 1e-7);
                Assert.True(best.Step.DirectionCosine > hits["0"].Step.DirectionCosine + 1e-7);
            }

            secant = Accept(mesh, path, secant, radius, modes[pick], best);
        }
        double force = bc.Where(z => z.Value == 1).Sum(z => mesh.InternalForces[z.Key]);
        Assert.InRange(Math.Abs(force - expectedForce), 0, 1e-5);
    }

    [Theory]
    [InlineData(8, 13, false)]
    [InlineData(16, 26, true)]
    [InlineData(8, 20, true)]
    public void FullStepAgainstTwoHalves(int divisor, int count, bool cosineMatches)
    {
        var (mesh, _, _, _, path, secant, modes) = CycleBase(false, 46);
        double radius = .000125 / divisor;
        void AdvanceBest(double r)
        {
            var (hits, pick) = Alternatives(mesh, path, secant, modes, r);
            secant = Accept(mesh, path, secant, r, modes[pick], hits[pick]);
        }

        for (int i = 1; i < count; i++) AdvanceBest(radius);
        // Полную пробу не фиксируем. Две половины начинаются с той же принятой истории.
        var (full, smooth) = Alternatives(mesh, path, secant, modes, radius);
        AdvanceBest(radius / 2);
        AdvanceBest(radius / 2);
        var reference = mesh.States.ToArray();
        double Gap(string key, Func<Cdpm2DamageState, double> field) =>
            full[key].States.Zip(reference, (a, b) => Math.Abs(field(a.History) - field(b.History))).Max();
        double Damage(string key) => Gap(key, a => a.Tension.Omega);

        string nearest = full.Keys.MinBy(Damage)!;
        Assert.InRange(Damage(nearest), 2e-7, 1.3e-6);
        Assert.Equal(cosineMatches, Damage(smooth) < 1.3e-6);
        Assert.True(Gap(nearest, a => a.Plasticity.Kp) < 3e-4);
        Assert.True(Gap(nearest, a => a.Tension.K) < 3e-10);
        Assert.True(Gap(nearest, a => a.Plasticity.Plastic.Xx) < 6e-10);
        Assert.All(full.Keys, key => Assert.Equal(0d, Gap(key, a => a.Compression.Omega)));

        // Наиболее заметное расхождение альтернативы локализовано в верхнем ряду Q4.
        string far = full.Keys.MaxBy(Damage)!;
        Assert.InRange(Damage(far), 8e-5, .002);
        Assert.True(Gap(far, a => a.Plasticity.Kp) > .008);
        int point = Enumerable.Range(0, reference.Length).MaxBy(i =>
            Math.Abs(full[far].States[i].History.Tension.Omega - reference[i].History.Tension.Omega));
        Assert.Equal(138, point / 4);
    }

    [Theory]
    [InlineData(false, 81, 82)]
    [InlineData(true, 0, 0)]
    public void U46DamageOnsetDependsOnPrefix(bool coarse, int first459, int first458)
    {
        var (mesh, _, _, _, path, secant, modes) = CycleBase(false, 46);
        const double radius = .000125 / 32;
        // Одна координата дуги в единицах Δ/32. Крупный префикс заканчивается до роста ωt.
        int prefix = coarse ? 48 : 0;
        for (int i = 0; i < prefix; i += 4)
        {
            var (hits, pick) = Alternatives(mesh, path, secant, modes, 4 * radius);
            secant = Accept(mesh, path, secant, 4 * radius, modes[pick], hits[pick]);
        }

        foreach (int ip in new[] { 458, 459, 558, 559 })
            Assert.Equal(0d, mesh.States[ip].History.Tension.Omega);

        for (int i = prefix + 1; i <= 88; i++)
        {
            // На обоих путях сначала пробуем хорду, затем моды в порядке CycleBase.
            var step = path.AdvanceBoundary(radius, secant);
            foreach (var shift in modes.Values)
            {
                if (step.Status == NewtonStatus.Converged) break;
                if (shift != null) step = path.AdvanceBoundary(radius, secant, shift: shift);
            }
            CheckProbe(step);
            secant = path.BoundaryChord();
            Assert.Equal(i >= 53, mesh.States[558].History.Tension.Omega > 0);
            Assert.Equal(i >= 53, mesh.States[559].History.Tension.Omega > 0);
            Assert.Equal(first459 > 0 && i >= first459, mesh.States[459].History.Tension.Omega > 0);
            Assert.Equal(first458 > 0 && i >= first458, mesh.States[458].History.Tension.Omega > 0);
        }
    }
}
