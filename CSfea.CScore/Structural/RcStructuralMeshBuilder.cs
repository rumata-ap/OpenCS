using CSfea.Core;
using CSfea.Sparse;

namespace CSfea.CScoreBridge.Structural;

/// <summary>
/// Фабрика откликов сечений по варианту расчёта (линейный / секущий / прямой). Сечение оболочки возвращается в
/// осях сечения — поворот в оси КЭ выполняет построитель. Фабрика сама решает, делить ли отклик между КЭ
/// (у stateful-сечений нелинейных вариантов он свой на каждый КЭ).
/// </summary>
public interface IRcSectionFactory
{
    IShellSectionResponse Shell(RcShell shell);
    IBeamSectionResponse Beam(RcBeam beam);
}

/// <summary>
/// Линейные упругие сечения: оболочка — <see cref="RcShellSection.Elastic"/> или однородный изотропный слой бетона
/// (E и ν из <see cref="PlateSectionMaterials"/>, толщина <see cref="CScore.PlateSection.H"/>; арматура не
/// учитывается — как упругая жёсткость SCAD/ЛИРЫ); стержень — <see cref="RcBeamSection.Elastic"/>.
/// </summary>
public sealed class LinearRcSectionFactory : IRcSectionFactory
{
    private readonly Dictionary<string, IShellSectionResponse> _shells = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IBeamSectionResponse> _beams = new(StringComparer.Ordinal);

    public IShellSectionResponse Shell(RcShell shell)
    {
        var s = shell.Section;
        if (_shells.TryGetValue(s.Key, out var cached)) return cached;
        Laminate lam;
        if (s.Elastic != null) lam = s.Elastic;
        else if (s.Plate != null && s.PlateMaterials != null)
        {
            double e = s.PlateMaterials.ConcreteE_MPa * 1e6, nu = s.PlateMaterials.Nu;
            lam = new Laminate(new[] { new Ply(new OrthotropicMaterial(e, e, nu, e / (2 * (1 + nu))), 0.0, s.Plate.H) },
                               s.PlateMaterials.KShear);
        }
        else throw new InvalidOperationException($"Оболочка {shell.Id}: сечение «{s.Key}» не задано (нет ламината и PlateSection).");
        return _shells[s.Key] = new LinearLaminateResponse(lam);
    }

    public IBeamSectionResponse Beam(RcBeam beam)
    {
        var s = beam.Section;
        if (_beams.TryGetValue(s.Key, out var cached)) return cached;
        if (s.Elastic == null)
            throw new NotSupportedException(
                $"Стержень {beam.Id}: линейный расчёт сечения CScore «{s.Key}» пока не поддержан — задайте упругое сечение.");
        return _beams[s.Key] = new LinearBeamResponse(s.Elastic);
    }
}

/// <summary>Сетка, ГУ и векторы нагрузок, построенные из <see cref="RcStructuralModel"/>.</summary>
public sealed class RcStructuralMeshBuild
{
    public required StructuralMesh Mesh { get; init; }
    public required BoundaryConditions Bc { get; init; }

    /// <summary>Номер узла модели → индекс узла сетки.</summary>
    public required IReadOnlyDictionary<int, int> NodeIndex { get; init; }

    /// <summary>Номера узлов модели по индексам сетки.</summary>
    public required int[] NodeIds { get; init; }

    /// <summary>Номера оболочек и стержней модели по индексам КЭ сетки.</summary>
    public required int[] ShellIds { get; init; }
    public required int[] BeamIds { get; init; }

    /// <summary>Узловые векторы загружений (Н, Н·м; длина — NDof сетки).</summary>
    public required IReadOnlyDictionary<int, double[]> LoadCases { get; init; }

    /// <summary>
    /// Согласованные узловые силы пролётных нагрузок стержней по загружениям: загружение → индекс стержня сетки → 12
    /// сил концов (глобальные оси; у шарнирного КЭ — приведённые к сохранённым DOF). Усилия концов КЭ — K·d минус они.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyDictionary<int, double[]>> BeamLoadCases { get; init; } =
        new Dictionary<int, IReadOnlyDictionary<int, double[]>>();

    /// <summary>Замечания построения (автоматические закрепления и т. п.).</summary>
    public required IReadOnlyList<string> Report { get; init; }

    /// <summary>
    /// Закреплённые DOF опор модели и DOF с заданными перемещениями (<see cref="PrescribedDofs"/>); прочие закреплённые DOF
    /// <see cref="Bc"/> — автоматические.
    /// </summary>
    public IReadOnlySet<int> SupportDofs { get; init; } = new HashSet<int>();

    /// <summary>DOF с заданными перемещениями хотя бы в одном загружении (закреплены в <see cref="Bc"/>).</summary>
    public IReadOnlySet<int> PrescribedDofs { get; init; } = new HashSet<int>();

    /// <summary>Заданные перемещения по загружениям: загружение → глобальный DOF → значение (м, рад).</summary>
    public IReadOnlyDictionary<int, IReadOnlyDictionary<int, double>> PrescribedLoadCases { get; init; } =
        new Dictionary<int, IReadOnlyDictionary<int, double>>();

    /// <summary>Пружины опор модели (узел–земля): индекс узла сетки, DOF узла, жёсткость.</summary>
    public IReadOnlyList<(int Node, int Dof, double K)> NodeSprings { get; init; } = [];

    /// <summary>Узловые матрицы 6 × 6 упругого основания C1 (глобальные оси): индекс узла сетки → матрица.</summary>
    public IReadOnlyDictionary<int, double[,]> FoundationSprings { get; init; } = new Dictionary<int, double[,]>();

    /// <summary>Глобальный DOF узла модели.</summary>
    public int Dof(int nodeId, int component) => 6 * NodeIndex[nodeId] + component;

    /// <summary>Сумма загружений с коэффициентами.</summary>
    public double[] Combination(IEnumerable<(int LoadCase, double Factor)> loads)
    {
        var f = new double[Mesh.NDof];
        foreach (var (lc, k) in loads)
        {
            if (!LoadCases.TryGetValue(lc, out var v)) throw new InvalidOperationException($"Нет загружения {lc}.");
            for (int i = 0; i < f.Length; i++) f[i] += k * v[i];
        }
        return f;
    }

