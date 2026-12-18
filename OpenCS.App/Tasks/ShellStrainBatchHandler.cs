using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CScore;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>
/// Пакетная задача поиска плоскости деформаций пластины по строкам ForceSet.ShellItems.
/// Режим определяется настройками CalcSettings:
///   BatchParallel=true  → параллельный Parallel.For, каждый поток на клоне сечения, без тёплого старта;
///   ShellWarmStart=true → последовательный SolveMany, результат строки N → начало строки N+1;
///   (оба false, по умолчанию) → последовательный, каждая строка стартует от упругого приближения.
/// </summary>
public sealed class ShellStrainBatchHandler : ITaskHandler
{
    public string Kind => "shell_strain_state_batch";

    public CalcResult Run(CalcTask task, CrossSection section, LoadItem item,
                          CalcSettings settings, TaskRunContext? ctx = null)
    {
        var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            if (ctx?.Database is null)
                throw new InvalidOperationException("Требуется контекст с DatabaseService.");

            var plate = ctx.Database.PlateSections.FirstOrDefault(s => s.Id == task.SectionId)
                ?? throw new InvalidOperationException($"Плитное сечение id={task.SectionId} не найдено.");
            var forceSet = ctx.Database.ForceSets.FirstOrDefault(fs => fs.Id == task.ForceSetId)
                ?? throw new InvalidOperationException($"Набор усилий id={task.ForceSetId} не найден.");
            if (forceSet.ShellItems.Count == 0)
                throw new InvalidOperationException($"Набор усилий «{forceSet.Tag}» не содержит строк для пластин.");

            var (cDiag, rDiag, layerDiags, _) =
                PlateMaterialResolver.Resolve(plate, ctx.Database.Materials, task.CalcType);
            var p        = ShellStrainParams.Parse(task.ParamsJson);
            bool central = settings.NewtonJacobian == "central";
            double hDiff = settings.NewtonDeltaH;
            double tolRes  = p.TolRes > 0 ? p.TolRes : settings.ShellNewtonTolRes;
            int    maxIter = p.MaxIter > 0 ? p.MaxIter : settings.NewtonMaxIter;
            bool? tensionOverride = task.CalcType is CalcType.C or CalcType.CL
               ? settings.ConsiderConcreteTensionUls : (bool?)null;
            var concrete = ctx.Database.Materials.FirstOrDefault(m => m.Id == plate.ConcreteMaterialId);
            var rebar    = ctx.Database.Materials.FirstOrDefault(m => m.Id == plate.RebarMaterialId);

            var items = forceSet.ShellItems;
            int best = -1;
            ShellStrainSolverResult? selected = null;
            double[]? target = null;
            var gate = new object();
            void Save(int i, double[] loads, ShellStrainSolverResult r)
            {
                lock (gate)
                {
                    if (selected == null || (!r.Converged && selected.Converged) ||
                        r.Converged == selected.Converged && (r.Residual > selected.Residual ||
                        r.Residual == selected.Residual && i < best))
                    {
                        best = i;
                        selected = r;
                        target = loads;
                    }
                }
            }
            int total = items.Count;
            var rows = new object[total];
            var converged = new bool[total];
            int done = 0;

            if (settings.BatchParallel && total > 1)
            {
                // Параллельный режим всегда без тёплого старта (независимые клоны)
                Parallel.For(0, total, (i, state) =>
                {
                    if (ctx?.CancellationToken.IsCancellationRequested == true) { state.Stop(); return; }
                    var clone = plate.CloneForCalc();
                    var si = items[i];
                    var (nx, ny, nxy) = p.AutoStressToForce ? si.ResolveN(plate.H) : (si.Nx, si.Ny, si.Nxy);
                    double[] tgt = { nx, ny, nxy, si.Mx, si.My, si.Mxy };
                    var r = new ShellStrainSolver(clone, cDiag, rDiag, layerDiags,
                        tolRes: tolRes, maxIter: maxIter,
                        hDiff: hDiff, centralJacobian: central,
                        tensionOverride: tensionOverride)
                        .SolveRobust(tgt, concrete, rebar, task.CalcType);
                    converged[i] = r.Converged;
                    Save(i, tgt, r);
                    rows[i] = BuildRow(si.Num, si.Label, r);
                    BatchProgress.Report(ctx, ref done, total);
                });
                ctx?.CancellationToken.ThrowIfCancellationRequested();
            }
            else if (settings.ShellWarmStart)
            {
                // Последовательный режим с тёплым стартом: результат строки N → начало строки N+1
                var solver = new ShellStrainSolver(plate, cDiag, rDiag, layerDiags,
                    tolRes: tolRes, maxIter: maxIter,
                    hDiff: hDiff, centralJacobian: central,
                    tensionOverride: tensionOverride);
                var targets = items.Select(si =>
                {
                    var (nx, ny, nxy) = p.AutoStressToForce ? si.ResolveN(plate.H) : (si.Nx, si.Ny, si.Nxy);
                    return new[] { nx, ny, nxy, si.Mx, si.My, si.Mxy };
                }).ToList();
                var results = solver.SolveMany(targets);
                for (int i = 0; i < total; i++)
                {
                    converged[i] = results[i].Converged;
                    Save(i, targets[i], results[i]);
                    rows[i] = BuildRow(items[i].Num, items[i].Label, results[i]);
                    BatchProgress.Report(ctx, ref done, total);
                }
            }
            else
            {
                // Последовательный режим без тёплого старта (по умолчанию): каждая строка
                // стартует независимо от упругого приближения
                var solver = new ShellStrainSolver(plate, cDiag, rDiag, layerDiags,
                    tolRes: tolRes, maxIter: maxIter,
                    hDiff: hDiff, centralJacobian: central,
                    tensionOverride: tensionOverride);
                for (int i = 0; i < total; i++)
                {
                    var si = items[i];
                    var (nx, ny, nxy) = p.AutoStressToForce ? si.ResolveN(plate.H) : (si.Nx, si.Ny, si.Nxy);
                    double[] tgt = { nx, ny, nxy, si.Mx, si.My, si.Mxy };
                    var r = solver.SolveRobust(tgt, concrete, rebar, task.CalcType);
                    converged[i] = r.Converged;
                    Save(i, tgt, r);
                    rows[i] = BuildRow(si.Num, si.Label, r);
                    BatchProgress.Report(ctx, ref done, total);
                }
            }

            int convergedCount = converged.Count(c => c);
            bool allOk = convergedCount == total;

            var data = new
            {
                governing_num = items[best].Num,
                governing_detail = new { Trace = ShellSectionTrace.Capture(plate, concrete, rebar,
                    cDiag, rDiag, layerDiags, tensionOverride, target!, selected!) },
                all_converged = allOk,
                converged_count = convergedCount,
                total,
                rows,
            };

            return new CalcResult
            {
                TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
                Created = created, Status = allOk ? "ok" : "partial",
                DataJson = JsonSerializer.Serialize(data),
            };
        }
        catch (Exception ex)
        {
            return new CalcResult
            {
                TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
                Created = created, Status = "error",
                DataJson = JsonSerializer.Serialize(new { error = ex.Message }),
            };
        }
    }

    static object BuildRow(int num, string label, ShellStrainSolverResult r) => new
    {
        num,
        label,
        converged = r.Converged,
        iterations = r.Iterations,
        total_iterations = r.TotalIterations,
        solve_strategy = r.Strategy,
        residual = Math.Round(r.Residual, 6),
        status = r.Converged ? "ok" : "not_converged",
    };
}
