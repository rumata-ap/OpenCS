using CSground.Domain;
using CSground.Loads;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>Прикладной сервис построения единого поля контактных давлений площадки и управления определяющими сочетаниями.</summary>
public sealed class GroundLoadFieldService(DatabaseService db)
{
    /// <summary>Строит единое поле вертикальных контактных давлений по всем активным фундаментам площадки.</summary>
    public SiteLoadField BuildSiteField(int siteId, SiteLoadFieldOptions? options = null)
    {
        var bundle = GroundSiteBundle.Load(db, siteId)
            ?? throw new InvalidOperationException(Loc.S("GroundErrSiteNotFound"));
        return BuildSiteField(bundle, options);
    }

    /// <summary>Строит единое поле вертикальных контактных давлений по уже загруженному снимку площадки.</summary>
    public static SiteLoadField BuildSiteField(GroundSiteBundle bundle, SiteLoadFieldOptions? options = null) =>
        SiteLoadFieldBuilder.BuildSite(
            bundle.Site,
            bundle.Structures,
            bundle.FoundationsByStructure,
            bundle.LoadsByFoundation,
            bundle.PilesByFoundation,
            options);

    /// <summary>Строит расчётное поле контактных давлений одного фундамента (для карточки и локальных проверок).</summary>
    public FoundationLoadField BuildFoundationField(
        int siteId,
        int foundationId,
        SiteLoadFieldOptions? options = null)
    {
        var bundle = GroundSiteBundle.Load(db, siteId)
            ?? throw new InvalidOperationException(Loc.S("GroundErrSiteNotFound"));

        foreach (var st in bundle.Structures)
        {
            if (!bundle.FoundationsByStructure.TryGetValue(st.Id, out var list))
                continue;
            var f = list.FirstOrDefault(x => x.Id == foundationId);
            if (f is null) continue;
            var loads = bundle.LoadsByFoundation.TryGetValue(f.Id, out var fl) ? fl : [];
            var piles = bundle.PilesByFoundation.TryGetValue(f.Id, out var fp) ? fp : [];
            return SiteLoadFieldBuilder.BuildFoundation(f, st.Name, loads, piles, options);
        }

        throw new InvalidOperationException(Loc.S("GroundErrFoundationNotFound"));
    }

    /// <summary>Устанавливает единственное определяющее сочетание нагрузок для указанного фундамента.</summary>
    public void SetGoverningLoad(int foundationId, int? loadId) =>
        db.SetGroundGoverningLoad(foundationId, loadId);

    /// <summary>Форматирует локализованные диагностические сообщения построения поля нагрузок.</summary>
    public static IReadOnlyList<string> FormatDiagnostics(IReadOnlyList<ValidationIssue> issues)
    {
        if (issues.Count == 0)
            return [];
        var list = new List<string>(issues.Count);
        foreach (var issue in issues)
        {
            var template = Loc.S(issue.MessageKey);
            list.Add(issue.Args.Length > 0 ? string.Format(template, issue.Args) : template);
        }
        return list;
    }

    /// <summary>Возвращает локализованное название фактического источника расчётного поля.</summary>
    public static string SourceDisplayName(LoadFieldSourceKind source) => source switch
    {
        LoadFieldSourceKind.SldMeshElements => Loc.S("GroundLoadSourceSldMesh"),
        LoadFieldSourceKind.GoverningLoad => Loc.S("GroundLoadSourceGoverning"),
        LoadFieldSourceKind.ConventionalPileFootprint => Loc.S("GroundLoadSourceConvPile"),
        LoadFieldSourceKind.FemReactions => Loc.S("GroundLoadSourceFem"),
        _ => Loc.S("GroundLoadSourceNone")
    };
}
