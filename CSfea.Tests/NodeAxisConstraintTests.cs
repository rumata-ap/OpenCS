using CSfea.Core;

namespace CSfea.Tests;

/// <summary>Ограничение «поворот узла вокруг оси = 0» (θ·a = 0) исключением DOF в <see cref="RigidLinks"/>.</summary>
public class NodeAxisConstraintTests
{
    static readonly double[][] One = [[0, 0, 0]];

    [Fact]
    public void Axis_along_x_eliminates_theta_x_with_zero_row()
    {
        var rl = new RigidLinks(One, [], [new NodeAxisConstraint(0, 1, 0, 0)]);
        Assert.True(rl.IsSlave(3));
        Assert.Empty(rl.Row(3));
        Assert.Equal(5, rl.NReduced);
    }

    [Fact]
    public void Skew_axis_keeps_rotation_about_perpendicular_free()
    {
        double c = Math.Cos(Math.PI / 6), s = Math.Sin(Math.PI / 6);
        var rl = new RigidLinks(One, [], [new NodeAxisConstraint(0, c, s, 0)]);
        // свободный поворот вокруг (−s, c, 0): θ = (−s, c, 0) удовлетворяет θ·m = 0
        var uRed = new double[rl.NReduced];
        uRed[rl.ToReducedIndex(4)] = c;   // θy свободна (|m_x| > |m_y| → ведомая θx)
        var u = rl.Expand(uRed);
        Assert.Equal(-s, u[3], 12);
        Assert.Equal(c, u[4], 12);
        Assert.Equal(0, c * u[3] + s * u[4], 12);
    }

    [Fact]
    public void Two_axes_in_plane_leave_only_normal_rotation()
    {
        var rl = new RigidLinks(One, [], [new NodeAxisConstraint(0, 1, 1, 0), new NodeAxisConstraint(0, 1, -1, 0)]);
        Assert.True(rl.IsSlave(3) && rl.IsSlave(4) && !rl.IsSlave(5));
        Assert.Empty(rl.Row(3));
        Assert.Empty(rl.Row(4));
    }

    [Fact]
    public void Three_axes_fix_all_rotations_and_parallel_axes_collapse()
    {
        var all = new RigidLinks(One, [], [new(0, 1, 0, 0), new(0, 0, 1, 0), new(0, 0, 0, 1)]);
        Assert.Equal(3, all.NReduced);
        var same = new RigidLinks(One, [], [new(0, 2, 0, 0), new(0, -1, 0, 0)]);
        Assert.Equal(5, same.NReduced);
    }

    [Fact]
    public void Conflict_with_rigid_link_slave_rotation_throws()
    {
        double[][] two = [[0, 0, 0], [1, 0, 0]];
        Assert.Throws<ArgumentException>(() =>
            new RigidLinks(two, [new RigidLink(0, 1)], [new NodeAxisConstraint(1, 1, 0, 0)]));
    }

    [Fact]
    public void Axis_on_rigid_link_master_is_substituted_into_slave_rows()
    {
        // ведущий 0 с θx = 0 (ось X); ведомый 1 в (0, 1, 0): uz_1 = uz_0 + θx_0·ry − θy_0·rx = uz_0
        double[][] two = [[0, 0, 0], [0, 1, 0]];
        var rl = new RigidLinks(two, [new RigidLink(0, 1)], [new NodeAxisConstraint(0, 1, 0, 0)]);
        var uRed = new double[rl.NReduced];
        for (int i = 0; i < uRed.Length; i++) uRed[i] = 1;   // все свободные DOF = 1
        var u = rl.Expand(uRed);
        Assert.Equal(0, u[3]);
        Assert.Equal(1, u[6 + 2], 12);                        // без вклада θx ведущего
        Assert.Equal(0, u[6 + 3]);                            // поворот ведомого = θx ведущего = 0
    }

    [Fact]
    public void Axis_constraint_alone_creates_links_in_mesh()
    {
        var mesh = new StructuralMesh(One, null, null, null, [new NodeAxisConstraint(0, 0, 1, 0)]);
        Assert.NotNull(mesh.Links);
        Assert.Single(mesh.Links!.AxisConstraints);
        Assert.Empty(mesh.Links.Links);
    }

