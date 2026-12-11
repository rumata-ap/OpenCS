using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CScore;
using CScore.Fem;
using CScore.LimitSurface;
using CScore.Planar;
using CSfea.CScoreBridge.Structural;
using CSlimit.Frames;
using CSlimit.Lp;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services.Limit;

/// <summary>Параметры стержневого МПР. Основное выражение постановки задаёт масштабируемую часть Q.</summary>
public sealed class FemFrameLimitParams
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PermanentLoadJson { get; set; }
    public double EtaY { get; set; } = 1;
    public double EtaZ { get; set; } = 1;
    [JsonConverter(typeof(JsonStringEnumConverter<FramePlane>))]
    public FramePlane Plane { get; set; }

    [JsonIgnore]
    public bool ValidEta => double.IsFinite(EtaY) && double.IsFinite(EtaZ) && EtaY >= 1 && EtaZ >= 1;
}

/// <summary>Пластический шарнир в координатах исходной схемы и на оси КЭ;
/// <see cref="Displacement"/> — перемещение точки шарнира после его скачка удлинения.</summary>
public sealed record FemFrameLimitHinge(string ElementTag, string? MemberTag, double Distance, FrameVector Position,
    double Extension, double RotationY, double RotationZ, FrameVector Displacement = default)
{
    public string Describe() => string.Format(Loc.S("FemFrameLimitHinge"), ElementTag, Distance, Extension, RotationY, RotationZ);
}

/// <summary>Станция деформируемой ломаной КЭ: недеформированная позиция и перемещение механизма в ней.</summary>
public sealed record FemFrameLimitDeformedPoint(FrameVector Position, FrameVector Displacement);

/// <summary>Деформируемая ломаная КЭ по станциям вдоль оси: концы, разрезы нагрузки, шарниры до/после их скачков.</summary>
public sealed record FemFrameLimitDeformedElement(string ElementTag, IReadOnlyList<FemFrameLimitDeformedPoint> Points);

/// <summary>Сохранённый результат МПР балок и рам. <see cref="Deformed"/> отсутствует в результатах,
/// посчитанных до его появления, — деформированная схема для них не строится.</summary>
public sealed record FemFrameLimitSummary(string Fingerprint, double? Lower, double? Upper,
    IReadOnlyList<FemFrameLimitHinge> Hinges, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings,
    IReadOnlyList<FemFrameLimitDeformedElement>? Deformed = null)
{
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static FemFrameLimitSummary? Parse(string? json)
    {
        try { return json == null ? null : JsonSerializer.Deserialize<FemFrameLimitSummary>(json, Options); }
        catch (JsonException) { return null; }
    }

    [JsonIgnore]
    public string Bounds => string.Format(Loc.S("FemFrameLimitBounds"), Format(Lower), Format(Upper));

    public IEnumerable<string> Describe()
    {
        if (Upper.HasValue) yield return Bounds;
        foreach (var e in Errors) yield return e;
        foreach (var w in Warnings) yield return w;
        foreach (var hinge in Hinges) yield return hinge.Describe();
    }

    static string Format(double? x) => x?.ToString("G6", CultureInfo.CurrentCulture) ?? "—";
}

/// <summary>Строит и запускает расчёт стержневой схемы, сохраняемый как отдельный вид FEM-постановки.</summary>
public static class FemFrameLimitRunner
{
    public const string AnalysisKind = "csfea_limit_frame";
    public const string TaskKind = "fem_limit_frame";
    static readonly JsonSerializerOptions HashOptions = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public static async Task<CalcResult> RunAsync(FemCsfeaRunContext ctx, FemSchema schema, FemAnalysis analysis,
        CalcSettings settings, CancellationToken ct)
    {
        var meshDiagnostics = new List<FemValidationDiagnostic>();
        await FemCsfeaRunner.EnsureMeshAsync(ctx, schema, true, meshDiagnostics, ct);
        var source = Read(ctx.Db, analysis, settings);
        var result = await Task.Run(() => Solve(source, meshDiagnostics, ct), ct);
        return new CalcResult
        {
            TaskKind = TaskKind, TaskTag = analysis.Tag,
            Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Status = result.Errors.Count > 0 ? "error" : result.Lower == null ? "partial" : "ok",
            DataJson = result.ToJson()
        };
    }

