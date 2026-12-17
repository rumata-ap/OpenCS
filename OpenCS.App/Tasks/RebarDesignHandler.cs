using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CScore;
using CScore.Design;
using CScore.Sp63;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>
/// Обработчик задачи «Подбор продольной арматуры по НДМ» (<c>rebar_design</c>):
/// строит раскладку по параметрическому источнику сечения, перебирает варианты
/// армирования и проверяет каждое сочетание усилий критерием <see cref="NdmStrengthCheck"/>.
/// </summary>
public sealed class RebarDesignHandler : ITaskHandler
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <inheritdoc/>
    public string Kind => "rebar_design";

    /// <inheritdoc/>
    public CalcResult Run(CalcTask task, CrossSection section, LoadItem item,
        CalcSettings settings, TaskRunContext? ctx = null)
    {
        var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            section.ResolveAndBuildDiagramms(settings.Sp63DescEtaMin,
                pool: ctx?.Database?.Diagrams,
                rebarDifferentialDiagram: settings.RebarDifferentialDiagram, ekbEtaMin: settings.EkbDescEtaMin);

            if (ctx?.Database is not { } database)
                throw new InvalidOperationException(
                    "Для rebar_design требуется контекст с DatabaseService.");

            var service = new ParametricRcSectionProjectService(database);
            if (!service.TryGetDefinition(section, out var definition))
                return Build(task, created, RebarDesignStatus.NotApplicable,
                    "Сечение не является параметрическим.", null);

            var parameters = RebarDesignParams.Parse(task.ParamsJson);
            var loads = ResolveLoads(parameters, task, database);
            if (loads.Count == 0)
                return Build(task, created, RebarDesignStatus.NotApplicable,
                    "Нет сочетаний усилий для подбора.", null);

            bool biaxial = loads.Any(load => Math.Abs(load.My) > 1e-9);
            var options = BuildOptions(parameters, settings, task.CalcType, loads);
            if (!RebarDesignLayoutFactory.TryCreate(section, definition, options, biaxial,
                    out var model, out var layoutError))
                return Build(task, created, RebarDesignStatus.NotApplicable,
                    layoutError ?? "Раскладка армирования для сечения не построена.", null);

            var cancellation = ctx?.CancellationToken ?? CancellationToken.None;
            var solver = new RebarDesignSolver();
            var result = solver.Solve(model!, options, loads, cancellation, (done,total) => Report(ctx,done,total));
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

    /// <summary>Усилия задачи: ручные из параметров либо строки набора усилий.</summary>
    internal static List<LoadItem> ResolveLoads(RebarDesignParams parameters, CalcTask task,
        DatabaseService database)
    {
        if (parameters.UseManualForces)
            return
            [
                new LoadItem
                {
                    N = parameters.N, Mx = parameters.Mx, My = parameters.My,
                    Label = "ручные усилия"
                }
            ];

        var forceSet = database.ForceSets.FirstOrDefault(fs => fs.Id == task.ForceSetId)
            ?? throw new InvalidOperationException(
                $"Набор усилий id={task.ForceSetId} не найден.");
        return [.. forceSet.Items];
    }

    /// <summary>Параметры подбора из параметров задачи и глобальных настроек расчёта.</summary>
    internal static RebarDesignOptions BuildOptions(RebarDesignParams parameters, CalcSettings settings,
        CalcType calcType, IReadOnlyList<LoadItem> loads)
    {
        var eta = parameters.Eta;
        double elementLengthM = eta?.LengthM is { } length ? length : 0.0;
        return new RebarDesignOptions
        {
            MaxRows = parameters.MaxRows,
            VerticalSpacingMm = parameters.VerticalSpacingMm,
            SurfaceCoverMm = parameters.SurfaceCoverMm,
            StirrupMm = parameters.StirrupMm,
            VerticalCasting = parameters.VerticalCasting,
            SameDiameter = parameters.SameDiameter,
            NonIncreasing = parameters.NonIncreasing,
            Exact = parameters.Exact,
            Budget = parameters.Budget,
            TopK = parameters.TopK,
            Objective = parameters.Objective,
            DiametersMm = parameters.DiametersMm,
            MinSpacingM = parameters.MinSpacingMm / 1000.0,
            MinCount = parameters.MinCount,
            MaxCount = parameters.MaxCount,
            Symmetry = ResolveSymmetry(parameters.Symmetry, loads),
            MinPercentOverride = parameters.MinPercentOverride,
            MaxPercent = parameters.MaxPercent,
            CoverFallbackM = 0.04,
            CalcType = calcType,
            ParallelLoads = settings.BatchParallel, Differential = settings.RebarDifferentialDiagram,
            Ten = settings.ResolveConcreteTension(calcType),
            SolverTol = settings.NewtonTolerance,
            SolverMaxIter = settings.NewtonMaxIter,
            SolverH = settings.NewtonDeltaH,
            EtaEnabled = eta is { Enabled: true },
            L0xM = elementLengthM * (eta?.MuX ?? 1.0),
            L0yM = elementLengthM * (eta?.MuY ?? 1.0),
            PsiX = eta?.PsiX ?? 1.0,
            PsiY = eta?.PsiY ?? 1.0,
            EtaIterative = eta?.Iterative == true,
            SlendernessThreshold = eta?.SlendernessThreshold
                ?? EccentricityAmplifier.SlendernessThreshold,
        };
    }

    /// <summary>Режим симметрии: явный из параметров либо авто (все N &lt; 0 — центральная).</summary>
    static RebarDesignSymmetry ResolveSymmetry(string? mode, IReadOnlyList<LoadItem> loads)
        => (mode ?? "").Trim().ToLowerInvariant() switch
        {
            "none" => RebarDesignSymmetry.None,
            "mx" => RebarDesignSymmetry.Mx,
            "my" => RebarDesignSymmetry.My,
            "both" => RebarDesignSymmetry.Both,
            _ => loads.Count > 0 && loads.All(load => load.N < 0)
                ? RebarDesignSymmetry.Both
                : RebarDesignSymmetry.None,
        };

    /// <summary>Итоговый <see cref="CalcResult"/> с JSON-контрактом результата подбора.</summary>
    static CalcResult Build(CalcTask task, string created, RebarDesignStatus status,
        string? reason, RebarDesignResult? result, string? source = null, object? report = null)
    {
        string statusText = StatusText(status);
        IReadOnlyList<RebarDesignZoneResult> zones = result?.Zones ?? [];
        IReadOnlyList<RebarDesignCombinationResult> combinations = result?.Combinations ?? [];
        var data = new
        {
            Status = statusText,
            Reason = RebarDesignHandler.ReasonText(reason ?? result?.Reason),
            Report = report, Source = source, ExplicitPositions = result?.ExplicitPositions ?? false,
            Optimal = result?.Optimal ?? false, BudgetExhausted = result?.BudgetExhausted ?? false,
            Unresolved = result?.Unresolved ?? 0, Visited = result?.Visited ?? 0,
            GeometryRejected = result?.GeometryRejected ?? 0, BoundRejected = result?.BoundRejected ?? 0,
            Alternatives = RebarDesignHandler.Alternatives(result),
            Zones = zones.Select(ZoneJson).ToArray(),
            TotalAreaM2 = Math.Round(result?.TotalAreaM2 ?? 0, 8),
            Percent = Math.Round(result?.Percent ?? 0, 6),
            Utilization = Math.Round(result?.Utilization ?? 0, 6),
            WorstCombinationIndex = result?.WorstCombinationIndex,
            Combinations = combinations.Select(CombinationJson).ToArray(),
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
            DataJson = JsonSerializer.Serialize(data, JsonOptions)
        };
    }

    /// <summary>Строковый код статуса подбора для <see cref="CalcResult.Status"/> и JSON.</summary>
    internal static string StatusText(RebarDesignStatus status) => status switch
    {
        RebarDesignStatus.Ok => "ok",
        RebarDesignStatus.NotPassed => "not_passed",
        RebarDesignStatus.NotApplicable => "not_applicable",
        _ => "error",
    };

    /// <summary>Снимок входных данных и состояния определяющего сочетания.</summary>
    internal static object ReportData(RebarDesignModel model, RebarDesignOptions options,
        RebarDesignResult result, IReadOnlyList<LoadItem> loads)
    {
        var concrete = model.Template.Areas.Where(a => a.Material?.Type == MatType.Concrete);
        var row = result.Combinations.FirstOrDefault(c => c.Index == result.WorstCombinationIndex);
        var check = row?.Check;
        return new
        {
            model.Layout.Tag, model.Layout.ConcreteAreaM2, options.Objective, options.MinPercentOverride,
            result.MinimumChecks,
            UncheckedLoads = result.Combinations.Count == 0
                ? loads.Select((l, index) => new { Index = index, l.Label, l.N, l.Mx, l.My }) : null,
            Concrete = concrete.Select(a => a.Material!.Tag).Distinct(),
            Steel = model.RebarMaterials.Values.Select(m => m.Tag).Distinct(),
            Holes = concrete.SelectMany(a => a.Holes)
                .Select(h => h.X.Zip(h.Y, (x, y) => new { X = x, Y = y })),
            Contours = concrete.Where(a => a.Hull != null)
                .Select(a => a.Hull!.X.Zip(a.Hull.Y, (x, y) => new { X = x, Y = y })),
            options.DiametersMm, options.MaxRows, options.MinSpacingM, options.VerticalSpacingMm,
            options.SurfaceCoverMm, options.StirrupMm, options.MaxPercent, options.EtaEnabled,
            options.Ten, options.SolverTol, options.Exact, options.Budget,
            Symmetry = options.Symmetry.ToString(), CalcType = options.CalcType.ToString(),
            Trace = check == null || row == null ? null : new
            {
                row.Index, InitialMx = loads[row.Index].Mx, InitialMy = loads[row.Index].My,
                check.Iterations, check.Residual, check.EpsConcreteCompression, check.EpsConcreteUlt,
                check.EpsRebarTension, check.EpsRebarUlt, check.ConcreteOk, check.RebarOk,
                check.Strain.e0, check.Strain.ky, check.Strain.kz
            }
        };
    }

    /// <summary>Зона раскладки в JSON: вид строкой, стержни и координаты центров.</summary>
    internal static object ZoneJson(RebarDesignZoneResult zone) => new
    {
        Kind = Camel(zone.Kind), zone.Row, zone.RowGapM,
        Count = zone.Count,
        DiameterMm = zone.DiameterMm,
        AreaM2 = zone.AreaM2,
        Positions = zone.Positions
            .Select(point => new { X = point.X, Y = point.Y })
            .ToArray(),
        CenterCoordinateM = zone.CenterCoordinateM,
        ClearSpacingM = zone.ClearSpacingM,
    };

    /// <summary>Проверка одного сочетания в JSON.</summary>
    internal static object CombinationJson(RebarDesignCombinationResult combination) => new
    {
        Index = combination.Index,
        Label = combination.Label,
        N = combination.N,
        Mx = combination.Mx,
        My = combination.My,
        Passed = combination.Passed,
        Utilization = Math.Round(combination.Utilization, 6),
        Governing = Camel(combination.Governing),
    };

    /// <summary>Имя значения перечисления в camelCase — как остальные поля JSON.</summary>
    internal static object[] Alternatives(RebarDesignResult? result) =>
        result?.Alternatives.Select(e => (object)new
        {
            Status = "ok", Zones = e.Zones.Select(ZoneJson), e.TotalAreaM2, e.Percent, e.Utilization,
            e.WorstCombinationIndex, Combinations = e.Combinations.Select(CombinationJson),
            Governing = Camel(e.Governing), result.IsBiaxial, result.CoverM, result.ExplicitPositions,
            MassKgM = e.TotalAreaM2 * 7850, DeltaPercent = (e.TotalAreaM2 / result.TotalAreaM2 - 1) * 100
        }).ToArray() ?? [];

    internal static string? ReasonText(string? reason) =>
        reason?.StartsWith("RebarDesign", StringComparison.Ordinal) == true ? Loc.S(reason) : reason;

    internal static void Report(TaskRunContext? ctx, int done, int total) =>
        ctx?.Progress?.Report(new CalcTaskProgress
        {
            Fraction = total > 0 ? (double)done / total : 0,
            Message = string.Format(Loc.S("RebarDesignProgress"),done)
        });

    static string Camel(Enum value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