    const double E = 30e9, Nu = 0.2, T = 0.05, L = 1.0, F = 1e3;
    const int Div = 8;

    static int Node(int i, int j) => j * (Div + 1) + i;

    /// <summary>
    /// Шарнирно опёртая квадратная пластина L × L (Div × Div Q4), узловые силы F·(доля площади). Перемещения в плоскости и
    /// θz закреплены во всех узлах. Неповёрнутая: на кромках uz = 0 и поворот вокруг нормали кромки в плоскости — маской
    /// (y = const → θy, x = const → θx); повёрнутая на φ вокруг Z: то же через <see cref="NodeAxisConstraint"/> по оси
    /// m = Z × t. Прогиб центра совпадает.
    /// </summary>
    static double CenterDeflection(double phi, bool axes = true)
    {
        double c = Math.Cos(phi), s = Math.Sin(phi);
        var nodes = new double[(Div + 1) * (Div + 1)][];
        for (int j = 0; j <= Div; j++)
            for (int i = 0; i <= Div; i++)
            {
                double x = i * L / Div, y = j * L / Div;
                nodes[Node(i, j)] = [c * x - s * y, s * x + c * y, 0];
            }
        var section = new LinearLaminateResponse(PlateBuilder.Plate(E, Nu, T));
        var shells = new List<StructuralShell>();
        for (int j = 0; j < Div; j++)
            for (int i = 0; i < Div; i++)
                shells.Add(new StructuralShell([Node(i, j), Node(i + 1, j), Node(i + 1, j + 1), Node(i, j + 1)], section));

        var fixedDofs = new SortedSet<int>();
        var constraints = new List<NodeAxisConstraint>();
        void Edge(int n, double tx, double ty)   // t — направление кромки в неповёрнутых осях
        {
            fixedDofs.Add(6 * n + 2);
            // m = Z × t = (−ty, tx) — ось закреплённого поворота (неповёрнутые оси), повернуть на φ
            double mx = -ty, my = tx;
            if (phi == 0)
            {
                // ось вдоль X или Y → маска
                fixedDofs.Add(6 * n + (Math.Abs(mx) > 0.5 ? 3 : 4));
            }
            else if (axes) constraints.Add(new NodeAxisConstraint(n, c * mx - s * my, s * mx + c * my, 0));
        }
        for (int k = 0; k <= Div; k++)
        {
            Edge(Node(k, 0), 1, 0);
            Edge(Node(k, Div), 1, 0);
            Edge(Node(0, k), 0, 1);
            Edge(Node(Div, k), 0, 1);
        }
        for (int n = 0; n < nodes.Length; n++)
        {
            fixedDofs.Add(6 * n);
            fixedDofs.Add(6 * n + 1);
            fixedDofs.Add(6 * n + 5);
        }
        var mesh = new StructuralMesh(nodes, shells, null, null, constraints);
        var f = new double[mesh.NDof];
        double h = L / Div;
        for (int j = 0; j <= Div; j++)
            for (int i = 0; i <= Div; i++)
                f[6 * Node(i, j) + 2] = -F * h * h * (i == 0 || i == Div ? 0.5 : 1) * (j == 0 || j == Div ? 0.5 : 1);
        var u = mesh.SolveLinear(f, BoundaryConditions.FromArrays(mesh, fixedDofs.ToArray()));
        return u[6 * Node(Div / 2, Div / 2) + 2];
    }

    [Fact]
    public void Rotated_pinned_plate_matches_axis_aligned()
    {
        double w0 = CenterDeflection(0), w30 = CenterDeflection(Math.PI / 6);
        Assert.True(w0 < 0);
        Assert.Equal(1.0, w30 / w0, 9);
        // без закрепления поворота кромки («мягкое» опирание Миндлина) прогиб заметно больше
        double soft = CenterDeflection(Math.PI / 6, axes: false) / w0;
        Assert.True(soft > 1.01, $"мягкое/жёсткое = {soft:F5}");
    }
}
