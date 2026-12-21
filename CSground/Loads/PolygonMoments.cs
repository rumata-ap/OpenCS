using CSgeometry;
using CSground.Geometry;

namespace CSground.Loads;

/// <summary>Геометрические характеристики плоской области (площадь, центроид, центральные моменты инерции).</summary>
public sealed record PolygonSectionProps(
    double Area,
    double CentroidX,
    double CentroidY,
    double Ixx,
    double Iyy,
    double Ixy);

/// <summary>Результат решения контактного давления под плоской подошвой с учётом возможного краевого отрыва.</summary>
public sealed record ContactPlaneSolution(
    Point2d[] ActiveOuterRing,
    Point2d[][] ActiveHoles,
    double ActiveArea,
    double ActiveCentroidX,
    double ActiveCentroidY,
    double PressureAvg,
    double PressureMin,
    double PressureMax,
    double GradientX,
    double GradientY,
    double ResultantX,
    double ResultantY,
    bool HasPartialLiftOff,
    bool IsOverturning);

/// <summary>Точные геометрические характеристики полигонов с отверстиями и расчёт линейной эпюры давления с отрывом (п. 5.6.27–5.6.29 СП 22).</summary>
public static class PolygonMoments
{
    /// <summary>Вычисляет площадь, центроид и центральные моменты инерции полигона с отверстиями по формуле Грина.</summary>
    public static PolygonSectionProps Compute(IReadOnlyList<Point2d> outerRing, IReadOnlyList<Point2d[]>? holes = null)
    {
        if (outerRing.Count < 3)
            return new PolygonSectionProps(0, 0, 0, 0, 0, 0);

        // Сдвиг к первой вершине исключает потерю точности на больших геодезических координатах.
        double ox = outerRing[0].X;
        double oy = outerRing[0].Y;

        AccumulateRing(outerRing, ox, oy, sign: +1.0, out double a, out double sx, out double sy, out double ixx0, out double iyy0, out double ixy0);
        if (holes is not null)
        {
            foreach (var hole in holes)
            {
                if (hole.Length < 3) continue;
                AccumulateRing(hole, ox, oy, sign: -1.0, out double ha, out double hsx, out double hsy, out double hixx, out double hiyy, out double hixy);
                a += ha;
                sx += hsx;
                sy += hsy;
                ixx0 += hixx;
                iyy0 += hiyy;
                ixy0 += hixy;
            }
        }

        if (a <= 1e-12)
            return new PolygonSectionProps(0, ox, oy, 0, 0, 0);

        double xcRel = sy / a;
        double ycRel = sx / a;
        double ixx = Math.Max(0.0, ixx0 - a * ycRel * ycRel);
        double iyy = Math.Max(0.0, iyy0 - a * xcRel * xcRel);
        double ixy = ixy0 - a * xcRel * ycRel;

        return new PolygonSectionProps(a, ox + xcRel, oy + ycRel, ixx, iyy, ixy);
    }

    static void AccumulateRing(
        IReadOnlyList<Point2d> ring,
        double ox,
        double oy,
        double sign,
        out double area,
        out double sx,
        out double sy,
        out double ixx0,
        out double iyy0,
        out double ixy0)
    {
        double a2 = 0.0;
        double sX6 = 0.0;
        double sY6 = 0.0;
        double ix12 = 0.0;
        double iy12 = 0.0;
        double ixy24 = 0.0;

        int n = ring.Count;
        for (int i = 0; i < n; i++)
        {
            var p0 = ring[i];
            var p1 = ring[(i + 1) % n];
            double x0 = p0.X - ox, y0 = p0.Y - oy;
            double x1 = p1.X - ox, y1 = p1.Y - oy;
            double cross = x0 * y1 - x1 * y0;
            a2 += cross;
            sY6 += (x0 + x1) * cross;
            sX6 += (y0 + y1) * cross;
            iy12 += (x0 * x0 + x0 * x1 + x1 * x1) * cross;
            ix12 += (y0 * y0 + y0 * y1 + y1 * y1) * cross;
            ixy24 += (x0 * y1 + 2.0 * x0 * y0 + 2.0 * x1 * y1 + x1 * y0) * cross;
        }

        // Приводим знак кольца к заданному (+1 для внешнего, -1 для отверстия) независимо от CW/CCW обхода.
        double dir = a2 >= 0.0 ? sign : -sign;
        area = dir * a2 / 2.0;
        sx = dir * sX6 / 6.0;
        sy = dir * sY6 / 6.0;
        ixx0 = dir * ix12 / 12.0;
        iyy0 = dir * iy12 / 12.0;
        ixy0 = dir * ixy24 / 24.0;
    }