    /// <summary>
    /// Заданные перемещения сочетания загружений с коэффициентами — значения на <see cref="BoundaryConditions.FixedDofs"/>
    /// условий <see cref="Bc"/> (в их порядке), как ждёт <see cref="StructuralMesh.SolveLinear(IReadOnlyList{double[]},
    /// BoundaryConditions, Func{int, double[,]}?, IReadOnlyList{double[]?}?)"/>; null — все значения нулевые.
    /// </summary>
    public double[]? PrescribedCombination(IEnumerable<(int LoadCase, double Factor)> loads)
    {
        var fixedDofs = Bc.FixedDofs;
        double[]? r = null;
        foreach (var (lc, k) in loads)
        {
            if (k == 0 || !PrescribedLoadCases.TryGetValue(lc, out var values)) continue;
            foreach (var (d, v) in values)
            {
                int t = Array.BinarySearch(fixedDofs, d);
                if (t < 0) throw new InvalidOperationException($"DOF {d} с заданным перемещением не закреплён в условиях сборки.");
                (r ??= new double[fixedDofs.Length])[t] += k * v;
            }
        }
        return r != null && r.Any(v => v != 0) ? r : null;
    }

    /// <summary>Сумма пролётных нагрузок стержней загружений с коэффициентами: индекс стержня → 12 сил (глобальные).</summary>
    public Dictionary<int, double[]> BeamCombination(IEnumerable<(int LoadCase, double Factor)> loads)
    {
        var r = new Dictionary<int, double[]>();
        foreach (var (lc, k) in loads)
        {
            if (!BeamLoadCases.TryGetValue(lc, out var beams)) continue;
            foreach (var (e, fe) in beams)
            {
                if (!r.TryGetValue(e, out var acc)) r[e] = acc = new double[12];
                for (int i = 0; i < 12; i++) acc[i] += k * fe[i];
            }
        }
        return r;
    }

    /// <summary>
    /// Поле начальных перемещений несовершенств модели (<see cref="RcStructuralModel.Imperfections"/>) на этой сетке:
    /// u₀ каждого элемента — поэлементно в узлах КЭ (глобальные оси), несколько элементов на КЭ складываются. null —
    /// несовершенств нет.
    /// </summary>
    public ImperfectionField? Imperfection(RcStructuralModel model) =>
        Imperfection(model, Mesh.Nodes, Mesh.Beams.Select(b => (b.I, b.J)).ToArray(),
            Mesh.Shells.Select(s => s.Nodes).ToArray(), BeamIds, ShellIds, NodeIds, Mesh.Beams.Select(b => b.Releases).ToArray());

    /// <summary>
    /// Поступательные u₀ несовершенств модели в узлах (номер узла модели → ux, uy, uz, м; глобальные оси) — для показа
    /// формы несовершенства. Тот же расчёт, что у решателя (<see cref="Imperfection(RcStructuralModel)"/>), без сборки
    /// сечений; u₀ поэлементное — в узле берётся наибольшее по модулю из КЭ, сходящихся в нём (погибь колонны не
    /// «разбавляется» примыкающими ригелями). Пусто — несовершенств нет.
    /// </summary>
    public static Dictionary<int, double[]> ImperfectionNodeTranslations(RcStructuralModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var result = new Dictionary<int, double[]>();
        if (model.Imperfections.Count == 0) return result;
        var nodeIds = model.Nodes.Select(n => n.Id).ToArray();
        var index = new Dictionary<int, int>();
        for (int i = 0; i < nodeIds.Length; i++) index.TryAdd(nodeIds[i], i);
        var coords = model.Nodes.Select(n => new[] { n.X, n.Y, n.Z }).ToArray();
        var beams = model.Beams.Where(b => index.ContainsKey(b.NodeI) && index.ContainsKey(b.NodeJ)).ToList();
        var shells = model.Shells.Where(s => s.NodeIds.All(index.ContainsKey)).ToList();
        var beamEnds = beams.Select(b => (index[b.NodeI], index[b.NodeJ])).ToArray();
        var shellNodes = shells.Select(s => s.NodeIds.Select(id => index[id]).ToArray()).ToArray();
        if (Imperfection(model, coords, beamEnds, shellNodes, beams.Select(b => b.Id).ToArray(),
                shells.Select(s => s.Id).ToArray(), nodeIds, null) is not { } field)
            return result;
        void Put(int node, double x, double y, double z)
        {
            int id = nodeIds[node];
            if (result.TryGetValue(id, out var old) && old[0] * old[0] + old[1] * old[1] + old[2] * old[2] >= x * x + y * y + z * z) return;
            result[id] = [x, y, z];
        }
        for (int e = 0; e < field.Beam.Length; e++)
            if (field.Beam[e] is { } u)
            {
                Put(beamEnds[e].Item1, u[0], u[1], u[2]);
                Put(beamEnds[e].Item2, u[6], u[7], u[8]);
            }
        for (int e = 0; e < field.Shell.Length; e++)
            if (field.Shell[e] is { } u)
                for (int i = 0; i < shellNodes[e].Length; i++) Put(shellNodes[e][i], u[3 * i], u[3 * i + 1], u[3 * i + 2]);
        return result;
    }

