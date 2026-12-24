using CSground.Domain;

namespace CSground.Interpolation;

/// <summary>Пакетная интерполяция виртуальных колонок в центроидах фундаментов площадки.</summary>
public static class BatchInterpolator
{
    /// <summary>Строит виртуальную скважину для каждого фундамента.</summary>
    public static IReadOnlyList<FoundationInterpolationResult> EvaluateFoundations(
        IReadOnlyList<InterpolationBorehole> boreholes,
        IReadOnlyList<GroundFoundation> foundations,
        InterpolationSettings settings)
    {
        var results = new List<FoundationInterpolationResult>(foundations.Count);
        var interpolate = settings.Prepare(boreholes);
        foreach (var f in foundations)
        {
            var c = FoundationCentroid.Get(f);
            var vb = interpolate(c.X, c.Y);
            vb.Id = string.IsNullOrWhiteSpace(f.Name) ? $"Ф-{f.Num}" : f.Name;
            results.Add(new FoundationInterpolationResult(f.Id, vb.Id, c.X, c.Y, vb));
        }
        return results;
    }
}