    static void AccumulateRingVec(
        IReadOnlyList<Vec2d> ring,
        double sign,
        out double area,
        out double sx,
        out double sy,
        out double ixx0,
        out double iyy0,
        out double ixy0)
    {
        double a2 = 0.0, sX6 = 0.0, sY6 = 0.0, ix12 = 0.0, iy12 = 0.0, ixy24 = 0.0;
        int n = ring.Count;
        for (int i = 0; i < n; i++)
        {
            var p0 = ring[i];
            var p1 = ring[(i + 1) % n];
            double x0 = p0.X, y0 = p0.Y;
            double x1 = p1.X, y1 = p1.Y;
            double cross = x0 * y1 - x1 * y0;
            a2 += cross;
            sY6 += (x0 + x1) * cross;
            sX6 += (y0 + y1) * cross;
            iy12 += (x0 * x0 + x0 * x1 + x1 * x1) * cross;
            ix12 += (y0 * y0 + y0 * y1 + y1 * y1) * cross;
            ixy24 += (x0 * y1 + 2.0 * x0 * y0 + 2.0 * x1 * y1 + x1 * y0) * cross;
        }
        double dir = a2 >= 0.0 ? sign : -sign;
        area = dir * a2 / 2.0;
        sx = dir * sX6 / 6.0;
        sy = dir * sY6 / 6.0;
        ixx0 = dir * ix12 / 12.0;
        iyy0 = dir * iy12 / 12.0;
        ixy0 = dir * ixy24 / 24.0;
    }

    /// <summary>
    /// Проверяет принадлежность точки полигону с отверстиями с учётом границы внешнего контура и отверстий.
    /// </summary>
    internal static bool Covers(Point2d[] outer, Point2d[][] holes, Point2d point)
    {
        if (outer.Length < 3) return false;
        double px = point.X, py = point.Y;
        var localOuter = new Vec2d[outer.Length];
        for (int i = 0; i < outer.Length; i++) localOuter[i] = new Vec2d(outer[i].X - px, outer[i].Y - py);
        var localHoles = holes.Length == 0
            ? []
            : holes.Select(h =>
            {
                var arr = new Vec2d[h.Length];
                for (int i = 0; i < h.Length; i++) arr[i] = new Vec2d(h[i].X - px, h[i].Y - py);
                return arr;
            }).ToArray();

        var poly = BuildLocalPolygon(localOuter, localHoles);
        return poly is not null && poly.Covers(new Vec2d(0, 0));
    }

