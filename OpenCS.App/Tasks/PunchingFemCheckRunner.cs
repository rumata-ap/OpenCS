using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CScore;
using CScore.Fem;
using CScore.Fem.Fragment.Masks;
using CScore.Sp63Punching;
using CScore.Sp63Punching.Fem;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>Строка результата проверки продавливания по МКЭ: узел × ключ усилий.</summary>
public sealed record PunchingFemRow
{
    public string Key { get; init; } = "";
    public double F { get; init; }
    public double Mx { get; init; }
    public double My { get; init; }
    /// <summary>"from_below" | "from_above".</summary>
    public string Side { get; init; } = "from_below";
    /// <summary>"column" | "contour".</summary>
    public string Method { get; init; } = "column";
    public double? ColumnAction { get; init; }
    public double? BaseLoad { get; init; }
    public double? ContourForce { get; init; }
    /// <summary>Капитель: сила проверки за капителью, кН (модуль); null — капители нет.</summary>
    public double? FCapital { get; init; }
    /// <summary>Капитель: нагрузка в основании пирамиды за капителью, кН (+ вверх).</summary>
    public double? BaseLoadCapital { get; init; }
    /// <summary>Капитель: сила по разрезу основания пирамиды за капителью, кН.</summary>
    public double? ContourForceCapital { get; init; }
    /// <summary>Узел стены: сила на гранях основания поперёк стены, кН (в силу продавливания не входит).</summary>
    public double? WallExcluded { get; init; }
    public double Ratio { get; init; }
    public double RatioConcrete { get; init; }
    public double RatioMaxSw { get; init; }
    /// <summary>"concrete" | "reinforcement" | "not_ensured" | "error".</summary>
    public string Status { get; init; } = "concrete";
    public bool Passed { get; init; }
    /// <summary>Определяющий вариант контура (id ядра).</summary>
    public string Governing { get; init; } = "";
    public string? Error { get; init; }
    /// <summary>Пилон из пластин: сила по разрезу у торца −x, +x и в середине, кН.</summary>
    public double? PylonMinus { get; init; }
    public double? PylonPlus { get; init; }
    public double? PylonMiddle { get; init; }
    /// <summary>Пилон из пластин: наибольший Кисп торцов (П-контур с силой торца).</summary>
    public double? PylonEndRatio { get; init; }
}

/// <summary>Узел результата: геометрия, статус, огибающая по ключам и строки.</summary>
public sealed record PunchingFemJointResult
{
    public string Node { get; init; } = "";
    /// <summary>Вид узла: "bar" | "pylon_shells" | "wall_end" | "wall_corner" | "pile" (свая-стержень или свая-точка).</summary>
    public string Kind { get; init; } = "bar";
    public int Slab { get; init; }
    /// <summary>Центр грузовой площади в общих осях, м.</summary>
    public double[] Origin { get; init; } = [];
    /// <summary>Ось x узла в общих осях.</summary>
    public double[] AxisX { get; init; } = [];
    public string Section { get; init; } = "";
    public string SlabSection { get; init; } = "";
    public double H { get; init; }
    public double H0 { get; init; }
    public int Edges { get; init; }
    public int Holes { get; init; }
    public List<string> Bars { get; init; } = [];
    /// <summary>"concrete" | "reinforcement" | "not_ensured" | "no_check".</summary>
    public string Status { get; init; } = "no_check";
    public bool Passed { get; init; }
    public double Ratio { get; init; }
    public string GoverningKey { get; init; } = "";
    public string? NoCheck { get; init; }
    public string? NoCheckText { get; init; }
    public List<PunchingWarningJson> Warnings { get; init; } = [];
    /// <summary>Контур грузовой площади в плане (общие X, Y), м.</summary>
    public List<double[]> Area { get; init; } = [];
    /// <summary>Контур капители в плане (общие X, Y), м; пусто — капители нет.</summary>
    public List<double[]> Capital { get; init; } = [];
    /// <summary>Высота капители hc, м; 0 — нет.</summary>
    public double CapitalHc { get; init; }
    /// <summary>Параметры одиночной задачи по определяющему ключу (без него — с нулевыми усилиями).</summary>
    public string ParamsJson { get; init; } = "";
    public List<PunchingFemRow> Rows { get; init; } = [];
    /// <summary>Подбор поперечной арматуры по ключу с наибольшим требованием: состояние (by_calculation … layout_ineffective); null — бетона хватает.</summary>
    public string? DesignState { get; init; }
    /// <summary>Ключ, по которому определено требование.</summary>
    public string? DesignKey { get; init; }
    /// <summary>Требуемое qsw равномерной раскладки, кН/м.</summary>
    public double? QswReq { get; init; }
    /// <summary>Требуемое qsw креста по рис. 8.11г: x — лучи вдоль Y, y — лучи вдоль X, кН/м.</summary>
    public double? QswXReq { get; init; }
    public double? QswYReq { get; init; }
    /// <summary>Rsw пересчёта требуемого qsw в Asw/sw, см²/м, кПа; null — результат записан до пересчёта.</summary>
    public double? RswConv { get; init; }
    /// <summary>Обозначение Rsw пересчёта: материал проекта или класс по умолчанию; пусто — ручное Rsw.</summary>
    public string? RswConvLabel { get; init; }
    /// <summary>Источник Rsw пересчёта: material | manual | default.</summary>
    public string? RswConvSrc { get; init; }
    /// <summary>Наименьший подходящий диаметр при заданных рядах, м.</summary>
    public double? BarDiameter { get; init; }
    /// <summary>Заданной арматуры достаточно.</summary>
    public bool? DesignSufficient { get; init; }
    /// <summary>Результат ЛИРЫ по этому узлу из приложенного к схеме *.asp; null — файла нет или узел ЛИРА не считала.</summary>
    public PunchingFemLiraJson? Lira { get; init; }
    /// <summary>Основной контур на h0/2 — контур ЛИРЫ (а не OpenCS).</summary>
    public bool LiraContour { get; init; }
    /// <summary>При контуре ЛИРЫ — справочно u определяющего основного контура OpenCS, м.</summary>
    public double? UOpenCs { get; init; }
}

