using CSfea.Core;

namespace CSfea.Tests;

public sealed class PasternakSolverTests
{
    static (double[][] Xy, List<SoilTriangle> Soil, int[,] Grid, double[] Xs, double[] Ys) BuildRectMesh(
        double hx, double hy, double pad, int nxPlate, int nyPlate, int nPad, double c1, double c2)
    {
        static double[] Axis(double h, double pad, int nIn, int nOut)
        {
            var list = new List<double>();
            for (int i = 0; i < nOut; i++)
                list.Add(-h - pad + pad * i / nOut);
            for (int i = 0; i <= nIn; i++)
                list.Add(-h + 2 * h * i / nIn);
            for (int i = 1; i <= nOut; i++)
                list.Add(h + pad * i / nOut);
            return list.ToArray();
        }

        var xs = Axis(hx, pad, nxPlate, nPad);
        var ys = Axis(hy, pad, nyPlate, nPad);
        int nx = xs.Length, ny = ys.Length;
        var xy = new double[nx * ny][];
        var grid = new int[nx, ny];
        for (int ix = 0; ix < nx; ix++)
            for (int iy = 0; iy < ny; iy++)
            {
                int id = ix * ny + iy;
                grid[ix, iy] = id;
                xy[id] = [xs[ix], ys[iy], 0];
            }

        var soil = new List<SoilTriangle>((nx - 1) * (ny - 1) * 2);
        for (int ix = 0; ix < nx - 1; ix++)
            for (int iy = 0; iy < ny - 1; iy++)
            {
                double cx = 0.5 * (xs[ix] + xs[ix + 1]);
                double cy = 0.5 * (ys[iy] + ys[iy + 1]);
                bool inside = Math.Abs(cx) < hx && Math.Abs(cy) < hy;
                int a = grid[ix, iy], b = grid[ix + 1, iy], c = grid[ix + 1, iy + 1], d = grid[ix, iy + 1];
                soil.Add(new(a, b, c, c1, c2, inside));
                soil.Add(new(a, c, d, c1, c2, inside));
            }
        return (xy, soil, grid, xs, ys);
    }

