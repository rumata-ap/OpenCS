using CSfea.Core;
using CSfea.Materials;
using Xunit.Abstractions;

namespace CSfea.Tests;

public class Cdpm2BandTests(ITestOutputHelper output)
{
    private static readonly Cdpm2Plasticity Model = new(30000, .2, 30, 3);

    // Исследовательский адаптер для сетки одинаково ориентированных прямоугольников.
    // На первой пробе с повреждением D вычислена при фиксированной нормали.
    private readonly record struct Point(Cdpm2DamageState History, double Nx, double Ny, double H);

    private sealed class Band(double dx, double dy, bool mean = false) : IMaterial3D<Point>
    {
        public Point Initial => default;

        public MaterialTrial<Point> Evaluate(in Strain6 strain, in Point state, Span<double> tangent = default)
        {
            var point = state;
            if (point.H == 0)
            {
                double d = strain.Xx - strain.Yy, g = strain.Xy;
                double gap = Math.Sqrt(d * d + g * g);
                if (gap > 1e-14 && strain.Xx + strain.Yy + gap > 2 * strain.Zz)
                {
                    double angle = .5 * Math.Atan2(g, d);
                    double x = Math.Cos(angle), y = Math.Sin(angle);
                    point = new(default, x, y, mean ? Math.Sqrt(dx * dy) : dx * Math.Abs(x) + dy * Math.Abs(y));
                }
                else point = new(default, 0, 0, Math.Sqrt(dx * dy));
            }
            var law = new Cdpm2Damage(Model, .1, point.H, .0001);
            var r = law.Evaluate(strain, state.History, tangent);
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
    [InlineData(20, 10)]
    [InlineData(20, 10, true)]
    [InlineData(10, 20)]
    [InlineData(10, 20, true)]
    [InlineData(10, 5)]
    [InlineData(10, 5, true)]
    [InlineData(5, 10)]
    [InlineData(5, 10, true)]
    [InlineData(5, 2.5)]
    [InlineData(5, 2.5, true)]
    [InlineData(2.5, 5)]
    [InlineData(2.5, 5, true)]
    public void NotchedPanel(double dx, double dy, bool mean = false)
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
            ids.Add((x, y), id);
            if (x == 0 || x == 60) bc.Add(2 * id, x / 60);
            if (x == 0 && y == 0) bc.Add(2 * id + 1, 0);
            return id;
        }
        for (double y = 0; y < 40; y += dy)
            for (double x = 0; x < 60; x += dx)
                if (y >= 20 || x < 20 || x >= 40)
                    cells.Add([Node(x, y), Node(x + dx, y), Node(x + dx, y + dy), Node(x, y + dy)]);
        var mesh = new PlaneStrainMesh<Point>(new Band(dx, dy, mean), nodes.ToArray(), cells.ToArray(),
            new double[2 * nodes.Count], bc, threads: 2);
        output.WriteLine($"mean={mean}");
        double peak = 0, at = 0, last = 0, work = 0;
        for (int i = 1; i <= 160; i++)
        {
            if (!mesh.Advance(i * .000125, retrySecant: true, maxCuts: 0, forceScale: 60))
            {
                var failure = mesh.Attempts.Last();
                output.WriteLine(failure.ToString());
                Assert.Equal(NewtonStatus.SearchFailed, failure.Result);
                Assert.Equal((i - 1) * .000125, mesh.Factor);
                break;
            }
            double force = bc.Where(pair => pair.Value == 1).Sum(pair => mesh.InternalForces[pair.Key]);
            if (force > peak) (peak, at) = (force, mesh.Factor);
            work += .0000625 * (force + last);
            last = force;
            var points = mesh.States.ToArray();
            double max = points.Max(p => p.History.Tension.Omega);
            int count = points.Count(p => p.History.Tension.Omega > .5);
            if (i == 36)
            {
                Assert.InRange(force, 49, 52);
                Assert.InRange(work, .114, .121);
                Assert.InRange(max, .02, .2);
                Assert.Contains(points, p => p.H == 0);
                Assert.InRange(Math.Abs(force + bc.Where(b => b.Value == 0 && b.Key % 2 == 0)
                    .Sum(b => mesh.InternalForces[b.Key])), 0, 2e-6);
            }
            if (i == 36 || i % 20 == 0 || i <= 2)
                output.WriteLine($"{dx}x{dy} u={mesh.Factor:G5} F={force:G7} W={work:G7} max={max:G6} A50={count * dx * dy / 4} peak={peak:G7}@{at}");
        }
        output.WriteLine($"END {dx}x{dy} u={mesh.Factor} F={last} W={work} peak={peak}@{at}");
        Assert.True(mesh.LuSolves > 0);
        Assert.True(mesh.Steps >= 36);
        if (!mean && dx > dy && dx != 10)
        {
            Assert.Equal(.02, mesh.Factor);
            var damaged = mesh.States.ToArray().Count(p => p.History.Tension.Omega > .5);
            Assert.Equal(dx == 20 ? 400 : 200, damaged * dx * dy / 4);
            Assert.InRange(last, dx == 20 ? 16 : 35, dx == 20 ? 18 : 37);
        }
        if (!mean && dx > dy)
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
}
