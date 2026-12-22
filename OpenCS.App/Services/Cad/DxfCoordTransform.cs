using CSground.Geometry;

namespace OpenCS.Services.Cad;

/// <summary>Аффинное преобразование координат CAD-подложки (масштаб, поворот и смещение).</summary>
public sealed record DxfCoordTransform(double OffsetX, double OffsetY, double Scale, double RotationDeg)
{
    /// <summary>Привязка по двум парам точек. Масштаб включает перевод исходной единицы в метры.</summary>
    public static DxfCoordTransform? Align(Point2d a, Point2d b, Point2d targetA, Point2d targetB)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double tx = targetB.X - targetA.X, ty = targetB.Y - targetA.Y;
        double scale = double.Hypot(tx, ty) / double.Hypot(dx, dy);
        if (!double.IsFinite(scale) || scale <= 0) return null;
        double angle = (Math.Atan2(ty, tx) - Math.Atan2(dy, dx)) * 180 / Math.PI;
        var transform = new DxfCoordTransform(0, 0, scale, Math.IEEERemainder(angle, 360));
        var mapped = transform.ToSite(a.X, a.Y);
        double x = targetA.X - mapped.X, y = targetA.Y - mapped.Y;
        return double.IsFinite(x) && double.IsFinite(y) ? transform with { OffsetX = x, OffsetY = y } : null;
    }

    /// <summary>Преобразует точку из координат чертежа (с учётом множителя единиц в метры) в координаты площадки (м).</summary>
    public Point2d ToSite(double cadX, double cadY, double metersPerUnit = 1.0)
    {
        var s = (Scale == 0.0 ? 1.0 : Scale) * (metersPerUnit <= 0.0 ? 1.0 : metersPerUnit);
        var rad = RotationDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var sx = cadX * s;
        var sy = cadY * s;
        return new Point2d(sx * cos - sy * sin + OffsetX, sx * sin + sy * cos + OffsetY);
    }

    /// <summary>Обратное преобразование из координат площадки (м) в координаты чертежа.</summary>
    public Point2d ToCad(double siteX, double siteY, double metersPerUnit = 1.0)
    {
        var s = (Scale == 0.0 ? 1.0 : Scale) * (metersPerUnit <= 0.0 ? 1.0 : metersPerUnit);
        var rad = -RotationDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var dx = siteX - OffsetX;
        var dy = siteY - OffsetY;
        return new Point2d((dx * cos - dy * sin) / s, (dx * sin + dy * cos) / s);
    }
}
