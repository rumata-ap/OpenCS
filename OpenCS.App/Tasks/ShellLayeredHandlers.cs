using System;
using System.Linq;
using System.Text.Json;
using CScore;
using CScore.Batch;
using CScore.Fem;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>
/// Задача «Проверка прочности слоистой пластины» (ULS): нелинейный расчёт НДС
/// по усилиям и проверка прочности по СП 63 п. 8.1.30 (предельные деформации
/// бетона/арматуры) через ShellLayeredCheck.CheckUls.
/// </summary>
public sealed class ShellLayeredUlsHandler : ITaskHandler
{
    public string Kind => "shell_layered_uls";

    internal static ShellSectionTrace Snapshot(PlateSection plate, Material concrete, Material steel,
        CalcType type, bool? tension, ShellLoadItem load, ShellLayeredCheck.Result check,
        ShellStrainState state, ShellResult forces, ShellSecantStiffness secant)
    {
        var (cd, rd) = ShellLayeredCheck.ResolveDiagrams(concrete, steel, type, plate.ConcreteDiagramType);
        return ShellSectionTrace.Capture(plate, concrete, steel, cd, rd, null, tension,
            [load.Nx, load.Ny, load.Nxy, load.Mx, load.My, load.Mxy],
            new ShellStrainSolverResult { StrainState = state, Forces = forces, Iterations = check.Iterations,
                Residual = check.Residual, Converged = check.Converged }, secant, check.Trace);
    }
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

            var concreteMat = ctx.Database.Materials
                .FirstOrDefault(m => m.Id == plate.ConcreteMaterialId)
                ?? throw new InvalidOperationException(
                    $"Материал бетона id={plate.ConcreteMaterialId} не найден.");
            var rebarMat = ctx.Database.Materials
                .FirstOrDefault(m => m.Id == plate.RebarMaterialId)
                ?? throw new InvalidOperationException(
                    $"Материал арматуры id={plate.RebarMaterialId} не найден.");

            var p = ShellStrainParams.Parse(task.ParamsJson);
            var shell = new ShellLoadItem { Nx = p.Nx, Ny = p.Ny, Nxy = p.Nxy,
                                            Mx = p.Mx, My = p.My, Mxy = p.Mxy };

            var chk = ShellLayeredCheck.CheckUls(plate, shell, concreteMat, rebarMat,
                task.CalcType, plate.ConcreteDiagramType,
                out var st, out var f, out var sec,
                tensionOverride: settings.ConsiderConcreteTensionUls);

            bool passed = chk.Converged && chk.Passed;
            string status = !chk.Converged ? "not_converged"
                          : passed ? "ok" : "not_passed";

            var data = new
            {
                Trace = Snapshot(plate, concreteMat, rebarMat, task.CalcType, settings.ConsiderConcreteTensionUls, shell, chk, st, f, sec),
                converged = chk.Converged, iterations = chk.Iterations,
                residual = Math.Round(chk.Residual, 6),
                section_h = plate.H,
                eps0x = Math.Round(st.Eps0x, 9), eps0y = Math.Round(st.Eps0y, 9),
                gamma0xy = Math.Round(st.Gamma0xy, 9),
                kx = Math.Round(st.Kx, 9), ky = Math.Round(st.Ky, 9), kxy = Math.Round(st.Kxy, 9),
                Nx_target = p.Nx, Ny_target = p.Ny, Nxy_target = p.Nxy,
                Mx_target = p.Mx, My_target = p.My, Mxy_target = p.Mxy,
                Nx_result = Math.Round(f.Nx, 4), Ny_result = Math.Round(f.Ny, 4),
                Nxy_result = Math.Round(f.Nxy, 4), Mx_result = Math.Round(f.Mx, 4),
                My_result = Math.Round(f.My, 4), Mxy_result = Math.Round(f.Mxy, 4),
                EAx_sec = Math.Round(sec.EAx, 1),   EAy_sec = Math.Round(sec.EAy, 1),
                zc_x_sec = Math.Round(sec.ZcxMm, 2), zc_y_sec = Math.Round(sec.ZcyMm, 2),
                EIxc_sec = Math.Round(sec.EIxc, 3), EIyc_sec = Math.Round(sec.EIyc, 3),
                EAx_el = Math.Round(sec.EAxEl, 1),   EAy_el = Math.Round(sec.EAyEl, 1),
                zc_x_el = Math.Round(sec.ZcxElMm, 2), zc_y_el = Math.Round(sec.ZcyElMm, 2),
                EIxc_el = Math.Round(sec.EIxcEl, 3), EIyc_el = Math.Round(sec.EIycEl, 3),
                phi_EAx = Math.Round(sec.PhiEAx, 4),  phi_EAy = Math.Round(sec.PhiEAy, 4),
                phi_EIxc = Math.Round(sec.PhiEIxc, 4), phi_EIyc = Math.Round(sec.PhiEIyc, 4),
                check = new
                {
                    passed,
                    // Кисп — как у строки проверки по КЭ (наибольшее ε/εult, п. 8.1.30); null — не конечен.
                    utilization = StrainStateJsonHelper.FiniteRounded(chk.Utilization, 6),
                    verdict = passed ? Loc.S("ShellStrainCheckVerdictOk")
                                     : (chk.Converged ? Loc.S("ShellStrainCheckVerdictFail")
                                                      : Loc.S("ShellStrainCheckNotConverged")),
                    formula = chk.Formula,
                    note = chk.Description,
                },
            };