    /// <summary>
    /// u₀ несовершенств модели на сетке из координат узлов <paramref name="nodes"/>, концов стержней <paramref name="beams"/>
    /// и узлов оболочек <paramref name="shells"/> (индексы узлов), номера КЭ модели — <paramref name="beamIds"/>,
    /// <paramref name="shellIds"/>, номера узлов модели — <paramref name="nodeIds"/>; общий расчёт для решателя и показа
    /// (<see cref="ImperfectionNodeTranslations"/>). <paramref name="beamReleases"/> — 12-битные маски шарниров стержней
    /// (край сплайна формы у шарнира по изгибу — нулевая кривизна); null — внутренний член форм не готовится (показ).
    /// </summary>
    internal static ImperfectionField? Imperfection(RcStructuralModel model, IReadOnlyList<double[]> nodes,
        IReadOnlyList<(int I, int J)> beams, IReadOnlyList<int[]> shells, int[] beamIds, int[] shellIds, int[] nodeIds,
        IReadOnlyList<int>? beamReleases)
    {
        if (model.Imperfections.Count == 0) return null;
        var field = new ImperfectionField(beams.Count, shells.Count);
        var beamIndex = new Dictionary<int, int>();
        for (int i = 0; i < beamIds.Length; i++) beamIndex[beamIds[i]] = i;
        void AddBeam(int e, int end, double[] u, double[] rot)
        {
            var a = field.Beam[e] ??= new double[12];
            for (int c = 0; c < 3; c++) { a[6 * end + c] += u[c]; a[6 * end + 3 + c] += rot[c]; }
        }
        foreach (var imp in model.Imperfections)
            switch (imp)
            {
                case RcSway sw:
                {
                    var d = Unit(sw.Direction, "Крен: направление");
                    for (int e = 0; e < beams.Count; e++)
                    {
                        if (sw.Beams != null && !sw.Beams.Contains(beamIds[e])) continue;
                        var b = beams[e];
                        var t = Unit(Sub(nodes[b.J], nodes[b.I]), $"Стержень {beamIds[e]}");
                        var rot = Scale(Cross(t, d), sw.Phi * t[2]);
                        AddBeam(e, 0, Scale(d, sw.Phi * (nodes[b.I][2] - sw.Z0)), rot);
                        AddBeam(e, 1, Scale(d, sw.Phi * (nodes[b.J][2] - sw.Z0)), rot);
                    }
                    for (int e = 0; e < shells.Count; e++)
                    {
                        if (sw.Shells != null && !sw.Shells.Contains(shellIds[e])) continue;
                        var sn = shells[e];
                        var a = field.Shell[e] ??= new double[3 * sn.Length];
                        for (int i = 0; i < sn.Length; i++)
                            for (int c = 0; c < 3; c++) a[3 * i + c] += sw.Phi * (nodes[sn[i]][2] - sw.Z0) * d[c];
                    }
                    break;
                }
                case RcBow bow:
                {
                    if (bow.Beams.Count == 0) throw new ArgumentException("Погибь: пустая цепочка стержней.");
                    var idx = bow.Beams.Select(id => beamIndex.TryGetValue(id, out int i) ? i
                        : throw new ArgumentException($"Погибь: нет стержня {id}.")).ToArray();
                    // Концы цепочки — узлы, входящие в один КЭ цепочки.
                    var degree = new Dictionary<int, int>();
                    foreach (int e in idx)
                        foreach (int n in new[] { beams[e].I, beams[e].J })
                            degree[n] = degree.GetValueOrDefault(n) + 1;
                    var ends = degree.Where(kv => kv.Value == 1).Select(kv => kv.Key).ToArray();
                    if (ends.Length != 2 || degree.Values.Any(v => v > 2))
                        throw new ArgumentException($"Погибь: стержни {string.Join(", ", bow.Beams)} не образуют цепочку.");
                    // Начало хорды — конец первого стержня (парабола симметрична — на u₀ выбор не влияет).
                    var b0 = beams[idx[0]];
                    int start = ends.Contains(b0.I) ? b0.I : ends.Contains(b0.J) ? b0.J : ends[0];
                    int stop = ends[0] == start ? ends[1] : ends[0];
                    var x0 = nodes[start];
                    var chord = Sub(nodes[stop], x0);
                    double len = Math.Sqrt(Dot(chord, chord));
                    var t = Scale(chord, 1.0 / len);
                    var dRaw = Unit(bow.Direction, "Погибь: направление");
                    var d = Unit(Sub(dRaw, Scale(t, Dot(dRaw, t))), "Погибь: направление вдоль хорды");
                    var txd = Cross(t, d);
                    foreach (int e in idx)
                    {
                        var b = beams[e];
                        int[] ends2 = [b.I, b.J];
                        for (int end = 0; end < 2; end++)
                        {
                            double s = Dot(Sub(nodes[ends2[end]], x0), t);
                            double w = 4.0 * bow.E0 * s * (len - s) / (len * len);
                            double dw = 4.0 * bow.E0 * (len - 2.0 * s) / (len * len);
                            AddBeam(e, end, Scale(d, w), Scale(txd, dw));
                        }
                    }
                    break;
                }
                case RcModesImperfection modes:
                {
                    double[] At(int node) => modes.Nodes.TryGetValue(nodeIds[node], out var u) ? u : new double[6];
                    for (int e = 0; e < beams.Count; e++)
                    {
                        var b = beams[e];
                        var ui = At(b.I);
                        var uj = At(b.J);
                        if (ui.Length != 6 || uj.Length != 6)
                            throw new ArgumentException($"Формы: у узлов стержня {beamIds[e]} нужно 6 чисел.");
                        bool hasPoints = modes.BarPoints.TryGetValue(beamIds[e], out var points) && points.Length > 0;
                        if (!hasPoints && ui.All(v => v == 0) && uj.All(v => v == 0)) continue;
                        AddBeam(e, 0, ui[..3], ui[3..]);
                        AddBeam(e, 1, uj[..3], uj[3..]);
                        if (!hasPoints || beamReleases == null) continue;
                        // Шарнир по изгибу (θy или θz местных осей) — край сплайна с нулевой кривизной.
                        int mask = beamReleases[e];
                        var g = ImperfectionField.Interior(nodes[b.I], nodes[b.J], ui, uj, points!,
                            hingeI: (mask & 0b110000) != 0, hingeJ: (mask & (0b110000 << 6)) != 0);
                        var acc = field.BeamInterior[e] ??= new double[12];
                        for (int k = 0; k < 12; k++) acc[k] += g[k];
                    }
                    for (int e = 0; e < shells.Count; e++)
                    {
                        var sn = shells[e];
                        if (sn.All(i => !modes.Nodes.ContainsKey(nodeIds[i]))) continue;
                        var a = field.Shell[e] ??= new double[3 * sn.Length];
                        for (int i = 0; i < sn.Length; i++)
                        {
                            var u = At(sn[i]);
                            for (int c = 0; c < 3; c++) a[3 * i + c] += u[c];
                        }
                    }
                    break;
                }
                case RcWallTierBow wall:
                {
                    double h = wall.ZTop - wall.ZBottom;
                    if (!(h > 0)) throw new ArgumentException("Погибь стены: высота яруса должна быть положительной.");
                    var n = Unit(wall.Normal, "Погибь стены: нормаль");
                    for (int e = 0; e < shells.Count; e++)
                    {
                        if (!wall.Shells.Contains(shellIds[e])) continue;
                        var sn = shells[e];
                        var a = field.Shell[e] ??= new double[3 * sn.Length];
                        for (int i = 0; i < sn.Length; i++)
                        {
                            double zeta = Math.Clamp((nodes[sn[i]][2] - wall.ZBottom) / h, 0.0, 1.0);
                            double w = 4.0 * wall.E0 * zeta * (1.0 - zeta);
                            for (int c = 0; c < 3; c++) a[3 * i + c] += w * n[c];
                        }
                    }
                    break;
                }
                default:
                    throw new NotSupportedException($"Несовершенство «{imp.GetType().Name}» не поддержано.");
            }
        return field.IsEmpty ? null : field;
    }