    /// <summary>
    /// Решает распределение контактного давления p(x, y) по подошве под действием (N, Mx, My)
    /// в системе координат центра тяжести полного контура (Mx — момент относительно оси X, создающий градиент по Y;
    /// My — момент относительно оси Y, создающий градиент по X). При наличии краевого отрыва (p_min &lt; 0)
    /// находит активную сжатую зону p(x, y) ≥ 0 с сохранением равновесия.
    /// </summary>
    public static ContactPlaneSolution SolveContactPlane(
        Point2d[] outerRing,
        Point2d[][] holes,
        double forceN,
        double momentMx,
        double momentMy)
    {
        var props = Compute(outerRing, holes);
        if (props.Area <= 1e-12)
        {
            return new ContactPlaneSolution(
                outerRing, holes, 0, props.CentroidX, props.CentroidY,
                0, 0, 0, 0, 0, props.CentroidX, props.CentroidY,
                HasPartialLiftOff: false, IsOverturning: false);
        }

        double xc = props.CentroidX;
        double yc = props.CentroidY;
        double p0 = forceN / props.Area;

        // Нулевая или растягивающая сила — без распределения по сжатому грунту.
        if (forceN <= 1e-9)
        {
            return new ContactPlaneSolution(
                outerRing, holes, props.Area, xc, yc,
                p0, p0, p0, 0, 0, xc, yc,
                HasPartialLiftOff: false, IsOverturning: forceN < -1e-6);
        }

        double gx = 0.0, gy = 0.0;
        double det = props.Iyy * props.Ixx - props.Ixy * props.Ixy;
        if (det > 1e-18 && (Math.Abs(momentMx) > 1e-12 || Math.Abs(momentMy) > 1e-12))
        {
            gx = (props.Ixx * momentMy - props.Ixy * momentMx) / det;
            gy = (props.Iyy * momentMx - props.Ixy * momentMy) / det;
        }

        EvaluateExtrema(outerRing, holes, xc, yc, p0, gx, gy, out double pMin, out double pMax);
        double resX = xc + momentMy / forceN;
        double resY = yc + momentMx / forceN;

        // Без отрыва (в пределах численной погрешности).
        if (pMin >= -1e-6 * Math.Max(1.0, p0))
        {
            return new ContactPlaneSolution(
                outerRing, holes, props.Area, xc, yc,
                p0, Math.Max(0.0, pMin), pMax, gx, gy, resX, resY,
                HasPartialLiftOff: false, IsOverturning: false);
        }

        // Есть краевой отрыв: строим полигон в локальных координатах относительно (xc, yc).
        var localPoly = BuildShiftedPolygon(outerRing, holes, xc, yc);
        if (localPoly is null || localPoly.IsEmpty)
        {
            return new ContactPlaneSolution(
                outerRing, holes, props.Area, xc, yc,
                p0, pMin, pMax, gx, gy, resX, resY,
                HasPartialLiftOff: true, IsOverturning: true);
        }

        double ex = momentMy / forceN;
        double ey = momentMx / forceN;
        var hullRing = PolygonOps2d.ConvexHull(localPoly.Outer);
        var hull = hullRing.Length >= 3 ? new Polygon2d(hullRing, null, normalizeOrientation: true) : null;
        var resPt = new Vec2d(ex, ey);
        // Точка приложения равнодействующей должна лежать внутри выпуклой оболочки подошвы (с малым допуском).
        if (hull is null || (!hull.Covers(resPt) && hull.DistanceTo(resPt) > 1e-7))
        {
            return new ContactPlaneSolution(
                outerRing, holes, props.Area, xc, yc,
                p0, pMin, pMax, gx, gy, resX, resY,
                HasPartialLiftOff: true, IsOverturning: true);
        }

        // Итерационный метод Ньютона с точным якобианом моментов активной сжатой области D = {p(x,y) >= 0}.
        double cVal = p0;
        double aVal = gx;
        double bVal = gy;
        double span = Math.Max(1.0, localPoly.Bounds.Diameter);

        bool converged = false;
        Polygon2d? activeLocal = null;

        for (int iter = 0; iter < 40; iter++)
        {
            var clipped = ClipHalfPlane(localPoly, cVal, aVal, bVal);
            if (clipped is null || clipped.Area <= 1e-12)
                break;

            ComputeLocalOriginMoments(clipped, out double areaD, out double sxD, out double syD, out double ixxD, out double iyyD, out double ixyD);

            double f0 = cVal * areaD + aVal * syD + bVal * sxD - forceN;
            double f1 = cVal * syD + aVal * iyyD + bVal * ixyD - momentMy;
            double f2 = cVal * sxD + aVal * ixyD + bVal * ixxD - momentMx;

            double errN = Math.Abs(f0) / Math.Max(1.0, forceN);
            double errM = Math.Max(Math.Abs(f1), Math.Abs(f2)) / Math.Max(1.0, forceN * span);
            if (errN < 1e-7 && errM < 1e-7)
            {
                activeLocal = clipped;
                converged = true;
                break;
            }

            if (!Solve3x3(
                    areaD, syD, sxD, -f0,
                    syD, iyyD, ixyD, -f1,
                    sxD, ixyD, ixxD, -f2,
                    out double dc, out double da, out double db))
            {
                break;
            }

            double curNorm = errN + errM;
            double step = 1.0;
            bool accepted = false;
            for (int ls = 0; ls < 12; ls++)
            {
                double nc = cVal + step * dc;
                double na = aVal + step * da;
                double nb = bVal + step * db;
                var testClip = ClipHalfPlane(localPoly, nc, na, nb);
                if (testClip is not null && testClip.Area > 1e-12)
                {
                    ComputeLocalOriginMoments(testClip, out double ta, out double tsx, out double tsy, out double tixx, out double tiyy, out double tixy);
                    double tf0 = nc * ta + na * tsy + nb * tsx - forceN;
                    double tf1 = nc * tsy + na * tiyy + nb * tixy - momentMy;
                    double tf2 = nc * tsx + na * tixy + nb * tixx - momentMx;
                    double nextNorm = Math.Abs(tf0) / Math.Max(1.0, forceN)
                        + Math.Max(Math.Abs(tf1), Math.Abs(tf2)) / Math.Max(1.0, forceN * span);
                    if (nextNorm < curNorm || ls == 11)
                    {
                        cVal = nc;
                        aVal = na;
                        bVal = nb;
                        activeLocal = testClip;
                        accepted = true;
                        break;
                    }
                }
                step *= 0.5;
            }

            if (!accepted)
                break;
        }

        if (!converged || activeLocal is null || activeLocal.Area <= 1e-12)
        {
            return new ContactPlaneSolution(
                outerRing, holes, props.Area, xc, yc,
                p0, pMin, pMax, gx, gy, resX, resY,
                HasPartialLiftOff: true, IsOverturning: true);
        }

        var actOuter = ToGlobalRing(activeLocal.Outer, xc, yc);
        var actHoles = activeLocal.Holes.Select(h => ToGlobalRing(h, xc, yc)).ToArray();
        var actProps = Compute(actOuter, actHoles);
        // Переходим от локального центра (xc, yc) к центру тяжести активной зоны (actXc, actYc).
        double pAvgActive = cVal + aVal * (actProps.CentroidX - xc) + bVal * (actProps.CentroidY - yc);
        EvaluateExtrema(actOuter, actHoles, actProps.CentroidX, actProps.CentroidY, pAvgActive, aVal, bVal, out double actMin, out double actMax);

        return new ContactPlaneSolution(
            ActiveOuterRing: actOuter,
            ActiveHoles: actHoles,
            ActiveArea: actProps.Area,
            ActiveCentroidX: actProps.CentroidX,
            ActiveCentroidY: actProps.CentroidY,
            PressureAvg: pAvgActive,
            PressureMin: Math.Max(0.0, actMin),
            PressureMax: actMax,
            GradientX: aVal,
            GradientY: bVal,
            ResultantX: resX,
            ResultantY: resY,
            HasPartialLiftOff: true,
            IsOverturning: false);
    }