            return new CalcResult
            {
                TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
                Created = created, Status = status,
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
}

/// <summary>Пакетная проверка прочности слоистой пластины по набору усилий.</summary>
public sealed class ShellLayeredUlsBatchHandler : ITaskHandler
{
    public string Kind => "shell_layered_uls_batch";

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
            var concreteMat = ctx.Database.Materials
                .FirstOrDefault(m => m.Id == plate.ConcreteMaterialId)
                ?? throw new InvalidOperationException($"Материал бетона id={plate.ConcreteMaterialId} не найден.");
            var rebarMat = ctx.Database.Materials
                .FirstOrDefault(m => m.Id == plate.RebarMaterialId)
                ?? throw new InvalidOperationException($"Материал арматуры id={plate.RebarMaterialId} не найден.");

            var forceSet = ctx.Database.ForceSets
                .FirstOrDefault(fs => fs.Id == task.ForceSetId)
                ?? throw new InvalidOperationException($"Набор усилий id={task.ForceSetId} не найден.");
            if (forceSet.ShellItems.Count == 0)
                throw new InvalidOperationException($"Набор усилий «{forceSet.Tag}» не содержит строк для пластин.");

            var p = ShellStrainParams.Parse(task.ParamsJson);
            // Плита и материалы только читаются — строки независимы.
            var items = forceSet.ShellItems;
            var rows = new object[items.Count];
            var passedArr = new bool[items.Count];
            var verdicts = new BatchRowVerdict[items.Count];
            int? best = null;
            Func<object>? detail = null;

            BatchProgress.ForEachRow(items.Count, settings, ctx, i =>
            {
                var si = items[i];
                var (nx, ny, nxy) = p.AutoStressToForce ? si.ResolveN(plate.H) : (si.Nx, si.Ny, si.Nxy);
                var resolved = new ShellLoadItem
                {
                    Num = si.Num, Label = si.Label,
                    Nx = nx, Ny = ny, Nxy = nxy,
                    Mx = si.Mx, My = si.My, Mxy = si.Mxy,
                    Qx = si.Qx, Qy = si.Qy,
                };

                var chk = ShellLayeredCheck.CheckUls(plate, resolved, concreteMat, rebarMat,
                    task.CalcType, plate.ConcreteDiagramType,
                    out var st, out var f, out var sec,
                    tensionOverride: settings.ConsiderConcreteTensionUls);

                bool passed = chk.Converged && chk.Passed;
                passedArr[i] = passed;
                string rowStatus = !chk.Converged ? "not_converged"
                                 : passed ? "ok" : "not_passed";
                verdicts[i] = ShellLayeredBatchVerdicts.Uls(chk);
                lock (verdicts)
                {
                    if (BatchVerdictSummary.IsGoverning(verdicts, i, best))
                    {
                        best = i;
                        detail = () => new
                        {
                            Trace = ShellLayeredUlsHandler.Snapshot(plate, concreteMat, rebarMat, task.CalcType,
                                settings.ConsiderConcreteTensionUls, resolved, chk, st, f, sec),
                            check = new { passed, utilization = chk.Utilization },
                        };
                    }
                }

                rows[i] = new
                {
                    num = si.Num,
                    label = si.Label,
                    elem = si.SourceElementNum,
                    status = rowStatus,
                    passed,
                    compression_omitted = chk.Trace?.CompressionOmitted == true,
                    formula = chk.Formula,
                    note = chk.Description,
                    iterations = chk.Iterations,
                    residual = Math.Round(chk.Residual, 6),
                    verdict = verdicts[i].ToJson(),
                };
            });

