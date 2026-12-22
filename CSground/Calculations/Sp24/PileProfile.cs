using System.Text.Json;
using CSground.Domain;

namespace CSground.Calculations.Sp24;

/// <summary>Свойства контактирующих слоёв с учётом локальных значений скважины.</summary>
public static class PileProfile
{
    public static PileSoil Resolve(GroundIge ige, GroundBoreLayer layer)
    {
        var p = JsonSerializer.Deserialize<GroundIgeSp24Props>(ige.Sp24PropsJson)
            ?? throw new JsonException();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(layer.PropsJson) ? "{}" : layer.PropsJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in doc.RootElement.EnumerateObject()) values[item.Name] = item.Value;
        double? Local(string key, double? fallback) =>
            !values.TryGetValue(key, out var value) ? fallback :
            value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) && double.IsFinite(n)
                ? n : throw new JsonException();

        if ((p.IsOrganic && p.SoilKind is not (PileSoilKind.Peat or PileSoilKind.Silt or PileSoilKind.Sapropel)) || p.IsCollapsible || Local("OverrideFi", p.OverrideFi) != null ||
            Local("OverrideR", p.OverrideR) != null)
            throw new NotSupportedException();
        var soil = new PileSoil(p.SoilKind ?? throw new ArgumentException(nameof(p.SoilKind)),
            p.SandDensity, Local("IL", ige.IL),
            Local("VoidRatioE0", Local("Ke", p.VoidRatioE0 ?? ige.Ke)),
            Local("PlasticityPercent", Local("Ip", p.PlasticityPercent)));
        soil.Effective();
        return soil;
    }
}
