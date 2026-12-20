using CSfea.Sparse;

namespace CSfea.Core;

/// <summary>Треугольник грунта. Коэффициенты в Н/м³ и Н/м. Plate отмечает общую с плитой область.</summary>
public sealed record SoilTriangle(int A, int B, int C, double C1, double C2, bool Plate);

/// <summary>Перемещения вниз положительны. Реакция — узловая сила сопротивления основания в Н.</summary>
public sealed record PasternakSolution(double[] Settlement, double[] Reaction, double[] ContactArea,
    double InsideForce, double OutsideForce, double Load, double RelativeResidual);

/// <summary>Линейная двусторонняя модель Пастернака. Общие перемещения грунта и горизонтальной плиты.
/// Внешняя граница свободна по потоку C₂·∂w/∂n, её удалённость проверяет вызывающий код.</summary>
public static class PasternakSolver
{
    static (double Area, double[,] K) Element(double[][] xy, SoilTriangle e)
    {
        var a = xy[e.A]; var b = xy[e.B]; var c = xy[e.C];
        double area = .5 * Math.Abs((b[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (b[1] - a[1]));
        if (!(area > 0 && e.C1 > 0 && e.C2 >= 0 && double.IsFinite(area + e.C1 + e.C2)))
            throw new ArgumentException(nameof(e));
        double[] x = [b[1] - c[1], c[1] - a[1], a[1] - b[1]];
        double[] y = [c[0] - b[0], a[0] - c[0], b[0] - a[0]];
        var k = new double[3, 3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                k[i, j] = e.C1 * area * (i == j ? 2 : 1) / 12 + e.C2 * (x[i] * x[j] + y[i] * y[j]) / (4 * area);
        return (area, k);
    }

    /// <summary>Для жёсткого штампа section=null. Для симметричной упругой плиты используются
    /// изгибные степени свободы оболочек CSfea. Узловые силы направлены вниз.</summary>
    public static PasternakSolution Solve(double[][] xy, IReadOnlyList<SoilTriangle> soil,
        double[] forces, LinearLaminateResponse? section = null, double[]? freeSettlement = null)
    {
        int n = xy.Length;
        if (n == 0 || forces.Length != n || forces.Any(v => !double.IsFinite(v)) ||
            xy.Any(t => t.Length != 3 || t[2] != 0 || !double.IsFinite(t[0] + t[1])))
            throw new ArgumentException(nameof(xy));
        var shells = new List<StructuralShell>();
        var area = new double[n];
        var ground = new CooMatrix(n, n);
        foreach (var e in soil)
        {
            int[] nodes = [e.A, e.B, e.C];
            var (a, k) = Element(xy, e);
            ground.AddBlock(nodes, k);
            if (!e.Plate) continue;
            foreach (int node in nodes) area[node] += a / 3;
            if (section != null) shells.Add(new(nodes, section));
        }
        if (area.Sum() <= 0) throw new ArgumentException(nameof(soil));
        var kSoil = ground.ToCsc();
        // Энергия основания ½(w−w₀)ᵀK(w−w₀). Перемещение свободного грунта не является
        // дополнительной силой в балансе нагрузок на данную плоскость.
        freeSettlement ??= new double[n];
        if (freeSettlement.Length != n || freeSettlement.Any(v => !double.IsFinite(v)))
            throw new ArgumentException(nameof(freeSettlement));
        var equivalent = kSoil.Multiply(freeSettlement);
        // Жёсткий штамп: точная кинематическая связь w = w0 + ix·Δx + iy·Δy.
        double x0 = xy.Where((_, i) => area[i] > 0).Average(t => t[0]);
        double y0 = xy.Where((_, i) => area[i] > 0).Average(t => t[1]);
        int count = section == null ? 3 : 0;
        var map = new (int D, double V)[n][];
        for (int i = 0; i < n; i++)
        {
            if (area[i] > 0 && section == null) map[i] = [(0, 1), (1, xy[i][0] - x0), (2, xy[i][1] - y0)];
            else { map[i] = [(count, 1)]; count += area[i] > 0 ? 3 : 1; }
        }
        var matrix = new CooMatrix(count, count);
        var rhs = new double[count];
        for (int i = 0; i < n; i++)
            foreach (var (di, vi) in map[i])
            {
                rhs[di] += (forces[i] + equivalent[i]) * vi;
                for (int k = kSoil.ColPtr[i]; k < kSoil.ColPtr[i + 1]; k++)
                    foreach (var (dj, vj) in map[kSoil.RowIdx[k]])
                        matrix.Add(di, dj, kSoil.Values[k] * vi * vj);
            }
        if (section != null)
        {
            var mesh = new StructuralMesh(xy, shells, null);
            for (int e = 0; e < shells.Count; e++)
            {
                var k = mesh.ElementK(e);
                var nodes = shells[e].Nodes;
                for (int i = 0; i < 9; i++)
                    for (int j = 0; j < 9; j++)
                        matrix.Add(map[nodes[i / 3]][0].D + i % 3, map[nodes[j / 3]][0].D + j % 3,
                            k[6 * (i / 3) + 2 + i % 3, 6 * (j / 3) + 2 + j % 3]);
            }
        }
        var system = matrix.ToCsc();
        var solver = new SupernodalCholeskySolver();
        solver.AnalyzePattern(system);
        solver.Factorize(system);
        if (!solver.LastFactorizationSpd) throw new InvalidOperationException(nameof(PasternakSolver));
        var u = solver.Solve(rhs);
        var w = map.Select(row => row.Sum(t => t.V * u[t.D])).ToArray();
        var relative = w.Zip(freeSettlement, (v, v0) => v - v0).ToArray();
        var reactions = kSoil.Multiply(relative);
        double inside = 0, outside = 0;
        foreach (var e in soil)
        {
            var (a, _) = Element(xy, e);
            double f = e.C1 * a * (relative[e.A] + relative[e.B] + relative[e.C]) / 3;
            if (e.Plate) inside += f; else outside += f;
        }
        double residual = system.Multiply(u).Zip(rhs, (v, f) => Math.Abs(v - f)).Max() / Math.Max(1, rhs.Max(Math.Abs));
        if (!double.IsFinite(residual + inside + outside)) throw new ArithmeticException(nameof(PasternakSolver));
        return new(w, reactions, area, inside, outside, forces.Sum(), residual);
    }
}