            int passedCount = passedArr.Count(x => x);
            bool allOk = passedCount == rows.Length;
            var data = new
            {
                all_ok = allOk,
                converged_count = passedCount,
                total = rows.Length,
                governing_num = best is int index ? items[index].Num : (int?)null,
                governing_detail = detail?.Invoke(),
                verdict_summary = BatchVerdictSummary.ToJson(verdicts, items.Select(si => si.Num).ToList()),
                rows,
            };

            return new CalcResult
            {
                TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
                Created = created, Status = BatchVerdictSummary.PackageStatus(verdicts),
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
}

/// <summary>Слагаемые раскрытия трещин по п. 8.2.7: acrc = acrc1 + acrc2 − acrc3 (у NL — только acrc1).</summary>
public sealed class ShellLayeredSlsCombination
{
    public double? Acrc1Mm { get; set; }
    public double? Acrc2Mm { get; set; }
    public double? Acrc3Mm { get; set; }
    /// <summary>Откуда длительная часть: «row» — строка NL, «share» — доля N, «none» — без неё.</summary>
    public string LongSource { get; set; } = "none";
    public double LtFraction { get; set; }
    /// <summary>Пояснение расчёта (как в строке проверки по КЭ).</summary>
    public string Note { get; set; } = "";
}

/// <summary>Данные результата shell_layered_sls в DataJson — полная картина трещин
/// (все полосы), не только победившая.</summary>
public sealed class ShellLayeredSlsResultData
{
    public ShellSectionTrace? Trace { get; set; }
    public List<ShellCrackStripResult> Strips { get; set; } = [];
    /// <summary>Индекс победившей записи в Strips; -1, если ни одна не растрескалась.</summary>
    public int GoverningIndex { get; set; } = -1;
    public double AcrcMaxMm { get; set; }
    public double AcrcLimMm { get; set; }
    public double Utilization { get; set; }
    public bool Passed { get; set; }
    public bool Converged { get; set; } = true;
    /// <summary>Раскрытие по п. 8.2.7 (задача с <see cref="ShellLayeredSlsParams.Combine827"/>); null — ручной φ1.</summary>
    public ShellLayeredSlsCombination? Combination { get; set; }
    /// <summary>Общие числовые переменные результата для отчёта.</summary>
    public Dictionary<string, double> Variables { get; set; } = [];
    /// <summary>Сошедшееся НДС (ε₀x, ε₀y, γ₀xy, κx, κy, κxy) — для эпюр по толщине;
    /// null у результатов, сохранённых до появления эпюр.</summary>
    public double[]? StrainState { get; set; }
    /// <summary>Центры тяжести по секущим жёсткостям (мм от срединной плоскости).</summary>
    public double ZcxSecMm { get; set; }
    public double ZcySecMm { get; set; }
}

/// <summary>
/// Задача «Ширина раскрытия трещин слоистой пластины» (SLS): одно состояние усилий,
/// полная картина трещин (все армслои × X/Y). Без комбинации длительного/
/// непродолжительного раскрытия (п. 8.2.7) — φ1 задаётся вручную.
/// </summary>
public sealed class ShellLayeredSlsHandler : ITaskHandler
{
    public string Kind => "shell_layered_sls";

    /// <summary>
    /// Диаграммы бетона и арматуры SLS-расчёта. П. 6.1.26: всегда CalcType.N,
    /// независимо от task.CalcType. Используется и вью результата для эпюр —
    /// они должны строиться на тех же диаграммах, что и НДС.
    /// </summary>
    public static (Diagramm cDiag, Diagramm rDiag) ResolveDiagrams(
        PlateSection plate, Material concreteMat, Material rebarMat)
    {
        var cDiag = concreteMat.GetDiagramms(plate.ConcreteDiagramType)?[CalcType.N]
            ?? concreteMat.GetDiagramms(DiagrammType.L3)?[CalcType.N]
            ?? throw new InvalidOperationException("Диаграмма бетона не построена.");
        var rDiag = rebarMat.GetDiagramms(
                DiagrammCompatibility.Coerce(rebarMat.Type, DiagrammType.L2))?[CalcType.N]
            ?? throw new InvalidOperationException("Диаграмма арматуры не построена.");
        return (cDiag, rDiag);
    }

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
            var concreteMat = ctx.Database.Materials.FirstOrDefault(m => m.Id == plate.ConcreteMaterialId)
                ?? throw new InvalidOperationException($"Материал бетона id={plate.ConcreteMaterialId} не найден.");
            var rebarMat = ctx.Database.Materials.FirstOrDefault(m => m.Id == plate.RebarMaterialId)
                ?? throw new InvalidOperationException($"Материал арматуры id={plate.RebarMaterialId} не найден.");

