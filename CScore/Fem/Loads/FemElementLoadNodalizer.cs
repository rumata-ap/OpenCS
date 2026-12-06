using CScore.Planar;

namespace CScore.Fem.Loads;

/// <summary>Узловое воздействие на узел сетки: силы и моменты в глобальных осях, Н и Н·м.</summary>
public sealed record FemNodalForce(string NodeTag, double Fx, double Fy, double Fz, double Mx, double My, double Mz);

/// <summary>
/// Перенос нагрузок на КЭ в согласованные узловые силы сетки. Пластина: равномерная — ∫Nᵢ dA, по узлам — ∫NᵢNⱼ dA,
/// сосредоточенная — Nᵢ в точке (моменты от неё не создаются). Стержень: равномерная и сосредоточенная — эрмитовы
/// функции (поперечная часть даёт концевые моменты), продольная — линейные.
/// </summary>
public static class FemElementLoadNodalizer
{
    /// <summary>
    /// Добавляет узловые силы нагрузки (с множителем <paramref name="factor"/>) в <paramref name="forces"/>.
    /// <paramref name="sink"/> — отдельный приёмник сил КЭ (например, стержня с шарнирами, которому нужны концевые силы
    /// самого КЭ); null у КЭ — общий <paramref name="forces"/>.
    /// </summary>
    public static void Accumulate(FemElementLoad load, FemLoadMeshContext mesh, double factor,
        Dictionary<string, double[]> forces, List<FemValidationDiagnostic> diagnostics,
        Func<FemElement, Dictionary<string, double[]>?>? sink = null)
    {
        var elements = FemLoadTargets.Resolve(load, mesh, diagnostics);
        if (load.LoadKind == FemElementLoadKinds.Line)
        {
            AccumulateLine(load, elements, mesh, factor, forces, diagnostics, sink);
            return;
        }
        var skipped = new List<string>();
        string? reason = null;
        foreach (var e in elements)
        {
            string? why = AccumulateElement(load, e, mesh, factor, sink?.Invoke(e) ?? forces);
            if (why == null) continue;
            skipped.Add(e.ElemTag);
            reason ??= why;
        }
        if (skipped.Count > 0)
            diagnostics.Add(new("element_load_skipped",
                $"Нагрузка {FemLoadTargets.Describe(load)}: пропущены КЭ {FemLoadTargets.Sample(skipped)} — {reason}.",
                true, skipped.ToArray()));
    }

    /// <summary>
    /// Погонная нагрузка [q] (Н/м) по ломаной в плане: участки по КЭ пластин (<see cref="FemLoadPlanPaths.Split"/>),
    /// на участке — ∫Nᵢ q ds Гауссом по 3 точкам (точно для линейных функций формы на прямом участке). Участки вне КЭ
    /// (отверстия, за плитой) не нагружают — замечание с длиной.
    /// </summary>
    static void AccumulateLine(FemElementLoad load, IReadOnlyList<FemElement> elements, FemLoadMeshContext mesh, double factor,
        Dictionary<string, double[]> forces, List<FemValidationDiagnostic> diagnostics,
        Func<FemElement, Dictionary<string, double[]>?>? sink)
    {
        if (elements.Count == 0) return;
        if (load.Geometry.Count < 2 || load.Values.Count < 1)
        {
            diagnostics.Add(new("element_load_line_geometry",
                $"Нагрузка {FemLoadTargets.Describe(load)}: нужны ломаная (не меньше двух вершин) и значение q.", true));
            return;
        }
        var path = mesh.LinePath(load, elements);
        foreach (var piece in path.Pieces)
            AccumulateLinePiece(load, piece, mesh, factor, sink?.Invoke(piece.Element) ?? forces);
        if (path.LoadedLength < path.TotalLength - 1e-6)
            diagnostics.Add(new("element_load_line_outside",
                $"Нагрузка {FemLoadTargets.Describe(load)}: {path.TotalLength - path.LoadedLength:0.###} м из {path.TotalLength:0.###} м " +
                "ломаной вне пластин цели (отверстия, за контуром) — не нагружают.", false));
    }

    /// <summary>Узловые силы одного участка ломаной погонной нагрузки.</summary>
    internal static void AccumulateLinePiece(FemElementLoad load, FemLinePathPiece piece, FemLoadMeshContext mesh, double factor,
        Dictionary<string, double[]> forces)
    {
        if (mesh.Geometry(piece.Element) is not { } g || Direction(load, g, null) is not { } dir) return;
        double q = load.Values[0] * factor, len = (piece.B - piece.A).Length;
        double r = Math.Sqrt(0.6);
        foreach (var (t, w) in new[] { (-r, 5.0 / 9), (0.0, 8.0 / 9), (r, 5.0 / 9) })
        {
            var at = piece.A + (piece.B - piece.A) * ((1 + t) / 2);
            if (g.ShellShapeAt(at) is not { } n) continue;
            for (int k = 0; k < n.Length; k++) Add(forces, g.NodeTags[k], dir * (q * w * len / 2 * n[k]), PlanarVector3.Zero);
        }
    }

