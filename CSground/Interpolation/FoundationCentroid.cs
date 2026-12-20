using System.Text.Json;
using CSground.Domain;
using CSground.Geometry;

namespace CSground.Interpolation;

/// <summary>Вычисление центроида фундамента по контуру ContourJson или явным координатам X/Y.</summary>
public static class FoundationCentroid
{
    /// <summary>Возвращает центроид: сначала контур (>= 3 точек), если контура нет — явные координаты X/Y.</summary>
    public static Point2d Get(GroundFoundation foundation)
    {
        // Для импортированной плиты X/Y уже учитывают все отверстия.
        if (Formats.Sld.SldMesh.IsImported(foundation)
            && foundation.X is double cx && foundation.Y is double cy)
            return new Point2d(cx, cy);
        var verts = ParseContour(foundation.ContourJson);
        if (verts.Count >= 3)
            return PolygonCentroid(verts);

        if (foundation.X is double x && foundation.Y is double y)
            return new Point2d(x, y);

        return verts.Count > 0 ? PolygonCentroid(verts) : new Point2d(0, 0);
    }

    /// <summary>Разбирает контур фундамента из JSON-массива [[x, y], ...].</summary>
    public static List<Point2d> ParseContour(string? contourJson)
    {
        if (string.IsNullOrWhiteSpace(contourJson) || contourJson == "[]")
            return [];

        try
        {
            using var doc = JsonDocument.Parse(contourJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return [];

            var result = new List<Point2d>();
            foreach (var pt in doc.RootElement.EnumerateArray())
            {
                if (pt.ValueKind == JsonValueKind.Array && pt.GetArrayLength() >= 2)
                    result.Add(new Point2d(pt[0].GetDouble(), pt[1].GetDouble()));
            }
            return result;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Вычисляет площадь полигона (м²) по формуле Гаусса (положительное значение).</summary>
    public static double PolygonArea(IReadOnlyList<Point2d> verts)
    {
        if (verts.Count < 3)
            return 0.0;

        double sum = 0.0;
        for (var i = 0; i < verts.Count; i++)
        {
            var a = verts[i];
            var b = verts[(i + 1) % verts.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Abs(sum) * 0.5;
    }

    /// <summary>Вычисляет центроид простого полигона (формула площади).</summary>
    public static Point2d PolygonCentroid(IReadOnlyList<Point2d> verts)
    {
        var n = verts.Count;
        if (n == 0) return new Point2d(0, 0);
        if (n == 1) return verts[0];

        double area = 0, cx = 0, cy = 0;
        for (var i = 0; i < n; i++)
        {
            var a = verts[i];
            var b = verts[(i + 1) % n];
            var cross = a.X * b.Y - b.X * a.Y;
            area += cross;
            cx += (a.X + b.X) * cross;
            cy += (a.Y + b.Y) * cross;
        }

        area *= 0.5;
        if (Math.Abs(area) < 1e-12)
            return new Point2d(verts.Average(v => v.X), verts.Average(v => v.Y));

        return new Point2d(Math.Round(cx / (6.0 * area), 4), Math.Round(cy / (6.0 * area), 4));
    }
}