            var p = ShellLayeredSlsParams.Parse(task.ParamsJson);
            var shell = new ShellLoadItem
            {
                Nx = p.Nx, Ny = p.Ny, Nxy = p.Nxy,
                Mx = p.Mx, My = p.My, Mxy = p.Mxy,
            };

            var (cDiag, rDiag) = ResolveDiagrams(plate, concreteMat, rebarMat);

            // П. 8.2.7, как проверка по КЭ: раскрытие и НДС — общим расчётом, полосы ниже — для картины трещин.
            LayeredSlsOutcome? combined = p.Combine827
                ? FemCheckRunner.LayeredSls(plate, shell, p.LongItem, p.LtFraction, concreteMat, rebarMat,
                    task.CalcType == CalcType.NL ? CalcType.NL : CalcType.N, plate.ConcreteDiagramType,
                    p.Phi2, p.AcrcLimMm, p.SigmaSCrc, p.WplGamma)
                : null;
            if (combined != null) plate = combined.Section;

            var solver = new ShellStrainSolver(plate, cDiag, rDiag);
            double[] target = [shell.Nx, shell.Ny, shell.Nxy, shell.Mx, shell.My, shell.Mxy];
            var solveResult = solver.Solve(target);

            if (!solveResult.Converged || combined is { Converged: false })
            {
                return new CalcResult
                {
                    TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
                    Created = created, Status = "not_converged",
                    DataJson = JsonSerializer.Serialize(new ShellLayeredSlsResultData { Converged = false }),
                };
            }

            // Материальные характеристики также всегда CalcType.N (п. 6.1.26).
            var cCh = concreteMat.GetChars(CalcType.N);
            if (cCh == null)
                throw new InvalidOperationException("Характеристики бетона CalcType.N не найдены.");
            var rCh = rebarMat.GetChars(CalcType.N);
            if (rCh == null)
                throw new InvalidOperationException("Характеристики арматуры CalcType.N не найдены.");

            // П. 8.2.8/8.2.14 — M_crc по деформационной модели вместо Rbt·γ·Wred; п. 8.2.18 —
            // σs,crc в том же сечении с трещиной при M = M_crc. Обе величины даёт один поиск.
            var crackingSolver = new ShellCrackingSolver(plate, cDiag, rDiag);

            // По п. 8.2.7 картина трещин — от полной нагрузки: φ1 = 1,0 (acrc2), у NL — 1,4.
            double phi1 = combined == null ? p.Phi1 : task.CalcType == CalcType.NL ? 1.4 : 1.0;
            var strips = ShellLayeredCrackWidth.ComputeAll(
                plate, shell, solveResult.StrainState, cCh, rCh,
                phi1, p.Phi2, p.SigmaSCrc, p.WplGamma,
                (t, alongX) => crackingSolver.Solve(t, alongX)).ToList();
            var governing = strips.Where(s => s.Cracked).OrderByDescending(s => s.AcrcMm).FirstOrDefault();
            int governingIndex = governing != null ? strips.IndexOf(governing) : -1;
            double acrcMax = combined?.AcrcMm ?? governing?.AcrcMm ?? 0.0;
            double utilization = combined?.Utilization ?? (p.AcrcLimMm > 1e-12 ? acrcMax / p.AcrcLimMm : 0.0);
            bool passed = utilization <= 1.0;

            var st = solveResult.StrainState;
            var sec = plate.ComputeSecant(st, cDiag, rDiag);

