using CSlimit.Geometry;
using CSlimit.Lp;

namespace CSlimit.Plates;

/// <summary>Размещение неизвестных ЛП: WCol — столбец прогиба вершины (−1 — закреплена);
/// по сторонам — столбцы θ⁺, θ⁻, строка связи и моменты Йохансена (−1 — сторона не участвует).</summary>
internal sealed class PlateLimitLpLayout
{
    public required int[] WCol { get; init; }
    public required int[] PosCol { get; init; }
    public required int[] NegCol { get; init; }
    public required int[] Row { get; init; }
    public required double[] MPos { get; init; }
    public required double[] MNeg { get; init; }
    public required double[] Length { get; init; }
    public int NormRow { get; set; } = -1;
    public string? Error { get; set; }
    /// <summary>Error — вырожденная разбивка (ошибка исходных данных), а не отсутствие механизма.</summary>
    public bool Degenerate { get; set; }
}

/// <summary>Кинематическая задача ЛП: min Σ ℓ(m⁺θ⁺ + m⁻θ⁻) при θ⁺ − θ⁻ = g_L·n − g_R·n и работе эталонной нагрузки = 1.</summary>
internal static class PlateLimitLp
{
    public static (LinearProgram? Lp, PlateLimitLpLayout Layout) Assemble(PlateLimitModel model, PlateLimitMesh mesh)
    {
        int nv = mesh.Vertices.Length, ne = mesh.Edges.Length;
        var b = new LinearProgramBuilder();
        var wCol = new int[nv];
        for (int v = 0; v < nv; v++)
            wCol[v] = mesh.FixedVertex[v] ? -1 : b.AddColumn(0, double.NegativeInfinity, double.PositiveInfinity);
        var layout = new PlateLimitLpLayout
        {
            WCol = wCol, PosCol = Filled(ne), NegCol = Filled(ne), Row = Filled(ne),
            MPos = new double[ne], MNeg = new double[ne], Length = new double[ne],
        };
        if (wCol.All(c => c < 0))
        {
            layout.Error = "Все точки плиты закреплены — механизма разрушения нет.";
            return (null, layout);
        }

        // Треугольник-игла (высота ~1e-9 габарита) даёт градиенты ~1e9 и выше: HiGHS не принимает такую матрицу
        // (kLoadError), Clarabel не сходится. Понятная причина вместо отказа решателя.
        double minTwoA = 1e-14 * mesh.Scale * mesh.Scale;
        for (int t = 0; t < mesh.Triangles.Length; t++)
        {
            var (a, bb, c) = mesh.Triangles[t];
            Pt p1 = mesh.Vertices[a], p2 = mesh.Vertices[bb], p3 = mesh.Vertices[c];
            if (Math.Abs(Geom2D.Cross(p2 - p1, p3 - p1)) > minTwoA) continue;
            var at = (1.0 / 3) * (p1 + p2 + p3);
            layout.Error = FormattableString.Invariant(
                $"Вырожденный треугольник разбивки у точки ({at.X:0.###}; {at.Y:0.###}) м: линия излома пользователя почти совпадает с контуром или другой линией. Поставьте её концы точно на контур или отодвиньте линию.");
            layout.Degenerate = true;
            return (null, layout);
        }
        var grad = Enumerable.Range(0, mesh.Triangles.Length).Select(t => Gradient(mesh, t)).ToArray();
        for (int e = 0; e < ne; e++)
        {
            var edge = mesh.Edges[e];
            if (edge.Kind is MeshEdgeKind.FreeBoundary or MeshEdgeKind.SimpleBoundary) continue;
            var d = mesh.Vertices[edge.B] - mesh.Vertices[edge.A];
            double len = d.Length, nx = d.Y / len, ny = -d.X / len; // нормаль от Left к Right
            var terms = new List<(int Col, double A)>();
            void AddSide(int t, double sign)
            {
                var (vs, gx, gy) = grad[t];
                for (int k = 0; k < 3; k++)
                {
                    int col = wCol[vs[k]];
                    // строка: θ⁺ − θ⁻ − θ(w) = 0, θ(w) = g_L·n − g_R·n
                    if (col >= 0) terms.Add((col, -sign * (gx[k] * nx + gy[k] * ny)));
                }
            }
            AddSide(edge.Left, +1);
            if (edge.Right >= 0) AddSide(edge.Right, -1);
            if (terms.Count == 0) continue; // обе стороны неподвижны (внутри колонны)
            if (mesh.HingeAllowed is { } allowed && !allowed[e])
            {
                b.AddRow(0, 0, terms); // схема пользователя: излом здесь запрещён, θ = 0
                continue;
            }

            var (mPos, mNeg) = HingeMoments(model, mesh, edge, nx, ny);
            int pos = b.AddColumn(len * mPos, 0, double.PositiveInfinity);
            int neg = b.AddColumn(len * mNeg, 0, double.PositiveInfinity);
            terms.Add((pos, 1));
            terms.Add((neg, -1));
            layout.PosCol[e] = pos; layout.NegCol[e] = neg;
            layout.MPos[e] = mPos; layout.MNeg[e] = mNeg; layout.Length[e] = len;
            layout.Row[e] = b.AddRow(0, 0, terms);
        }

        var f = new double[nv];
        for (int t = 0; t < mesh.Triangles.Length; t++)
        {
            if (mesh.RigidTriangle[t] || mesh.TriangleLoad[t] == 0) continue;
            double share = mesh.TriangleLoad[t] * mesh.TriangleArea(t) / 3;
            var (a, bb, c) = mesh.Triangles[t];
            f[a] += share; f[bb] += share; f[c] += share;
        }
        for (int v = 0; v < nv; v++) f[v] += mesh.VertexForce[v];
        var norm = Enumerable.Range(0, nv).Where(v => wCol[v] >= 0 && f[v] != 0).Select(v => (wCol[v], f[v])).ToList();
        if (norm.Count == 0)
        {
            layout.Error = "Нагрузка приходится только на закреплённые точки — работа нагрузки на любом механизме равна нулю.";
            return (null, layout);
        }
        layout.NormRow = b.AddRow(1, 1, norm);
        return (b.Build(), layout);
    }

