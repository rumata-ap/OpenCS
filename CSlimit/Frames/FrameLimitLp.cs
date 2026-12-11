using CSlimit.Lp;

namespace CSlimit.Frames;

/// <summary>Статическая ЛП. Неизвестные — λ и начальные усилия каждого стержня в глобальных осях.</summary>
internal sealed class FrameLimitLp
{
    static readonly FrameVector[] World = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
    const double Inf = double.PositiveInfinity;
    readonly record struct YieldRow(int Row, int Station, FrameYieldPlane Plane);
    readonly record struct End(int Member, bool IsJ);
    sealed record CapacitySite(int Station, double Position, double Derivative, IReadOnlyList<FrameYieldPlane> Planes)
    {
        public HashSet<int> Added { get; } = [];
    }

    readonly LinearProgramBuilder _builder = new();
    readonly Span[] _spans;
    readonly List<YieldRow>[] _yieldRows;
    readonly List<CapacitySite>[] _sites;
    readonly int[,] _equilibriumRows;
    readonly int _divisions;
    readonly int _normalIndex;
    readonly bool _inner;

    internal static FrameLimitLp Build(FrameModel model, int divisions, bool inner) => new(model, divisions, inner);

    FrameLimitLp(FrameModel model, int divisions, bool inner)
    {
        _divisions = divisions;
        _normalIndex = model.NormalIndex;
        _inner = inner;
        _equilibriumRows = new int[model.Nodes.Count, 6];
        for (int i = 0; i < model.Nodes.Count; i++)
            for (int d = 0; d < 6; d++) _equilibriumRows[i, d] = -1;
        var ends = Enumerable.Range(0, model.Nodes.Count).Select(_ => new List<End>()).ToArray();
        _spans = new Span[model.Members.Count];
        _yieldRows = new List<YieldRow>[model.Members.Count];
        _sites = new List<CapacitySite>[model.Members.Count];
        _builder.AddColumn(-1, 0, Inf);
        for (int i = 0; i < _spans.Length; i++)
        {
            var m = model.Members[i];
            _spans[i] = new(m, model.Nodes[m.I].Position, model.Nodes[m.J].Position, _builder.Columns);
            _yieldRows[i] = [];
            _sites[i] = [];
            for (int k = 0; k < 6; k++) _builder.AddColumn(0, -Inf, Inf);
            ends[m.I].Add(new(i, false));
            ends[m.J].Add(new(i, true));
        }

        for (int i = 0; i < model.Nodes.Count; i++)
            NodeEquilibrium(i, model.Nodes[i], ends[i]);
        for (int i = 0; i < _spans.Length; i++)
        {
            var s = _spans[i];
            if (_normalIndex >= 0) Plane(s);
            Release(s, 0, s.Member.ReleaseI);
            Release(s, s.Length, s.Member.ReleaseJ);
            Capacity(i);
        }
    }

    /// <summary>Добавляет нарушенные грани и возвращает решение после проверки всех граней и станций.</summary>
    public LpResult Solve(ILinearProgramSolver solver, CancellationToken cancel, bool atZero = false)
    {
        for (int pass = 0; ; pass++)
        {
            cancel.ThrowIfCancellationRequested();
            var lp = _builder.Build();
            if (atZero) lp.ColUpper[0] = 0;
            var result = solver.Solve(lp, cancel);
            if (result.Status != LpStatus.Optimal || !AddViolated(result.X, pass >= 24))
                return result;
        }
    }

    void NodeEquilibrium(int index, FrameNode node, IReadOnlyList<End> ends)
    {
        var terms = new List<(int, double)>(1 + 6 * ends.Count);
        int fixedDofs = node.Fixed;
        if (_normalIndex >= 0)
        {
            int normalBit = 1 << _normalIndex;
            fixedDofs |= normalBit | ((7 ^ normalBit) << 3);
        }
        for (int dof = 0; dof < 6; dof++)
        {
            if ((fixedDofs & (1 << dof)) != 0) continue;
            var (f, m) = Direction(World, dof);
            double g = f.Dot(node.Permanent.Force) + m.Dot(node.Permanent.Moment);
            double q = f.Dot(node.Reference.Force) + m.Dot(node.Reference.Moment);
            terms.Clear();
            terms.Add((0, q));
            foreach (var e in ends)
            {
                var span = _spans[e.Member];
                // Стержень прикладывает к узлу +усилие сечения начала, −усилие сечения конца.
                g += e.IsJ ? span.Expression(terms, s: span.Length, d: 0, -1 * f, -1 * m)
                           : span.Expression(terms, s: 0, d: 0, f, m);
            }
            if (g != 0 || terms.Any(t => t.Item2 != 0))
                _equilibriumRows[index, dof] = _builder.AddRow(-g, -g, terms);
        }
    }

    void Plane(Span span)
    {
        // Если нагрузка лежит в плоскости, начальные нулевые компоненты остаются нулевыми по длине.
        _builder.AddRow(0, 0, [(span.FirstColumn + _normalIndex, 1)]);
        for (int k = 0; k < 3; k++)
            if (k != _normalIndex) _builder.AddRow(0, 0, [(span.FirstColumn + 3 + k, 1)]);
    }