            var data = new ShellLayeredSlsResultData
            {
                Trace = ShellSectionTrace.Capture(plate, concreteMat, rebarMat, cDiag, rDiag, null, null, target, solveResult, sec),
                StrainState = [st.Eps0x, st.Eps0y, st.Gamma0xy, st.Kx, st.Ky, st.Kxy],
                ZcxSecMm = sec.ZcxMm,
                ZcySecMm = sec.ZcyMm,
                Strips = strips,
                GoverningIndex = governingIndex,
                AcrcMaxMm = acrcMax,
                AcrcLimMm = p.AcrcLimMm,
                Utilization = utilization,
                Passed = passed,
                Converged = true,
                Combination = combined == null ? null : new ShellLayeredSlsCombination
                {
                    Acrc1Mm = combined.Acrc1, Acrc2Mm = combined.Acrc2, Acrc3Mm = combined.Acrc3,
                    LongSource = p.Long != null ? "row" : p.LtFraction > 1e-9 ? "share" : "none",
                    LtFraction = p.LtFraction,
                    Note = combined.Description,
                },
                Variables = new Dictionary<string, double>
                {
                    ["phi1"] = phi1,
                    ["phi2"] = p.Phi2,
                    ["acrc_lim_mm"] = p.AcrcLimMm,
                    ["acrc_max_mm"] = acrcMax,
                    ["utilization"] = utilization,
                },
            };

            return new CalcResult
            {
                TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
                Created = created, Status = passed ? "ok" : "not_passed",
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
}

/// <summary>Задача «Ширина раскрытия трещин слоистой пластины» (SLS), по набору усилий.
/// На строку — только победившая полоса, детализация — только для определяющей строки, чтобы не раздувать DataJson.</summary>
public sealed class ShellLayeredSlsBatchHandler : ITaskHandler
{
    public string Kind => "shell_layered_sls_batch";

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
            var concreteMat = ctx.Database.Materials.FirstOrDefault(m => m.Id == plate.ConcreteMaterialId)
                ?? throw new InvalidOperationException($"Материал бетона id={plate.ConcreteMaterialId} не найден.");
            var rebarMat = ctx.Database.Materials.FirstOrDefault(m => m.Id == plate.RebarMaterialId)
                ?? throw new InvalidOperationException($"Материал арматуры id={plate.RebarMaterialId} не найден.");
            var forceSet = ctx.Database.ForceSets.FirstOrDefault(fs => fs.Id == task.ForceSetId)
                ?? throw new InvalidOperationException($"Набор усилий id={task.ForceSetId} не найден.");
            if (forceSet.ShellItems.Count == 0)
                throw new InvalidOperationException($"Набор усилий «{forceSet.Tag}» не содержит строк для пластин.");

            var p = ShellLayeredSlsParams.Parse(task.ParamsJson);
            var cCh = concreteMat.GetChars(CalcType.N)
                ?? throw new InvalidOperationException("Характеристики бетона CalcType.N не найдены.");
            var rCh = rebarMat.GetChars(CalcType.N)
                ?? throw new InvalidOperationException("Характеристики арматуры CalcType.N не найдены.");
            var (cDiag, rDiag) = ShellLayeredSlsHandler.ResolveDiagrams(plate, concreteMat, rebarMat);

            // Один поиск состояния трещинообразования на сечение (см. одиночную задачу);
            // сам решатель кэша не держит, но и не зависит от набора усилий.
            var crackingSolver = new ShellCrackingSolver(plate, cDiag, rDiag);

