using System.Text.Json;
using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>Фасад пространственной интерполяции S2/S3 и построения профилей разрезов по данным БД.</summary>
public sealed class GroundInterpolationService(DatabaseService db)
{
    /// <summary>Строит виртуальную колонку в точке (x, y) по настройкам площадки.</summary>
    public VirtualBorehole InterpolatePoint(int siteId, double x, double y)
    {
        var bundle = GroundSiteBundle.LoadGeology(db, siteId);
        var (mapped, settings) = bundle.Geology();

        return settings.Prepare(mapped)(x, y);
    }

    /// <summary>Строит виртуальную колонку в центроиде каждого фундамента площадки.</summary>
    public IReadOnlyList<FoundationInterpolationResult> InterpolateFoundations(int siteId)
    {
        var bundle = GroundSiteBundle.LoadGeology(db, siteId);
        var (mapped, settings) = bundle.Geology();
        var foundations = db.GetGroundFoundationsBySite(siteId);
        return BatchInterpolator.EvaluateFoundations(mapped, foundations, settings);
    }

    /// <summary>Строит профиль сохранённого геологического разреза площадки.</summary>
    public SectionProfile BuildSection(int siteId, int sectionId)
    {
        var section = db.GetGroundSections(siteId).FirstOrDefault(s => s.Id == sectionId)
            ?? throw new InvalidOperationException(Loc.S("GroundErrSectionNotFound"));
        var pts = ParsePoints(section.PointsJson);
        return BuildSection(siteId, pts, section.StepM);
    }

    /// <summary>Строит профиль геологического разреза вдоль произвольной ломаной линии.</summary>
    public SectionProfile BuildSection(int siteId, IReadOnlyList<Point2d> linePoints, double stepM,
        Guid? variantId = null, bool excavated = false)
    {
        var bundle = variantId == null ? GroundSiteBundle.LoadGeology(db, siteId) : GroundSiteBundle.Load(db, siteId)!;
        var model = variantId == null ? null : bundle.Design(bundle.Variants.Single(v => v.Id == variantId));
        var (mapped, settings) = bundle.Geology();
        return SectionBuilder.BuildPolyline(mapped, linePoints, stepM, settings, design: model, excavated: excavated);
    }

    /// <summary>Разбирает JSON-массив точек [[x, y], ...] линии разреза.</summary>
    public static List<Point2d> ParsePoints(string? pointsJson)
    {
        if (string.IsNullOrWhiteSpace(pointsJson) || pointsJson == "[]")
            return [];

        try
        {
            using var doc = JsonDocument.Parse(pointsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return [];

            var list = new List<Point2d>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() >= 2)
                    list.Add(new Point2d(item[0].GetDouble(), item[1].GetDouble()));
            }
            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