    private static double[] Sub(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    private static double[] Scale(double[] a, double k) => [a[0] * k, a[1] * k, a[2] * k];
    private static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

    private static double[] Unit(double[] v, string what)
    {
        if (v is not { Length: 3 }) throw new ArgumentException($"{what}: нужен вектор из 3 чисел.");
        double n = Math.Sqrt(Dot(v, v));
        if (!(n > 1e-12)) throw new ArgumentException($"{what}: нулевой вектор.");
        return Scale(v, 1.0 / n);
    }
}

/// <summary>
/// Построитель <see cref="StructuralMesh"/> из <see cref="RcStructuralModel"/>: сечения — через фабрику варианта
/// (оболочки поворачиваются из осей сечения в оси КЭ, <see cref="RotatedShellResponse"/>), закрепления и пружины —
/// в <see cref="BoundaryConditions"/>, жёсткие тела — в <see cref="RigidLink"/>, распределённые нагрузки — в
/// согласованные узловые силы (оболочки — ∫Nᵢ dA по функциям формы Q4 (Гаусс 2 × 2) / T3, стержни — концевые силы
/// и моменты wL²/12).
/// </summary>
public static class RcStructuralMeshBuilder
{
    public static RcStructuralMeshBuild Build(RcStructuralModel model, IRcSectionFactory factory)
    {
        var report = new List<string>();
        var nodeIds = model.Nodes.Select(n => n.Id).ToArray();
        var index = new Dictionary<int, int>();
        for (int i = 0; i < nodeIds.Length; i++)
            if (!index.TryAdd(nodeIds[i], i)) throw new ArgumentException($"Повтор узла {nodeIds[i]}.");
        int Idx(int id, string owner) => index.TryGetValue(id, out int i) ? i
            : throw new ArgumentException($"{owner}: нет узла {id}.");
        var coords = model.Nodes.Select(n => new[] { n.X, n.Y, n.Z }).ToArray();

        var shells = new List<StructuralShell>(model.Shells.Count);
        foreach (var s in model.Shells)
        {
            var nodes = s.NodeIds.Select(id => Idx(id, $"Оболочка {s.Id}")).ToArray();
            var resp = factory.Shell(s);
            if (s.SectionAxisX != null)
            {
                double alpha = SectionAngle(nodes.Select(n => coords[n]).ToArray(), s.SectionAxisX, s.Id);
                if (Math.Abs(alpha) > 1e-12) resp = new RotatedShellResponse(resp, alpha);
            }
            shells.Add(new StructuralShell(nodes, resp));
        }
        var beams = model.Beams.Select(b => new StructuralBeam(
            Idx(b.NodeI, $"Стержень {b.Id}"), Idx(b.NodeJ, $"Стержень {b.Id}"), factory.Beam(b), b.RefVec,
            b.ReleaseI, b.ReleaseJ)).ToArray();

        var links = new List<RigidLink>();
        foreach (var rb in model.RigidBodies)
        {
            int m = Idx(rb.Master, $"Жёсткое тело {rb.Id}");
            foreach (int s in rb.Slaves) links.Add(new RigidLink(m, Idx(s, $"Жёсткое тело {rb.Id}"), rb.Mask, rb.EqualDofs));
        }
        // Ограничения осей поворота. В их узлах закреплённые опорой повороты тоже становятся осями (единичными): иначе
        // RigidLinks мог бы выбрать ведомым закреплённый DOF, а ведомый закреплять нельзя. Ранг осей узла сводит их вместе.
        const int rotationBits = 0b111000;
        var axes = new List<NodeAxisConstraint>();
        var axisNodes = new HashSet<int>();
        foreach (var a in model.AxisConstraints)
        {
            int n = Idx(a.NodeId, "Ограничение оси поворота");
            axes.Add(new NodeAxisConstraint(n, a.Ax, a.Ay, a.Az));
            axisNodes.Add(n);
        }
        if (axisNodes.Count > 0)
        {
            var fixedRotations = new Dictionary<int, int>();
            foreach (var sup in model.Supports)
            {
                int n = Idx(sup.NodeId, "Опора");
                if (axisNodes.Contains(n)) fixedRotations[n] = fixedRotations.GetValueOrDefault(n) | sup.Mask & rotationBits;
            }
            foreach (var (n, bits) in fixedRotations)
                for (int c = 3; c < 6; c++)
                    if ((bits & (1 << c)) != 0) axes.Add(new NodeAxisConstraint(n, c == 3 ? 1 : 0, c == 4 ? 1 : 0, c == 5 ? 1 : 0));
        }
        var mesh = new StructuralMesh(coords, shells, beams, links, axes);

        var bc = new BoundaryConditions(mesh);
        var supportDofs = new HashSet<int>();
        foreach (var sup in model.Supports)
        {
            int supMask = axisNodes.Contains(Idx(sup.NodeId, "Опора")) ? sup.Mask & ~rotationBits : sup.Mask;
            var dofs = Enumerable.Range(0, 6).Where(c => (supMask & (1 << c)) != 0).ToArray();
            int n = Idx(sup.NodeId, "Опора");
            if (dofs.Length > 0) bc.Fix(new[] { n }, dofs);
            foreach (int c in dofs) supportDofs.Add(6 * n + c);
        }
        var nodeSprings = new List<(int, int, double)>();
        foreach (var sp in model.Springs)
        {
            int n = Idx(sp.NodeId, "Пружина");
            bc.Spring(n, sp.Dof, sp.Stiffness);
            nodeSprings.Add((n, sp.Dof, sp.Stiffness));
        }
        var (prescribedDofs, prescribedCases) = AddPrescribed(model, mesh, links, bc, index, nodeSprings, report);
        supportDofs.UnionWith(prescribedDofs);
        var foundation = AddFoundation(model, mesh, coords, bc, report);
        FixUnconnectedDofs(mesh, links, bc, nodeIds, report);
        FixReleasedDofs(mesh, links, bc, nodeIds, report);

        var loadCases = new Dictionary<int, double[]>();
        var beamLoadCases = new Dictionary<int, IReadOnlyDictionary<int, double[]>>();
        foreach (var lc in model.LoadCases)
        {
            var beamLoads = new Dictionary<int, double[]>();
            loadCases[lc.Id] = LoadVector(lc, model, mesh, index, coords, beamLoads);
            if (beamLoads.Count > 0) beamLoadCases[lc.Id] = beamLoads;
        }

        return new RcStructuralMeshBuild
        {
            Mesh = mesh, Bc = bc, NodeIndex = index, NodeIds = nodeIds,
            ShellIds = model.Shells.Select(s => s.Id).ToArray(), BeamIds = model.Beams.Select(b => b.Id).ToArray(),
            LoadCases = loadCases, BeamLoadCases = beamLoadCases, Report = report,
            SupportDofs = supportDofs, NodeSprings = nodeSprings, FoundationSprings = foundation,
            PrescribedDofs = prescribedDofs, PrescribedLoadCases = prescribedCases,
        };
    }