    void Release(Span span, double s, int mask)
    {
        if (mask == 0) return;
        FrameVector[] basis = [span.X, span.Y, span.Z];
        for (int dof = 0; dof < 6; dof++)
        {
            if ((mask & (1 << dof)) == 0) continue;
            var (f, m) = Direction(basis, dof);
            var terms = new List<(int, double)>(7);
            double g = span.Expression(terms, s, 0, f, m);
            _builder.AddRow(-g, -g, terms);
        }
    }

    static (FrameVector F, FrameVector M) Direction(FrameVector[] basis, int dof) =>
        dof < 3 ? (basis[dof], default) : (default, basis[dof - 3]);

    int Divisions(Span span) => span.Member.Permanent == default && span.Member.Reference == default ? 1 : _divisions;

    void Capacity(int memberIndex)
    {
        var span = _spans[memberIndex];
        int n = Divisions(span);
        var section = span.Member.Section;
        var planes = _inner ? section.Inner : section.Outer ?? section.Inner;
        double step = span.Length / n;
        for (int i = 0; i <= n; i++)
        {
            double s = i == n ? span.Length : i * step;
            Add(i, s, 0);
            // Для кубики контрольные точки Бернштейна: P(a), P(a)+h/3 P'(a), P(b)−h/3 P'(b), P(b).
            // Выпуклость их оболочки гарантирует соблюдение неравенства по всей длине интервала.
            if (!_inner || n == 1 && span.Member.Permanent == default && span.Member.Reference == default) continue;
            if (i > 0) Add(i, s, -step / 3);
            if (i < n) Add(i, s, step / 3);
        }

        void Add(int station, double s, double d)
        {
            if (section.Envelope is { Count: > 0 }) _sites[memberIndex].Add(new(station, s, d, planes));
            foreach (var plane in section.Envelope ?? planes) AddCapacityRow(memberIndex, station, s, d, plane);
        }
    }

    readonly List<(int, double)> _capacityTerms = new(7);

    void AddCapacityRow(int index, int station, double s, double d, FrameYieldPlane plane)
    {
        var span = _spans[index];
        _capacityTerms.Clear();
        double g = span.Expression(_capacityTerms, s, d, plane.A * span.X, plane.B * span.Y + plane.C * span.Z);
        int row = _builder.AddRow(-Inf, plane.Resistance - g, _capacityTerms);
        if (!_inner) _yieldRows[index].Add(new(row, station, plane));
    }

    bool AddViolated(double[] solution, bool allViolated)
    {
        bool changed = false;
        for (int i = 0; i < _spans.Length; i++)
            foreach (var site in _sites[i])
            {
                var span = _spans[i];
                var (n, my, mz) = span.Efforts(solution, site.Position, site.Derivative);
                double largest = 0;
                int worst = -1;
                for (int p = 0; p < site.Planes.Count; p++)
                {
                    var plane = site.Planes[p];
                    double violation = plane.A * n + plane.B * my + plane.C * mz - plane.Resistance;
                    if (violation <= 1e-8 * Math.Max(1, Math.Abs(plane.Resistance)) || site.Added.Contains(p)) continue;
                    if (allViolated) Add(p);
                    else if (violation > largest) (largest, worst) = (violation, p);
                }
                if (worst >= 0) Add(worst);

                void Add(int p)
                {
                    site.Added.Add(p);
                    AddCapacityRow(i, site.Station, site.Position, site.Derivative, site.Planes[p]);
                    changed = true;
                }
            }
        return changed;
    }

    /// <summary>Перемещения и повороты узлов механизма: двойственные переменные уравнений равновесия
    /// (знак −dual, как у скачков шарниров); закреплённым и отсутствующим строкам соответствует 0.</summary>
    public (IReadOnlyList<FrameVector> Displacements, IReadOnlyList<FrameVector> Rotations) ExtractDisplacements(LpResult lp)
    {
        int count = _equilibriumRows.GetLength(0);
        var displacements = new FrameVector[count];
        var rotations = new FrameVector[count];
        for (int i = 0; i < count; i++)
        {
            displacements[i] = new(Dual(i, 0, lp), Dual(i, 1, lp), Dual(i, 2, lp));
            rotations[i] = new(Dual(i, 3, lp), Dual(i, 4, lp), Dual(i, 5, lp));
        }
        return (displacements, rotations);

        double Dual(int node, int dof, LpResult solution)
        {
            int row = _equilibriumRows[node, dof];
            return row >= 0 ? -solution.RowDual[row] : 0;
        }
    }

