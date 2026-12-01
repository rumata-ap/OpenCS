using System.Globalization;
using CScore.ParametricSteel;
using CScore.Sp16;

namespace OpenCS.Utilites;

/// <summary>Строка списка сортамента: подтип, вид, изготовление, профиль.</summary>
public sealed record SteelCatalogHit(SteelCatalogSubtype Subtype, SteelProfileKind Kind, SteelFabrication Fabrication,
    SteelCatalogProfileItem Profile);

/// <summary>Итог поиска профиля: строка либо «нет» / «неоднозначно» (подтипы «Id — стандарт»).</summary>
public sealed record SteelCatalogFindResult(SteelCatalogEntry? Entry, IReadOnlyList<string> Ambiguous)
{
    /// <summary>Профиль не найден.</summary>
    public bool Missing => Entry == null && Ambiguous.Count == 0;
}

/// <summary>Поиск строки сортамента по имени профиля — общий для консоли (<c>add steel-section</c>) и мастеров схем.</summary>
public static class SteelCatalogSearch
{
    /// <summary>Имя профиля для сравнения: без пробелов, заглавными, латиница-двойники — кириллицей («30K1» = «30К1»).</summary>
    public static string NormalizeProfileName(string name)
    {
        const string lat = "ABEKMHOPCTXY", cyr = "АВЕКМНОРСТХУ";
        var chars = name.Where(c => !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant)
            .Select(c => lat.IndexOf(c) is >= 0 and var i ? cyr[i] : c).ToArray();
        return new string(chars).Replace(',', '.');
    }

    /// <summary>Все профили сортамента (с фильтром вида и изготовления).</summary>
    public static IEnumerable<SteelCatalogHit> Profiles(ISteelSortament sortament, SteelProfileKind? kind, SteelFabrication? fabrication)
    {
        foreach (var k in Enum.GetValues<SteelProfileKind>().Where(k => kind == null || k == kind))
            foreach (var f in Enum.GetValues<SteelFabrication>().Where(f => fabrication == null || f == fabrication))
                foreach (var subtype in sortament.GetSteelCatalogSubtypes(k, f))
                    foreach (var profile in sortament.GetSteelCatalogProfiles(subtype.Id))
                        yield return new SteelCatalogHit(subtype, k, f, profile);
    }

    /// <summary>Строка по имени и (необязательно) стандарту — части названия подтипа или его номеру.</summary>
    public static SteelCatalogFindResult Find(ISteelSortament sortament, string profile, string? standard)
    {
        string name = NormalizeProfileName(profile);
        var hits = Profiles(sortament, null, null).Where(h => NormalizeProfileName(h.Profile.Name) == name).ToList();
        if (!string.IsNullOrWhiteSpace(standard))
        {
            string s = standard.Trim();
            hits = int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && hits.Any(h => h.Subtype.Id == id)
                ? hits.Where(h => h.Subtype.Id == id).ToList()
                : hits.Where(h => h.Subtype.Name.Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (hits.Count > 1) return new(null, hits.Select(h => $"{h.Subtype.Id} — {h.Subtype.Name}").ToList());
        if (hits.Count == 0) return new(null, []);
        return new(sortament.GetSteelCatalogEntry(hits[0].Subtype.Id, hits[0].Profile.Id), []);
    }
}