    /// <summary>Собственный вес всей сетки с коэффициентом (вниз по −Z): пластины γ·h, стержни γ·A.</summary>
    public static void AccumulateSelfWeight(double coefficient, IEnumerable<FemElement> elements, FemLoadMeshContext mesh,
        Dictionary<string, double[]> forces, List<FemValidationDiagnostic> diagnostics,
        Func<FemElement, Dictionary<string, double[]>?>? sink = null)
    {
        var skipped = new List<string>();
        foreach (var e in elements)
        {
            var g = mesh.Geometry(e);
            double? q = g == null ? null : SelfWeightIntensity(e, g, mesh.SelfWeight);
            if (q is not { } value)
            {
                // КЭ без жёсткости (стержневой аналог) веса не несёт и в модель не входит — не пропуск.
                if (mesh.SelfWeight is not IFemElementStiffnessSource { } p || !p.IsWithoutStiffness(e)) skipped.Add(e.ElemTag);
                continue;
            }
            Distribute(g!, new PlanarVector3(0, 0, -value * coefficient), sink?.Invoke(e) ?? forces);
        }
        if (skipped.Count > 0)
            diagnostics.Add(new("self_weight_skipped",
                $"Собственный вес не учтён у КЭ {FemLoadTargets.Sample(skipped)}: нет удельного веса, толщины или площади сечения.",
                false, skipped.ToArray()));
    }

    /// <summary>Интенсивность собственного веса КЭ: пластина γ·h (Па), стержень γ·A (Н/м); null — данных нет.</summary>
    public static double? SelfWeightIntensity(FemElement e, FemElementGeometry g, IFemSelfWeightSource? source)
    {
        if (source?.UnitWeight(e) is not { } gamma || gamma <= 0) return null;
        if (g.IsShell) return e.ThicknessM is { } h && h > 0 ? gamma * h : null;
        return source.BarArea(e) is { } a && a > 0 ? gamma * a : null;
    }

    /// <summary>Узловые силы одного КЭ; возвращает причину пропуска или null.</summary>
    static string? AccumulateElement(FemElementLoad load, FemElement e, FemLoadMeshContext mesh, double factor,
        Dictionary<string, double[]> forces)
    {
        var g = mesh.Geometry(e);
        if (g == null) return "нет узлов сетки";
        var v = load.Values;

        if (load.LoadKind == FemElementLoadKinds.SelfWeight)
        {
            if (v.Count < 1) return "нет коэффициента";
            if (SelfWeightIntensity(e, g, mesh.SelfWeight) is not { } q) return "нет удельного веса, толщины или площади";
            Distribute(g, new PlanarVector3(0, 0, -q * v[0] * factor), forces);
            return null;
        }

        if (Direction(load, g, mesh.BarRotationDeg(e)) is not { } dir) return g.IsBar && load.IsLocal
            ? "местные оси стержня импорта не прочитаны (дочитайте граничные условия)" : "неизвестное направление";

        switch (load.LoadKind)
        {
            case FemElementLoadKinds.Uniform:
                if (v.Count < 1) return "нет значения";
                Distribute(g, dir * (v[0] * factor), forces);
                return null;

            case FemElementLoadKinds.Nodal:
                if (!g.IsShell) return "интенсивность по узлам — только для пластин";
                if (v.Count != g.Points.Count) return $"ожидалось {g.Points.Count} значений по узлам";
                var m = g.ShellConsistentMatrix();
                for (int a = 0; a < g.Points.Count; a++)
                {
                    double s = 0;
                    for (int b = 0; b < g.Points.Count; b++) s += m[a, b] * v[b];
                    Add(forces, g.NodeTags[a], dir * (s * factor), PlanarVector3.Zero);
                }
                return null;

            case FemElementLoadKinds.Point when g.IsShell:
            {
                if (v.Count < 3) return "ожидалось [P, x, y]";
                var point = ShellPointAt(g, v[1], v[2]);
                if (g.ShellShapeAt(point) is not { } n) return "точка вне КЭ";
                for (int k = 0; k < n.Length; k++) Add(forces, g.NodeTags[k], dir * (v[0] * n[k] * factor), PlanarVector3.Zero);
                return null;
            }

            case FemElementLoadKinds.Point:
            {
                if (v.Count < 2) return "ожидалось [P, a]";
                double l = g.Length, a = v[1];
                if (a < -1e-9 || a > l + 1e-9) return "точка вне стержня";
                BarPoint(g, dir * (v[0] * factor), Math.Clamp(a, 0, l), forces);
                return null;
            }

            case FemElementLoadKinds.Trapezoid:
            {
                if (!g.IsBar) return "трапеция на участке — только для стержней";
                if (v.Count < 4) return "ожидалось [q1, a1, q2, a2]";
                if (TrapezoidOnBar(v[0], v[1], v[2], v[3], g.Length) is not var (a, qa, b, qb)) return "участок вне стержня";
                BarSegment(g, a, b, dir * (qa * factor), dir * (qb * factor), forces);
                return null;
            }

            case FemElementLoadKinds.Edge:
            {
                if (!g.IsShell) return "нагрузка на ребро — только для пластин";
                if (v.Count < 4) return "ожидалось [i, j, q1, q2]";
                if (ShellEdge(g, v[0], v[1]) is not var (i, j)) return "узлы i, j — не ребро пластины";
                // Линейная погонная по ребру: функции формы на ребре линейны (Q4 и T3) — L(2q₁+q₂)/6 и L(q₁+2q₂)/6.
                double l = (g.Points[j] - g.Points[i]).Length;
                Add(forces, g.NodeTags[i], dir * (l * (2 * v[2] + v[3]) / 6 * factor), PlanarVector3.Zero);
                Add(forces, g.NodeTags[j], dir * (l * (v[2] + 2 * v[3]) / 6 * factor), PlanarVector3.Zero);
                return null;
            }

            default:
                return $"неизвестный вид «{load.LoadKind}»";
        }
    }