    static int[] Filled(int n) => Enumerable.Repeat(-1, n).ToArray();

    /// <summary>Производные функций формы линейного треугольника: ∂w/∂x = Σ gx·w, ∂w/∂y = Σ gy·w.</summary>
    static (int[] V, double[] Gx, double[] Gy) Gradient(PlateLimitMesh mesh, int t)
    {
        var (a, b, c) = mesh.Triangles[t];
        var p1 = mesh.Vertices[a]; var p2 = mesh.Vertices[b]; var p3 = mesh.Vertices[c];
        double twoA = (p2.X - p1.X) * (p3.Y - p1.Y) - (p3.X - p1.X) * (p2.Y - p1.Y);
        return ([a, b, c],
            [(p2.Y - p3.Y) / twoA, (p3.Y - p1.Y) / twoA, (p1.Y - p2.Y) / twoA],
            [(p3.X - p2.X) / twoA, (p1.X - p3.X) / twoA, (p2.X - p1.X) / twoA]);
    }

    /// <summary>Моменты на стороне: у жёсткого треугольника (колонна) берётся сторона плиты; между зонами — меньший.</summary>
    static (double Pos, double Neg) HingeMoments(PlateLimitModel model, PlateLimitMesh mesh, MeshEdge edge, double nx, double ny)
    {
        PlateMoments? Of(int t) => t < 0 ? null : mesh.TriangleMoments[t];
        var l = Of(edge.Left); var r = Of(edge.Right);
        if (l is null && r is null) return (0, 0);
        if (l is null) return (r!.PositiveAcross(nx, ny), r.NegativeAcross(nx, ny));
        if (r is null) return (l.PositiveAcross(nx, ny), l.NegativeAcross(nx, ny));
        return (Math.Min(l.PositiveAcross(nx, ny), r.PositiveAcross(nx, ny)),
                Math.Min(l.NegativeAcross(nx, ny), r.NegativeAcross(nx, ny)));
    }
}
