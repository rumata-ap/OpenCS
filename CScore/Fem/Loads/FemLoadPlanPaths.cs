using CScore.Planar;

namespace CScore.Fem.Loads;

/// <summary>Участок ломаной погонной нагрузки на одном КЭ пластины: концы на плоскости КЭ, глобальные оси, м.</summary>
public sealed record FemLinePathPiece(FemElement Element, PlanarVector3 A, PlanarVector3 B);

/// <summary>Ломаная погонной нагрузки, разложенная по КЭ: участки, длина ломаной в плане и длина на КЭ, м.</summary>
public sealed record FemLinePath(IReadOnlyList<FemLinePathPiece> Pieces, double TotalLength, double LoadedLength);

/// <summary>
/// Геометрия нагрузок в плане (<see cref="FemElementLoad.Geometry"/>, глобальные X, Y): КЭ зоны — по центру КЭ внутри
/// полигона, ломаная погонной нагрузки — участками по КЭ пластин. Плоскость КЭ проецируется на XY вдоль Z; КЭ,
/// почти вертикальные (|nz| &lt; 0,1), в плане не участвуют.
/// </summary>
public static class FemLoadPlanPaths
{
    const double MinNormalZ = 0.1;

    /// <summary>Точка внутри полигона (чёт-нечет; на границе — как получится, сетка вшивает границу).</summary>
    public static bool InPolygon(double x, double y, IReadOnlyList<(double X, double Y)> polygon)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (a, b) = (polygon[i], polygon[j]);
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>КЭ пластин из <paramref name="elements"/> с центром в полигоне <paramref name="polygon"/>.</summary>
    public static List<FemElement> InZone(IEnumerable<FemElement> elements, FemLoadMeshContext mesh,
        IReadOnlyList<(double X, double Y)> polygon)
    {
        var result = new List<FemElement>();
        if (polygon.Count < 3) return result;
        foreach (var e in elements)
        {
            if (mesh.Geometry(e) is not { IsShell: true } g || Math.Abs(Normal(g).Z) < MinNormalZ) continue;
            var c = g.Centroid;
            if (InPolygon(c.X, c.Y, polygon)) result.Add(e);
        }
        return result;
    }

