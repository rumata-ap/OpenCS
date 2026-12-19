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
        foreach (var f in foundations)
        {
            var c = FoundationCentroid.Get(f);
            var vb = settings.Strategy == GroundInterpStrategy.S3
                ? InterpolateS3.Evaluate(boreholes, c.X, c.Y, settings.IdwPower, settings.S3Dz)
                : InterpolateS2.Evaluate(boreholes, c.X, c.Y, settings.IdwPower);
            vb.Id = string.IsNullOrWhiteSpace(f.Name) ? $"Ф-{f.Num}" : f.Name;
            results.Add(new FoundationInterpolationResult(f.Id, vb.Id, c.X, c.Y, vb));
        }
        return results;
    }
}
