using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CScore;
using CScore.Design;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>
/// Обработчик задачи «Подбор продольной арматуры по НДМ (весь набор)» (<c>rebar_design_batch</c>):
/// как <see cref="RebarDesignHandler"/>, но сочетания берутся из набора усилий
/// <see cref="CalcTask.ForceSetId"/>, а результат содержит строки проверки каждого сочетания.
/// </summary>
public sealed class RebarDesignBatchHandler : ITaskHandler
{
    /// <inheritdoc/>
    public string Kind => "rebar_design_batch";

    /// <inheritdoc/>
    public CalcResult Run(CalcTask task, CrossSection section, LoadItem item,
        CalcSettings settings, TaskRunContext? ctx = null)
    {
        var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            if (ctx?.Database is not { } database)
                throw new InvalidOperationException(
                    "Для rebar_design_batch требуется контекст с DatabaseService.");

            section.ResolveAndBuildDiagramms(settings.Sp63DescEtaMin,
                pool: database.Diagrams,
                rebarDifferentialDiagram: settings.RebarDifferentialDiagram, ekbEtaMin: settings.EkbDescEtaMin);

            var service = new ParametricRcSectionProjectService(database);
            if (!service.TryGetDefinition(section, out var definition))
                return Build(task, created, RebarDesignStatus.NotApplicable,
                    "Сечение не является параметрическим.", null);

            var forceSet = database.ForceSets.FirstOrDefault(fs => fs.Id == task.ForceSetId);
            if (forceSet is null)
                return Build(task, created, RebarDesignStatus.NotApplicable,
                    task.ForceSetId > 0
                        ? $"Набор усилий id={task.ForceSetId} не найден."
                        : "Набор усилий не задан.", null);

            IReadOnlyList<LoadItem> loads = [.. forceSet.Items];
            if (loads.Count == 0)
                return Build(task, created, RebarDesignStatus.NotApplicable,
                    "Набор усилий пуст.", null);

            var parameters = RebarDesignParams.Parse(task.ParamsJson);
            bool biaxial = loads.Any(load => Math.Abs(load.My) > 1e-9);
            var options = RebarDesignHandler.BuildOptions(parameters, settings, task.CalcType, loads);
            if (!RebarDesignLayoutFactory.TryCreate(section, definition, options, biaxial,
                    out var model, out var layoutError))
                return Build(task, created, RebarDesignStatus.NotApplicable,
                    layoutError ?? "Раскладка армирования для сечения не построена.", null);

            var solver = new RebarDesignSolver();
            var result = solver.Solve(model!, options, loads,
                ctx?.CancellationToken ?? CancellationToken.None, (done,total) => RebarDesignHandler.Report(ctx,done,total));
            return Build(task, created, result.Status, null, result, RebarDesignApplyService.Source(section, definition, task, loads),
                RebarDesignHandler.ReportData(model!, options, result, loads));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new CalcResult
            {
                TaskId = task.Id,
                TaskKind = task.Kind,
                TaskTag = task.Tag,
                Created = created,
                Status = "error",
                DataJson = JsonSerializer.Serialize(new { error = ex.Message })
            };
        }
    }

    /// <summary>Итоговый <see cref="CalcResult"/> с JSON-контрактом пакетного подбора.</summary>
    static CalcResult Build(CalcTask task, string created, RebarDesignStatus status,
        string? reason, RebarDesignResult? result, string? source = null, object? report = null)
    {
        string statusText = RebarDesignHandler.StatusText(status);
        IReadOnlyList<RebarDesignZoneResult> zones = result?.Zones ?? [];
        IReadOnlyList<RebarDesignCombinationResult> rows = result?.Combinations ?? [];
        var data = new
        {
            Status = statusText,
            Reason = RebarDesignHandler.ReasonText(reason ?? result?.Reason),
            Report = report, Source = source, ExplicitPositions = result?.ExplicitPositions ?? false,
            Optimal = result?.Optimal ?? false, BudgetExhausted = result?.BudgetExhausted ?? false,
            Unresolved = result?.Unresolved ?? 0, Visited = result?.Visited ?? 0,
            GeometryRejected = result?.GeometryRejected ?? 0, BoundRejected = result?.BoundRejected ?? 0,
            Alternatives = RebarDesignHandler.Alternatives(result),
            Rows = rows.Select(RebarDesignHandler.CombinationJson).ToArray(),
            Zones = zones.Select(RebarDesignHandler.ZoneJson).ToArray(),
            TotalAreaM2 = Math.Round(result?.TotalAreaM2 ?? 0, 8),
            Percent = Math.Round(result?.Percent ?? 0, 6),
            Utilization = Math.Round(result?.Utilization ?? 0, 6),
            WorstCombinationIndex = result?.WorstCombinationIndex,
            VariantsChecked = result?.VariantsChecked ?? 0,
            ElapsedMs = result is null ? 0.0 : Math.Round(result.Elapsed.TotalMilliseconds, 1),
            IsBiaxial = result?.IsBiaxial ?? false,
            CoverM = Math.Round(result?.CoverM ?? 0, 6),
        };
        return new CalcResult
        {
            TaskId = task.Id,
            TaskKind = task.Kind,
            TaskTag = task.Tag,
            Created = created,
            Status = statusText,
            DataJson = JsonSerializer.Serialize(data, RebarDesignHandler.JsonOptions)
        };
    }
}
