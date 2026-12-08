using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CScore;
using CScore.Fem;
using CScore.Planar;
using CSlimit.Geometry;
using CSlimit.Plates;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services.Limit;

/// <summary>Постановка «Предельное равновесие плит (МПР)»: вид, расчёт, хранение результата.</summary>
public static partial class FemPlateLimitRunner
{
    public const string AnalysisKind = "csfea_limit_plate";
    public const string TaskKind = "fem_limit_plate";

    /// <summary>Сумма эталонной нагрузки по разбивке, кН: давление × площадь нежёстких треугольников + силы в вершинах
    /// (сосредоточенные и от погонных). Учитывает обрезку нагрузок контуром плиты и отверстиями.</summary>
    public static double ReferenceTotal(PlateLimitMesh mesh)
    {
        double sum = 0;
        for (int t = 0; t < mesh.Triangles.Length; t++)
            if (!mesh.RigidTriangle[t]) sum += mesh.TriangleLoad[t] * mesh.TriangleArea(t);
        return sum + mesh.VertexForce.Sum();
    }

    /// <summary>Ряд шагов разбивки, м.</summary>
    static readonly double[] Steps = [0.05, 0.1, 0.125, 0.2, 0.25, 0.5, 1.0];

    /// <summary>Шаг по площади плиты: около 5 000 ячеек h × h (≈ 70 тыс. переменных ЛП) — ближайшее по отношению значение
    /// ряда 0,05 / 0,1 / 0,125 / 0,2 / 0,25 / 0,5 / 1 м («Плита_упругое», 324 м² → 0,25 м). Не «вниз»: при редком ряде
    /// округление вниз давало маленькой плите в 3 раза больше ячеек (6 × 6 м: 0,085 → 0,05).</summary>
    public static double AutoH(double areaM2)
    {
        double h = Math.Sqrt(Math.Max(areaM2, 1e-6) / 5000);
        return Steps.MinBy(s => Math.Abs(Math.Log(s / h)));
    }

    /// <summary>Параметры постановки.</summary>
    public static FemPlateLimitParams Params(FemAnalysis analysis) =>
        FemAnalysisParams.Parse(analysis.ParamsJson).Limit ?? new FemPlateLimitParams();

    /// <summary>Сохранённая сводка, годная для текущей схемы (отпечаток совпал); null — нет или устарела.</summary>
    public static FemPlateLimitSummary? Current(DatabaseService db, FemAnalysis analysis, out CalcResult? saved)
    {
        saved = analysis.ResultId is int rid ? db.GetCalcResultById(rid) : null;
        if (saved is not { TaskKind: TaskKind }) { saved = null; return null; }
        if (FemPlateLimitSummary.Parse(saved.DataJson) is not { } summary) return null;
        var p = Params(analysis);
        var data = FemLimitSchemaData.Load(db, analysis.SchemaId, analysis);
        var input = FemPlateLimitModelBuilder.Build(data, p);
        return summary.Fingerprint == Fingerprint(data, input, analysis, p) ? summary : null;
    }

    /// <summary>Сетка схемы (устаревшая — перестраивается: нужна для нагрузок на КЭ), модель, расчёт; результат — в БД.</summary>
    public static async Task<CalcResult> RunAsync(FemCsfeaRunContext ctx, FemSchema schema, FemAnalysis analysis, CancellationToken ct)
    {
        string created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var diag = new List<FemValidationDiagnostic>();
        await FemCsfeaRunner.EnsureMeshAsync(ctx, schema, true, diag, ct);
        var p = Params(analysis);
        var data = FemLimitSchemaData.Load(ctx.Db, schema.Id, analysis);
        data.Diagnostics.InsertRange(0, diag);
        var summary = await Task.Run(() => Solve(data, analysis, p, ct, ctx.Log), ct);
        var result = new CalcResult
        {
            TaskId = 0, TaskKind = TaskKind, TaskTag = analysis.Tag, Created = created,
            Status = summary.Governing != null && summary.Errors.Count == 0 ? "ok" : "error", DataJson = summary.ToJson(),
        };
        ctx.Db.SaveCalcResult(result);
        return result;
    }

