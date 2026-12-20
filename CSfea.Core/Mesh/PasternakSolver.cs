using CSfea.Sparse;

namespace CSfea.Core;

/// <summary>Треугольник грунта. Коэффициенты в Н/м³ и Н/м. Plate отмечает общую с плитой область.</summary>
public sealed record SoilTriangle(int A, int B, int C, double C1, double C2, bool Plate);

/// <summary>Исключение при потере устойчивости контакта (опрокидывание плиты / выход равнодействующей за контур).</summary>
public sealed class PasternakOverturningException(string message) : InvalidOperationException(message);

/// <summary>Перемещения вниз положительны. Реакция — узловая сила сопротивления основания в Н.</summary>
public sealed record PasternakSolution(
    double[] Settlement,
    double[] Reaction,
    double[] ContactArea,
    double InsideForce,
    double OutsideForce,
    double Load,
    double RelativeResidual,
    double[]? PlateSettlement = null,
    double[]? ContactReaction = null,
    bool[]? InContact = null,
    int ContactIterations = 1,
    double LiftOffAreaRatio = 0,
    double MomentBalance = 0);

/// <summary>Модель Пастернака (двусторонняя или односторонняя с отрывом методом активных ограничений).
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

    sealed record StepState(double[] WSoil, double[] WPlate, double[] SoilReaction, double[] ContactReaction, double Residual);

    static bool HasNonCollinearSupport(double[][] xy, int[] plateNodes, bool[] active)
    {
        int count = 0;
        double sx = 0, sy = 0;
        foreach (int i in plateNodes)
        {
            if (!active[i]) continue;
            sx += xy[i][0]; sy += xy[i][1]; count++;
        }
        if (count < 3) return false;
        double mx = sx / count, my = sy / count;
        double xx = 0, yy = 0, xySum = 0;
        foreach (int i in plateNodes)
        {
            if (!active[i]) continue;
            double dx = xy[i][0] - mx, dy = xy[i][1] - my;
            xx += dx * dx; yy += dy * dy; xySum += dx * dy;
        }
        double trace = xx + yy;
        return trace > 1e-18 && (xx * yy - xySum * xySum) > 1e-12 * trace * trace;
    }

    static string MaskKey(int[] plateNodes, bool[] active)
    {
        var chars = new char[plateNodes.Length];
        for (int k = 0; k < plateNodes.Length; k++)
            chars[k] = active[plateNodes[k]] ? '1' : '0';
        return new string(chars);
    }

    /// <summary>Для жёсткого штампа section=null. Для симметричной упругой плиты используются
    /// изгибные степени свободы оболочек CSfea. Узловые силы направлены вниз.
    /// При allowLiftOff=true выполняется односторонний контакт Синьорини с сохранением работы грунта под отрывом.</summary>
    public static PasternakSolution Solve(
        double[][] xy,
        IReadOnlyList<SoilTriangle> soil,
        double[] forces,
        LinearLaminateResponse? section = null,
        double[]? freeSettlement = null,
        double[]? soilForces = null,
        bool allowLiftOff = false,
        int maxContactIterations = 60)
    {
        int n = xy.Length;
        if (n == 0 || forces.Length != n || forces.Any(v => !double.IsFinite(v)) ||
            xy.Any(t => t.Length != 3 || t[2] != 0 || !double.IsFinite(t[0] + t[1])))
            throw new ArgumentException(nameof(xy));
        if (soilForces != null && (soilForces.Length != n || soilForces.Any(v => !double.IsFinite(v))))
            throw new ArgumentException(nameof(soilForces));
        if (maxContactIterations < 1)
            throw new ArgumentException(nameof(maxContactIterations));

        var shells = new List<StructuralShell>();
        var area = new double[n];
        var elemAreas = new double[soil.Count];
        var ground = new CooMatrix(n, n);
        for (int ei = 0; ei < soil.Count; ei++)
        {
            var e = soil[ei];
            int[] nodes = [e.A, e.B, e.C];
            var (a, k) = Element(xy, e);
            elemAreas[ei] = a;
            ground.AddBlock(nodes, k);
            if (!e.Plate) continue;
            foreach (int node in nodes) area[node] += a / 3;
            if (section != null) shells.Add(new(nodes, section));
        }

        double totalPlateArea = area.Sum();
        if (totalPlateArea <= 0) throw new ArgumentException(nameof(soil));
        var plateNodes = Enumerable.Range(0, n).Where(i => area[i] > 0).ToArray();
        var kSoil = ground.ToCsc();

        // Разделяем силы, приложенные непосредственно к плите, и силы на поверхность грунта.
        var plateF = new double[n];
        var soilF = new double[n];
        for (int i = 0; i < n; i++)
        {
            if (area[i] > 0)
            {
                plateF[i] = forces[i];
                soilF[i] = soilForces != null ? soilForces[i] : 0;
            }
            else
            {
                plateF[i] = 0;
                soilF[i] = (soilForces != null ? soilForces[i] : 0) + forces[i];
            }
        }

        // Энергия основания ½(w−w₀)ᵀK(w−w₀). Перемещение свободного грунта не является
        // дополнительной силой в балансе нагрузок на данную плоскость.
        freeSettlement ??= new double[n];
        if (freeSettlement.Length != n || freeSettlement.Any(v => !double.IsFinite(v)))
            throw new ArgumentException(nameof(freeSettlement));
        var equivalent = kSoil.Multiply(freeSettlement);

        // Кэшируем изгибные матрицы жёсткости оболочек 9×9 один раз до цикла контакта.
        double[][,]? shellK = null;
        if (section != null)
        {
            var mesh = new StructuralMesh(xy, shells, null);
            shellK = new double[shells.Count][,];
            for (int e = 0; e < shells.Count; e++)
            {
                var kFull = mesh.ElementK(e);
                var kBend = new double[9, 9];
                for (int i = 0; i < 9; i++)
                    for (int j = 0; j < 9; j++)
                        kBend[i, j] = kFull[6 * (i / 3) + 2 + i % 3, 6 * (j / 3) + 2 + j % 3];
                shellK[e] = kBend;
            }
        }

        double x0 = plateNodes.Sum(i => xy[i][0] * area[i]) / totalPlateArea;
        double y0 = plateNodes.Sum(i => xy[i][1] * area[i]) / totalPlateArea;

        StepState? TrySolve(bool[] active)
        {
            if (allowLiftOff && !HasNonCollinearSupport(xy, plateNodes, active))
                return null;

            var soilMap = new (int D, double V)[n][];
            var plateMap = new (int D, double V)[n][];
            int[]? plateDof = section != null ? new int[n] : null;
            int count = section == null ? 3 : 0;

            for (int i = 0; i < n; i++)
            {
                if (area[i] > 0)
                {
                    if (section == null)
                    {
                        var rigid = new (int D, double V)[] { (0, 1), (1, xy[i][0] - x0), (2, xy[i][1] - y0) };
                        plateMap[i] = rigid;
                        soilMap[i] = active[i] ? rigid : [(count++, 1)];
                    }
                    else
                    {
                        int d = count;
                        plateDof![i] = d;
                        count += 3;
                        plateMap[i] = [(d, 1)];
                        soilMap[i] = active[i] ? [(d, 1)] : [(count++, 1)];
                    }
                }
                else
                {
                    if (plateDof != null) plateDof[i] = -1;
                    plateMap[i] = [];
                    soilMap[i] = [(count++, 1)];
                }
            }

            var matrix = new CooMatrix(count, count);
            var rhs = new double[count];
            for (int i = 0; i < n; i++)
            {
                foreach (var (di, vi) in plateMap[i])
                    rhs[di] += plateF[i] * vi;
                foreach (var (di, vi) in soilMap[i])
                {
                    rhs[di] += (soilF[i] + equivalent[i]) * vi;
                    for (int k = kSoil.ColPtr[i]; k < kSoil.ColPtr[i + 1]; k++)
                        foreach (var (dj, vj) in soilMap[kSoil.RowIdx[k]])
                            matrix.Add(di, dj, kSoil.Values[k] * vi * vj);
                }
            }

            if (section != null)
            {
                for (int e = 0; e < shells.Count; e++)
                {
                    var kBend = shellK![e];
                    var nodes = shells[e].Nodes;
                    for (int i = 0; i < 9; i++)
                        for (int j = 0; j < 9; j++)
                            matrix.Add(plateDof![nodes[i / 3]] + i % 3, plateDof[nodes[j / 3]] + j % 3, kBend[i, j]);
                }
            }

            var system = matrix.ToCsc();
            var solver = new SupernodalCholeskySolver();
            solver.AnalyzePattern(system);
            solver.Factorize(system);
            if (!solver.LastFactorizationSpd) return null;

            var u = solver.Solve(rhs);
            if (u.Any(v => !double.IsFinite(v))) return null;

            var wSoil = new double[n];
            var wPlate = new double[n];
            for (int i = 0; i < n; i++)
            {
                double ws = 0;
                foreach (var (d, v) in soilMap[i]) ws += v * u[d];
                wSoil[i] = ws;
                if (area[i] > 0)
                {
                    double wp = 0;
                    foreach (var (d, v) in plateMap[i]) wp += v * u[d];
                    wPlate[i] = wp;
                }
                else wPlate[i] = ws;
            }

            var relative = new double[n];
            for (int i = 0; i < n; i++) relative[i] = wSoil[i] - freeSettlement[i];
            var soilReaction = kSoil.Multiply(relative);
            var contactReaction = new double[n];
            for (int i = 0; i < n; i++)
                contactReaction[i] = area[i] > 0 && active[i] ? soilReaction[i] - soilF[i] : 0;

            double maxRhs = 1;
            for (int i = 0; i < count; i++) maxRhs = Math.Max(maxRhs, Math.Abs(rhs[i]));
            var au = system.Multiply(u);
            double maxDiff = 0;
            for (int i = 0; i < count; i++) maxDiff = Math.Max(maxDiff, Math.Abs(au[i] - rhs[i]));
            double residual = maxDiff / maxRhs;
            return new StepState(wSoil, wPlate, soilReaction, contactReaction, residual);
        }

        var active = new bool[n];
        foreach (int i in plateNodes) active[i] = true;

        var current = TrySolve(active) ?? throw new InvalidOperationException(nameof(PasternakSolver));
        int contactIterations = 1;

        if (allowLiftOff)
        {
            var visited = new HashSet<string> { MaskKey(plateNodes, active) };
            double totalPlateLoad = Math.Max(1.0, plateNodes.Sum(i => Math.Abs(plateF[i])));
            double avgNodeLoad = totalPlateLoad / plateNodes.Length;

            for (int iter = 1; iter <= maxContactIterations; iter++)
            {
                double maxW = Math.Max(1e-6, current.WSoil.Max(Math.Abs));
                double epsR = 1e-7 * Math.Max(1.0, avgNodeLoad);
                double epsW = 1e-9 * Math.Max(1.0, maxW);

                var tensile = new List<(int Node, double Severity)>();
                var penetrating = new List<(int Node, double Severity)>();
                foreach (int i in plateNodes)
                {
                    if (active[i] && current.ContactReaction[i] < -epsR)
                        tensile.Add((i, -current.ContactReaction[i] / epsR));
                    else if (!active[i] && current.WPlate[i] > current.WSoil[i] + epsW)
                        penetrating.Add((i, (current.WPlate[i] - current.WSoil[i]) / epsW));
                }

                if (tensile.Count == 0 && penetrating.Count == 0)
                    break;

                if (iter == maxContactIterations)
                    break;

                StepState? accepted = null;
                bool[]? acceptedMask = null;

                // 1) Пакетный шаг: переключаем все нарушающие узлы сразу.
                var batch = (bool[])active.Clone();
                foreach (var (node, _) in tensile) batch[node] = false;
                foreach (var (node, _) in penetrating) batch[node] = true;
                string batchKey = MaskKey(plateNodes, batch);
                if (!visited.Contains(batchKey))
                {
                    var trial = TrySolve(batch);
                    if (trial != null)
                    {
                        visited.Add(batchKey);
                        accepted = trial;
                        acceptedMask = batch;
                    }
                }

                // 2) Полушаг при потере SPD/цикле на пакетном шаге: отключаем половину самых растянутых узлов.
                if (accepted == null && tensile.Count > 1)
                {
                    var half = (bool[])active.Clone();
                    foreach (var (node, _) in penetrating) half[node] = true;
                    var ordered = tensile.OrderByDescending(t => t.Severity).ToList();
                    int dropCount = Math.Max(1, ordered.Count / 2);
                    for (int k = 0; k < dropCount; k++) half[ordered[k].Node] = false;
                    string halfKey = MaskKey(plateNodes, half);
                    if (!visited.Contains(halfKey))
                    {
                        var trial = TrySolve(half);
                        if (trial != null)
                        {
                            visited.Add(halfKey);
                            accepted = trial;
                            acceptedMask = half;
                        }
                    }
                }

                // 3) Поштучное переключение наиболее нарушающего узла (гарантия отсутствия цикла и диагностика опрокидывания).
                if (accepted == null)
                {
                    var candidates = tensile.Select(t => (t.Node, NewState: false, t.Severity))
                        .Concat(penetrating.Select(t => (t.Node, NewState: true, t.Severity)))
                        .OrderByDescending(t => t.Severity);
                    foreach (var (node, newState, _) in candidates)
                    {
                        var single = (bool[])active.Clone();
                        single[node] = newState;
                        string key = MaskKey(plateNodes, single);
                        if (visited.Contains(key)) continue;
                        var trial = TrySolve(single);
                        if (trial != null)
                        {
                            visited.Add(key);
                            accepted = trial;
                            acceptedMask = single;
                            break;
                        }
                    }
                }

                if (accepted == null || acceptedMask == null)
                    throw new PasternakOverturningException("GroundCalcOverturning");

                current = accepted;
                active = acceptedMask;
                contactIterations++;
            }

            // Финальная проверка: если после выхода остались растянутые узлы и опоры вырождены (опрокидывание)
            double finalEpsR = 1e-5 * Math.Max(1.0, avgNodeLoad);
            if (plateNodes.Any(i => active[i] && current.ContactReaction[i] < -finalEpsR))
                throw new PasternakOverturningException("GroundCalcOverturning");
        }

        double inside = 0, outside = 0;
        for (int ei = 0; ei < soil.Count; ei++)
        {
            var e = soil[ei];
            double f = e.C1 * elemAreas[ei] * (
                (current.WSoil[e.A] - freeSettlement[e.A]) +
                (current.WSoil[e.B] - freeSettlement[e.B]) +
                (current.WSoil[e.C] - freeSettlement[e.C])) / 3;
            if (e.Plate) inside += f; else outside += f;
        }

        double totalLoad = plateF.Sum() + soilF.Sum();
        double liftOffArea = plateNodes.Where(i => !active[i]).Sum(i => area[i]);
        double liftOffRatio = liftOffArea / totalPlateArea;

        double plateLoadSum = plateNodes.Sum(i => plateF[i]);
        double mxApplied = plateNodes.Sum(i => (xy[i][1] - y0) * plateF[i]);
        double myApplied = plateNodes.Sum(i => (xy[i][0] - x0) * plateF[i]);
        double mxContact = plateNodes.Sum(i => (xy[i][1] - y0) * current.ContactReaction[i]);
        double myContact = plateNodes.Sum(i => (xy[i][0] - x0) * current.ContactReaction[i]);
        double charLength = Math.Sqrt(totalPlateArea);
        double momentScale = Math.Max(1.0, Math.Abs(plateLoadSum) * charLength);
        double momentBalance = Math.Max(Math.Abs(mxContact - mxApplied), Math.Abs(myContact - myApplied)) / momentScale;

        if (!double.IsFinite(current.Residual + inside + outside + momentBalance))
            throw new ArithmeticException(nameof(PasternakSolver));

        var inContact = new bool[n];
        for (int i = 0; i < n; i++) inContact[i] = area[i] <= 0 || active[i];

        return new PasternakSolution(
            current.WSoil,
            current.SoilReaction,
            area,
            inside,
            outside,
            totalLoad,
            current.Residual,
            current.WPlate,
            current.ContactReaction,
            inContact,
            contactIterations,
            liftOffRatio,
            momentBalance);
    }
}
