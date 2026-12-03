using CSfea.Sparse;

namespace CSfea.Core;

/// <summary>
/// Жёсткая связь ведомого узла с ведущим. <paramref name="Mask"/> — подчинённые DOF ведомого (бит i — DOF i:
/// ux, uy, uz, θx, θy, θz): для перемещения u_s,i = u_m,i + (θ_m × r)_i, для поворота θ_s,i = θ_m,i;
/// неподчинённые DOF ведомого остаются свободными. <paramref name="EqualDofs"/> — объединение перемещений
/// (ЛИРА, документ 5): u_s,i = u_m,i по всем DOF маски, без поворотного члена θ × r.
/// </summary>
public readonly record struct RigidLink(int Master, int Slave, int Mask = RigidLink.All, bool EqualDofs = false)
{
    /// <summary>Все 6 DOF (жёсткое тело «Beam»).</summary>
    public const int All = 0x3F;

    /// <summary>Только перемещения (жёсткое тело «Bar»): повороты ведомого свободны.</summary>
    public const int Translations = 0x07;
}

/// <summary>
/// Ограничение поворота узла: θ·a = 0 — поворот вокруг оси a (общие оси, нормируется внутри) запрещён, повороты вокруг
/// перпендикулярных осей свободны. Нужен шарниру наклонной кромки пластины: закрепить поворот вокруг оси, не
/// совпадающей с общими осями, маской нельзя. Несколько ограничений одного узла складываются (две непараллельные оси
/// оставляют поворот только вокруг их общей нормали, три — закрепляют все повороты).
/// </summary>
public readonly record struct NodeAxisConstraint(int Node, double Ax, double Ay, double Az);

/// <summary>
/// Жёсткие тела и объединения перемещений (MPC) исключением ведомых DOF: u = T·u_red, где u_red — все DOF, кроме ведомых.
/// K_red = Tᵀ·K·T, F_red = Tᵀ·F. Связь <b>линеаризована</b> (малые повороты ведущего: θ × r),
/// поэтому в геометрически нелинейном расчёте она точна лишь при поворотах ≪ 1 рад.
/// Цепочки (ведомый одной связи — ведущий другой) и повторное подчинение DOF запрещены.
/// Ограничения осей поворота (<see cref="NodeAxisConstraint"/>) исключают компоненты поворота узла через свободные
/// компоненты того же узла; поворот ведущего жёсткой связи может быть ограничен — строки ведомых выражаются через его
/// свободные компоненты. Ограничивать поворот, уже подчинённый жёсткой связи, нельзя.
/// Сетка — 6 DOF/узел.
/// </summary>
public sealed class RigidLinks
{
    private readonly int _ndof;
    // Для каждой строки T: (индекс в u_red, коэффициент). Не ведомые DOF — одна единица.
    private readonly (int Col, double Coef)[][] _rows;
    private readonly int[] _fullToReduced;   // −1 для ведомых DOF
    private readonly int[] _reducedToFull;

    /// <summary>Связи.</summary>
    public IReadOnlyList<RigidLink> Links { get; }

    /// <summary>Ограничения осей поворота узлов.</summary>
    public IReadOnlyList<NodeAxisConstraint> AxisConstraints { get; }

    /// <summary>Размер полного пространства DOF.</summary>
    public int NDof => _ndof;

    /// <summary>Размер редуцированного пространства (без ведомых DOF).</summary>
    public int NReduced => _reducedToFull.Length;