    /// <summary>
    /// Заданные перемещения загружений: DOF закрепляются в <paramref name="bc"/> (значения — по загружениям, в
    /// <see cref="RcStructuralMeshBuild.PrescribedCombination"/>). Ошибки — DOF вне 0…5, повтор DOF в загружении, узел без
    /// КЭ (кроме ведущего жёсткого тела), DOF ведомого узла жёсткого тела; пружина на том же DOF — предупреждение.
    /// </summary>
    private static (HashSet<int> Dofs, Dictionary<int, IReadOnlyDictionary<int, double>> Cases) AddPrescribed(
        RcStructuralModel model, StructuralMesh mesh, List<RigidLink> links, BoundaryConditions bc,
        Dictionary<int, int> index, List<(int Node, int Dof, double K)> nodeSprings, List<string> report)
    {
        var dofs = new HashSet<int>();
        var cases = new Dictionary<int, IReadOnlyDictionary<int, double>>();
        if (model.LoadCases.All(lc => lc.Prescribed.Count == 0)) return (dofs, cases);
        var hasElement = new bool[mesh.NNodes];
        foreach (var s in mesh.Shells) foreach (int n in s.Nodes) hasElement[n] = true;
        foreach (var b in mesh.Beams) { hasElement[b.I] = true; hasElement[b.J] = true; }
        foreach (var l in links) hasElement[l.Master] = true;
        var slaveMask = new int[mesh.NNodes];
        foreach (var l in links) slaveMask[l.Slave] |= l.Mask;
        foreach (var lc in model.LoadCases)
        {
            if (lc.Prescribed.Count == 0) continue;
            var values = new Dictionary<int, double>();
            foreach (var p in lc.Prescribed)
            {
                string owner = $"Загружение {lc.Id}, заданное перемещение узла {p.NodeId}";
                if (p.Dof is < 0 or > 5) throw new ArgumentException($"{owner}: DOF {p.Dof} вне 0…5.");
                if (!index.TryGetValue(p.NodeId, out int n)) throw new ArgumentException($"{owner}: нет узла {p.NodeId}.");
                if ((slaveMask[n] & (1 << p.Dof)) != 0)
                    throw new ArgumentException(
                        $"{owner}: DOF {p.Dof} подчинён жёсткому телу — задайте перемещение ведущего узла.");
                if (!hasElement[n]) throw new ArgumentException($"{owner}: узел {p.NodeId} не примыкает ни к одному КЭ.");
                int d = 6 * n + p.Dof;
                if (!values.TryAdd(d, p.Value)) throw new ArgumentException($"{owner}: DOF {p.Dof} задан повторно.");
                if (dofs.Add(d)) bc.Fix(new[] { n }, new[] { p.Dof });
            }
            cases[lc.Id] = values;
        }
        var springNodes = nodeSprings.Where(s => dofs.Contains(6 * s.Node + s.Dof)).Select(s => model.Nodes[s.Node].Id)
            .Distinct().ToList();
        if (springNodes.Count > 0)
            report.Add($"На DOF с заданными перемещениями стоят пружины — на перемещения они не влияют ({springNodes.Count}): " +
                       $"{Preview(springNodes)}.");
        return (dofs, cases);
    }

    /// <summary>
    /// Угол (рад) от оси x КЭ CSfea до проекции <paramref name="axis"/> на плоскость КЭ, против часовой вокруг
    /// нормали КЭ.
    /// </summary>
    public static double SectionAngle(double[][] coords, double[] axis, int shellId = 0)
    {
        var r = ShellGeometry.LocalFrame(coords);
        double ax = axis[0] * r[0, 0] + axis[1] * r[0, 1] + axis[2] * r[0, 2];
        double ay = axis[0] * r[1, 0] + axis[1] * r[1, 1] + axis[2] * r[1, 2];
        if (Math.Sqrt(ax * ax + ay * ay) < 1e-9 * Math.Max(Dense.Norm(axis), 1e-300))
            throw new ArgumentException($"Оболочка {shellId}: ось сечения перпендикулярна плоскости КЭ.");
        return Math.Atan2(ay, ax);
    }