    /// <summary>
    /// Участки ломаной <paramref name="path"/> по КЭ пластин <paramref name="elements"/>: отрезки ломаной делятся
    /// пересечениями с рёбрами КЭ, участок отдаётся первому (по порядку <paramref name="elements"/>) КЭ, содержащему
    /// его середину, — участок по общему ребру двух КЭ учитывается один раз (функции формы на ребре у них общие).
    /// Участки вне КЭ (отверстия, за плитой) не нагружают.
    /// </summary>
    public static FemLinePath Split(IReadOnlyList<(double X, double Y)> path, IReadOnlyList<FemElement> elements, FemLoadMeshContext mesh)
    {
        var shells = new List<(FemElement E, FemElementGeometry G, (double X, double Y)[] Poly, double X0, double Y0, double X1, double Y1, double Size)>();
        foreach (var e in elements)
        {
            if (mesh.Geometry(e) is not { IsShell: true } g || Math.Abs(Normal(g).Z) < MinNormalZ) continue;
            var poly = g.Contour.Select(i => (g.Points[i].X, g.Points[i].Y)).ToArray();
            double x0 = poly.Min(p => p.X), x1 = poly.Max(p => p.X), y0 = poly.Min(p => p.Y), y1 = poly.Max(p => p.Y);
            shells.Add((e, g, poly, x0, y0, x1, y1, Math.Max(x1 - x0, y1 - y0)));
        }
        var pieces = new List<FemLinePathPiece>();
        double total = 0, loaded = 0;
        for (int s = 0; s + 1 < path.Count; s++)
        {
            var (p, q) = (path[s], path[s + 1]);
            double dx = q.X - p.X, dy = q.Y - p.Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) continue;
            total += len;
            double bx0 = Math.Min(p.X, q.X), bx1 = Math.Max(p.X, q.X), by0 = Math.Min(p.Y, q.Y), by1 = Math.Max(p.Y, q.Y);
            var near = shells.Where(c => c.X1 >= bx0 - 1e-9 && c.X0 <= bx1 + 1e-9 && c.Y1 >= by0 - 1e-9 && c.Y0 <= by1 + 1e-9).ToList();
            var ts = new List<double> { 0, 1 };
            foreach (var c in near)
                for (int i = 0; i < c.Poly.Length; i++)
                {
                    var a = c.Poly[i];
                    var b = c.Poly[(i + 1) % c.Poly.Length];
                    double sx = b.X - a.X, sy = b.Y - a.Y, ax = a.X - p.X, ay = a.Y - p.Y;
                    double den = dx * sy - dy * sx;
                    if (Math.Abs(den) <= 1e-12 * len * Math.Sqrt(sx * sx + sy * sy))
                    {
                        // ребро на прямой отрезка — его концы
                        if (Math.Abs(ax * dy - ay * dx) > 1e-9 * len) continue;
                        foreach (var (px, py) in new[] { a, b })
                        {
                            double tc = ((px - p.X) * dx + (py - p.Y) * dy) / (len * len);
                            if (tc > 0 && tc < 1) ts.Add(tc);
                        }
                        continue;
                    }
                    double t = (ax * sy - ay * sx) / den, u = (ax * dy - ay * dx) / den;
                    if (t > 0 && t < 1 && u >= -1e-12 && u <= 1 + 1e-12) ts.Add(t);
                }
            ts.Sort();
            for (int k = 0; k + 1 < ts.Count; k++)
            {
                double t0 = ts[k], t1 = ts[k + 1];
                if ((t1 - t0) * len < 1e-9) continue;
                double mx = p.X + (t0 + t1) / 2 * dx, my = p.Y + (t0 + t1) / 2 * dy;
                foreach (var c in near)
                {
                    if (mx < c.X0 - 1e-9 || mx > c.X1 + 1e-9 || my < c.Y0 - 1e-9 || my > c.Y1 + 1e-9) continue;
                    if (!InPolygon(mx, my, c.Poly) && !OnBoundary(mx, my, c.Poly, 1e-7 * Math.Max(c.Size, 1e-3))) continue;
                    pieces.Add(new FemLinePathPiece(c.E, Lift(c.G, p.X + t0 * dx, p.Y + t0 * dy), Lift(c.G, p.X + t1 * dx, p.Y + t1 * dy)));
                    loaded += (t1 - t0) * len;
                    break;
                }
            }
        }
        return new FemLinePath(pieces, total, loaded);
    }

    /// <summary>Точка плана (x, y) на плоскости КЭ (вдоль Z).</summary>
    static PlanarVector3 Lift(FemElementGeometry g, double x, double y)
    {
        var n = Normal(g);
        var c = g.Centroid;
        return new PlanarVector3(x, y, c.Z - (n.X * (x - c.X) + n.Y * (y - c.Y)) / n.Z);
    }

    static PlanarVector3 Normal(FemElementGeometry g) => g.ShellFrame().Z;

    static bool OnBoundary(double x, double y, (double X, double Y)[] poly, double tol)
    {
        for (int i = 0; i < poly.Length; i++)
        {
            var (a, b) = (poly[i], poly[(i + 1) % poly.Length]);
            double rx = b.X - a.X, ry = b.Y - a.Y, l2 = rx * rx + ry * ry;
            double t = l2 == 0 ? 0 : Math.Clamp(((x - a.X) * rx + (y - a.Y) * ry) / l2, 0, 1);
            double ex = x - (a.X + t * rx), ey = y - (a.Y + t * ry);
            if (ex * ex + ey * ey <= tol * tol) return true;
        }
        return false;
    }
}