    public static FemFrameLimitSummary? Current(DatabaseService db, FemAnalysis analysis, CalcSettings settings,
        CalcResult result)
    {
        if (result.TaskKind != TaskKind || FemFrameLimitSummary.Parse(result.DataJson) is not { } found) return null;
        return found.Fingerprint == Read(db, analysis, settings).Fingerprint ? found : null;
    }

    sealed record Input(FemRcModelInput Mesh, FemFrameLimitParams Params, bool HasPermanent, CalcType Calc,
        bool ConcreteTension, double Sp63EtaMin, double EkbEtaMin, bool RebarDifference,
        IReadOnlyList<Diagramm> Diagrams, Func<FemElement, (int? Id, CrossSection? Section)> Section, string Fingerprint);

    static Input Read(DatabaseService db, FemAnalysis a, CalcSettings settings)
    {
        var p = FemAnalysisParams.Parse(a.ParamsJson);
        var frame = p.FrameLimit ?? new();
        bool hasPermanent = !string.IsNullOrWhiteSpace(frame.PermanentLoadJson);
        var stages = new List<FemAnalysisStage> { Stage(a.LoadExpressionJson) };
        if (hasPermanent) stages.Add(Stage(frame.PermanentLoadJson!));
        var mesh = FemCsfeaInputBuilder.Build(db, a.SchemaId, new FemCsfeaSetup { Stages = stages, GrossBars = true }, sections: false);
        var byMember = mesh.Members.GroupBy(m => m.ElemTag).ToDictionary(g => g.Key, g => g.First());
        var sections = db.CrossSections.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        var materials = db.Materials.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        int? SectionId(FemElement e) => e.CrossSectionId ??
            (e.SourceMemberTag is { } tag ? byMember.GetValueOrDefault(tag)?.CrossSectionId : null);
        var used = mesh.MeshElements.Select(SectionId).OfType<int>().Distinct().Order().ToArray();
        var usedSections = used.Where(sections.ContainsKey).Select(id => sections[id]).ToArray();
        Material? MaterialOf(MaterialArea area) => area.Material ?? materials.GetValueOrDefault(area.MaterialId);
        var usedMaterial = usedSections.SelectMany(s => s.Areas).Select(MaterialOf).OfType<Material>().Distinct().OrderBy(m => m.Id).ToArray();
        var diagramIds = usedMaterial.SelectMany(m => m.CustomDiagramIds.Values).ToHashSet();
        var diagrams = db.Diagrams.Where(d => diagramIds.Contains(d.Id)).OrderBy(d => d.Id).ToArray();
        var calc = p.CalcType ?? CalcType.C;
        bool ten = settings.ResolveConcreteTension(calc);
        var hash = new
        {
            mesh.GeometryFingerprint, mesh.MeshElements, mesh.Nodes, mesh.Members,
            mesh.LoadCases, mesh.Stages, mesh.NodeLoads, mesh.MemberLoads, mesh.ElementLoads, mesh.MeshNodeLoads,
            mesh.KinematicLoads, mesh.MeshNodeKinematicLoads, frame, calc, ten,
            settings.Sp63DescEtaMin, settings.EkbDescEtaMin, settings.RebarDifferentialDiagram,
            sections = usedSections.Select(s => new { s.Id, s.Areas }),
            materials = usedMaterial.Select(m => new { m.Id, Value = m, m.MaterialChars }),
            diagrams,
        };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(hash, HashOptions)));
        return new(mesh, frame, hasPermanent, calc, ten, settings.Sp63DescEtaMin, settings.EkbDescEtaMin,
            settings.RebarDifferentialDiagram, diagrams, Section, fingerprint);

        (int? Id, CrossSection? Section) Section(FemElement e)
        {
            int? id = SectionId(e);
            return (id, id is int sid ? sections.GetValueOrDefault(sid) : null);
        }
        static FemAnalysisStage Stage(string json) => new() { LoadExpressionJson = json, LoadFactorStep = 1, MaxLoadFactor = 1 };
    }

    static FemFrameLimitSummary Solve(Input source, List<FemValidationDiagnostic> diagnostics, CancellationToken ct)
    {
        List<string> errors = diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList();
        List<string> warnings = diagnostics.Where(d => !d.IsError).Select(d => d.Message).ToList();
        if (!source.Params.ValidEta) errors.Add(Loc.S("FemFrameLimitEtaInvalid"));
        if (source.Mesh.Stages.Count != (source.HasPermanent ? 2 : 1))
            errors.Add(Loc.S("FemFrameLimitLoadExpressionsInvalid"));
        if (errors.Count > 0) return Failed();
        var surfaces = new Dictionary<int, LimitSurfaceMesh>();
        var strengths = new Dictionary<(int Id, double Y, double Z), FrameSection>();
        PlanarVector3 normal = source.Params.Plane switch
        {
            FramePlane.XY => new(0, 0, 1), FramePlane.XZ => new(0, 1, 0), FramePlane.YZ => new(1, 0, 0), _ => default
        };
        var built = FemFrameLimitModelBuilder.Build(source.Mesh,
            source.HasPermanent ? source.Mesh.Stages[1].Terms : [], source.Mesh.Stages[0].Terms, Strength);
        errors.AddRange(built.Errors);
        warnings.AddRange(built.Warnings);
        if (errors.Count > 0) return Failed();

        var r = FrameLimitSolver.Solve(built.Model with { Plane = source.Params.Plane }, cancel: ct);
        if (r.Status != LpStatus.Optimal)
        {
            errors.Add(string.Format(Loc.S("FemFrameLimitLpError"), r.Status, r.Message));
            return Failed();
        }
        warnings.Add(Loc.S("FemFrameLimitLimits"));
        if (!r.Lower.HasValue) warnings.Add(Loc.S("FemFrameLimitNoLower"));
        else if (r.Message.Length > 0) warnings.Add(Loc.S("FemFrameLimitWideGap"));
        if (r.Hinges.Count == 0) warnings.Add(Loc.S("FemFrameLimitNoMechanism"));
        var membersByTag = built.Model.Members.ToDictionary(m => m.Tag);
        var hinges = r.Hinges.Select(h =>
        {
            var segment = built.Segments[h.MemberTag];
            var (unit, _) = MemberAxis(built.Model, membersByTag[h.MemberTag]);
            return new FemFrameLimitHinge(segment.ElementTag, segment.MemberTag, segment.Start + h.Distance,
                h.Position, h.Extension, h.RotationY, h.RotationZ, h.Displacement + h.Extension * unit);
        }).ToArray();
        return new(source.Fingerprint, r.Lower, r.Upper, hinges, errors, warnings, BuildDeformed(built, r));

        FemFrameLimitSummary Failed() => new(source.Fingerprint, null, null, [], errors, warnings);

        FrameSection? Strength(FemElement e, (PlanarVector3 X, PlanarVector3 Y, PlanarVector3 Z) axes)
        {
            ct.ThrowIfCancellationRequested();
            if (source.Section(e) is not (int id, { } section)) return null;
            var key = (Id: id, Y: Math.Round(normal.Dot(axes.Y), 12), Z: Math.Round(normal.Dot(axes.Z), 12));
            if (strengths.TryGetValue(key, out var cached)) return cached;
            if (!surfaces.TryGetValue(id, out var surface))
            {
                if (section is StagedSection)
                    throw new NotSupportedException(Loc.S("FemFrameLimitStagedSection"));
                var clone = section.CloneForCalc();
                clone.ResolveAndBuildDiagramms(source.Sp63EtaMin, source.Diagrams, source.RebarDifference, source.EkbEtaMin);
                var criterion = new UlsStrainCriterion(source.Calc, source.ConcreteTension);
                var options = new LimitSurfaceOptions { InitialMeridians = 16, ThetaIntervals = 12, RefineTol = 0 };
                surfaces[id] = surface = new StrainDomainMesher(clone, criterion, options).Build(ct);
            }
            return strengths[key] = source.Params.Plane == FramePlane.Spatial
                ? FemFrameLimitSection.FromSurface(surface, source.Params.EtaY, source.Params.EtaZ)
                : FemFrameLimitSection.FromPlanarSurface(surface, key.Y, key.Z, source.Params.EtaY, source.Params.EtaZ);
        }
    }

    static (FrameVector Unit, double Length) MemberAxis(FrameModel model, FrameMember member)
    {
        var axis = model.Nodes[member.J].Position - model.Nodes[member.I].Position;
        return ((1 / axis.Length) * axis, axis.Length);
    }

    /// <summary>Деформируемые ломаные КЭ по станциям: концы участков модели, шарниры (до/после скачка)
    /// между ними. Перемещения — из механизма решателя, нормировка — работой эталонной нагрузки;
    /// масштаб показа (доля габарита) задаёт слой результата.</summary>
    static IReadOnlyList<FemFrameLimitDeformedElement>? BuildDeformed(FemFrameLimitModel built, FrameLimitResult r)
    {
        if (r.NodeDisplacements is not { } displacements) return null;
        var nodes = built.Model.Nodes;
        var members = built.Model.Members.ToDictionary(m => m.Tag);
        var hingesByMember = r.Hinges.GroupBy(h => h.MemberTag)
            .ToDictionary(g => g.Key, g => g.OrderBy(h => h.Distance).ToArray());
        var result = new List<FemFrameLimitDeformedElement>();
        foreach (var group in built.Segments.GroupBy(p => p.Value.ElementTag))
        {
            var segments = group.OrderBy(p => p.Value.Start).ToArray();
            var first = members[segments[0].Key];
            var last = members[segments[^1].Key];
            var origin = nodes[first.I].Position;
            var end = nodes[last.J].Position;
            double elementLength = (end - origin).Length;
            if (elementLength <= 0) continue;
            var stations = new List<(double Distance, int Sequence, FrameVector Displacement)>();
            int sequence = 0;
            void Add(double distance, FrameVector displacement) => stations.Add((distance, sequence++, displacement));
            foreach (var (tag, segment) in segments)
            {
                var member = members[tag];
                var (unit, length) = MemberAxis(built.Model, member);
                Add(segment.Start, displacements[member.I]);
                if (hingesByMember.TryGetValue(tag, out var hinges))
                    foreach (var h in hinges)
                    {
                        Add(segment.Start + h.Distance, h.Displacement);
                        Add(segment.Start + h.Distance, h.Displacement + h.Extension * unit);
                    }
                Add(segment.Start + length, displacements[member.J]);
            }
            var points = new List<FemFrameLimitDeformedPoint>();
            foreach (var s in stations.OrderBy(s => s.Distance).ThenBy(s => s.Sequence))
            {
                double ratio = Math.Clamp(s.Distance / elementLength, 0, 1);
                var point = new FemFrameLimitDeformedPoint(origin + ratio * (end - origin), s.Displacement);
                if (points.Count > 0
                    && (point.Position - points[^1].Position).Length < 1e-9 * Math.Max(1, elementLength)
                    && (point.Displacement - points[^1].Displacement).Length < 1e-10) continue;
                points.Add(point);
            }
            if (points.Count > 1) result.Add(new(group.Key, points));
        }
        return result.Count > 0 ? result : null;
    }
}
