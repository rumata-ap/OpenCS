using System.Globalization;
using CScore.Fem;
using CScore.Fem.Fields;
using CScore.Fem.Fragment.Masks;
using CSfea.CScoreBridge.Structural;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>Источник перемещений: расчёт CSfea схемы проекта (<see cref="AnalysisId"/>) или снимок результатов ЛИРА-САПР/SCAD
/// во вложении импортной схемы (<see cref="Kind"/> — <see cref="FragmentMaskSet.SourceLira"/>/<see cref="FragmentMaskSet.SourceScad"/>).</summary>
public sealed record FemDisplacementSourceOption(int SchemaId, string Kind, int? AnalysisId, string Label)
{
    public const string KindCsfea = "csfea";
    public override string ToString() => Label;
}

/// <summary>Загружение (стадия) источника: шаг полей CSfea (<see cref="StepN"/>) или номер загружения снимка (<see cref="LoadNum"/>).</summary>
public sealed record FemDisplacementSourceCase(string Label, int StepN, int LoadNum)
{
    public override string ToString() => Label;
}

/// <summary>Точки перемещений источника: координаты узлов сетки источника (м), значения ux uy uz rx ry rz (м, рад, общие оси);
/// <see cref="Origin"/> — отметка происхождения для поля.</summary>
public sealed record FemDisplacementTable(IReadOnlyList<FieldPoint> Points, string Origin, IReadOnlyList<string> Notes);

/// <summary>
/// «Взять из результата…» для полей заданных смещений (спека пересмотра мастера плиты, подсрез 5): перемещения узлов из
/// сохранённого результата CSfea (линейный — по загружениям, секущий — конец стадии; пакет — нет) или из снимка
/// результатов программы. Узлы копируются в таблицу точек (с Z); живой связи нет — повтор кнопкой. Читает БД — вызывать в
/// потоке соединения.
/// </summary>
public static class FemDisplacementResultSource
{
    /// <summary>Источники проекта: расчёты CSfea (линейные и секущие с результатом) и снимки программ импортных схем.</summary>
    public static List<FemDisplacementSourceOption> Sources(DatabaseService db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var result = new List<FemDisplacementSourceOption>();
        foreach (var schema in db.FemSchemas.OrderBy(s => s.Tag, StringComparer.CurrentCulture))
        {
            foreach (var a in db.GetFemAnalyses(schema.Id))
            {
                if (a.ResultId is null || a.Kind is not (FemCsfeaRunner.LinearAnalysisKind or FemCsfeaRunner.AnalysisKind)) continue;
                string kind = a.Kind == FemCsfeaRunner.LinearAnalysisKind ? "линейный" : "секущий";
                result.Add(new(schema.Id, FemDisplacementSourceOption.KindCsfea, a.Id,
                    $"«{schema.Tag}» — расчёт «{a.Tag}» ({kind})"));
            }
            foreach (var (kind, program) in new[] { (FragmentMaskSet.SourceLira, "ЛИРА-САПР"), (FragmentMaskSet.SourceScad, "SCAD") })
                if (db.GetFemSchemaSourceFile(schema.Id, StoreyFragmentMaskService.SnapshotFileKind(kind)) is not null)
                    result.Add(new(schema.Id, kind, null, $"«{schema.Tag}» — результаты {program}"));
        }
        return result;
    }

