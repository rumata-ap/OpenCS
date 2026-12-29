using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>Полный снимок иерархии площадки подсистемы «Грунт» из БД проекта.</summary>
public sealed class GroundSiteBundle
{
    IReadOnlyList<GroundFoundation>? _allFoundations;

    public required GroundSite Site { get; init; }
    public List<GroundIge> Iges { get; init; } = [];
    public List<GroundBore> Bores { get; init; } = [];
    public SurfaceMesh? NaturalSurvey { get; init; }
    public SurfaceMesh? DesignSurvey { get; init; }
    public SiteTerrain Terrain => new(NaturalSurvey ?? SurveyTerrainBuilder.FromBores(Bores), DesignSurvey);

    /// <summary>Общий источник колонок для разрезов, карточек и расчётов.</summary>
    internal (IReadOnlyList<InterpolationBorehole> Bores, InterpolationSettings Settings) Geology()
    {
        var terrain = Site.UseTerrain ? Terrain : null;
        return (BoreholeMapper.Map(Bores, Iges, terrain?.Natural),
            new(Site.InterpStrategy, Site.IdwPower, Site.S3Dz, terrain));
    }

    public DesignGeology Design(GeologyVariant variant)
    {
        try { return new(variant, Iges, Pits, PlanningByStructure, AllFoundations, Terrain); }
        catch (ArgumentException) { throw new CSground.Calculations.Sp22.GroundInputException("GeoInvalid"); }
    }

    public Func<double, double, VirtualBorehole> Columns(Guid? variantId)
    {
        var (bores, settings) = Geology();
        return Columns(variantId, bores, settings);
    }

    internal Func<double, double, VirtualBorehole> Columns(Guid? variantId,
        IReadOnlyList<InterpolationBorehole> bores, InterpolationSettings settings,
        IEnumerable<GroundFoundation>? checkContact = null, CancellationToken token = default)
    {
        var interpolate = settings.Prepare(bores);
        if (variantId == null) return interpolate;
        var variant = Variants.SingleOrDefault(v => v.Id == variantId)
            ?? throw new CSground.Calculations.Sp22.GroundInputException("GeoMissing");
        if (variant.Draft) throw new CSground.Calculations.Sp22.GroundInputException("GeoDraftBlocked");
        var model = Design(variant);
        foreach (var f in checkContact ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (model.CheckWorks(f,interpolate).FirstOrDefault() is { } issue)
                throw new CSground.Calculations.Sp22.GroundInputException(issue.Key) { ContactError = issue, Data = { ["Foundation"] = f.Id } };
        }
        return (x,y) => model.Evaluate(interpolate(x,y)).Final;
    }

    public List<GeologyVariant> Variants { get; init; } = [];
    public List<GroundPit> Pits { get; init; } = [];
    public List<GroundSection> Sections { get; init; } = [];
    public List<GroundStructure> Structures { get; init; } = [];
    public Dictionary<int, List<GroundPlanningVertex>> PlanningByStructure { get; init; } = [];
    public Dictionary<int, List<GroundFoundation>> FoundationsByStructure { get; init; } = [];
    public Dictionary<int, List<GroundFoundationLoad>> LoadsByFoundation { get; init; } = [];
    public Dictionary<int, List<GroundPile>> PilesByFoundation { get; init; } = [];
    public List<GroundCalcResult> CalcResults { get; init; } = [];

    /// <summary>Все фундаменты площадки во всех сооружениях (результат кешируется).</summary>
    public IReadOnlyList<GroundFoundation> AllFoundations =>
        _allFoundations ??= FoundationsByStructure.Values.SelectMany(x => x).ToList();

    /// <summary>Только геология и поверхности, без нагрузок и сохранённых результатов.</summary>
    internal static GroundSiteBundle LoadGeology(DatabaseService db, int siteId) => new()
    {
        Site = db.GetGroundSite(siteId) ?? throw new InvalidOperationException(Loc.S("GroundErrSiteNotFound")),
        Bores = db.GetGroundBores(siteId),
        Iges = db.GetGroundIges(siteId),
        NaturalSurvey = ReadSurface(db, siteId, false),
        DesignSurvey = ReadSurface(db, siteId, true)
    };

    static SurfaceMesh? ReadSurface(DatabaseService db, int siteId, bool design) =>
        db.GetSurvey(siteId, design) is { } survey ? SurveyTerrainBuilder.Build(survey).Mesh : null;

    /// <summary>Загружает полную иерархию площадки из БД пакетными запросами; null если площадка не найдена.</summary>
    public static GroundSiteBundle? Load(DatabaseService db, int siteId)
    {
        var site = db.GetGroundSite(siteId);
        if (site is null)
            return null;

        var structures = db.GetGroundStructures(siteId);
        var allFoundations = db.GetGroundFoundationsBySite(siteId);
        var allPlanning = db.GetGroundPlanningVerticesBySite(siteId);
        var allLoads = db.GetGroundFoundationLoadsBySite(siteId);
        var allPiles = db.GetGroundPilesBySite(siteId);

        var planning = new Dictionary<int, List<GroundPlanningVertex>>(structures.Count);
        var foundationsBySt = new Dictionary<int, List<GroundFoundation>>(structures.Count);
        foreach (var st in structures)
        {
            planning[st.Id] = [];
            foundationsBySt[st.Id] = [];
        }
        foreach (var v in allPlanning)
        {
            if (planning.TryGetValue(v.StructureId, out var list))
                list.Add(v);
        }
        foreach (var f in allFoundations)
        {
            if (foundationsBySt.TryGetValue(f.StructureId, out var list))
                list.Add(f);
        }

        var loadsByF = new Dictionary<int, List<GroundFoundationLoad>>();
        foreach (var l in allLoads)
        {
            if (!loadsByF.TryGetValue(l.FoundationId, out var list))
            {
                list = [];
                loadsByF[l.FoundationId] = list;
            }
            list.Add(l);
        }

        var pilesByF = new Dictionary<int, List<GroundPile>>();
        foreach (var p in allPiles)
        {
            if (!pilesByF.TryGetValue(p.FoundationId, out var list))
            {
                list = [];
                pilesByF[p.FoundationId] = list;
            }
            list.Add(p);
        }

        return new GroundSiteBundle
        {
            Site = site,
            NaturalSurvey = ReadSurface(db, siteId, false),
            DesignSurvey = ReadSurface(db, siteId, true),
            Iges = db.GetGroundIges(siteId),
            Bores = db.GetGroundBores(siteId, includeLayers: true),
            Variants = db.GetGeologyVariants(siteId),
            Pits = db.GetGroundPits(siteId),
            Sections = db.GetGroundSections(siteId),
            Structures = structures,
            PlanningByStructure = planning,
            FoundationsByStructure = foundationsBySt,
            LoadsByFoundation = loadsByF,
            PilesByFoundation = pilesByF,
            CalcResults = db.GetGroundCalcResults(siteId),
            _allFoundations = allFoundations
        };
    }
}