    /// <summary>
    /// Направление нагрузки (единичный вектор); null — не определено. Местные y/z стержня — оси
    /// <see cref="BeamLocalAxisConvention"/> с поворотом <paramref name="barRotationDeg"/> (null — оси неизвестны).
    /// </summary>
    internal static PlanarVector3? Direction(FemElementLoad load, FemElementGeometry g, double? barRotationDeg)
    {
        int axis = load.AxisIndex;
        if (axis < 0) return null;
        if (!load.IsLocal)
            return axis switch { 0 => new(1, 0, 0), 1 => new(0, 1, 0), _ => new(0, 0, 1) };
        if (g.IsShell)
        {
            var (x, y, z) = g.ShellFrame();
            return axis switch { 0 => x, 1 => y, _ => z };
        }
        // Стержень: местная x — по оси I → J однозначно; y/z — по конвенции с поворотом сечения.
        if (axis == 0) return (g.Points[1] - g.Points[0]).Normalize();
        if (barRotationDeg is not { } rotation || g.Length < 1e-12) return null;
        var (_, by, bz) = BeamLocalAxisConvention.Frame(g.Points[0], g.Points[1], rotation);
        return axis == 1 ? by : bz;
    }

    /// <summary>
    /// Точка сосредоточенной силы на пластине по местным координатам (<paramref name="x"/>, <paramref name="y"/>) от
    /// первого узла контура в осях <see cref="FemElementGeometry.ShellFrame"/>.
    /// </summary>
    public static PlanarVector3 ShellPointAt(FemElementGeometry g, double x, double y)
    {
        var (ex, ey, _) = g.ShellFrame();
        return g.Points[g.Contour[0]] + ex * x + ey * y;
    }

    /// <summary>
    /// Участок трапеции [q1 в a1, q2 в a2] на стержне длины <paramref name="length"/>, обрезанный по [0, L] с линейной
    /// интерполяцией (привязки ЛИРЫ при жёстких вставках бывают за концом КЭ); a1 &gt; a2 — концы меняются местами.
    /// Null — участок нулевой длины или целиком вне стержня.
    /// </summary>
    public static (double A, double QA, double B, double QB)? TrapezoidOnBar(double q1, double a1, double q2, double a2, double length)
    {
        if (a1 > a2) (q1, a1, q2, a2) = (q2, a2, q1, a1);
        if (!(a2 - a1 > 1e-12)) return null;
        double Q(double s) => q1 + (q2 - q1) * (s - a1) / (a2 - a1);
        double a = Math.Max(a1, 0), b = Math.Min(a2, length);
        return b - a > 1e-12 ? (a, Q(a), b, Q(b)) : null;
    }

    /// <summary>
    /// Индексы узлов ребра пластины по номерам <paramref name="i"/>, <paramref name="j"/> (с 1, порядок хранения);
    /// null — не целые, вне КЭ или не соседние по контуру (у Q4 контур 1-2-4-3).
    /// </summary>
    public static (int I, int J)? ShellEdge(FemElementGeometry g, double i, double j)
    {
        int n = g.Points.Count;
        if (i != Math.Floor(i) || j != Math.Floor(j) || i < 1 || j < 1 || i > n || j > n || i == j) return null;
        int d = Math.Abs(ContourIndex((int)i - 1) - ContourIndex((int)j - 1));
        return d == 1 || d == n - 1 ? ((int)i - 1, (int)j - 1) : null;

        int ContourIndex(int node)
        {
            for (int k = 0; k < n; k++)
                if (g.Contour[k] == node) return k;
            return -1;
        }
    }