    static void EvaluateExtrema(
        Point2d[] outer,
        Point2d[][] holes,
        double cx,
        double cy,
        double pCenter,
        double gx,
        double gy,
        out double pMin,
        out double pMax)
    {
        pMin = double.PositiveInfinity;
        pMax = double.NegativeInfinity;
        foreach (var pt in outer)
        {
            double p = pCenter + gx * (pt.X - cx) + gy * (pt.Y - cy);
            if (p < pMin) pMin = p;
            if (p > pMax) pMax = p;
        }
        foreach (var hole in holes)
        {
            foreach (var pt in hole)
            {
                double p = pCenter + gx * (pt.X - cx) + gy * (pt.Y - cy);
                if (p < pMin) pMin = p;
                if (p > pMax) pMax = p;
            }
        }
    }

    static Polygon2d? BuildShiftedPolygon(Point2d[] outer, Point2d[][] holes, double ox, double oy)
    {
        if (outer.Length < 3) return null;
        var ext = new Vec2d[outer.Length];
        for (int i = 0; i < outer.Length; i++) ext[i] = new Vec2d(outer[i].X - ox, outer[i].Y - oy);
        var inner = holes
            .Where(h => h.Length >= 3)
            .Select(h =>
            {
                var arr = new Vec2d[h.Length];
                for (int i = 0; i < h.Length; i++) arr[i] = new Vec2d(h[i].X - ox, h[i].Y - oy);
                return arr;
            })
            .ToArray();
        return BuildLocalPolygon(ext, inner);
    }

