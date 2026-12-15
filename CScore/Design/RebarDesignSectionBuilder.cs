using System;
using System.Collections.Generic;
using System.Linq;

namespace CScore.Design;

/// <summary>
/// Собирает конкретное сечение по раскладке и выбранному армированию:
/// клонирует шаблон бетона и добавляет точечные арматурные области.
/// </summary>
public sealed class RebarDesignSectionBuilder
{
    readonly RebarDesignModel _model;

    /// <summary>Создаёт сборщик для модели подбора.</summary>
    public RebarDesignSectionBuilder(RebarDesignModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
    }

    /// <summary>Строит сечение по варианту армирования.</summary>
    public CrossSection Build(RebarDesignCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return Build(candidate.Zones.OrderBy(z => z.Key)
            .Select(z => (z.Key, z.Value.DiameterMm, PointsFor(z.Key, z.Value.Count))));
    }

    internal CrossSection Build(IEnumerable<(RebarDesignZoneKind Kind, int DiameterMm,
        IReadOnlyList<(double X, double Y)> Points)> rows, bool differential = true)
    {
        var built = _model.Template.CloneForCalc();
        var host = built.Areas
            .Where(a => a.Category == AreaCategory.Region)
            .OrderByDescending(AreaOf)
            .FirstOrDefault();
        int nextId = built.Areas.Count == 0 ? 1 : built.Areas.Max(a => a.Id) + 1;

        foreach (var (kind, diameterMm, points) in rows)
        {
            if (points.Count == 0 || diameterMm <= 0) continue;
            int materialId = MaterialIdFor(kind);
            var area = new MaterialArea
            {
                Id = nextId++,
                Tag = TagFor(kind),
                Category = AreaCategory.RebarGroup,
                MaterialId = materialId,
                Material = _model.RebarMaterials.TryGetValue(materialId, out var material) ? material : null,
                HostArea = host,
                HostAreaId = host?.Id,
                RebarRepresentation = RebarRepresentation.PhysicalBars,
                DiagrammType = DiagrammType.L2,
            };
            double diameterM = diameterMm / 1000.0;
            foreach (var (x, y) in points)
                area.Fibers.Add(Fiber.CreatePoint(diameterM, x, y));
            area.ResolveAndBuildDiagramms(0.85, pool: null, rebarDifferentialDiagram: differential);
            built.Areas.Add(area);
        }
        return built;
    }

    /// <summary>Координаты центров стержней варианта без сборки сечения — для эскиза и результата.</summary>
    public IReadOnlyList<(double X, double Y)> Positions(RebarDesignCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var positions = new List<(double X, double Y)>();
        foreach (var kind in candidate.Zones.Keys.OrderBy(k => (int)k))
        {
            var choice = candidate.Zones[kind];
            if (choice.Count <= 0 || choice.DiameterMm <= 0) continue;
            positions.AddRange(PointsFor(kind, choice.Count));
        }
        return positions;
    }

    /// <summary>Координаты центров стержней зоны; пусто — зона не армируется.</summary>
    public IReadOnlyList<(double X, double Y)> PointsFor(RebarDesignZoneKind kind, int count)
    {
        if (count <= 0) return [];
        if (kind == RebarDesignZoneKind.Corner) return _model.Layout.Corners;
        var edge = _model.Layout.Edges.FirstOrDefault(e => e.Kind == kind);
        return edge is null ? [] : EdgePoints(edge, count);
    }

    /// <summary>Точки вдоль грани: полный ряд с концами или только промежуточные.</summary>
    static IReadOnlyList<(double X, double Y)> EdgePoints(RebarDesignEdge edge, int count)
    {
        var points = new List<(double X, double Y)>(count);
        if (edge.CountIncludesEnds)
        {
            if (count == 1)
            {
                points.Add(((edge.StartX + edge.EndX) / 2, (edge.StartY + edge.EndY) / 2));
                return points;
            }
            for (int i = 0; i < count; i++)
            {
                double t = (double)i / (count - 1);
                points.Add((edge.StartX + t * (edge.EndX - edge.StartX),
                    edge.StartY + t * (edge.EndY - edge.StartY)));
            }
        }
        else
        {
            for (int i = 1; i <= count; i++)
            {
                double t = (double)i / (count + 1);
                points.Add((edge.StartX + t * (edge.EndX - edge.StartX),
                    edge.StartY + t * (edge.EndY - edge.StartY)));
            }
        }
        return points;
    }

    int MaterialIdFor(RebarDesignZoneKind kind)
    {
        var edge = _model.Layout.Edges.FirstOrDefault(e => e.Kind == kind);
        return edge?.MaterialId ?? _model.Layout.Edges.FirstOrDefault()?.MaterialId ?? 0;
    }

    static string TagFor(RebarDesignZoneKind kind) => kind switch
    {
        RebarDesignZoneKind.Corner => "Угловая арматура",
        RebarDesignZoneKind.EdgeTop => "Арматура верхней грани",
        RebarDesignZoneKind.EdgeBottom => "Арматура нижней грани",
        RebarDesignZoneKind.EdgeLeft => "Арматура левой грани",
        RebarDesignZoneKind.EdgeRight => "Арматура правой грани",
        _ => "Арматура",
    };

    static double AreaOf(MaterialArea area) => area.Fibers.Count > 0
        ? area.Fibers.Sum(f => f.Area)
        : (area.Hull is { } hull ? WktHelper.PolygonArea(hull.X, hull.Y) : 0);
}