    /// <summary>Загружения (стадии) источника с записанными перемещениями; пропуски — в <paramref name="warnings"/>.</summary>
    public static List<FemDisplacementSourceCase> Cases(DatabaseService db, FemDisplacementSourceOption source, List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind != FemDisplacementSourceOption.KindCsfea)
        {
            if (Snapshot(db, source, warnings) is not { } snapshot) return [];
            return snapshot.Loads.Where(l => l.NodeNums.Length > 0)
                .Select(l => new FemDisplacementSourceCase(string.IsNullOrEmpty(l.Name) ? $"№ {l.Num}" : $"№ {l.Num} «{l.Name}»", 0, l.Num))
                .ToList();
        }
        if (Summary(db, source, warnings) is not { } s) return [];
        var loadCases = db.GetFemLoadCases(source.SchemaId);
        var identity = loadCases.ToDictionary(c => c.Id, c => c.Id);
        var stages = FemAnalysisParams.Parse(s.Analysis.ParamsJson).ResolveStages(s.Analysis);
        return FragmentMaskSourceKeys.Select(s.Summary, stages, loadCases, identity, warnings)
            .Select(step => new FemDisplacementSourceCase(step.Label, step.StepN, 0)).ToList();
    }

    /// <summary>
    /// Перемещения узлов источника в загружении <paramref name="c"/>: точки — узлы сетки источника с перемещениями;
    /// <paramref name="onlyConstrained"/> — только закреплённые узлы источника (опоры, маски узлов, линейные связи).
    /// </summary>
    public static FemDisplacementTable Read(DatabaseService db, FemDisplacementSourceOption source, FemDisplacementSourceCase c,
        bool onlyConstrained)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(c);
        var notes = new List<string>();
        var nodes = new Dictionary<int, FemMeshNode>();
        foreach (var n in db.GetFemMeshNodes(source.SchemaId))
            if (int.TryParse(n.NodeTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) nodes.TryAdd(id, n);
        var constrained = onlyConstrained ? FemFieldService.ConstrainedNodes(db, source.SchemaId) : null;
        bool Wanted(int id) => constrained == null || constrained.ContainsKey(id.ToString(CultureInfo.InvariantCulture));

        var points = new List<FieldPoint>();
        void Add(int id, ReadOnlySpan<double> d)
        {
            if (!Wanted(id) || !nodes.TryGetValue(id, out var n)) return;
            var v = d.ToArray();
            if (v.Any(double.IsNaN)) return;
            points.Add(new FieldPoint(new FieldVec3(n.X, n.Y, n.Z), v));
        }
        if (source.Kind != FemDisplacementSourceOption.KindCsfea)
        {
            if (Snapshot(db, source, notes)?.Loads.FirstOrDefault(l => l.Num == c.LoadNum) is { } load)
                for (int i = 0; i < load.NodeNums.Length; i++)
                    Add(load.NodeNums[i], load.Displacements.AsSpan(i * ImportedResultLoad.NodeComponents, 6));
        }
        else if (Summary(db, source, notes) is { } s && db.GetFemResultStep(s.ResultId, c.StepN) is { } data)
        {
            RcSecantStepFields? fields = null;
            try { fields = FemCsfeaStepFieldsCodec.Unpack(data); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { notes.Add($"Поля шага «{c.Label}» не читаются."); }
            if (fields != null)
                for (int i = 0; i < fields.NodeIds.Length; i++)
                {
                    int o = i * RcSecantStepFields.NodeComponents;
                    if (o + 6 <= fields.Displacements.Length) Add(fields.NodeIds[i], fields.Displacements.AsSpan(o, 6));
                }
        }
        if (points.Count == 0) notes.Add(onlyConstrained
            ? "В источнике нет закреплённых узлов с перемещениями — снимите флажок «только опорные узлы»."
            : "В источнике нет узлов с перемещениями.");
        string origin = $"результат: {source.Label}, {c.Label}";
        return new FemDisplacementTable(points, origin, notes);
    }

    sealed record CsfeaSummary(FemAnalysis Analysis, int ResultId, FemCsfeaResultSummary Summary);

    static CsfeaSummary? Summary(DatabaseService db, FemDisplacementSourceOption source, List<string> warnings)
    {
        if (source.AnalysisId is not int id || db.GetFemAnalysis(id) is not { } a || a.SchemaId != source.SchemaId
            || a.ResultId is not int resultId || db.GetCalcResultById(resultId) is not { } result
            || FemCsfeaResultSummary.Parse(result.DataJson) is not { } summary)
        {
            warnings.Add("Результат расчёта не найден — пересчитайте постановку.");
            return null;
        }
        return new CsfeaSummary(a, resultId, summary);
    }

    static ImportedResultSnapshot? Snapshot(DatabaseService db, FemDisplacementSourceOption source, List<string> warnings)
    {
        if (db.GetFemSchemaSourceFile(source.SchemaId, StoreyFragmentMaskService.SnapshotFileKind(source.Kind)) is not { } file)
        {
            warnings.Add("Снимок результатов программы не найден.");
            return null;
        }
        try { return ImportedResultSnapshotCodec.Decode(file.Data); }
        catch (InvalidDataException ex)
        {
            warnings.Add($"Снимок результатов не читается: {ex.Message}");
            return null;
        }
    }
}