    static Polygon2d? BuildLocalPolygon(Vec2d[] ext, Vec2d[][] inner)
    {
        var poly = new Polygon2d(ext, inner, normalizeOrientation: true);
        if (poly.IsValid()) return poly;
        return PolygonBoolean2d.FixPolygon(poly);
    }

    static Point2d[] ToGlobalRing(Vec2d[] ring, double ox, double oy)
    {
        var res = new Point2d[ring.Length];
        for (int i = 0; i < ring.Length; i++) res[i] = new Point2d(ox + ring[i].X, oy + ring[i].Y);
        return res;
    }

    static Polygon2d? ClipHalfPlane(Polygon2d poly, double c, double a, double b)
    {
        double norm = Math.Sqrt(a * a + b * b);
        if (norm < 1e-14)
            return c >= 0.0 ? poly : null;

        // Условие a*x + b*y + c >= 0  ⇔  (a/norm)*x + (b/norm)*y >= -c/norm
        var hp = new HalfPlane2d(a / norm, b / norm, -c / norm);
        var pieces = PolygonClip2d.ClipByHalfPlane(poly, hp, tol: 1e-10, minArea: 1e-12);
        if (pieces.Count == 0) return null;
        if (pieces.Count == 1) return pieces[0];
        Polygon2d? largest = null;
        foreach (var p in pieces)
            if (largest is null || p.Area > largest.Area) largest = p;
        return largest;
    }

    static void ComputeLocalOriginMoments(
        Polygon2d localPoly,
        out double area,
        out double sx,
        out double sy,
        out double ixx,
        out double iyy,
        out double ixy)
    {
        AccumulateRingVec(localPoly.Outer, +1.0, out area, out sx, out sy, out ixx, out iyy, out ixy);
        foreach (var hole in localPoly.Holes)
        {
            AccumulateRingVec(hole, -1.0, out double ha, out double hsx, out double hsy, out double hixx, out double hiyy, out double hixy);
            area += ha;
            sx += hsx;
            sy += hsy;
            ixx += hixx;
            iyy += hiyy;
            ixy += hixy;
        }
    }

    static bool Solve3x3(
        double a00, double a01, double a02, double b0,
        double a10, double a11, double a12, double b1,
        double a20, double a21, double a22, double b2,
        out double x0, out double x1, out double x2)
    {
        double[,] m =
        {
            { a00, a01, a02, b0 },
            { a10, a11, a12, b1 },
            { a20, a21, a22, b2 }
        };

        for (int col = 0; col < 3; col++)
        {
            int pivot = col;
            double maxVal = Math.Abs(m[col, col]);
            for (int row = col + 1; row < 3; row++)
            {
                double v = Math.Abs(m[row, col]);
                if (v > maxVal) { maxVal = v; pivot = row; }
            }
            if (maxVal < 1e-18)
            {
                x0 = x1 = x2 = 0;
                return false;
            }
            if (pivot != col)
            {
                for (int k = col; k < 4; k++)
                    (m[col, k], m[pivot, k]) = (m[pivot, k], m[col, k]);
            }
            double diag = m[col, col];
            for (int k = col; k < 4; k++) m[col, k] /= diag;
            for (int row = 0; row < 3; row++)
            {
                if (row == col) continue;
                double f = m[row, col];
                for (int k = col; k < 4; k++) m[row, k] -= f * m[col, k];
            }
        }

        x0 = m[0, 3];
        x1 = m[1, 3];
        x2 = m[2, 3];
        return double.IsFinite(x0) && double.IsFinite(x1) && double.IsFinite(x2);
    }
}