    /// <summary>Равномерная интенсивность <paramref name="q"/> (Па или Н/м) по КЭ.</summary>
    static void Distribute(FemElementGeometry g, PlanarVector3 q, Dictionary<string, double[]> forces)
    {
        if (g.IsShell)
        {
            var w = g.ShellNodeWeights();
            for (int k = 0; k < w.Length; k++) Add(forces, g.NodeTags[k], q * w[k], PlanarVector3.Zero);
            return;
        }
        double l = g.Length;
        var axis = (g.Points[1] - g.Points[0]) * (1 / l);
        var transverse = q - axis * q.Dot(axis);
        var m = axis.Cross(transverse) * (l * l / 12);
        Add(forces, g.NodeTags[0], q * (l / 2), m);
        Add(forces, g.NodeTags[1], q * (l / 2), m * -1);
    }

    /// <summary>
    /// Линейно меняющаяся погонная нагрузка (Н/м, глобальные оси) на участке [a, b] стержня (м от узла I) →
    /// согласованные узловые силы: поперечная часть — эрмитовы функции (концевые моменты), продольная — линейные.
    /// Гаусс по 3 точкам точен (кубическая функция формы × линейная интенсивность).
    /// </summary>
    public static void BarSegment(FemElementGeometry g, double a, double b, PlanarVector3 qa, PlanarVector3 qb,
        Dictionary<string, double[]> forces)
    {
        double l = g.Length;
        var axis = (g.Points[1] - g.Points[0]) * (1 / l);
        PlanarVector3 fi = PlanarVector3.Zero, fj = PlanarVector3.Zero, ti = PlanarVector3.Zero, tj = PlanarVector3.Zero;
        double half = (b - a) / 2, mid = (a + b) / 2, r = Math.Sqrt(0.6);
        foreach (var (t, w) in new[] { (-r, 5.0 / 9), (0.0, 8.0 / 9), (r, 5.0 / 9) })
        {
            double s = mid + half * t, xi = s / l, u = (s - a) / (b - a), jw = w * half;
            var q = qa * (1 - u) + qb * u;
            var axial = axis * q.Dot(axis);
            var transverse = q - axial;
            double n1 = 1 - 3 * xi * xi + 2 * xi * xi * xi, n2 = l * (xi - 2 * xi * xi + xi * xi * xi);
            double n3 = 3 * xi * xi - 2 * xi * xi * xi, n4 = l * (xi * xi * xi - xi * xi);
            fi += (axial * (1 - xi) + transverse * n1) * jw;
            fj += (axial * xi + transverse * n3) * jw;
            ti += transverse * (n2 * jw);
            tj += transverse * (n4 * jw);
        }
        Add(forces, g.NodeTags[0], fi, axis.Cross(ti));
        Add(forces, g.NodeTags[1], fj, axis.Cross(tj));
    }

    /// <summary>Сосредоточенная сила (Н, глобальные оси) на стержне в точке a (м от узла I).</summary>
    public static void BarPointForce(FemElementGeometry g, PlanarVector3 p, double a, Dictionary<string, double[]> forces) =>
        BarPoint(g, p, a, forces);

    /// <summary>Сосредоточенная сила на стержне в точке a от узла I: эрмитовы функции для поперечной части.</summary>
    static void BarPoint(FemElementGeometry g, PlanarVector3 p, double a, Dictionary<string, double[]> forces)
    {
        double l = g.Length, b = l - a;
        var axis = (g.Points[1] - g.Points[0]) * (1 / l);
        var axial = axis * p.Dot(axis);
        var transverse = p - axial;
        var c = axis.Cross(transverse);
        Add(forces, g.NodeTags[0], axial * (b / l) + transverse * (b * b * (3 * a + b) / (l * l * l)), c * (a * b * b / (l * l)));
        Add(forces, g.NodeTags[1], axial * (a / l) + transverse * (a * a * (a + 3 * b) / (l * l * l)), c * (-a * a * b / (l * l)));
    }

    static void Add(Dictionary<string, double[]> forces, string tag, PlanarVector3 f, PlanarVector3 m)
    {
        if (!forces.TryGetValue(tag, out var v)) forces[tag] = v = new double[6];
        v[0] += f.X; v[1] += f.Y; v[2] += f.Z;
        v[3] += m.X; v[4] += m.Y; v[5] += m.Z;
    }
}