    /// <summary>
    /// DOF узлов, не примыкающих ни к одному КЭ и не подчинённых связи (одиночные узлы, свободные DOF ведомых без КЭ),
    /// не имеют жёсткости — закрепляются с записью в отчёт. Ведущий узел без КЭ получает жёсткость от ведомых.
    /// </summary>
    private static void FixUnconnectedDofs(StructuralMesh mesh, List<RigidLink> links, BoundaryConditions bc,
                                           int[] nodeIds, List<string> report)
    {
        var hasElement = new bool[mesh.NNodes];
        foreach (var s in mesh.Shells) foreach (int n in s.Nodes) hasElement[n] = true;
        foreach (var b in mesh.Beams) { hasElement[b.I] = true; hasElement[b.J] = true; }
        var masters = links.Select(l => l.Master).ToHashSet();
        var slaveMask = new int[mesh.NNodes];
        foreach (var l in links) slaveMask[l.Slave] |= l.Mask;
        var orphan = new List<int>();
        var partial = new List<int>();
        for (int n = 0; n < mesh.NNodes; n++)
        {
            if (hasElement[n] || masters.Contains(n)) continue;
            int freeMask = RigidLink.All & ~slaveMask[n];
            if (freeMask == 0) continue;
            bc.Fix(new[] { n }, Enumerable.Range(0, 6).Where(c => (freeMask & (1 << c)) != 0));
            (slaveMask[n] == 0 ? orphan : partial).Add(nodeIds[n]);
        }
        if (orphan.Count > 0)
            report.Add($"Узлы без КЭ и связей закреплены ({orphan.Count}): {Preview(orphan)}.");
        if (partial.Count > 0)
            report.Add($"Свободные DOF ведомых узлов без КЭ закреплены ({partial.Count}): {Preview(partial)}.");
    }

    /// <summary>
    /// Узлы, где шарниры всех сходящихся стержней оставили DOF без жёсткости (например, все стержни узла фермы
    /// освобождены по My и Mz): нулевой собственный вектор блока 6×6 узла (сконденсированные стержни + пружины, без
    /// закреплённых DOF). Вектор вдоль глобального DOF — DOF закрепляется (на решение не влияет: жёсткости и реакции по
    /// нему нет), запись в отчёт; косой вектор (стержни разной ориентации) одним DOF не закрепить — только запись в отчёт:
    /// система изменяема, как сообщил бы SCAD. Проверяются узлы у шарниров без оболочек и жёстких связей (оболочка даёт
    /// узлу жёсткость по всем DOF, у связей — свои DOF ведущего).
    /// </summary>
    private static void FixReleasedDofs(StructuralMesh mesh, List<RigidLink> links, BoundaryConditions bc,
                                        int[] nodeIds, List<string> report)
    {
        var candidates = new HashSet<int>();
        foreach (var b in mesh.Beams)
        {
            if (b.ReleaseI != 0) candidates.Add(b.I);
            if (b.ReleaseJ != 0) candidates.Add(b.J);
        }
        foreach (var s in mesh.Shells) foreach (int n in s.Nodes) candidates.Remove(n);
        foreach (var l in links) { candidates.Remove(l.Master); candidates.Remove(l.Slave); }
        if (candidates.Count == 0) return;

        var blocks = candidates.ToDictionary(n => n, _ => new double[6, 6]);
        for (int e = 0; e < mesh.Beams.Count; e++)
        {
            var b = mesh.Beams[e];
            bool hasI = blocks.TryGetValue(b.I, out var ki), hasJ = blocks.TryGetValue(b.J, out var kj);
            if (!hasI && !hasJ) continue;
            var k = BeamElements.Beam3dKGlobal(mesh.BeamCoords(e), b.Section, b.RefVec, b.Releases);
            for (int a = 0; a < 6; a++)
                for (int c = 0; c < 6; c++)
                {
                    if (hasI) ki![a, c] += k[a, c];
                    if (hasJ) kj![a, c] += k[6 + a, 6 + c];
                }
        }
        var springs = bc.AssembleKSpring().ToCsc();
        for (int col = 0; col < springs.Cols; col++)
            for (int p = springs.ColPtr[col]; p < springs.ColPtr[col + 1]; p++)
            {
                int row = springs.RowIdx[p];
                if (row / 6 == col / 6 && blocks.TryGetValue(col / 6, out var kn)) kn[row % 6, col % 6] += springs.Values[p];
            }

        var fixedSet = bc.FixedDofs.ToHashSet();
        var fixedDofs = new List<string>();
        var oblique = new List<int>();
        foreach (var (n, k) in blocks)
        {
            var free = Enumerable.Range(0, 6).Where(c => !fixedSet.Contains(6 * n + c)).ToArray();
            if (free.Length == 0) continue;
            // Поступательные и вращательные члены разной размерности: масштаб по диагонали (D·K·D, единичная диагональ)
            // нулевых векторов не меняет — у неотрицательно определённой матрицы нулевой диагональный член значит нулевую
            // строку.
            int nf = free.Length;
            var d = new double[nf];
            for (int a = 0; a < nf; a++)
            {
                double kaa = k[free[a], free[a]];
                d[a] = kaa > 0 ? 1 / Math.Sqrt(kaa) : 0.0;
            }
            var m = new double[nf, nf];
            for (int a = 0; a < nf; a++)
                for (int c = 0; c < nf; c++) m[a, c] = d[a] == 0 || d[c] == 0 ? 0.0 : k[free[a], free[c]] * d[a] * d[c];
            var (vals, vecs) = JacobiEigen(m);
            bool anyOblique = false;
            for (int v = 0; v < nf; v++)
            {
                if (vals[v] > 1e-9) continue;
                // Вектор в исходных DOF: x = D·y (у DOF с нулевой диагональю — сам y).
                var x = new double[nf];
                double norm = 0, maxAbs = 0;
                int big = 0;
                for (int a = 0; a < nf; a++)
                {
                    x[a] = d[a] == 0 ? vecs[a, v] : vecs[a, v] * d[a];
                    norm += x[a] * x[a];
                    if (Math.Abs(x[a]) > maxAbs) { maxAbs = Math.Abs(x[a]); big = a; }
                }
                if (maxAbs * maxAbs > (1 - 1e-9) * norm)
                {
                    bc.Fix(new[] { n }, new[] { free[big] });
                    fixedDofs.Add($"{nodeIds[n]} {DofNames[free[big]]}");
                }
                else anyOblique = true;
            }
            if (anyOblique) oblique.Add(nodeIds[n]);
        }
        if (fixedDofs.Count > 0)
            report.Add($"DOF узлов без жёсткости из-за шарниров стержней закреплены ({fixedDofs.Count}): {Preview(fixedDofs)}.");
        if (oblique.Count > 0)
            report.Add($"Узлы, изменяемые из-за шарниров стержней (нулевая жёсткость не по глобальной оси) ({oblique.Count}): " +
                       $"{Preview(oblique)}.");
    }

