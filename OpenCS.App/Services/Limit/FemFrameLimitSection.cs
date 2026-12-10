using CScore.LimitSurface;
using CScore.Planar;
using CSlimit.Frames;
using OpenCS.Utilites;

namespace OpenCS.Services.Limit;

/// <summary>Приводит поверхность прочности CScore к многогранникам в осях стержня.</summary>
public static class FemFrameLimitSection
{
    /// <summary>Сечение поверхности плоскостью N–M физического изгиба, заданного проекциями оси поворота.</summary>
    public static FrameSection FromPlanarSurface(LimitSurfaceMesh surface, double y, double z, double etaY, double etaZ)
    {
        double dMx = -z * etaZ, dMy = y * etaY;
        double lengthSquared = dMx * dMx + dMy * dMy;
        if (!(lengthSquared > 1e-12)) return FromSurface(surface, etaY, etaZ);
        var loops = surface.SliceLoops(new(0, dMy, -dMx), 0);
        if (loops.Count != 1) return FromSurface(surface, etaY, etaZ);
        var points = loops[0].Select(p => new PlanarPoint2D(p.N, (p.Mx * dMx + p.My * dMy) / lengthSquared)).ToArray();
        double n = points.Max(p => Math.Abs(p.U)), m = points.Max(p => Math.Abs(p.V));
        if (!(n > 0 && m > 0)) return FromSurface(surface, etaY, etaZ);
        var polygon = PlanarPolygonOps.Ccw(points.Select(p => new PlanarPoint2D(p.U / n, p.V / m)).ToArray());
        var hull = PlanarPolygonOps.ConvexHull(polygon, 1e-12);
        if (hull.Count < 3 || Math.Abs(PlanarPolygonOps.SignedArea(polygon)) < 1e-12)
            return FromSurface(surface, etaY, etaZ);
        var inner = Edges(polygon, expand: false).Distinct().ToArray();
        var outer = Edges(hull, expand: true).ToArray();
        PlanarPoint2D[] axes = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];
        return new(inner, outer) { Envelope = axes.Select(a => Plane(a.U, a.V, Support(a.U, a.V))).ToArray() };

        IEnumerable<FrameYieldPlane> Edges(IReadOnlyList<PlanarPoint2D> boundary, bool expand)
        {
            for (int i = 0; i < boundary.Count; i++)
            {
                var a = boundary[i];
                var b = boundary[(i + 1) % boundary.Count];
                double du = b.V - a.V, dv = a.U - b.U;
                double length = Math.Sqrt(du * du + dv * dv);
                if (length <= 1e-12) continue;
                du /= length;
                dv /= length;
                yield return Plane(du, dv, expand ? Support(du, dv) : du * a.U + dv * a.V);
            }
        }

        double Support(double a, double b) => polygon.Max(p => a * p.U + b * p.V);
        FrameYieldPlane Plane(double a, double b, double h) => new(a / n, y * b / m, z * b / m, h);
    }

    public static FrameSection FromSurface(LimitSurfaceMesh surface, double etaY = 1, double etaZ = 1)
    {
        double n = surface.Vertices.Max(p => Math.Abs(p.N));
        double mx = surface.Vertices.Max(p => Math.Abs(p.Mx));
        double my = surface.Vertices.Max(p => Math.Abs(p.My));
        if (!(n > 0 && mx > 0 && my > 0))
            throw new InvalidOperationException(Loc.S("FemFrameLimitDegenerateSection"));
        var points = surface.Vertices.Select(p => new ForcePoint(p.N / n, p.Mx / mx, p.My / my)).ToArray();
        var faces = new HashSet<(ForcePoint Direction, double Offset)>();
        foreach (var (a, b, c) in surface.Triangles)
        {
            var direction = (points[b] - points[a]).Cross(points[c] - points[a]);
            double length = direction.Length;
            if (length <= 1e-14) continue;
            direction = (1 / length) * direction;
            faces.Add((direction, direction.Dot(points[a])));
        }
        if (faces.Count < 4)
            throw new InvalidOperationException(Loc.S("FemFrameLimitDegenerateSection"));

        // Пересечение ориентированных плоскостей граней лежит в замкнутом теле.
        // Для невыпуклой сетки внешние плоскости отодвигаются до поддержки по всем вершинам.
        var inner = faces.Select(f => Plane(f.Direction, f.Offset)).ToArray();
        var outer = faces.Select(f => f.Direction).Distinct()
            .Select(d => Plane(d, points.Max(p => p.Dot(d)))).ToArray();
        ForcePoint[] axes = [new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)];
        var envelope = axes.Select(d => Plane(d, points.Max(p => p.Dot(d)))).ToArray();
        return new(inner, outer) { Envelope = envelope };

        // У сечения координаты (Xсеч, Yсеч) = (z, y) стержня. Из r×σe_x
        // следуют физические My = ∫σ·z dA = My_сеч и Mz = −∫σ·y dA = −Mx_сеч.
        FrameYieldPlane Plane(ForcePoint d, double h) => new(d.N / n, etaY * d.My / my, -etaZ * d.Mx / mx, h);
    }
}