/// <summary>Узел продавливания ЛИРЫ (таблица 47) для сверки: результат и расчётный контур.</summary>
public sealed record PunchingFemLiraJson
{
    /// <summary>Номер записи в таблице ЛИРЫ.</summary>
    public int Index { get; init; }
    /// <summary>Требуемая Asw, см²; 0 — не требуется.</summary>
    public double Asw { get; init; }
    public double Ksw { get; init; }
    /// <summary>Код сообщения ЛИРЫ; 0 — проверка выполнена.</summary>
    public int ErrorCode { get; init; }
    public string? ErrorText { get; init; }
    public string RebarClass { get; init; } = "";
    public string ConcreteClass { get; init; } = "";
    /// <summary>Периметр контура U, м.</summary>
    public double Perimeter { get; init; }
    /// <summary>Отрезки контура в общих осях: [x1, y1, z1, x2, y2, z2], м.</summary>
    public List<double[]> Contour { get; init; } = [];

    public static PunchingFemLiraJson From(CScore.Import.LiraAspPunching p) => new()
    {
        Index = p.Index, Asw = p.Asw, Ksw = p.Ksw, ErrorCode = p.ErrorCode, ErrorText = p.ErrorText,
        RebarClass = p.RebarClass, ConcreteClass = p.ConcreteClass, Perimeter = p.Perimeter,
        Contour = p.Contour.Select(s => new[] { s.X1, s.Y1, s.Z1, s.X2, s.Y2, s.Z2 }).ToList(),
    };
}

/// <summary>Предупреждение в JSON результата.</summary>
public sealed record PunchingWarningJson(string Code, string Text);

/// <summary>Плита для плана перекрытия: петли свободных рёбер в плане (общие X, Y), м; первая — наибольшая.</summary>
public sealed record PunchingFemSlabOutline
{
    public int Index { get; init; }
    public double Z { get; init; }
    public List<List<double[]>> Loops { get; init; } = [];
}

/// <summary>Стена у плиты для плана перекрытия: ось примыкания в плане (общие X, Y), м, толщина, м, отметка плиты, м.</summary>
public sealed record PunchingFemWallOutline
{
    public int Slab { get; init; }
    public double Z { get; init; }
    public double[] A { get; init; } = [];
    public double[] B { get; init; } = [];
    public double T { get; init; }
}

/// <summary>Сводка результата проверки продавливания по МКЭ (<see cref="CalcResult.DataJson"/>).</summary>
public sealed record PunchingFemCheckData
{
    public string NormCode { get; init; } = PunchingFemCheckParams.NormCode;
    public string Schema { get; init; } = "";
    public string Source { get; init; } = "";
    public string SourceKind { get; init; } = "";
    /// <summary>Постановка-источник (CSfea) и её результат, по которым посчитана проверка; null — снимок импорта или
    /// результат до 27.11.2026 (без полей).</summary>
    public int? SourceAnalysisId { get; init; }
    public int? SourceResultId { get; init; }
    public bool Passed { get; init; }
    public double Ratio { get; init; }
    /// <summary>Наибольший Кисп под общим именем (его читает консоль: <c>run checks</c>).</summary>
    public double Utilization => Ratio;
    public int TotalJoints { get; init; }
    public int PassedJoints { get; init; }
    public int FailedJoints { get; init; }
    public int NoCheckJoints { get; init; }
    public int Keys { get; init; }
    public string? Error { get; init; }
    public List<PunchingWarningJson> Warnings { get; init; } = [];
    public List<PunchingFemJointResult> Joints { get; init; } = [];
    /// <summary>Плиты с узлами — для плана перекрытия.</summary>
    public List<PunchingFemSlabOutline> Slabs { get; init; } = [];
    /// <summary>Стены у плит с узлами — линией по всей длине на плане (старые результаты — без них).</summary>
    public List<PunchingFemWallOutline> Walls { get; init; } = [];
    /// <summary>Имя *.asp ЛИРЫ, по которому сверены узлы; null — файл не приложен.</summary>
    public string? LiraAspFile { get; init; }
    /// <summary>Определяющий узел (наибольший Кисп).</summary>
    public string? GoverningNode { get; init; }
    /// <summary>DataJson одиночной задачи по определяющей строке определяющего узла (с ходом вычислений) — для отчёта.</summary>
    public string? GoverningDetail { get; init; }