    static int NearestNode(double[][] xy, double x, double y)
    {
        int best = 0;
        double bestDist = double.PositiveInfinity;
        for (int i = 0; i < xy.Length; i++)
        {
            double d = (xy[i][0] - x) * (xy[i][0] - x) + (xy[i][1] - y) * (xy[i][1] - y);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    [Fact]
    public void Bilateral_And_Unilateral_CentralLoad_Match()
    {
        var (xy, soil, _, _, _) = BuildRectMesh(1.0, 1.0, 5.0, 10, 10, 10, 1e7, 1e7);
        var forces = new double[xy.Length];
        forces[NearestNode(xy, 0, 0)] = 1e6;

        var bi = PasternakSolver.Solve(xy, soil, forces, allowLiftOff: false);
        var uni = PasternakSolver.Solve(xy, soil, forces, allowLiftOff: true);

        Assert.Equal(1, uni.ContactIterations);
        Assert.Equal(0, uni.LiftOffAreaRatio, 12);
        Assert.True(uni.MomentBalance < 1e-10);
        for (int i = 0; i < xy.Length; i++)
        {
            Assert.Equal(bi.Settlement[i], uni.Settlement[i], 10);
            Assert.Equal(bi.Settlement[i], uni.PlateSettlement![i], 10);
            Assert.Equal(bi.Reaction[i], uni.Reaction[i], 4);
        }
    }

    [Fact]
    public void RigidFooting_WinklerLimit_Sp22_512_LiftOff()
    {
        // Штамп l = 2 м (X in [-1, 1]), b = 1 м (Y in [-0.5, 0.5]), e = 0.5 м => C0 = 0.5 м.
        // При C2 -> 0 характерная длина s = sqrt(C2/C1) -> 0 (законтурная лунка отсутствует).
        // По СП 22 (5.12): сжатая длина 3*C0 = 1.5 м (отрыв 25%), p_max = 2*N / (3*b*C0) = 1333.33 кПа.
        var (xy, soil, _, _, _) = BuildRectMesh(1.0, 0.5, 0.0, 20, 10, 0, 1e7, 1e-3);
        var forces = new double[xy.Length];
        double loadN = 1e6;
        int loadNode = NearestNode(xy, 0.5, 0.0);
        forces[loadNode] = loadN;

        var sol = PasternakSolver.Solve(xy, soil, forces, allowLiftOff: true);

        Assert.True(sol.ContactIterations >= 2);
        Assert.InRange(sol.LiftOffAreaRatio, 0.20, 0.30);
        Assert.True(sol.MomentBalance < 1e-6);
        Assert.True(sol.RelativeResidual < 1e-7);

        double sumContact = 0;
        double sumMx = 0, sumMy = 0;
        double maxP = 0;
        bool hasLiftGap = false;
        for (int i = 0; i < xy.Length; i++)
        {
            if (sol.ContactArea[i] <= 0) continue;
            double rc = sol.ContactReaction![i];
            Assert.True(rc >= -1e-2, $"Tensile contact reaction {rc} at node {i}");
            sumContact += rc;
            sumMy += xy[i][0] * rc;
            sumMx += xy[i][1] * rc;
            double p = rc / sol.ContactArea[i];
            if (p > maxP) maxP = p;
            if (!sol.InContact![i])
            {
                Assert.Equal(0, rc, 9);
                Assert.True(sol.PlateSettlement![i] < sol.Settlement[i] + 1e-12);
                if (sol.Settlement[i] - sol.PlateSettlement[i] > 1e-5) hasLiftGap = true;
            }
        }
        Assert.True(hasLiftGap);
        Assert.Equal(loadN, sumContact, 2);
        Assert.Equal(loadN * xy[loadNode][0], sumMy, 1);
        Assert.Equal(0, sumMx, 1);

        double expectedPmax = 2.0 * loadN / (3.0 * 1.0 * 0.5);
        Assert.InRange(maxP / expectedPmax, 0.94, 1.06);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PasternakC2_RigidAndFlexible_LiftOff_PreservesSoilContinuityAndEquilibrium(bool flexible)
    {
        var (xy, soil, _, _, _) = BuildRectMesh(1.0, 1.0, 5.0, 12, 12, 8, 1e7, 1e7);
        var forces = new double[xy.Length];
        double loadN = 1e6;
        // Эксцентричная нагрузка у правого края плиты (x = 0.833 м) гарантирует отрыв левого края даже при C2 > 0.
        int loadNode = NearestNode(xy, 0.833333, 0.0);
        forces[loadNode] = loadN;

        LinearLaminateResponse? section = null;
        if (flexible)
        {
            double young = 30e9;
            section = new(new Laminate([new Ply(new OrthotropicMaterial(young, young, 0.2, young / 2.4), 0, 0.3)]));
        }

        var sol = PasternakSolver.Solve(xy, soil, forces, section, allowLiftOff: true);

        Assert.True(sol.LiftOffAreaRatio > 0.05);
        Assert.True(sol.MomentBalance < 1e-5);
        Assert.True(sol.RelativeResidual < 1e-6);
        Assert.True(Math.Abs(sol.InsideForce + sol.OutsideForce - loadN) / loadN < 1e-6);

        double sumContact = 0;
        bool hasContinuousSoilUnderLift = false;
        for (int i = 0; i < xy.Length; i++)
        {
            if (sol.ContactArea[i] <= 0) continue;
            double rc = sol.ContactReaction![i];
            Assert.True(rc >= -1e-2);
            sumContact += rc;
            if (!sol.InContact![i])
            {
                Assert.Equal(0, rc, 9);
                Assert.True(sol.PlateSettlement![i] <= sol.Settlement[i] + 1e-9);
                // Грунт под оторванной зоной остаётся в работе на сдвиг C2 и оседает положительно (лунка).
                if (sol.Settlement[i] > 1e-6 && sol.Settlement[i] - sol.PlateSettlement[i] > 1e-6)
                    hasContinuousSoilUnderLift = true;
            }
        }
        Assert.True(hasContinuousSoilUnderLift);
        Assert.Equal(loadN, sumContact, 2);
    }

    [Fact]
    public void Overturning_OutsideContour_ThrowsPasternakOverturningException()
    {
        var (xy, soil, _, _, _) = BuildRectMesh(1.0, 1.0, 3.0, 8, 8, 6, 1e7, 1e7);
        var forces = new double[xy.Length];
        // Равнодействующая на x = +1.5 м при контуре [-1, 1]: приложим пару сил на узлах плиты (N = 1e6, M = 1.5e6).
        int right = NearestNode(xy, 1.0, 0.0);
        int left = NearestNode(xy, -1.0, 0.0);
        forces[right] = 1.25e6;
        forces[left] = -0.25e6; // суммарно N = 1e6, My = 1.5e6 => e = 1.5 > 1.0

        Assert.Throws<PasternakOverturningException>(() =>
            PasternakSolver.Solve(xy, soil, forces, allowLiftOff: true));
    }
}
