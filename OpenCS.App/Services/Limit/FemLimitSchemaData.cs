using CScore;
using CScore.Fem;
using CScore.Fem.Loads;
using CScore.Planar;
using CSfea.CScoreBridge.Structural;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services.Limit;

/// <summary>
/// Всё, что нужно МПР плит из схемы: КонЭ и их области, сетка (для нагрузок на КЭ), опоры, загружения и нагрузки,
/// сечения пластин и материалы. Чистые данные — построитель модели работает без БД (тесты собирают их вручную).
/// </summary>
public sealed record FemLimitSchemaData
{
    public IReadOnlyList<FemMember> Members { get; init; } = [];
    public IReadOnlyList<PlanarRegion> Regions { get; init; } = [];
    public IReadOnlyList<FemMeshNode> MeshNodes { get; init; } = [];
    public IReadOnlyList<FemElement> Elements { get; init; } = [];
    public IReadOnlyList<FemMemberGroup> Groups { get; init; } = [];
    public IReadOnlyList<FemNode> Nodes { get; init; } = [];
    /// <summary>Закрепления узлов сетки (в том числе от линейных связей — Origin «line:…»).</summary>
    public IReadOnlyList<FemMeshNodeSupport> MeshSupports { get; init; } = [];
    public IReadOnlyList<FemSpring> Springs { get; init; } = [];
    public IReadOnlyList<FemLineSupport> LineSupports { get; init; } = [];
    public IReadOnlyList<FemLoadCase> LoadCases { get; init; } = [];
    public IReadOnlyList<FemElementLoad> ElementLoads { get; init; } = [];
    public IReadOnlyList<FemMeshNodeLoad> MeshNodeLoads { get; init; } = [];
    public IReadOnlyList<FemNodeLoad> NodeLoads { get; init; } = [];
    public IReadOnlyList<FemMemberLoad> MemberLoads { get; init; } = [];
    public IReadOnlyList<FemKinematicLoad> KinematicLoads { get; init; } = [];
    public IFemSelfWeightSource? SelfWeight { get; init; }
    /// <summary>Контур сечения стержня по Id сечения в осях стержня (Y, Z), м, от ц. т.; null — нет.</summary>
    public Func<int, IReadOnlyList<(double Y, double Z)>?> SectionOutline { get; init; } = _ => null;
    /// <summary>Угол оси стержня к плоскости плиты, с которого стержень входит в плиту (колонна), град.</summary>
    public double JunctionAngleDeg { get; init; } = 10;
    public IReadOnlyDictionary<int, PlateSection> PlateSections { get; init; } = new Dictionary<int, PlateSection>();
    public IReadOnlyDictionary<int, Material> Materials { get; init; } = new Dictionary<int, Material>();
    /// <summary>Эталонная нагрузка: загружения с коэффициентами.</summary>
    public IReadOnlyList<(int LoadCaseId, double Factor)> Terms { get; init; } = [];
    /// <summary>Отпечаток геометрии схемы (сетка, опоры) — часть отпечатка результата.</summary>
    public string GeometryFingerprint { get; init; } = "";
    public List<FemValidationDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Чтение схемы из БД тем же путём, что вход CSfea (без сечений CSfea), и выражение нагрузки постановки.</summary>
    public static FemLimitSchemaData Load(DatabaseService db, int schemaId, FemAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(analysis);
        // Одна стадия с множителем 1: коэффициенты — ровно из выражения нагрузки (MaxLoadFactor постановок CSfea не нужен).
        FemAnalysisStage[] stages = [new() { Tag = analysis.Tag, LoadExpressionJson = analysis.LoadExpressionJson, MaxLoadFactor = 1, LoadFactorStep = 1 }];
        var setup = new FemCsfeaSetup { Stages = stages, GrossBars = true };
        var input = FemCsfeaInputBuilder.Build(db, schemaId, setup, sections: false);
        var (_, angle) = db.GetFemSchemaRigidJunctions(schemaId);
        var diag = input.Diagnostics.ToList();
        if (input.Stages.Count != 1)
            diag.Add(new("limit_load_expression", "Эталонная нагрузка постановки МПР — одно выражение нагрузки (загружение или сочетание).", true));
        return new FemLimitSchemaData
        {
            Members = input.Members, Regions = db.GetPlanarRegions(schemaId), MeshNodes = input.MeshNodes,
            Elements = input.MeshElements, Groups = input.Groups, Nodes = input.Nodes,
            MeshSupports = input.Supports, Springs = input.Springs, LineSupports = db.GetFemLineSupports(schemaId),
            LoadCases = input.LoadCases, ElementLoads = input.ElementLoads, MeshNodeLoads = input.MeshNodeLoads,
            NodeLoads = input.NodeLoads, MemberLoads = input.MemberLoads, KinematicLoads = input.KinematicLoads,
            SelfWeight = input.Properties, SectionOutline = db.SectionOutlines(), JunctionAngleDeg = angle,
            PlateSections = db.PlateSections.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First()),
            Materials = db.Materials.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First()),
            Terms = input.Stages.Count > 0 ? input.Stages[0].Terms : [],
            GeometryFingerprint = input.GeometryFingerprint,
            Diagnostics = diag,
        };
    }
}