    static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Opts);

    public static PunchingFemCheckData? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PunchingFemCheckData>(json, Opts); }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Проверка продавливания по МКЭ-схеме (<c>punching_check</c>, спека 2026-11-15, срез 3): узлы схемы → усилия по
/// ключам источника → одиночная задача по каждому узлу и ключу → огибающая по узлам. Узел, который не проверяется,
/// входит в результат со статусом «нет проверки» и причиной. Читает БД — вызывать в потоке, где можно читать БД.
/// </summary>
public static class PunchingFemCheckRunner
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Допуск невязки способов: доля |F| и абсолютный, кН.</summary>
    const double MismatchShare = 0.01, MismatchAbs = 0.5;
    /// <summary>Допуск самопроверки ΔM торца: доля от ΔM (не меньше этой же доли от Σ|m| по контуру).</summary>
    const double DeltaMShare = 0.10;

    public static CalcResult Run(DatabaseService db, FemCheck check, IProgress<double>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(check);
        string created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var p = PunchingFemCheckParams.Parse(check.ParamsJson);
        var data = Compute(db, check.SchemaId, p, CalcTypeOf(check), progress, token);
        return new CalcResult
        {
            TaskId = 0, TaskKind = PunchingFemCheckParams.NormCode, TaskTag = check.DisplayTag, Created = created,
            Status = data.Error != null ? "error" : data.Passed ? "ok" : "not_passed",
            DataJson = data.ToJson(),
        };
    }

    /// <summary>Тип расчёта (ПС1 по умолчанию; переопределение проверки — если задано).</summary>
    static CalcType CalcTypeOf(FemCheck check) =>
        check.CalcTypeOverride is { } s && Enum.TryParse<CalcType>(s, out var t) ? t : CalcType.C;

    /// <summary>Расчёт проверки: сводка с узлами и строками.</summary>
    public static PunchingFemCheckData Compute(DatabaseService db, int schemaId, PunchingFemCheckParams p, CalcType calcType,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        var schema = db.FemSchemas.FirstOrDefault(s => s.Id == schemaId);
        if (schema == null) return new PunchingFemCheckData { Error = "Схема проверки не найдена." };
        string swClass = db.LoadCalcSettings().PunchingSwClass;
        var warnings = new List<PunchingWarningJson>();
        var diag = new List<FemValidationDiagnostic>();

        PunchingFemSource? source = null;
        if (p.IsCsfea)
        {
            if (!int.TryParse(p.SourceRef, NumberStyles.Integer, CultureInfo.InvariantCulture, out int analysisId))
                return new PunchingFemCheckData { Schema = schema.Tag, Error = "Не выбрана постановка расчёта CSfea — источник усилий." };
            source = PunchingFemService.OpenCsfea(db, schema, analysisId, diag);
        }
        else if (p.SourceKind is FragmentMaskSet.SourceLira or FragmentMaskSet.SourceScad)
            source = PunchingFemService.OpenImported(db, schema, p.SourceKind, diag);
        else
            diag.Add(new("punching_fem_source_unsupported", $"Источник усилий «{p.SourceKind}» не поддерживается.", true));
        foreach (var d in diag.Where(d => !d.IsError)) warnings.Add(new(d.Code, d.Message));
        if (source == null)
            return new PunchingFemCheckData
            {
                Schema = schema.Tag, Warnings = warnings,
                Error = diag.FirstOrDefault(d => d.IsError)?.Message ?? "Источник усилий не открыт.",
            };
        if (source.Nodal == null && p.MainMethod != PunchingFemForceMethod.Column)
            warnings.Add(new("punching_fem_nodal_unavailable",
                $"Сила по разрезу основания пирамиды недоступна ({source.NodalUnavailable}) — продавливающая сила по стержням колонн."));

        var schemaData = PunchingFemService.Load(db, schema, p.FinderOptions);
        var materials = db.Materials.ToList();
        var excluded = p.Overrides.Where(o => o.Excluded).Select(o => o.Node).ToHashSet(StringComparer.Ordinal);
        var joints = schemaData.Joints.Where(j => !excluded.Contains(j.NodeTag)).ToList();

        // ЛИРА (*.asp схемы): сверка результата и, в режиме «контур ЛИРЫ», основной контур узла.
        string? aspName = null;
        var liraByNode = new Dictionary<string, CScore.Import.LiraAspPunching>(StringComparer.Ordinal);
        if (PunchingFemService.LoadLiraAsp(db, schemaId) is { } asp)
        {
            aspName = asp.FileName;
            if (asp.Error != null)
                warnings.Add(new("punching_fem_lira_asp_error", $"Подбор ЛИРЫ {asp.FileName} не прочитан: {asp.Error}"));
            else if (asp.File is { Punching.Count: > 0 } file)
            {
                var match = PunchingFemService.MatchLira(file, schemaData.Joints);
                foreach (var (node, rec) in match.ByNode) liraByNode[node] = rec;
                if (match.Unmatched.Count > 0)
                    warnings.Add(new("punching_fem_lira_unmatched", string.Create(CultureInfo.GetCultureInfo("ru-RU"),
                        $"Узлов продавливания ЛИРЫ ({asp.FileName}) без пары среди найденных узлов схемы: {match.Unmatched.Count} " +
                        $"({string.Join(", ", match.Unmatched.Take(12).Select(r => r.Node is int n ? $"узел {n}" : $"запись {r.Index}"))}" +
                        $"{(match.Unmatched.Count > 12 ? ", …" : "")}).")));
            }
        }
        if (aspName == null && (p.LiraContour || p.Overrides.Any(o => o.Contour == "lira")))
            warnings.Add(new("punching_fem_lira_contour_no_asp",
                "Задан основной контур по ЛИРЕ, но подбор ЛИРЫ (*.asp) к схеме не приложен — контуры OpenCS."));

        var results = new List<PunchingFemJointResult>();
        for (int i = 0; i < joints.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var lira = liraByNode.GetValueOrDefault(joints[i].NodeTag);
            var jr = Joint(schemaData, source, joints[i], p, materials, calcType, swClass, lira);
            results.Add(lira != null ? jr with { Lira = PunchingFemLiraJson.From(lira) } : jr);
            progress?.Report((i + 1.0) / Math.Max(1, joints.Count));
        }
        if (joints.Count == 0)
            warnings.Add(new("punching_fem_no_joints",
                "В схеме не найдено узлов «колонна — плита»: стержень под углом к горизонтальной плите с концом в её узле или в теле АЖТ."));

        int failed = results.Count(r => r.Status != "no_check" && !r.Passed);
        int noCheck = results.Count(r => r.Status == "no_check");
        var govJoint = results.Where(r => r.Status != "no_check" && r.Rows.Count > 0).MaxBy(r => r.Ratio);
        string? detail = null;
        if (govJoint != null && RowParams(govJoint, govJoint.Rows.First(r => r.Key == govJoint.GoverningKey)) is { } gp)
        {
            var st = PunchingRunner.ResolveStrengths(gp, materials, calcType, out var me, swClass);
            if (me.Count == 0 && gp.Validate().Count == 0)
            {
                var input = gp.ToInput(st.Rbt, st.Rsw);
                var task = new CalcTask { Kind = PunchingRunner.Kind, CalcType = calcType, Tag = $"{schema.Tag}, узел {govJoint.Node}, {govJoint.GoverningKey}" };
                detail = PunchingRunner.Serialize(task, gp, st, input, PunchingChecker.Check(input));
            }
        }
        return new PunchingFemCheckData
        {
            GoverningNode = govJoint?.Node, GoverningDetail = detail,
            Schema = schema.Tag, Source = source.Label, SourceKind = source.Kind,
            SourceAnalysisId = source.AnalysisId, SourceResultId = source.AnalysisResultId,
            Passed = results.Count > 0 && failed == 0 && noCheck == 0,
            Ratio = results.Where(r => r.Status != "no_check").Select(r => r.Ratio).DefaultIfEmpty(0).Max(),
            TotalJoints = results.Count, PassedJoints = results.Count(r => r.Passed), FailedJoints = failed, NoCheckJoints = noCheck,
            Keys = source.Keys.Count, Warnings = warnings, Joints = results, LiraAspFile = aspName,
            Slabs = Outlines(schemaData, results.Select(r => r.Slab).ToHashSet()),
            Walls = schemaData.Walls.Where(w => results.Any(r => r.Slab == w.SlabIndex))
                .Select(w => new PunchingFemWallOutline
                {
                    Slab = w.SlabIndex, Z = schemaData.Slabs[w.SlabIndex].Point.Z, A = [w.A.X, w.A.Y], B = [w.B.X, w.B.Y], T = w.T,
                }).ToList(),
        };
    }

    /// <summary>Петли плит с узлами в плане; почти коллинеарные вершины (отклонение до 0,5°) выбрасываются.</summary>
    static List<PunchingFemSlabOutline> Outlines(PunchingFemSchemaData data, IReadOnlySet<int> slabs)
    {
        var list = new List<PunchingFemSlabOutline>();
        foreach (var s in data.Slabs.Where(s => slabs.Contains(s.Index)))
        {
            var loops = new List<List<double[]>>();
            foreach (var loop in s.Loops)
            {
                var pts = loop.Where(data.Model.Nodes.ContainsKey).Select(t => data.Model.Nodes[t]).Select(n => new[] { n.X, n.Y }).ToList();
                var kept = new List<double[]>();
                for (int i = 0; i < pts.Count; i++)
                {
                    var a = pts[(i - 1 + pts.Count) % pts.Count];
                    var b = pts[i];
                    var c = pts[(i + 1) % pts.Count];
                    double ux = b[0] - a[0], uy = b[1] - a[1], vx = c[0] - b[0], vy = c[1] - b[1];
                    double lu = Math.Sqrt(ux * ux + uy * uy), lv = Math.Sqrt(vx * vx + vy * vy);
                    if (lu < 1e-9 || lv < 1e-9) continue;
                    if (Math.Abs(ux * vy - uy * vx) / (lu * lv) > Math.Sin(0.5 * Math.PI / 180) || (ux * vx + uy * vy) < 0) kept.Add(b);
                }
                if (kept.Count >= 3) loops.Add(kept);
            }
            loops = loops.OrderByDescending(l => Math.Abs(Area(l))).ToList();
            list.Add(new PunchingFemSlabOutline { Index = s.Index, Z = s.Point.Z, Loops = loops });
        }
        return list;
    }

    static double Area(List<double[]> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++)
        {
            var q = p[(i + 1) % p.Count];
            a += p[i][0] * q[1] - q[0] * p[i][1];
        }
        return a / 2;
    }

    /// <summary>Имя контура ЛИРЫ в задаче узла (контур пользователя).</summary>
    public const string LiraContourName = "ЛИРА";

    /// <summary>
    /// Основной контур узла по ЛИРЕ: отрезки *.asp в осях узла — контур пользователя «ЛИРА»; null с предупреждением —
    /// узел стены, ЛИРА узел не считала или отрезки не сцепляются (тогда контур OpenCS).
    /// </summary>
    public static (PunchingCustomContourParams? Contour, PunchingWarningJson? Warning) LiraMainContour(PunchingFemJoint joint,
        CScore.Import.LiraAspPunching? lira)
    {
        if (joint.IsWall)
            return (null, new("punching_fem_lira_contour_wall", "Узел стены: контур ЛИРЫ не применяется — контуры по СП 430."));
        if (lira == null)
            return (null, new("punching_fem_lira_contour_missing", "ЛИРА этот узел не считала (нет записи в *.asp) — контур OpenCS."));
        if (PunchingFemLiraContour.ToLocal(joint, lira.Contour) is not var (pts, inactive))
            return (null, new("punching_fem_lira_contour_broken", "Отрезки контура ЛИРЫ не сцепляются в один контур — контур OpenCS."));
        return (new PunchingCustomContourParams
        {
            Name = LiraContourName, Points = pts.Select(q => new[] { q.X, q.Y }).ToList(), InactiveEdges = [.. inactive],
        }, null);
    }

    /// <summary>Задача узла с контуром ЛИРЫ вместо основного контура OpenCS на h0/2.</summary>
    public static PunchingTaskParams WithLiraContour(PunchingTaskParams tp, PunchingCustomContourParams contour) =>
        tp with { CustomContours = [contour], Options = tp.Options with { CustomReplacesMain = true } };

    static PunchingFemJointResult Joint(PunchingFemSchemaData data, PunchingFemSource source, PunchingFemJoint joint,
        PunchingFemCheckParams p, IReadOnlyList<Material> materials, CalcType calcType, string? swClass,
        CScore.Import.LiraAspPunching? lira = null)
    {
        var warnings = joint.Warnings.Select(w => new PunchingWarningJson(w.Code, w.Text)).ToList();
        // Основной контур по ЛИРЕ: её отрезки в осях узла — контур пользователя вместо контуров OpenCS на h0/2.
        PunchingCustomContourParams? liraContour = null;
        if (p.UsesLiraContour(joint.NodeTag) && joint.NoCheck == null)
        {
            (liraContour, var liraWarning) = LiraMainContour(joint, lira);
            if (liraWarning != null) warnings.Add(liraWarning);
        }
        var baseResult = new PunchingFemJointResult
        {
            Node = joint.NodeTag, Slab = joint.SlabIndex,
            Kind = joint.Kind switch
            {
                PunchingFemJointKind.PylonShells => "pylon_shells",
                PunchingFemJointKind.WallEnd => "wall_end",
                PunchingFemJointKind.WallCorner => "wall_corner",
                PunchingFemJointKind.Pile => "pile",
                _ => "bar",
            },
            Origin = [joint.Origin.X, joint.Origin.Y, joint.Origin.Z], AxisX = [joint.AxisX.X, joint.AxisX.Y, joint.AxisX.Z],
            Section = joint.SectionLabel, SlabSection = joint.SlabLabel, H = joint.H, H0 = joint.H0,
            Edges = joint.Edges.Count, Holes = joint.Holes.Count, Bars = joint.Bars.Select(b => b.ElemTag).ToList(),
            Warnings = warnings,
            // Кусок стены у угла — Г-образный: точки многоугольника как есть, без выпуклой оболочки.
            Area = joint.Area == null ? [] : (joint.IsWall && joint.Area is PunchingLoadArea.Polygon wallArea
                    ? wallArea.Points.ToList() : PunchingContourBuilder.AreaPolygon(joint.Area))
                .Where((_, i) => joint.Area is not (PunchingLoadArea.Circle or PunchingLoadArea.Ring) || i % 20 == 0)
                .Select(q => joint.ToGlobal(q)).Select(g => new[] { g.X, g.Y }).ToList(),
        };
        // Капитель узла (по схеме или из переопределения) — для плана перекрытия.
        if (!joint.IsWall && joint.Area != null
            && PunchingFemService.CapitalParams(joint, p.Overrides.FirstOrDefault(x => x.Node == joint.NodeTag)) is { Enabled: true } capP
            && capP.ToCore(PunchingFemService.AreaParams(joint.Area).Shape) is { } capCore)
        {
            var probe = new PunchingInput(joint.Area, 1, 1, new PunchingForces(0, 0, 0), Capital: capCore);
            baseResult = baseResult with
            {
                Capital = PunchingCapitalCheck.CapitalPolygon(probe)
                    .Where((_, i) => capCore.Area is not PunchingLoadArea.Circle || i % 20 == 0)
                    .Select(q => joint.ToGlobal(q)).Select(g => new[] { g.X, g.Y }).ToList(),
                CapitalHc = capCore.Hc,
            };
        }
        if (joint.NoCheck != null)
            return baseResult with
            {
                Status = "no_check", NoCheck = joint.NoCheck,
                NoCheckText = joint.NoCheck == PunchingFemNoCheck.AreaUnknown && !source.Kind.StartsWith("csfea", StringComparison.Ordinal)
                    ? joint.NoCheckText + " Назначьте стержням сечения (у импорта — «Создать сечения стержней» по жёсткостям)."
                    : joint.NoCheckText,
            };

        var forces = PunchingFemService.Evaluate(data, source, joint, p.MainMethod,
            PunchingFemService.EffectiveCapital(joint, p.Overrides.FirstOrDefault(x => x.Node == joint.NodeTag)));
        if (joint.IsWall && source.Nodal == null && source.ShellCut)
            warnings.Add(new("punching_fem_wall_shell_cut",
                "Узел стены: сила — по интегралу поперечных сил пластин по контуру, ΔM — по моментам пластин (импорт, справочно; поперечные силы программ и CSfea расходятся до четверти)."));
        if (forces.CutFailure != null && source.Nodal != null)
            warnings.Add(new("punching_fem_cut_failed", $"Разрез основания пирамиды не удался ({forces.CutFailure}) — сила по стержням колонн."));
        if (forces.ByKey.Count == 0)
            return baseResult with
            {
                Status = "no_check", NoCheck = joint.IsWall ? PunchingFemNoCheck.WallNoCut : PunchingFemNoCheck.NoForces,
                NoCheckText = joint.IsWall
                    ? $"Нет силы по разрезу плиты у стены в результате «{source.Label}» ({forces.Missing ?? forces.CutFailure ?? "нет ключей"})."
                    : $"Нет усилий колонн узла в результате «{source.Label}» ({forces.Missing ?? "нет ключей"}).",
            };

        var rows = new List<PunchingFemRow>();
        PunchingGeometryCache? geometry = null;
        PunchingStrengths? strengths = null;
        PunchingTaskParams? governingParams = null;
        double worst = double.NegativeInfinity;
        double mismatchWorst = 0;
        string mismatchKey = "";
        (double Plate, double Nodal, string Key)? dmWorst = null;
        double dmWorstExcess = 0;
        bool baseUnknown = false;
        PunchingDesignResult? design = null;
        string? designKey = null;
        foreach (var (key, label) in source.Keys)
        {
            if (!forces.ByKey.TryGetValue(key, out var f)) continue;
            if (f.BaseLoad == null) baseUnknown = true;
            // Узел стены: самопроверка равновесия разреза — действие стены в основании = сила по контуру + грани поперёк стены.
            if (joint.IsWall && f.ColumnForce is double wf && f.ContourForce is double wc && f.WallExcluded is double wx
                && Math.Abs(wf - wc - wx) > MismatchShare * Math.Abs(wf) + MismatchAbs && Math.Abs(wf - wc - wx) > mismatchWorst)
            {
                mismatchWorst = Math.Abs(wf - wc - wx);
                mismatchKey = label;
            }
            // Торец стены: ΔM по пластинам в центрах КЭ против узловых сил на П-контуре h0/2 (10 % по спеке среза 5).
            if (f.WallDeltaMCheck is var (dmPlate, dmNodal, dmScale))
            {
                double tol = DeltaMShare * Math.Max(Math.Max(Math.Abs(dmPlate), Math.Abs(dmNodal)), DeltaMShare * dmScale) + MismatchAbs;
                double excess = Math.Abs(dmPlate - dmNodal) - tol;
                if (excess > 0 && excess > dmWorstExcess)
                {
                    dmWorstExcess = excess;
                    dmWorst = (dmPlate, dmNodal, label);
                }
            }
            if (!joint.IsWall && !joint.Ribs && f.Mismatch is double mm && Math.Abs(mm) > MismatchShare * Math.Abs(f.F) + MismatchAbs && Math.Abs(mm) > mismatchWorst)
            {
                mismatchWorst = Math.Abs(mm);
                mismatchKey = label;
            }
            var tp = PunchingFemService.TaskParams(joint, f, p, data.Schema.Tag, label);
            if (liraContour != null)
                tp = WithLiraContour(tp, liraContour);
            var row = new PunchingFemRow
            {
                Key = label, F = tp.Forces.F, Mx = tp.Forces.Mx, My = tp.Forces.My, Side = tp.Forces.LoadSide,
                Method = f.Method == PunchingFemForceMethod.Contour ? "contour" : "column",
                ColumnAction = f.ColumnAction, BaseLoad = f.BaseLoad, ContourForce = f.ContourForce, WallExcluded = f.WallExcluded,
                FCapital = tp.Forces.FCapital, BaseLoadCapital = f.BaseLoadCapital, ContourForceCapital = f.ContourForceCapital,
            };
            var errors = tp.Validate();
            if (errors.Count == 0 && strengths == null)
            {
                strengths = PunchingRunner.ResolveStrengths(tp, materials, calcType, out var materialErrors, swClass);
                if (materialErrors.Count > 0) { errors.AddRange(materialErrors); strengths = null; }
                else foreach (var w in strengths.Warnings) warnings.Add(new("material", w));
            }
            if (errors.Count > 0 || strengths == null)
            {
                string text = string.Join("; ", errors.Select(c => Loc.S("PunchingErr_" + c, c)));
                return baseResult with
                {
                    Status = "no_check", NoCheck = "input_invalid",
                    NoCheckText = $"Исходные данные узла не годятся для расчёта: {text}.", ParamsJson = tp.ToJson(),
                };
            }
            var input = tp.ToInput(strengths.Rbt, strengths.Rsw);
            geometry ??= PunchingGeometryCache.Prepare(input);
            var r = PunchingChecker.Check(input, includeTrace: false, geometry);
            if (r.UtilizationConcreteOnly > 1.0)
            {
                // Подбор qsw узла — по ключу с наибольшим требованием (без ширины зоны: её даёт окно задачи по строке).
                var d = PunchingDesign.Solve(input, includeZone: false, geometry);
                if (design == null || d.Lambda > design.Lambda) { design = d; designKey = label; }
            }
            row = row with
            {
                Ratio = r.Utilization, RatioConcrete = r.UtilizationConcreteOnly, RatioMaxSw = r.UtilizationMaxReinforcement,
                Status = StatusCode(r.Status), Passed = r.Passed, Governing = r.Governing?.Variant.Id ?? "",
            };
            if (f.PylonParts is var (pm, pp, pmid) && joint.Area is PunchingLoadArea.Rectangle pr)
            {
                // Торцы пилона из пластин: каждый — свой П-контур с силой торца по разрезу (М = 0), определяет худший.
                row = row with { PylonMinus = pm, PylonPlus = pp, PylonMiddle = pmid };
                double side = tp.Forces.LoadSide == "from_above" ? -1 : 1;
                foreach (var (signed, sign, id) in new[] { (pm, -1, "pylon_end_minus"), (pp, 1, "pylon_end_plus") })
                {
                    double fe = side * signed;
                    if (!(fe > 0)) continue;
                    var ep = tp with
                    {
                        Forces = tp.Forces with { F = fe, Mx = 0, My = 0 },
                        CustomContours = [EndContour(pr, input.H0, sign, id)],
                    };
                    var er = PunchingChecker.Check(ep.ToInput(strengths.Rbt, strengths.Rsw), includeTrace: false);
                    if (er.Variants.FirstOrDefault(v => v.Variant.Kind == PunchingVariantKind.Custom) is not { } ev) continue;
                    row = row with { PylonEndRatio = Math.Max(row.PylonEndRatio ?? 0, ev.Utilization) };
                    if (ev.Utilization > row.Ratio)
                        row = row with
                        {
                            Ratio = ev.Utilization, Governing = id, Passed = row.Passed && ev.Passed,
                            Status = StatusCode(ev.UtilizationConcreteOnly <= 1 ? PunchingStatus.ConcreteSufficient
                                : ev.UtilizationMaxReinforcement <= 1 ? PunchingStatus.ReinforcementRequired : PunchingStatus.NotEnsured),
                        };
                    else if (!ev.Passed) row = row with { Passed = false };
                }
            }
            rows.Add(row);
            if (r.Utilization > worst || governingParams == null)
            {
                worst = r.Utilization;
                governingParams = tp;
            }
        }
        if (baseUnknown)
            warnings.Add(new("punching_fem_base_load_unknown", "Нагрузки схемы в основании пирамиды неизвестны — сила по стержням без вычета (в запас)."));
        if (dmWorst is var (wp, wn, wk))
            warnings.Add(new("punching_fem_wall_dm_mismatch", string.Create(Ru,
                $"ΔM торца по моментам пластин в центрах КЭ и по узловым силам на П-контуре h0/2 расходятся: {wp:0.##} против {wn:0.##} кН·м («{wk}»). Сетка у торца груба для ΔM — сгустите её у стены или проверьте ΔM вручную.")));
        if (mismatchWorst > 0 && joint.IsWall)
            warnings.Add(new("punching_fem_wall_mismatch", string.Create(Ru,
                $"Равновесие разреза у стены не сходится до {mismatchWorst:0.##} кН («{mismatchKey}»): действие стены в основании не равно силе по контуру и граням поперёк стены — проверьте связи и опоры у узла.")));
        else if (mismatchWorst > 0)
            warnings.Add(new("punching_fem_mismatch", string.Create(Ru,
                $"Сила по стержням колонн и по разрезу основания расходятся до {mismatchWorst:0.##} кН («{mismatchKey}»): проверьте связи и опоры у узла.")));

        var gov = rows.MaxBy(r => r.Ratio)!;
        var status = rows.Select(r => r.Status).OrderByDescending(Rank).First();

        // Справочно при контуре ЛИРЫ: u определяющего основного контура OpenCS при тех же усилиях.
        double? uOpenCs = null;
        if (liraContour != null && strengths != null)
        {
            var plain = governingParams! with { CustomContours = [], Options = governingParams.Options with { CustomReplacesMain = false } };
            uOpenCs = PunchingChecker.Check(plain.ToInput(strengths.Rbt, strengths.Rsw), includeTrace: false).Variants
                .Where(v => v.Variant.Zone == PunchingZone.Main && v.Variant.Kind != PunchingVariantKind.PylonReduced)
                .MaxBy(v => v.Utilization)?.Geometry.U;
        }
        return baseResult with
        {
            LiraContour = liraContour != null, UOpenCs = uOpenCs,
            Status = status, Passed = rows.All(r => r.Passed), Ratio = gov.Ratio, GoverningKey = gov.Key,
            DesignState = design == null ? null : design.State switch
            {
                PunchingDesignState.ByCalculation => "by_calculation",
                PunchingDesignState.ByThreshold => "by_threshold",
                PunchingDesignState.NotEnsured => "not_ensured",
                PunchingDesignState.LayoutIneffective => "layout_ineffective",
                _ => "not_required",
            },
            DesignKey = designKey,
            QswReq = design is { Cross: false } du && double.IsFinite(du.QswReq) ? du.QswReq : null,
            QswXReq = design is { Cross: true } dx && double.IsFinite(dx.QswYReq) ? dx.QswYReq : null,
            QswYReq = design is { Cross: true } dy && double.IsFinite(dy.QswXReq) ? dy.QswXReq : null,
            RswConv = design == null ? null : strengths?.Conv?.Rsw,
            RswConvLabel = design == null ? null : strengths?.Conv?.Label,
            RswConvSrc = design == null ? null : strengths?.Conv?.Source,
            BarDiameter = design?.BarDiameter,
            DesignSufficient = design?.ProvidedSufficient,
            // h0 расчёта: с переопределением ax/ay узла (у найденного узла — по защитному слою по умолчанию).
            H0 = governingParams!.H0,
            ParamsJson = governingParams!.ToJson(), Rows = rows, Warnings = warnings.DistinctBy(w => w.Code + w.Text).ToList(),
        };
    }

    static string StatusCode(PunchingStatus s) => s switch
    {
        PunchingStatus.ConcreteSufficient => "concrete",
        PunchingStatus.ReinforcementRequired => "reinforcement",
        _ => "not_ensured",
    };

    /// <summary>Строгость статуса: «нет проверки» — худший.</summary>
    public static int Rank(string status) => status switch
    {
        "concrete" => 0,
        "reinforcement" => 1,
        "not_ensured" => 2,
        _ => 3,
    };

    /// <summary>
    /// П-контур торца пилона (СП 430, рис. 6.1а; как у <see cref="PunchingContourBuilder"/>): торцевой отрезок Lmin + h0 на
    /// h0/2 за торцом и ветви длиной Lmin + h0 вдоль пилона; сторона внутрь пилона выключена.
    /// </summary>
    static PunchingCustomContourParams EndContour(PunchingLoadArea.Rectangle r, double h0, int sign, string name)
    {
        bool alongX = r.Bx >= r.By;
        double cmin = Math.Min(r.Bx, r.By), cmax = Math.Max(r.Bx, r.By);
        double w = cmin + h0, leg = cmin + h0, end = cmax / 2 + h0 / 2;
        double[] P(double u, double v) => alongX ? [sign * u, v] : [v, sign * u];
        return new PunchingCustomContourParams
        {
            Name = name,
            Points = [P(end - leg, -w / 2), P(end, -w / 2), P(end, w / 2), P(end - leg, w / 2)],
            InactiveEdges = [3],
        };
    }

    /// <summary>Параметры одиночной задачи по строке узла: параметры узла с усилиями и источником строки.</summary>
    public static PunchingTaskParams? RowParams(PunchingFemJointResult joint, PunchingFemRow row)
    {
        if (string.IsNullOrEmpty(joint.ParamsJson)) return null;
        var p = PunchingTaskParams.Parse(joint.ParamsJson);
        return p with
        {
            Forces = p.Forces with { F = row.F, Mx = row.Mx, My = row.My, LoadSide = row.Side, FCapital = row.FCapital },
            Source = (p.Source ?? new PunchingSourceParams()) with
            {
                Key = row.Key, Method = row.Method, ColumnAction = row.ColumnAction, BaseLoad = row.BaseLoad, ContourForce = row.ContourForce,
                BaseLoadCapital = row.BaseLoadCapital, ContourForceCapital = row.ContourForceCapital,
            },
        };
    }
}