    public RigidLinks(double[][] nodes, IReadOnlyList<RigidLink> links, IReadOnlyList<NodeAxisConstraint>? axes = null)
    {
        Links = links;
        AxisConstraints = axes ?? [];
        _ndof = 6 * nodes.Length;
        var slaveDofs = new Dictionary<int, (int Master, int Comp, bool Equal)>();
        var masters = new HashSet<int>();
        var slaves = new HashSet<int>();
        foreach (var l in links)
        {
            if (l.Master == l.Slave)
                throw new ArgumentException($"Жёсткая связь узла {l.Master} с самим собой.");
            if (l.Master < 0 || l.Master >= nodes.Length || l.Slave < 0 || l.Slave >= nodes.Length)
                throw new ArgumentException($"Жёсткая связь {l.Master}→{l.Slave}: узел вне диапазона.");
            masters.Add(l.Master);
            slaves.Add(l.Slave);
            if ((l.Mask & RigidLink.All) == 0 || (l.Mask & ~RigidLink.All) != 0)
                throw new ArgumentException($"Жёсткая связь {l.Master}→{l.Slave}: недопустимая маска DOF 0x{l.Mask:X}.");
            for (int c = 0; c < 6; c++)
                if ((l.Mask & (1 << c)) != 0 && !slaveDofs.TryAdd(6 * l.Slave + c, (l.Master, c, l.EqualDofs)))
                    throw new ArgumentException(
                        $"DOF {c} узла {l.Slave} подчинён нескольким жёстким связям.");
        }
        foreach (int s in slaves)
            if (masters.Contains(s))
                throw new ArgumentException(
                    $"Цепочка жёстких связей через узел {s} (он ведомый и ведущий одновременно) не поддерживается — " +
                    "подчините все узлы тела одному ведущему.");

        var axisRows = AxisRows(nodes.Length, AxisConstraints, slaveDofs);

        _fullToReduced = new int[_ndof];
        var red = new List<int>(_ndof);
        for (int i = 0; i < _ndof; i++)
        {
            if (slaveDofs.ContainsKey(i) || axisRows.ContainsKey(i)) { _fullToReduced[i] = -1; continue; }
            _fullToReduced[i] = red.Count;
            red.Add(i);
        }
        _reducedToFull = red.ToArray();

        // Строка в полных DOF → в редуцированные; ведомый оси раскрывается своей строкой (через свободные DOF узла).
        (int, double)[] Map(IEnumerable<(int Full, double Coef)> terms)
        {
            var list = new List<(int, double)>();
            foreach (var (full, coef) in terms)
            {
                if (axisRows.TryGetValue(full, out var axisRow))
                    foreach (var (f2, c2) in axisRow) list.Add((_fullToReduced[f2], coef * c2));
                else list.Add((_fullToReduced[full], coef));
            }
            return list.ToArray();
        }

        _rows = new (int, double)[_ndof][];
        for (int i = 0; i < _ndof; i++)
        {
            if (axisRows.TryGetValue(i, out var own)) { _rows[i] = Map(own); continue; }
            if (!slaveDofs.TryGetValue(i, out var sm)) { _rows[i] = new[] { (_fullToReduced[i], 1.0) }; continue; }
            int m = sm.Master, s = i / 6, c = sm.Comp;
            int F(int comp) => 6 * m + comp;
            if (c >= 3 || sm.Equal) { _rows[i] = Map([(F(c), 1.0)]); continue; }
            double rx = nodes[s][0] - nodes[m][0], ry = nodes[s][1] - nodes[m][1], rz = nodes[s][2] - nodes[m][2];
            // u_s = u_m + θ × r: (θy·rz − θz·ry, θz·rx − θx·rz, θx·ry − θy·rx).
            _rows[i] = Map(c switch
            {
                0 => [(F(0), 1.0), (F(4), rz), (F(5), -ry)],
                1 => [(F(1), 1.0), (F(5), rx), (F(3), -rz)],
                _ => [(F(2), 1.0), (F(3), ry), (F(4), -rx)],
            });
        }
    }

    /// <summary>
    /// Строки ведомых поворотов ограничений осей (полный DOF → свободные полные DOF того же узла с коэффициентами).
    /// Оси узла ортонормируются (Грам–Шмидт, почти параллельные отбрасываются) → ранг r. r = 1, ось m: ведомый θk,
    /// k = argmax|m_k|, θk = Σ_{j≠k} (−m_j/m_k)·θj. r = 2: разрешён поворот только вокруг n = m1 × m2, ведомые — две
    /// компоненты кроме k = argmax|n_k|, θj = (n_j/n_k)·θk. r = 3 — все три поворота нулевые (пустые строки).
    /// </summary>
    static Dictionary<int, (int Full, double Coef)[]> AxisRows(int nodeCount, IReadOnlyList<NodeAxisConstraint> axes,
        Dictionary<int, (int Master, int Comp, bool Equal)> slaveDofs)
    {
        var rows = new Dictionary<int, (int, double)[]>();
        foreach (var g in axes.GroupBy(a => a.Node))
        {
            int node = g.Key;
            if (node < 0 || node >= nodeCount) throw new ArgumentException($"Ограничение оси поворота: узел {node} вне диапазона.");
            var basis = new List<double[]>();
            foreach (var a in g)
            {
                double[] v = [a.Ax, a.Ay, a.Az];
                if (!v.All(double.IsFinite)) throw new ArgumentException($"Ограничение оси поворота узла {node}: ось не число.");
                foreach (var b in basis)
                {
                    double d = v[0] * b[0] + v[1] * b[1] + v[2] * b[2];
                    for (int i = 0; i < 3; i++) v[i] -= d * b[i];
                }
                double len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
                double scale = Math.Sqrt(a.Ax * a.Ax + a.Ay * a.Ay + a.Az * a.Az);
                if (len > 1e-9 * Math.Max(scale, 1e-300)) basis.Add([v[0] / len, v[1] / len, v[2] / len]);
            }
            if (basis.Count == 0) throw new ArgumentException($"Ограничение оси поворота узла {node}: нулевая ось.");

            int Dof(int c) => 6 * node + 3 + c;
            void Slave(int c, (int, double)[] row)
            {
                if (slaveDofs.ContainsKey(Dof(c)))
                    throw new ArgumentException(
                        $"Поворот {c} узла {node} подчинён жёсткой связи — ограничение оси поворота с ней несовместимо.");
                rows[Dof(c)] = row;
            }
            const double tiny = 1e-15;
            if (basis.Count == 3)
            {
                for (int c = 0; c < 3; c++) Slave(c, []);
                continue;
            }
            if (basis.Count == 1)
            {
                var m = basis[0];
                int k = ArgMaxAbs(m);
                Slave(k, Enumerable.Range(0, 3).Where(j => j != k && Math.Abs(m[j]) > tiny)
                    .Select(j => (Dof(j), -m[j] / m[k])).ToArray());
                continue;
            }
            var n = Cross(basis[0], basis[1]);
            int kk = ArgMaxAbs(n);
            for (int j = 0; j < 3; j++)
                if (j != kk) Slave(j, Math.Abs(n[j]) > tiny ? [(Dof(kk), n[j] / n[kk])] : []);
        }
        // свободные DOF строк осей не должны быть ведомыми жёстких связей
        foreach (var row in rows.Values)
            foreach (var (free, _) in row)
                if (slaveDofs.ContainsKey(free))
                    throw new ArgumentException(
                        $"Поворот {free % 6 - 3} узла {free / 6}: ограничение оси поворота ссылается на DOF, подчинённый жёсткой связи.");
        return rows;
    }