    private static readonly string[] DofNames = { "X", "Y", "Z", "UX", "UY", "UZ" };

    // Собственные числа и векторы (столбцы) малой симметричной матрицы — вращения Якоби.
    private static (double[] Values, double[,] Vectors) JacobiEigen(double[,] a0)
    {
        int n = a0.GetLength(0);
        var a = (double[,])a0.Clone();
        var v = new double[n, n];
        for (int i = 0; i < n; i++) v[i, i] = 1.0;
        for (int sweep = 0; sweep < 100; sweep++)
        {
            double off = 0;
            for (int p = 0; p < n; p++)
                for (int q = p + 1; q < n; q++) off += a[p, q] * a[p, q];
            if (off < 1e-30) break;
            for (int p = 0; p < n; p++)
                for (int q = p + 1; q < n; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-300) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = Math.Sign(theta == 0 ? 1.0 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < n; k++)
                    {
                        double akp = a[k, p], akq = a[k, q];
                        a[k, p] = c * akp - s * akq;
                        a[k, q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double apk = a[p, k], aqk = a[q, k];
                        a[p, k] = c * apk - s * aqk;
                        a[q, k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
        }
        var vals = new double[n];
        for (int i = 0; i < n; i++) vals[i] = a[i, i];
        return (vals, v);
    }

    /// <summary>
    /// Упругое основание оболочек (Винклер, C1 вдоль нормали КЭ) — узловыми пружинами-матрицами: узлу КЭ добавляется
    /// C1·wᵢ·n·nᵀ по поступательным DOF, wᵢ — доля площади узла (<see cref="AreaWeights"/>), n — нормаль КЭ; вклады
    /// смежных КЭ суммируются. Матрица сосредоточенная (диагональ по узлам), как у узловых связей основания SCAD/ЛИРЫ.
    /// </summary>
    private static Dictionary<int, double[,]> AddFoundation(RcStructuralModel model, StructuralMesh mesh, double[][] coords,
                                      BoundaryConditions bc, List<string> report)
    {
        var k = new Dictionary<int, double[,]>();
        int shells = 0;
        double area = 0;
        for (int e = 0; e < model.Shells.Count; e++)
        {
            if (model.Shells[e].FoundationC1 is not { } c1 || c1 == 0) continue;
            if (!(c1 > 0) || double.IsInfinity(c1))
                throw new ArgumentException($"Оболочка {model.Shells[e].Id}: коэффициент постели C1 = {c1} — нужен положительный.");
            var nodes = mesh.Shells[e].Nodes;
            var xyz = nodes.Select(n => coords[n]).ToArray();
            var n0 = Normal(xyz);
            var w = AreaWeights(xyz);
            for (int i = 0; i < nodes.Length; i++)
            {
                if (!k.TryGetValue(nodes[i], out var m)) k[nodes[i]] = m = new double[6, 6];
                for (int a = 0; a < 3; a++)
                    for (int b = 0; b < 3; b++) m[a, b] += c1 * w[i] * n0[a] * n0[b];
                area += w[i];
            }
            shells++;
        }
        foreach (var (node, m) in k) bc.SpringMatrix(node, m);
        if (shells > 0)
            report.Add($"Упругое основание C1: оболочек {shells}, площадь {area:F2} м², узлов {k.Count}.");
        return k;
    }

    private static string Preview<T>(List<T> ids)
        => string.Join(", ", ids.Take(10)) + (ids.Count > 10 ? ", …" : "");

    private static double[] LoadVector(RcLoadCase lc, RcStructuralModel model, StructuralMesh mesh,
                                       Dictionary<int, int> index, double[][] coords, Dictionary<int, double[]> beamLoads)
    {
        void AddBeam(int e, double[] fe)
        {
            if (!beamLoads.TryGetValue(e, out var acc)) beamLoads[e] = acc = new double[12];
            for (int i = 0; i < 12; i++) acc[i] += fe[i];
        }
        var f = new double[mesh.NDof];
        foreach (var p in lc.Nodal)
        {
            if (!index.TryGetValue(p.NodeId, out int n)) throw new ArgumentException($"Загружение {lc.Id}: нет узла {p.NodeId}.");
            for (int c = 0; c < 6 && c < p.Force.Length; c++) f[6 * n + c] += p.Force[c];
        }
        var shellById = model.Shells.Select((s, i) => (s.Id, i)).ToDictionary(t => t.Id, t => t.i);
        foreach (var q in lc.Shells)
        {
            if (!shellById.TryGetValue(q.ShellId, out int e)) throw new ArgumentException($"Загружение {lc.Id}: нет оболочки {q.ShellId}.");
            var nodes = mesh.Shells[e].Nodes;
            var xyz = nodes.Select(n => coords[n]).ToArray();
            var dir = q.Direction ?? Normal(xyz);
            var w = AreaWeights(xyz);
            for (int k = 0; k < nodes.Length; k++)
                for (int c = 0; c < 3; c++) f[6 * nodes[k] + c] += q.Pressure * w[k] * dir[c];
        }
        var beamById = model.Beams.Select((b, i) => (b.Id, i)).ToDictionary(t => t.Id, t => t.i);
        foreach (var q in lc.Beams)
        {
            if (!beamById.TryGetValue(q.BeamId, out int e)) throw new ArgumentException($"Загружение {lc.Id}: нет стержня {q.BeamId}.");
            var b = mesh.Beams[e];
            var fe = BeamUniformLoad(new[] { coords[b.I], coords[b.J] }, q.Force, b.RefVec, b.Releases == 0 ? null : b);
            for (int c = 0; c < 6; c++) { f[6 * b.I + c] += fe[c]; f[6 * b.J + c] += fe[6 + c]; }
            AddBeam(e, fe);
        }
        foreach (var q in lc.BeamEnds)
        {
            if (!beamById.TryGetValue(q.BeamId, out int e)) throw new ArgumentException($"Загружение {lc.Id}: нет стержня {q.BeamId}.");
            if (q.Forces.Length != 12) throw new ArgumentException($"Загружение {lc.Id}, стержень {q.BeamId}: нужно 12 концевых сил.");
            var b = mesh.Beams[e];
            var fe = b.Releases == 0 ? q.Forces : CondensedEndLoad(new[] { coords[b.I], coords[b.J] }, q.Forces, b);
            for (int c = 0; c < 6; c++) { f[6 * b.I + c] += fe[c]; f[6 * b.J + c] += fe[6 + c]; }
            AddBeam(e, fe);
        }
        return f;
    }

    /// <summary>Концевые силы КЭ без шарниров (глобальные оси) → приведённые к сохранённым DOF шарнирного КЭ.</summary>
    private static double[] CondensedEndLoad(double[][] ends, double[] global, StructuralBeam released)
    {
        var (r, l) = BeamElements.Beam3dFrame(ends, released.RefVec);
        var local = new double[12];
        for (int blk = 0; blk < 4; blk++)
            for (int i = 0; i < 3; i++)
                for (int k = 0; k < 3; k++) local[3 * blk + i] += r[i, k] * global[3 * blk + k];
        local = BeamReleases.CondenseLoad(BeamElements.Beam3dKLocal(released.Section, l), released.Releases, local);
        var g = new double[12];
        for (int blk = 0; blk < 4; blk++)
            for (int i = 0; i < 3; i++)
                for (int k = 0; k < 3; k++) g[3 * blk + i] += r[k, i] * local[3 * blk + k];
        return g;
    }

    private static double[] Normal(double[][] xyz)
    {
        var r = ShellGeometry.LocalFrame(xyz);
        return new[] { r[2, 0], r[2, 1], r[2, 2] };
    }

    /// <summary>Доли площади на узлы: Q4 — ∫Nᵢ dA (билинейная интерполяция, Гаусс 2 × 2), T3 — A/3.</summary>
    public static double[] AreaWeights(double[][] p)
    {
        if (p.Length == 3)
        {
            double a = 0.5 * Dense.Norm(Dense.Cross(Dense.SubV(p[1], p[0]), Dense.SubV(p[2], p[0])));
            return new[] { a / 3, a / 3, a / 3 };
        }
        var w = new double[4];
        double g = 1 / Math.Sqrt(3);
        double[] xi = { -1, 1, 1, -1 }, eta = { -1, -1, 1, 1 };
        foreach (double gx in new[] { -g, g })
            foreach (double gy in new[] { -g, g })
            {
                var dx = new double[3];
                var dy = new double[3];
                var n = new double[4];
                for (int k = 0; k < 4; k++)
                {
                    n[k] = 0.25 * (1 + xi[k] * gx) * (1 + eta[k] * gy);
                    for (int c = 0; c < 3; c++)
                    {
                        dx[c] += p[k][c] * 0.25 * xi[k] * (1 + eta[k] * gy);
                        dy[c] += p[k][c] * 0.25 * eta[k] * (1 + xi[k] * gx);
                    }
                }
                double j = Dense.Norm(Dense.Cross(dx, dy));
                for (int k = 0; k < 4; k++) w[k] += n[k] * j;
            }
        return w;
    }

    /// <summary>
    /// Согласованные узловые силы стержня (12, глобальные) от равномерной погонной нагрузки w (глобальные оси):
    /// силы wL/2 на концы, моменты Mz = ±w_y·L²/12, My = ∓w_z·L²/12 в локальных осях (w' = −θy). У стержня с шарнирами
    /// (<paramref name="released"/>) нагрузка приводится к сохранённым DOF его матрицей (<see cref="BeamReleases.CondenseLoad"/>):
    /// у шарнирного конца момент закрепления переходит в поперечные силы — wL/2 ± wL/8 у балки с одним шарниром.
    /// </summary>
    public static double[] BeamUniformLoad(double[][] ends, double[] wGlobal, double[]? refVec,
                                           StructuralBeam? released = null)
    {
        var (r, l) = BeamElements.Beam3dFrame(ends, refVec);
        var wl = Dense.MatVec(r, wGlobal);
        var local = new double[12];
        for (int c = 0; c < 3; c++) { local[c] = wl[c] * l / 2; local[6 + c] = wl[c] * l / 2; }
        double m = l * l / 12;
        local[5] = wl[1] * m; local[11] = -wl[1] * m;
        local[4] = -wl[2] * m; local[10] = wl[2] * m;
        if (released is { Releases: not 0 })
            local = BeamReleases.CondenseLoad(BeamElements.Beam3dKLocal(released.Section, l), released.Releases, local);
        var g = new double[12];
        for (int blk = 0; blk < 4; blk++)
            for (int i = 0; i < 3; i++)
                for (int k = 0; k < 3; k++) g[3 * blk + i] += r[k, i] * local[3 * blk + k];
        return g;
    }
}