            var items = forceSet.ShellItems;
            var rows = new object[items.Count];
            var okArr = new bool[items.Count];
            var verdicts = new BatchRowVerdict[items.Count];
            int? best = null;
            Func<object>? detail = null;
            BatchProgress.ForEachRow(items.Count, settings, ctx, i =>
            {
                var si = items[i];
                var (nx, ny, nxy) = p.AutoStressToForce
                    ? si.ResolveN(plate.H)
                    : (si.Nx, si.Ny, si.Nxy);
                var shell = new ShellLoadItem
                {
                    Num = si.Num, Label = si.Label,
                    Nx = nx, Ny = ny, Nxy = nxy,
                    Mx = si.Mx, My = si.My, Mxy = si.Mxy,
                };

                var solver = new ShellStrainSolver(plate, cDiag, rDiag);
                double[] target = [shell.Nx, shell.Ny, shell.Nxy, shell.Mx, shell.My, shell.Mxy];
                var solveResult = solver.Solve(target);
                IReadOnlyList<ShellCrackStripResult> strips = [];
                string rowStatus;
                double? acrcMm = null;
                double? angle = null;
                string direction = "";
                string face = "";

                if (!solveResult.Converged)
                {
                    rowStatus = "not_converged";
                }
                else
                {
                    strips = ShellLayeredCrackWidth.ComputeAll(
                        plate, shell, solveResult.StrainState, cCh, rCh,
                        p.Phi1, p.Phi2, p.SigmaSCrc, p.WplGamma,
                        (t, alongX) => crackingSolver.Solve(t, alongX));
                    var worst = strips.Where(s => s.Cracked).MaxBy(s => s.AcrcMm);
                    acrcMm = worst?.AcrcMm ?? 0.0;
                    angle = worst?.CrackAngleDeg;
                    direction = worst?.Direction ?? "";
                    face = worst is null ? "" : (worst.IsTop ? "верх" : "низ");
                    bool passed = p.AcrcLimMm > 1e-12
                        ? acrcMm.Value / p.AcrcLimMm <= 1.0
                        : true;
                    rowStatus = passed ? "ok" : "not_passed";
                }

                okArr[i] = rowStatus == "ok";
                verdicts[i] = ShellLayeredBatchVerdicts.Sls(solveResult.Converged, solveResult.Residual,
                    acrcMm ?? 0.0, p.AcrcLimMm, direction, face);
                lock (verdicts)
                {
                    if (BatchVerdictSummary.IsGoverning(verdicts, i, best))
                    {
                        best = i;
                        detail = () => new ShellLayeredSlsResultData
                        {
                            Trace = ShellSectionTrace.Capture(plate, concreteMat, rebarMat, cDiag, rDiag, null, null, target, solveResult),
                            Strips = strips.ToList(),
                            GoverningIndex = strips.ToList().FindIndex(s => s.Cracked && s.AcrcMm == acrcMm),
                            AcrcMaxMm = acrcMm!.Value, AcrcLimMm = p.AcrcLimMm,
                            Utilization = verdicts[i].Util!.Value, Passed = rowStatus == "ok",
                        };
                    }
                }
                rows[i] = new
                {
                    num = si.Num,
                    label = si.Label,
                    elem = si.SourceElementNum,
                    status = rowStatus,
                    acrc_mm = acrcMm,
                    crack_angle_deg = angle,
                    direction,
                    face,
                    verdict = verdicts[i].ToJson(),
                };
            });

            int okCount = okArr.Count(x => x);
            bool allOk = okCount == rows.Length;
            var data = new
            {
                all_ok = allOk, ok_count = okCount, total = rows.Length,
                acrc_lim_mm = p.AcrcLimMm,
                governing_num = best is int index ? items[index].Num : (int?)null,
                governing_detail = detail?.Invoke(),
                verdict_summary = BatchVerdictSummary.ToJson(verdicts, items.Select(si => si.Num).ToList()),
                rows,
            };
            return new CalcResult
            {
                TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
                Created = created, Status = BatchVerdictSummary.PackageStatus(verdicts),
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
}

/// <summary>Причина строки пакетов слоистой пластины (ПС1 — деформации, ПС2 — ширина трещин).</summary>
internal static class ShellLayeredBatchVerdicts
{
    /// <summary>ПС1: Кисп и критерий решателя проверки; несходимость НДС — «не сошлось», а не «не проходит».</summary>
    public static BatchRowVerdict Uls(ShellLayeredCheck.Result chk)
        => !chk.Converged
            ? BatchRowVerdict.NotConverged(
                $"НДС слоистой оболочки не найден за {chk.Iterations} ит. (невязка {BatchVerdictText.N(chk.Residual, 3)})")
            : new BatchRowVerdict(chk.Passed ? BatchRowStatus.Ok : BatchRowStatus.NotPassed,
                chk.Utilization, "shell_uls", chk.Formula, chk.Description);

    /// <summary>ПС2: acrc ≤ acrc,ult (п. 8.2.6, (8.118)); направление и грань — в тексте.</summary>
    public static BatchRowVerdict Sls(bool converged, double residual, double acrcMm, double acrcLimMm,
        string direction, string face)
    {
        if (!converged)
            return BatchRowVerdict.NotConverged($"НДС слоистой оболочки не найден (невязка {BatchVerdictText.N(residual, 3)})");
        double u = acrcLimMm > 1e-12 ? acrcMm / acrcLimMm : 0.0;
        string where = direction.Length > 0 ? $", {direction} / {face}" : "";
        string cmp = u > BatchRowVerdict.Threshold ? ">" : "≤";
        return BatchRowVerdict.Worst(new BatchCriterion("acrc", u, "п. 8.2.6, (8.118)",
            $"acrc = {BatchVerdictText.F3(acrcMm)} мм {cmp} acrc,ult = {BatchVerdictText.F3(acrcLimMm)} мм{where}"));
    }
}