    static int ArgMaxAbs(double[] v) => Math.Abs(v[0]) >= Math.Abs(v[1])
        ? (Math.Abs(v[0]) >= Math.Abs(v[2]) ? 0 : 2)
        : (Math.Abs(v[1]) >= Math.Abs(v[2]) ? 1 : 2);

    static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

    /// <summary>Является ли полный DOF ведомым.</summary>
    public bool IsSlave(int dof) => _fullToReduced[dof] < 0;

    /// <summary>Индекс полного DOF в редуцированном пространстве (−1 для ведомого).</summary>
    public int ToReducedIndex(int dof) => _fullToReduced[dof];

    /// <summary>Полный DOF редуцированного индекса.</summary>
    public int ToFullIndex(int reduced) => _reducedToFull[reduced];

    /// <summary>Строка T для полного DOF: (индекс в u_red, коэффициент).</summary>
    public IReadOnlyList<(int Col, double Coef)> Row(int dof) => _rows[dof];

    /// <summary>K_red = Tᵀ·K·T.</summary>
    public CooMatrix ReduceMatrix(CooMatrix k)
    {
        var csc = k.ToCsc();
        var res = new CooMatrix(NReduced, NReduced, csc.Nnz);
        for (int c = 0; c < csc.Cols; c++)
        {
            var rowC = _rows[c];
            for (int p = csc.ColPtr[c]; p < csc.ColPtr[c + 1]; p++)
            {
                double v = csc.Values[p];
                if (v == 0.0) continue;
                foreach (var (a, ta) in _rows[csc.RowIdx[p]])
                    foreach (var (b, tb) in rowC)
                        res.Add(a, b, ta * v * tb);
            }
        }
        return res;
    }

    /// <summary>F_red = Tᵀ·F.</summary>
    public double[] ReduceVector(double[] f)
    {
        var r = new double[NReduced];
        for (int i = 0; i < _ndof; i++)
        {
            double fi = f[i];
            if (fi == 0.0) continue;
            foreach (var (a, t) in _rows[i]) r[a] += t * fi;
        }
        return r;
    }

    /// <summary>u = T·u_red.</summary>
    public double[] Expand(double[] uRed)
    {
        var u = new double[_ndof];
        for (int i = 0; i < _ndof; i++)
        {
            double s = 0.0;
            foreach (var (a, t) in _rows[i]) s += t * uRed[a];
            u[i] = s;
        }
        return u;
    }

    /// <summary>Сужение полного вектора на редуцированные DOF (без пересчёта ведомых).</summary>
    public double[] Restrict(double[] u)
    {
        var r = new double[NReduced];
        for (int a = 0; a < r.Length; a++) r[a] = u[_reducedToFull[a]];
        return r;
    }

    /// <summary>Перевести закреплённые DOF в редуцированное пространство; ведомый DOF закреплять нельзя.</summary>
    public int[] ReduceFixedDofs(int[] fixedDofs)
    {
        var r = new int[fixedDofs.Length];
        for (int t = 0; t < fixedDofs.Length; t++)
        {
            int d = fixedDofs[t];
            if (IsSlave(d))
                throw new InvalidOperationException(
                    $"Закреплён DOF {d % 6} узла {d / 6}, подчинённый жёсткой связи; закрепите ведущий узел.");
            r[t] = _fullToReduced[d];
        }
        return r;
    }
}
