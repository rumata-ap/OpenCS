using System.Text.Json;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Geometry;
using OpenCS.Services.Ground;

namespace OpenCS.ViewModels.Ground;

/// <summary>Запросы окна для одного результата. Смена отчёта сбрасывает кеш вместе с параметрами.</summary>
public sealed class GroundProfileRequests
{
    readonly Dictionary<Point2d, GroundVertical> cache = [];
    CancellationTokenSource? active;

    public void Cancel()
    {
        active?.Cancel();
        active = null;
    }

    public void Reset()
    {
        Cancel();
        cache.Clear();
    }

    public async Task<GroundVertical?> GetAsync(Point2d point, Func<CancellationToken, Task<GroundVertical>> calculate,
        Func<bool> stillCurrent)
    {
        Cancel();
        if (cache.TryGetValue(point, out var saved)) return saved;
        using var request = new CancellationTokenSource();
        active = request;
        try
        {
            var result = await calculate(request.Token);
            if (request.IsCancellationRequested || !stillCurrent() || request.IsCancellationRequested) return null;
            if (cache.Count >= 128) cache.Clear();
            cache[point] = result;
            return result;
        }
        catch (Exception) when (request.IsCancellationRequested) { return null; }
        finally
        {
            if (active == request) active = null;
        }
    }
}

/// <summary>Доступные данные одного отчёта без обращения к текущей геологии.</summary>
public static class GroundResultsVM
{
    public sealed record NodeValues(int Number, double X, double Y, double Wmm, double? PlateWmm, double BackgroundMm,
        double? ContactKpa, double ReactionKn, double AppliedKn, double Area, double? GapMm, bool? InContact);

    public static NodeValues NodeRow(PasternakNode p, int index) => new(index + 1, p.X, p.Y, p.Wmm, p.PlateWmm,
        p.BackgroundMm, p.ContactKpa, p.ReactionKn, p.AppliedKn, p.Area, p.PlateWmm.HasValue ? p.GapMm : null,
        p.PlateWmm.HasValue ? p.InContact : null);

    public static GroundReport Read(IEnumerable<GroundCalcResult> records, int id)
    {
        var record = records.First(r => r.Id == id);
        var data = JsonSerializer.Deserialize<GroundReport>(record.ResultJson);
        if (data?.Options == null) throw new JsonException();
        if (data.Coupled is { } mesh && (mesh.Cells == null || mesh.Nodes == null ||
            mesh.Cells.Any(t => t == null || (uint)t.A >= mesh.Nodes.Length || (uint)t.B >= mesh.Nodes.Length ||
                (uint)t.C >= mesh.Nodes.Length) || mesh.Nodes.Any(n => n == null))) throw new JsonException();
        return data with { Layers = data.Layers ?? [], Points = data.Points ?? [], Warnings = data.Warnings ?? [] };
    }

    public static IEnumerable<GroundField> Fields(GroundReport report)
    {
        if (report.Coupled is { Nodes.Length: > 0 } m)
        {
            yield return GroundField.Wmm;
            bool plate = m.Nodes.Any(p => p.PlateWmm.HasValue);
            if (plate) yield return GroundField.PlateWmm;
            yield return GroundField.BackgroundMm;
            if (m.Nodes.Any(p => p.ContactKpa.HasValue)) yield return GroundField.ContactKpa;
            yield return GroundField.ReactionKn;
            if (plate && m.LiftOffEnabled) yield return GroundField.GapMm;
            if (m.Cells.Length > 0)
            {
                yield return GroundField.C1;
                yield return GroundField.C2;
            }
        }
        if (report.Points.Length > 0)
        {
            yield return GroundField.Q;
            yield return GroundField.Smm;
            yield return GroundField.Hc;
            yield return GroundField.LocalC1;
            yield return GroundField.LocalC2;
        }
    }

    public static (double Delta, double Distance, double? Ratio) Compare(GroundProbe a, GroundProbe b, GroundField field)
    {
        double d = b.Value - a.Value, l = double.Hypot(b.X - a.X, b.Y - a.Y);
        return (d, l, l > 0 && field is GroundField.Wmm or GroundField.PlateWmm or GroundField.Smm or GroundField.BackgroundMm
            ? Math.Abs(d) / 1000 / l : null);
    }

    public static double[] Cumulative(StressRow[] rows)
    {
        double sum = 0;
        return rows.Select(r => sum += r.SiMm).ToArray();
    }
}
