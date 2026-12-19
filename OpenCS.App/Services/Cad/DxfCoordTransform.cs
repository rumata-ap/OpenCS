using CSground.Geometry;

namespace OpenCS.Services.Cad;

/// <summary>Аффинное преобразование координат CAD-подложки (масштаб, поворот и смещение).</summary>
public sealed record DxfCoordTransform(double OffsetX, double OffsetY, double Scale, double RotationDeg)
{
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
