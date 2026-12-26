using System.Text.Json;
using CSground.Domain;

namespace CSground.Interpolation;

/// <summary>Преобразует доменные скважины и ИГЭ в структуры для интерполяции.</summary>
public static class BoreholeMapper
{
    /// <summary>Собирает список <see cref="InterpolationBorehole"/> с учётом переопределений свойств в слоях.</summary>
    public static IReadOnlyList<InterpolationBorehole> Map(
        IReadOnlyList<GroundBore> bores,
        IReadOnlyList<GroundIge> iges, Geometry.SurfaceMesh? natural = null)
    {
        var igeById = new Dictionary<int, (GroundIge Ige, int Order)>();
        for (var i = 0; i < iges.Count; i++)
            igeById[iges[i].Id] = (iges[i], i + 1);

        var result = new List<InterpolationBorehole>(bores.Count);
        foreach (var bore in bores)
        {
            var layers = new List<InterpolationLayer>(bore.Layers.Count);
            foreach (var layer in bore.Layers.OrderBy(l => l.SortOrder).ThenBy(l => l.DepthFrom))
            {
                var hasIge = igeById.TryGetValue(layer.IgeId, out var entry);
                var name = hasIge ? IgeNaming.TreeTitle(entry.Ige, entry.Order) : $"ИГЭ-{layer.IgeId}";
                var color = hasIge ? IgePalette.Resolve(entry.Ige.Color, entry.Order) : IgePalette.ForNum(layer.IgeId);
                var props = BuildLayerProps(hasIge ? entry.Ige : null, layer.PropsJson);

                layers.Add(new InterpolationLayer
                {
                    IgeId = layer.IgeId,
                    Name = name,
                    Color = color,
                    DepthFrom = layer.DepthFrom,
                    DepthTo = layer.DepthTo,
                    Props = props
                });
            }

            result.Add(new InterpolationBorehole
            {
                BoreId = bore.Id,
                Name = bore.Name,
                X = bore.X,
                Y = bore.Y,
                ZTop = natural?.TrySampleElevation(bore.X, bore.Y) ?? (bore.ZTop + bore.Dz),
                Wl = bore.Wl,
                Layers = layers
            });
        }

        return result;
    }

    internal static Dictionary<string, double> BuildLayerProps(GroundIge? ige, string? propsJson)
    {
        var props = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (ige is not null)
        {
            if (ige.RoII is double ro) props["RoII"] = ro;
            if (ige.FiII is double fi) props["FiII"] = fi;
            if (ige.CII is double c) props["CII"] = c;
            if (ige.E is double e) props["E"] = e;
            if (ige.Nu is double nu) props["Nu"] = nu;
            if (ige.Ys is double ys) props["Ys"] = ys;
            if (ige.Ke is double ke) props["Ke"] = ke;
            if (ige.IL is double il) props["IL"] = il;
            if (ige.R0 is double r0) props["R0"] = r0;
            props["DeltaPc"] = ige.EffectiveDeltaPcKpa();
            props["StructuralR"] = ige.EffectiveStructuralR();
        }

        if (!string.IsNullOrWhiteSpace(propsJson) && propsJson != "{}")
        {
            try
            {
                using var doc = JsonDocument.Parse(propsJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out var v))
                            props[p.Name] = v;
                    }
                }
            }
            catch (JsonException)
            {
                // Некорректный props_json игнорируется; используются свойства ИГЭ.
            }
        }

        return props;
    }
}