    public IReadOnlyList<FrameHinge> ExtractHinges(LpResult lp,
        IReadOnlyList<FrameVector>? displacements = null, IReadOnlyList<FrameVector>? rotations = null)
    {
        var hinges = new List<FrameHinge>();
        for (int i = 0; i < _spans.Length; i++)
        {
            var span = _spans[i];
            int n = Divisions(span);
            var jumps = new FrameVector[n + 1];
            foreach (var r in _yieldRows[i])
            {
                var p = r.Plane;
                jumps[r.Station] += -lp.RowDual[r.Row] * new FrameVector(p.A, p.B, p.C);
            }
            double max = jumps.Max(j => j.Length);
            for (int j = 0; j <= n; j++)
            {
                var jump = jumps[j];
                if (jump.Length <= max * 1e-8 || jump.Length <= 1e-13) continue;
                if (_normalIndex >= 0)
                {
                    var normal = World[_normalIndex];
                    double y = normal.Dot(span.Y), z = normal.Dot(span.Z);
                    double rotation = y * jump.Y + z * jump.Z;
                    jump = new(jump.X, rotation * y, rotation * z);
                    if (jump.Length <= max * 1e-8 || jump.Length <= 1e-13) continue;
                }
                double distance = span.Length * j / n;
                var displacement = displacements == null ? default : HingeDisplacement(span, j, n, jumps, displacements, rotations!);
                hinges.Add(new(span.Member.Tag, distance, span.Origin + distance * span.X, jump.X, jump.Y, jump.Z, displacement));
            }
        }
        return hinges;

        // Перемещение точки станции j со стороны начала стержня: узел I, его поворот
        // и вклады скачков станций раньше j (поворот — вокруг точки шарнира, удлинение — вдоль оси).
        FrameVector HingeDisplacement(Span span, int station, int divisions, FrameVector[] jumps,
            IReadOnlyList<FrameVector> nodeDisplacements, IReadOnlyList<FrameVector> nodeRotations)
        {
            double s = span.Length * station / divisions;
            var u = nodeDisplacements[span.Member.I] + nodeRotations[span.Member.I].Cross(s * span.X);
            for (int k = 0; k < station; k++)
            {
                var earlier = EffectiveJump(jumps[k], span);
                double sk = span.Length * k / divisions;
                var theta = earlier.Y * span.Y + earlier.Z * span.Z;
                u += theta.Cross((s - sk) * span.X) + earlier.X * span.X;
            }
            return u;
        }

        FrameVector EffectiveJump(FrameVector jump, Span span)
        {
            if (_normalIndex < 0) return jump;
            var normal = World[_normalIndex];
            double y = normal.Dot(span.Y), z = normal.Dot(span.Z);
            double rotation = y * jump.Y + z * jump.Z;
            return new(jump.X, rotation * y, rotation * z);
        }
    }

    sealed class Span
    {
        public FrameMember Member { get; }
        public FrameVector Origin { get; }
        public FrameVector X { get; }
        public FrameVector Y => Member.LocalY;
        public FrameVector Z { get; }
        public double Length { get; }
        public int FirstColumn { get; }

        public Span(FrameMember member, FrameVector start, FrameVector end, int firstColumn)
        {
            Member = member;
            Origin = start;
            Length = (end - start).Length;
            X = (1 / Length) * (end - start);
            Z = X.Cross(Y);
            FirstColumn = firstColumn;
        }

        // Уравнения сечения: F' = −q и M' = −X×F. Строка использует (F+dF', M+dM').
        public double Expression(List<(int, double)> terms, double s, double d, FrameVector f, FrameVector m)
        {
            var mx = m.Cross(X);
            var f0 = f - (s + d) * mx;
            terms.Add((FirstColumn, f0.X));
            terms.Add((FirstColumn + 1, f0.Y));
            terms.Add((FirstColumn + 2, f0.Z));
            terms.Add((FirstColumn + 3, m.X));
            terms.Add((FirstColumn + 4, m.Y));
            terms.Add((FirstColumn + 5, m.Z));
            var q = LoadPart(Member.Reference, s, d);
            var g = LoadPart(Member.Permanent, s, d);
            terms.Add((0, -f.Dot(q.Force) + mx.Dot(q.Moment)));
            return -f.Dot(g.Force) + mx.Dot(g.Moment);
        }

        public (double N, double My, double Mz) Efforts(double[] u, double s, double d)
        {
            int c = FirstColumn;
            var f0 = new FrameVector(u[c], u[c + 1], u[c + 2]);
            var m0 = new FrameVector(u[c + 3], u[c + 4], u[c + 5]);
            var q = LoadPart(Member.Reference, s, d);
            var g = LoadPart(Member.Permanent, s, d);
            var f = f0 - g.Force - u[0] * q.Force;
            var m = m0 + X.Cross(-(s + d) * f0 + g.Moment + u[0] * q.Moment);
            return (f.Dot(X), m.Dot(Y), m.Dot(Z));
        }

        FrameAction LoadPart(FrameLineLoad load, double s, double d)
        {
            var dq = load.End - load.Start;
            double t = s / Length;
            var intensity = load.Start + t * dq;
            var force = s * (load.Start + (t / 2) * dq);
            var moment = (s * s / 2) * (load.Start + (t / 3) * dq);
            return new(force + d * intensity, moment + d * force);
        }
    }
}
