using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CScore;
using CScore.Batch;
using CScore.Design;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>
/// Обработчик задачи «Проверка прочности по НДМ (весь набор)».
/// Для каждой строки набора усилий находит плоскость деформаций методом Ньютона-Рафсона,
/// затем проверяет условия прочности по п.8.1.24 СП63.13330:
///   |ε_b,max| ≤ ε_b,ult   (бетон на сжатие)
///   |ε_s,max| ≤ ε_s,ult   (арматура на растяжение)
/// Предельные деформации определяются по п.8.1.30.
/// </summary>
public sealed class StrengthNDMBatchHandler : ITaskHandler
{
    public string Kind => "strength_ndm_batch";

    public CalcResult Run(CalcTask task, CrossSection section, LoadItem item,
                          CalcSettings settings, TaskRunContext? ctx = null)
    {
        var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            if (ctx?.Database is null)
                throw new InvalidOperationException(
                    "Для strength_ndm_batch требуется контекст с DatabaseService.");

            var forceSet = ctx.Database.ForceSets.FirstOrDefault(fs => fs.Id == task.ForceSetId)
                ?? throw new InvalidOperationException(
                    $"Набор усилий id={task.ForceSetId} не найден.");

            section.ResolveAndBuildDiagramms(settings.Sp63DescEtaMin,
                pool: ctx.Database.Diagrams,
                rebarDifferentialDiagram: settings.RebarDifferentialDiagram, ekbEtaMin: settings.EkbDescEtaMin);
            bool ten = settings.ResolveConcreteTension(task.CalcType);

            var items = forceSet.Items;
            int total = items.Count;
            var rowResults = new object[total];
            var convergedArr = new bool[total];
            var passedArr = new bool[total];
            var verdicts = new BatchRowVerdict[total];
            int done = 0;

            void Solve(int i)
            {
                var fi = items[i];
                var clone = settings.BatchParallel ? section.CloneForCalc() : section;
                var r = Evaluate(clone, fi, task.CalcType, ten, settings);
                convergedArr[i] = r.Converged;
                passedArr[i] = r.StrengthOk;
                verdicts[i] = RowVerdict(r);
                rowResults[i] = BuildRow(fi, r, verdicts[i]);
                BatchProgress.Report(ctx, ref done, total);
            }

            if (settings.BatchParallel && total > 1)
            {
                Parallel.For(0, total, (i, state) =>
                {
                    if (ctx?.CancellationToken.IsCancellationRequested == true) { state.Stop(); return; }
                    Solve(i);
                });
                ctx?.CancellationToken.ThrowIfCancellationRequested();
            }
            else
                for (int i = 0; i < total; i++) Solve(i);

            int convergedCount = convergedArr.Count(c => c);
            int passedCount = passedArr.Count(p => p);
            bool allConverged = convergedCount == total;
            bool allPassed = passedCount == total;

            var data = new
            {
                all_converged = allConverged,
                converged_count = convergedCount,
                all_passed = allPassed,
                passed_count = passedCount,
                total,
                verdict_summary = BatchVerdictSummary.ToJson(verdicts, items.Select(fi => fi.Num).ToList()),
                rows = rowResults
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

    /// <summary>Результат проверки прочности по НДМ одной строки усилий.</summary>
    public sealed record StrengthNdmItemResult(
        Kurvature Strain, bool Converged, int Iterations, double Residual,
        double EpsConcreteCompression, double EpsConcreteUlt,
        double EpsRebarTension, double EpsRebarUlt,
        bool ConcreteOk, bool RebarOk)
    {
        /// <summary>Условие прочности выполнено (бетон и арматура).</summary>
        public bool StrengthOk => Converged && ConcreteOk && RebarOk;

        /// <summary>Отношение ε_b/ε_b,ult (по модулю); 0 при несошедшемся НДС.</summary>
        public double ConcreteRatio => Converged && Math.Abs(EpsConcreteUlt) > 1e-12
            ? Math.Abs(EpsConcreteCompression) / Math.Abs(EpsConcreteUlt) : 0;

        /// <summary>Отношение ε_s/ε_s,ult (только растяжение); 0 при несошедшемся НДС.</summary>
        public double RebarRatio => Converged && EpsRebarUlt > 1e-12
            ? Math.Max(EpsRebarTension, 0) / EpsRebarUlt : 0;
    }

    /// <summary>
    /// Проверяет прочность сечения по НДМ для одной строки усилий (п. 8.1.24, 8.1.30 СП 63).
    /// Делегирует общий критерий <see cref="NdmStrengthCheck"/> и маппит его результат
    /// в форму строки пакетной задачи.
    /// </summary>
    public static StrengthNdmItemResult Evaluate(CrossSection section, LoadItem fi,
        CalcType calcType, bool ten, CalcSettings settings)
    {
        var r = NdmStrengthCheck.Evaluate(section, fi, calcType, ten,
            settings.NewtonTolerance, settings.NewtonMaxIter, settings.NewtonDeltaH);
        return new StrengthNdmItemResult(r.Strain, r.Converged, r.Iterations, r.Residual,
            r.EpsConcreteCompression, r.EpsConcreteUlt, r.EpsRebarTension, r.EpsRebarUlt,
            r.ConcreteOk, r.RebarOk);
    }

    /// <summary>Причина строки: определяющий из критериев (8.37) бетона и (8.38) арматуры.</summary>
    internal static BatchRowVerdict RowVerdict(StrengthNdmItemResult r)
        => r.Converged
            ? BatchRowVerdictReader.NdmVerdict(r.EpsConcreteCompression, r.EpsConcreteUlt, r.EpsRebarTension, r.EpsRebarUlt)
            : BatchRowVerdict.NotConverged($"НДС не найден (невязка {BatchVerdictText.N(r.Residual, 3)})");

    static object BuildRow(LoadItem fi, StrengthNdmItemResult r, BatchRowVerdict verdict) => new
    {
        label = fi.Label,
        num = fi.Num,
        N = fi.N,
        Mx = fi.Mx,
        My = fi.My,
        e0 = Math.Round(r.Strain.e0, 8),
        ky = Math.Round(r.Strain.ky, 8),
        kz = Math.Round(r.Strain.kz, 8),
        eps_concrete_compression = Math.Round(r.EpsConcreteCompression, 8),
        eps_concrete_ult = Math.Round(r.EpsConcreteUlt, 8),
        eps_rebar_tension = Math.Round(r.EpsRebarTension, 8),
        eps_rebar_ult = Math.Round(r.EpsRebarUlt, 8),
        concrete_ok = r.ConcreteOk,
        rebar_ok = r.RebarOk,
        strength_ok = r.StrengthOk,
        iterations = r.Iterations,
        residual = Math.Round(r.Residual, 6),
        status = r.Converged ? "ok" : "not_converged",
        verdict = verdict.ToJson()
    };
}
