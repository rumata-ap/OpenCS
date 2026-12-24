using CSground.Domain;
using CSgeometry;

namespace CSground.Interpolation;

/// <summary>Константы числовых свойств, переносимых при пространственной интерполяции.</summary>
public static class InterpolationConstants
{
    public static readonly string[] NumericProps = ["RoII", "FiII", "CII", "E", "Nu", "Ys", "Ke", "IL", "R0", "DeltaPc", "StructuralR"];
}

/// <summary>Параметры интерполяции геологии.</summary>
public sealed record InterpolationSettings(
    GroundInterpStrategy Strategy = GroundInterpStrategy.S2,
    double IdwPower = 2.0,
    double S3Dz = 0.1)
{
    /// <summary>Подготавливает общую для всех запросов границу по скважинам с колонками.</summary>
    public Func<double, double, VirtualBorehole> Prepare(IReadOnlyList<InterpolationBorehole> bores)
    {
        bool boundary = Strategy is GroundInterpStrategy.S2Boundary or GroundInterpStrategy.S3Boundary;
        var hull = boundary
            ? PolygonOps2d.ConvexHull(bores.Where(b => b.Layers.Count > 0).Select(b => new Vec2d(b.X, b.Y)))
            : [];
        return (x, y) =>
        {
            var p = new Vec2d(x, y);
            var q = boundary ? FoundationCentroid.Project(hull, p) : p;
            var column = Strategy is GroundInterpStrategy.S3 or GroundInterpStrategy.S3Boundary
                ? InterpolateS3.Evaluate(bores, q.X, q.Y, IdwPower, S3Dz)
                : InterpolateS2.Evaluate(bores, q.X, q.Y, IdwPower);
            column.Strategy = Strategy;
            if (p != q)
            {
                column.X = x;
                column.Y = y;
                column.Id = $"({x:F1}, {y:F1})";
            }
            return column;
        };
    }
}

/// <summary>Слой скважины, подготовленный для интерполяции.</summary>
public sealed class InterpolationLayer
{
    public required int IgeId { get; init; }
    public required string Name { get; init; }
    public required string Color { get; init; }
    public required double DepthFrom { get; init; }
    public required double DepthTo { get; init; }
    public Dictionary<string, double> Props { get; init; } = new();
}

/// <summary>Скважина, подготовленная для интерполяции (включая отметку УГВ).</summary>
public sealed class InterpolationBorehole
{
    public required int BoreId { get; init; }
    public required string Name { get; init; }
    public required double X { get; init; }
    public required double Y { get; init; }
    public required double ZTop { get; init; }
    public double? Wl { get; init; }
    public List<InterpolationLayer> Layers { get; init; } = [];

    /// <summary>Абсолютная отметка кровли слоя.</summary>
    public double AbsTop(InterpolationLayer layer) => ZTop - layer.DepthFrom;

    /// <summary>Абсолютная отметка подошвы слоя.</summary>
    public double AbsBot(InterpolationLayer layer) => ZTop - layer.DepthTo;

    /// <summary>Максимальная глубина забоя скважины (м).</summary>
    public double MaxDepth() => Layers.Count == 0 ? 0.0 : Layers.Max(l => l.DepthTo);
}

/// <summary>Слой виртуальной скважины.</summary>
public sealed class VirtualLayer
{
    public required int IgeId { get; init; }
    public required string Name { get; init; }
    public required string Color { get; init; }
    public required double AbsTop { get; init; }
    public required double AbsBot { get; init; }
    public required double DepthFrom { get; init; }
    public required double DepthTo { get; init; }
    public Dictionary<string, double> Props { get; init; } = new();

    /// <summary>Мощность слоя (м).</summary>
    public double Thickness => Math.Max(0.0, AbsTop - AbsBot);
}

/// <summary>Виртуальная геологическая колонка в произвольной точке площадки.</summary>
public sealed class VirtualBorehole
{
    public string Id { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double ZTop { get; set; }
    public double? Wl { get; set; }
    public GroundInterpStrategy Strategy { get; set; } = GroundInterpStrategy.S2;
    public List<VirtualLayer> Layers { get; set; } = [];
}

/// <summary>Результат пакетной интерполяции под один фундамент.</summary>
public sealed record FoundationInterpolationResult(
    int FoundationId,
    string FoundationName,
    double CentroidX,
    double CentroidY,
    VirtualBorehole Borehole);

/// <summary>Точка (станция) вдоль линии геологического разреза.</summary>
public sealed record SectionStation(
    double Distance,
    double X,
    double Y,
    VirtualBorehole Borehole);

/// <summary>Реальная скважина, спроецированная на линию геологического разреза.</summary>
public sealed record SectionProjectedBore(
    int BoreId,
    string Name,
    double Distance,
    double OffsetM,
    double ZTop,
    double? Wl);

/// <summary>Профиль геологического разреза вдоль ломаной линии.</summary>
public sealed class SectionProfile
{
    public List<CSground.Geometry.Point2d> LinePoints { get; init; } = [];
    public double StepM { get; init; }
    public List<SectionStation> Stations { get; init; } = [];
    public List<SectionProjectedBore> ProjectedBores { get; init; } = [];
}