    /// <summary>Расчёт всех плит по готовым данным схемы (без БД); плиты — по очереди, с отменой.</summary>
    public static FemPlateLimitSummary Solve(FemLimitSchemaData data, FemAnalysis analysis, FemPlateLimitParams p,
        CancellationToken ct = default, ILogService? log = null)
    {
        var clock = Stopwatch.StartNew();
        var input = FemPlateLimitModelBuilder.Build(data, p);
        var summary = new FemPlateLimitSummary { Fingerprint = Fingerprint(data, input, analysis, p) };
        foreach (var d in input.Diagnostics)
            (d.IsError ? summary.Errors : summary.Warnings).Add(d.Message);
        if (summary.Errors.Count > 0) { summary.ElapsedSeconds = clock.Elapsed.TotalSeconds; return summary; }

        foreach (var plate in input.Plates)
        {
            ct.ThrowIfCancellationRequested();
            var ps = new FemLimitPlateSummary { Tag = plate.Tag, MemberTags = [.. plate.MemberTags], ReferenceQ = plate.ReferenceQ };
            foreach (var d in plate.Diagnostics) (d.IsError ? ps.Messages : ps.Warnings).Add(d.Message);
            summary.Plates.Add(ps);
            if (ps.Messages.Count > 0) { ps.Status = "error"; continue; }

            double h = p.H is > 0 and var given ? given : AutoH(plate.Area);
            ps.H = h;
            log?.Info($"[{analysis.Tag}] МПР плиты «{plate.Tag}»: h = {h.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU"))} м…");
            var r = PlateLimitSolver.Solve(plate.Model, new PlateLimitOptions(h), ct);
            Fill(ps, plate, r);
        }
        summary.ElapsedSeconds = clock.Elapsed.TotalSeconds;
        return summary;
    }

    static void Fill(FemLimitPlateSummary ps, FemLimitPlate plate, PlateLimitResult r)
    {
        ps.Seconds = r.TotalTime.TotalSeconds;
        ps.Variants = r.Variants.Select(v => new FemLimitVariantSummary(v.Variant?.Name ?? "", v.Lambda, v.Status.ToString())).ToList();
        if (r.Status != PlateLimitStatus.Ok)
        {
            ps.Status = "error";
            ps.Messages.AddRange(r.Messages.Count > 0 ? r.Messages : [StatusText(r.Status)]);
            return;
        }
        ps.Lambda = r.Lambda;
        ps.Variant = r.Variant?.Name ?? "";
        ps.Variables = r.Variables;
        ps.Warnings.AddRange(r.Messages);
        if (r.Mesh is { } mesh)
        {
            ps.ReferenceTotal = ReferenceTotal(mesh);
            ps.Lines = Lines(plate, r.YieldLines);
            ps.Mechanism = Mechanism(plate, mesh, r.Deflection);
        }
        if (r.UserPatternCheck is { } u)
        {
            if (u.Status == PlateLimitStatus.Ok)
            {
                ps.UserLambda = u.Lambda;
                ps.UserLines = Lines(plate, u.YieldLines);
            }
            else ps.UserMessage = (u.Status == PlateLimitStatus.NoMechanism
                    ? "По заданным линиям излома плита не может стать механизмом"
                    : "Проверка по заданным линиям излома не выполнена") +
                (u.Messages.Count > 0 ? ": " + string.Join("; ", u.Messages) : ".");
        }
    }

    static string StatusText(PlateLimitStatus s) => s switch
    {
        PlateLimitStatus.NoMechanism => "Механизм разрушения не найден.",
        PlateLimitStatus.ZeroCapacity => "λ ≈ 0: часть плиты не закреплена или отделена линиями нулевой прочности.",
        PlateLimitStatus.SolverFailure => "Сбой решателя ЛП.",
        _ => "Модель плиты некорректна.",
    };

    static List<FemLimitLineSummary> Lines(FemLimitPlate plate, IReadOnlyList<YieldLine> lines) =>
        lines.Select(l => new FemLimitLineSummary
        {
            Sign = l.Sign, Length = l.Length, MeanRotation = l.MeanRotation, MaxRotation = l.MaxRotation, WorkShare = l.WorkShare,
            Points = YieldLineSimplifier.Simplify(l.Points).Select(q => Xyz(plate.ToGlobal(q))).ToList(),
        }).ToList();

    static FemLimitMechanism Mechanism(FemLimitPlate plate, PlateLimitMesh mesh, double[] w)
    {
        double max = w.Select(Math.Abs).DefaultIfEmpty(0).Max();
        var o = plate.Model.Outer.Points;
        double span = Math.Max(o.Max(q => q.X) - o.Min(q => q.X), o.Max(q => q.Y) - o.Min(q => q.Y));
        return new FemLimitMechanism
        {
            Points = mesh.Vertices.Select(v => Xyz(plate.ToGlobal(v))).ToList(),
            Triangles = mesh.Triangles.Select(t => new[] { t.A, t.B, t.C }).ToList(),
            W = w.Select(x => max > 0 ? Math.Round(x / max, 6) : 0).ToList(),
            Down = [plate.Down.X, plate.Down.Y, plate.Down.Z],
            Span = span,
        };
    }

    static double[] Xyz(PlanarVector3 g) => [Math.Round(g.X, 5), Math.Round(g.Y, 5), Math.Round(g.Z, 5)];

    /// <summary>
    /// Отпечаток входа: геометрия схемы (сетка, опоры), выражение нагрузки, параметры, модели плит (контуры, опоры, нагрузки)
    /// и источники моментов (сечения, зоны армирования, материалы) — всё, от чего зависит результат.
    /// </summary>
    public static string Fingerprint(FemLimitSchemaData data, FemLimitModelInput input, FemAnalysis analysis, FemPlateLimitParams p)
    {
        var sb = new StringBuilder();
        sb.Append("v1|").Append(data.GeometryFingerprint).Append('|').Append(analysis.LoadExpressionJson).Append('|')
          .Append(JsonSerializer.Serialize(p)).Append('|');
        foreach (var plate in input.Plates)
        {
            var m = plate.Model;
            sb.Append(plate.Tag).Append('|').Append(JsonSerializer.Serialize(new
            {
                m.Outer, m.Holes, m.Columns, m.Walls, m.PointSupports, m.AreaLoads, m.PointLoads, m.LineLoads, m.UserYieldLines,
                Boundaries = m.MomentField?.Boundaries,
            }));
        }
        var used = data.Members.Where(x => input.Plates.Any(pl => pl.MemberTags.Contains(x.ElemTag))).ToList();
        foreach (var x in used)
        {
            sb.Append('|').Append(x.ElemTag).Append(':').Append(x.ThicknessM).Append(':');
            if (x.PlateSectionId is int sid && data.PlateSections.TryGetValue(sid, out var s))
            {
                sb.Append(JsonSerializer.Serialize(new { s.H, s.ConcreteMaterialId, s.RebarMaterialId, s.RebarLayers }));
                foreach (int mid in new[] { s.ConcreteMaterialId, s.RebarMaterialId })
                    if (data.Materials.TryGetValue(mid, out var mat) && mat.GetChars(p.CalcType) is { } c)
                        sb.Append('|').Append(mid).Append(':').Append(c.Fc.ToString("R", CultureInfo.InvariantCulture))
                          .Append(':').Append(c.Ft.ToString("R", CultureInfo.InvariantCulture)).Append(':').Append(c.E.ToString("R", CultureInfo.InvariantCulture));
            }
            if (data.Regions.FirstOrDefault(r => r.Id == x.PlanarRegionId) is { } region)
                sb.Append('|').Append(JsonSerializer.Serialize(region.RebarZones));
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
