using CSground.Domain;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>Полный снимок иерархии площадки подсистемы «Грунт» из БД проекта.</summary>
public sealed class GroundSiteBundle
{
    public required GroundSite Site { get; init; }
    public List<GroundIge> Iges { get; init; } = [];
    public List<GroundBore> Bores { get; init; } = [];
    public List<GroundSection> Sections { get; init; } = [];
    public List<GroundStructure> Structures { get; init; } = [];
    public Dictionary<int, List<GroundPlanningVertex>> PlanningByStructure { get; init; } = [];
    public Dictionary<int, List<GroundFoundation>> FoundationsByStructure { get; init; } = [];
    public Dictionary<int, List<GroundFoundationLoad>> LoadsByFoundation { get; init; } = [];
    public Dictionary<int, List<GroundPile>> PilesByFoundation { get; init; } = [];
    public List<GroundCalcResult> CalcResults { get; init; } = [];

    /// <summary>Все фундаменты площадки во всех сооружениях.</summary>
    public IReadOnlyList<GroundFoundation> AllFoundations =>
        FoundationsByStructure.Values.SelectMany(x => x).ToList();

    /// <summary>Загружает полную иерархию площадки из БД; null если площадка не найдена.</summary>
    public static GroundSiteBundle? Load(DatabaseService db, int siteId)
    {
        var site = db.GetGroundSite(siteId);
        if (site is null)
            return null;

        var structures = db.GetGroundStructures(siteId);
        var planning = new Dictionary<int, List<GroundPlanningVertex>>();
        var foundationsBySt = new Dictionary<int, List<GroundFoundation>>();
        var loadsByF = new Dictionary<int, List<GroundFoundationLoad>>();
        var pilesByF = new Dictionary<int, List<GroundPile>>();

        foreach (var st in structures)
        {
            planning[st.Id] = db.GetGroundPlanningVertices(st.Id);
            var founds = db.GetGroundFoundations(st.Id);
            foundationsBySt[st.Id] = founds;
            foreach (var f in founds)
            {
                loadsByF[f.Id] = db.GetGroundFoundationLoads(f.Id);
                pilesByF[f.Id] = db.GetGroundPiles(f.Id);
            }
        }

        return new GroundSiteBundle
        {
            Site = site,
            Iges = db.GetGroundIges(siteId),
            Bores = db.GetGroundBores(siteId, includeLayers: true),
            Sections = db.GetGroundSections(siteId),
            Structures = structures,
            PlanningByStructure = planning,
            FoundationsByStructure = foundationsBySt,
            LoadsByFoundation = loadsByF,
            PilesByFoundation = pilesByF,
            CalcResults = db.GetGroundCalcResults(siteId)
        };
    }
}
