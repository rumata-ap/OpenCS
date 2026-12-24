using CSgeometry;

namespace CSground.Geometry;

/// <summary>Отрезок профиля в координатах «расстояние вдоль разреза — абсолютная отметка».</summary>
public readonly record struct TerrainSegment(double D0, double Z0, double D1, double Z1);

public static class TerrainProfile
{
    /// <summary>Отсечение звеньев разреза гранями сетки без соединения разрывов покрытия.</summary>
    public static TerrainSegment[] Trace(SurfaceMesh? mesh, IReadOnlyList<Point2d> path)
    {
        if (mesh == null) return [];
        var result = new List<TerrainSegment>();
        double distance = 0;
        for (int i = 1; i < path.Count; i++)
        {
            var a = new Vec2d(path[i-1].X,path[i-1].Y);
            var b = new Vec2d(path[i].X,path[i].Y);
            double length = (b-a).Length;
            if (length < 1e-10) continue;
            foreach (var t in mesh.Triangles)
            {
                var u = new Vec2d(t.A.X,t.A.Y);
                var v = new Vec2d(t.B.X,t.B.Y);
                var w = new Vec2d(t.C.X,t.C.Y);
                double orientation = Math.Sign((v-u).Cross(w-u));
                double lo = 0, hi = 1;
                bool Clip(Vec2d p, Vec2d q)
                {
                    double f = orientation*(q-p).Cross(a-p), g = orientation*(q-p).Cross(b-p);
                    if (f < 0 && g < 0) return false;
                    if (f < 0) lo = Math.Max(lo, f/(f-g));
                    if (g < 0) hi = Math.Min(hi, f/(f-g));
                    return hi > lo;
                }
                if (!Clip(u,v) || !Clip(v,w) || !Clip(w,u)) continue;
                var start = a + (b-a)*lo;
                var end = a + (b-a)*hi;
                if (t.TrySampleElevation(start.X,start.Y,out var z0,1e-7) &&
                    t.TrySampleElevation(end.X,end.Y,out var z1,1e-7))
                    result.Add(new(distance+length*lo,z0,distance+length*hi,z1));
            }
            distance += length;
        }
        return result.Distinct().OrderBy(s => s.D0).ToArray();
    }
}
