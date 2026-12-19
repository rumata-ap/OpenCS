namespace CSground.Domain;

/// <summary>Слой грунта внутри скважины.</summary>
public sealed class GroundBoreLayer
{
    public int Id { get; set; }
    public int BoreId { get; set; }
    public int SortOrder { get; set; }
    public int IgeId { get; set; }

    /// <summary>Глубина кровли от устья (м).</summary>
    public double DepthFrom { get; set; }

    /// <summary>Глубина подошвы от устья (м).</summary>
    public double DepthTo { get; set; }

    /// <summary>Примечание к слою.</summary>
    public string Description { get; set; } = "";

    /// <summary>Локальные переопределения числовых свойств грунта в слое (JSON-словарь).</summary>
    public string PropsJson { get; set; } = "{}";
}

/// <summary>Представление слоя скважины для всех трёх режимов табличного ввода.</summary>
public sealed record BoreLayerDepthRow(
    int SortOrder,
    int IgeId,
    double DepthFrom,
    double DepthTo,
    double Thickness,
    double ElevTop,
    double ElevBottom);

/// <summary>Пересчёт глубин слоёв скважины между режимами «глубина», «мощность» и «абсолютная отметка».</summary>
public static class BoreLayerDepthBuilder
{
    /// <summary>Формирует строки с глубинами, мощностями и абсолютными отметками.</summary>
    public static IReadOnlyList<BoreLayerDepthRow> ToRows(IReadOnlyList<GroundBoreLayer> layers, double zTop)
    {
        var result = new List<BoreLayerDepthRow>(layers.Count);
        foreach (var layer in layers.OrderBy(l => l.SortOrder))
        {
            var thick = Math.Max(0.0, layer.DepthTo - layer.DepthFrom);
            result.Add(new BoreLayerDepthRow(
                layer.SortOrder,
                layer.IgeId,
                layer.DepthFrom,
                layer.DepthTo,
                thick,
                zTop - layer.DepthFrom,
                zTop - layer.DepthTo));
        }
        return result;
    }

    /// <summary>Пересчитывает DepthFrom/DepthTo по списку мощностей слоёв сверху вниз.</summary>
    public static void ApplyFromThickness(IList<GroundBoreLayer> layers, IReadOnlyList<double> thicknesses)
    {
        if (layers.Count != thicknesses.Count)
            throw new ArgumentException("Количество мощностей должно совпадать с количеством слоёв.", nameof(thicknesses));

        var depth = 0.0;
        for (var i = 0; i < layers.Count; i++)
        {
            var h = Math.Max(0.0, thicknesses[i]);
            layers[i].SortOrder = i;
            layers[i].DepthFrom = depth;
            depth += h;
            layers[i].DepthTo = depth;
        }
    }

    /// <summary>Пересчитывает DepthFrom/DepthTo по абсолютным отметкам подошвы каждого слоя.</summary>
    public static void ApplyFromElevations(IList<GroundBoreLayer> layers, double zTop, IReadOnlyList<double> bottomElevations)
    {
        if (layers.Count != bottomElevations.Count)
            throw new ArgumentException("Количество отметок подошвы должно совпадать с количеством слоёв.", nameof(bottomElevations));

        var depth = 0.0;
        for (var i = 0; i < layers.Count; i++)
        {
            var nextDepth = Math.Max(depth, zTop - bottomElevations[i]);
            layers[i].SortOrder = i;
            layers[i].DepthFrom = depth;
            layers[i].DepthTo = nextDepth;
            depth = nextDepth;
        }
    }
}
