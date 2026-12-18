using System.Text.Json;
using CScore;
using CScore.Batch;
using CScore.Fire;
using CScore.Fire.Entities;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>R-проверка по всем строкам набора усилий задачи.</summary>
public sealed class FireRCheckBatchHandler : ITaskHandler
{
    /// <summary>Причина строки R-проверки: Кисп = 1/запас (запас = Margin + 1, Passed = запас ≥ 1).</summary>
    internal static BatchRowVerdict RowVerdict(FireCheckResult check)
        => BatchRowVerdictReader.FireVerdict(check.Margin + 1.0,
            check.Details.GetValueOrDefault("governing")?.ToString() is { Length: > 0 } g ? g : "r");

    public string Kind => "fire_r_check_batch";

    public CalcResult Run(CalcTask task, CrossSection section, LoadItem item, CalcSettings settings, TaskRunContext? ctx = null)
    {
        var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            if (ctx?.Database is null)
                throw new InvalidOperationException(Loc.S("FireTaskErrNoDatabase"));

            var p = FireRCheckParams.Parse(task.ParamsJson);
            if (p.FireSectionId <= 0)
                throw new InvalidOperationException(Loc.S("CalcTaskNeedFireSection"));

            FireSectionDef? fireDef = ctx.FireSections?.FirstOrDefault(f => f.Id == p.FireSectionId);
            if (fireDef is null)
                throw new InvalidOperationException(string.Format(Loc.S("FireTaskErrFireSectionNotFound"), p.FireSectionId));

            var forceSet = ctx.Database.ForceSets.FirstOrDefault(fs => fs.Id == task.ForceSetId);
            if (forceSet is null)
                throw new InvalidOperationException(Loc.S("CalcTaskErrSetNotFound"));

            section.ResolveAndBuildDiagramms(settings.Sp63DescEtaMin, pool: ctx?.Database?.Diagrams,
               rebarDifferentialDiagram: settings.RebarDifferentialDiagram, ekbEtaMin: settings.EkbDescEtaMin);
            var reference = FireThermalReference.Resolve(ctx!.Database!, fireDef, section);
            FireThermalResult thermal = reference.Thermal;
            int? thermalId = reference.ResultId;
            int snapshotIndex = FireThermalReference.ResolveSnapshotIndex(thermal, p.SnapshotTimeMin, p.SnapshotIndex);

            var items = forceSet.Items;
            if (items.Count == 0) throw new InvalidOperationException(Loc.S("TotalCurvature_ForceSetEmpty"));
            var rows = new object[items.Count];
            var passedArr = new bool[items.Count];
            var gate = new object();
            int worst = -1;
            FireCheckResult? governing = null;
            var verdicts = new BatchRowVerdict[items.Count];

            BatchProgress.ForEachRow(items.Count, settings, ctx, i =>
            {
                var fi = items[i];
                // Проверка строит диаграммы на сечении — в параллели у каждой строки свой клон.
                var sec = settings.BatchParallel ? section.CloneForCalc() : section;
                FireCheckResult check = FireRCheck.Run(
                    thermal,
                    sec,
                    fi.N,
                    fi.Mx,
                    fi.My,
                    task.CalcType,
                    p.Method,
                    snapshotIndex,
                    fireDef,
                    thermalId,
                    settings.Sp63DescEtaMin,
                    settings.RebarDifferentialDiagram,
                    ctx?.Database?.Diagrams, settings.EkbDescEtaMin);

                passedArr[i] = check.Passed;
                lock (gate)
                {
                    if (governing == null || check.Margin < governing.Margin ||
                        (check.Margin == governing.Margin && i < worst))
                    {
                        worst = i;
                        governing = check;
                    }
                }
                verdicts[i] = RowVerdict(check);

                rows[i] = new
                {
                    force_item_id = fi.Id,
                    num = fi.Num,
                    label = fi.Label,
                    N_target = fi.N, Mx_target = fi.Mx, My_target = fi.My,
                    converged = check.Details["converged"],
                    passed = check.Passed,
                    margin = check.Margin,
                    factor = check.Details.GetValueOrDefault("factor"),
                    governing = check.Details.GetValueOrDefault("governing"),
                    verdict = verdicts[i].ToJson()
                };
            });

            bool allPassed = passedArr.All(x => x);

            var data = new
            {
                criterion = "R",
                passed = allPassed,
                worst_margin = governing!.Margin,
                governing_index = worst,
                governing_detail = governing.Details,
                field = FireRCheckHandler.Field(thermal, snapshotIndex),
                thermal_result_id = reference.ResultId,
                thermal_input_hash = reference.InputHash,
                mesh_warning = FireMeshWarning.Text(section, fireDef),
                verdict_summary = BatchVerdictSummary.ToJson(verdicts, items.Select(fi => fi.Num).ToList()),
                rows
            };

            return new CalcResult
            {
                TaskId = task.Id,
                TaskKind = task.Kind,
                TaskTag = task.Tag,
                Created = created,
                Status = BatchVerdictSummary.PackageStatus(verdicts),
                DataJson = JsonSerializer.Serialize(data)
            };
        }
        catch (Exception ex)
        {
            string error = ex is FireCalculationException fireError
                ? Loc.S(fireError.ErrorKey) : ex.Message;
            return new CalcResult
            {
                TaskId = task.Id,
                TaskKind = task.Kind,
                TaskTag = task.Tag,
                Created = created,
                Status = "error",
                DataJson = JsonSerializer.Serialize(new { error })
            };
        }
    }
}
