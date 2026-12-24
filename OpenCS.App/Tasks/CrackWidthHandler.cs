using System;
using System.Linq;
using System.Text.Json;
using CScore;
using CScore.Sp63;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>
/// Обработчик задачи «Ширина раскрытия трещин» на одну строку усилий («полная» нагрузка).
/// Длительная часть — по CrackWidthTaskParams.ForcesMode: total_only / share / manual / force_item_long.
/// </summary>
public sealed class CrackWidthHandler : ITaskHandler
{
    public string Kind => "crack_width";

    public CalcResult Run(CalcTask task, CrossSection section, LoadItem item, CalcSettings settings, TaskRunContext? ctx = null)
    {
        var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            section.ResolveAndBuildDiagramms(settings.Sp63DescEtaMin,
                pool: ctx?.Database?.Diagrams,
                rebarDifferentialDiagram: settings.RebarDifferentialDiagram, ekbEtaMin: settings.EkbDescEtaMin);

            var p = CrackWidthTaskParams.Parse(task.ParamsJson);

            double nTotal = item.N, mxTotal = item.Mx, myTotal = item.My;
            double mxLong, myLong;

            switch (p.ForcesMode)
            {
                case "share":
                    mxLong = mxTotal * p.LongShare;
                    myLong = myTotal * p.LongShare;
                    break;
                case "manual":
                    mxLong = p.MxLongManual ?? 0.0;
                    myLong = p.MyLongManual ?? 0.0;
                    break;
                case "force_item_long":
                {
                    if (ctx?.Database is null)
                        throw new InvalidOperationException("Для режима force_item_long требуется контекст с DatabaseService.");
                    if (p.ForceSetLongId is null || p.ForceItemLongId is null)
                        throw new InvalidOperationException("Не выбрана строка длительной нагрузки (force_item_long).");

                    var longSet = ctx.Database.ForceSets.FirstOrDefault(fs => fs.Id == p.ForceSetLongId.Value)
                        ?? throw new InvalidOperationException($"Набор усилий id={p.ForceSetLongId} не найден.");
                    var longItem = longSet.Items.FirstOrDefault(i => i.Id == p.ForceItemLongId.Value)
                        ?? throw new InvalidOperationException($"Строка усилия id={p.ForceItemLongId} не найдена в наборе '{longSet.Tag}'.");

                    mxLong = longItem.Mx;
                    myLong = longItem.My;
                    break;
                }
                default: // "total_only" и неизвестные значения
                    mxLong = mxTotal;
                    myLong = myTotal;
                    break;
            }

            double mxLongIn = mxLong, myLongIn = myLong, mxTotalIn = mxTotal, myTotalIn = myTotal;
            object? etaData = null;

            var etaParams = LimitForceParams.Parse(task.ParamsJson);
            if (etaParams.EtaEnabled)
            {
                double psiX = CrackWidthEta.AutoPsi(mxLongIn, mxTotalIn);
                double psiY = CrackWidthEta.AutoPsi(myLongIn, myTotalIn);
                double threshold = etaParams.EtaSlendernessThreshold
                    ?? EccentricityAmplifier.SlendernessThreshold;

                bool ten = settings.ResolveConcreteTension(CalcType.N);
                var strainSolver = new StrainSolver(section, CalcType.N,
                    ten: ten,
                    tol: settings.NewtonTolerance,
                    maxIter: settings.NewtonMaxIter,
                    h: settings.NewtonDeltaH,
                    centralJacobian: settings.NewtonJacobian == "central");

                var wiring = RodEtaWiring.Apply(
                    section, nTotal, mxTotalIn, myTotalIn,
                    etaParams.EtaL0x, etaParams.EtaL0y,
                    psiX, psiY,
                    etaParams.EtaIterative,
                    (mx, my) => strainSolver.Solve(nTotal, mx, my),
                    threshold);

                var scaled = CrackWidthEta.ScaleLongTotal(
                    mxLongIn, mxTotalIn, myLongIn, myTotalIn, wiring.MxEff, wiring.MyEff);
                mxLong = scaled.MxLongEff;
                mxTotal = scaled.MxTotalEff;
                myLong = scaled.MyLongEff;
                myTotal = scaled.MyTotalEff;

                etaData = new
                {
                    mode = etaParams.EtaIterative ? "iterative" : "formula",
                    slendernessThreshold = threshold,
                    psiX,
                    psiY,
                    mxOriginal = mxTotalIn,
                    myOriginal = myTotalIn,
                    mxLongOriginal = mxLongIn,
                    myLongOriginal = myLongIn,
                    l0x = StrainStateJsonHelper.FiniteRounded(wiring.X.L0, 4),
                    hx = StrainStateJsonHelper.FiniteRounded(wiring.X.H, 4),
                    ix  = StrainStateJsonHelper.FiniteRounded(wiring.X.I, 4),
                    radiusFallbackX = wiring.X.RadiusFromBoundingBox,
                    slendernessX = wiring.X.I > 1e-9
                        ? StrainStateJsonHelper.FiniteRounded(wiring.X.L0 / wiring.X.I, 2)
                        : (double?)null,
                    dX = StrainStateJsonHelper.FiniteRounded(wiring.X.D, 2),
                    etaX = StrainStateJsonHelper.FiniteRounded(wiring.X.Eta, 6),
                    ncrX = StrainStateJsonHelper.FiniteRounded(wiring.X.Ncr, 4),
                    slenderX = wiring.X.Slender,
                    stableX = wiring.X.Stable,
                    extrapolationFailedX = wiring.X.ExtrapolationFailed,
                    etaHistoryX = StrainStateJsonHelper.FiniteRoundedArray(wiring.X.EtaHistory, 6),
                    l0y = StrainStateJsonHelper.FiniteRounded(wiring.Y.L0, 4),
                    hy = StrainStateJsonHelper.FiniteRounded(wiring.Y.H, 4),
                    iy  = StrainStateJsonHelper.FiniteRounded(wiring.Y.I, 4),
                    radiusFallbackY = wiring.Y.RadiusFromBoundingBox,
                    slendernessY = wiring.Y.I > 1e-9
                        ? StrainStateJsonHelper.FiniteRounded(wiring.Y.L0 / wiring.Y.I, 2)
                        : (double?)null,
                    dY = StrainStateJsonHelper.FiniteRounded(wiring.Y.D, 2),
                    etaY = StrainStateJsonHelper.FiniteRounded(wiring.Y.Eta, 6),
                    ncrY = StrainStateJsonHelper.FiniteRounded(wiring.Y.Ncr, 4),
                    slenderY = wiring.Y.Slender,
                    stableY = wiring.Y.Stable,
                    extrapolationFailedY = wiring.Y.ExtrapolationFailed,
                    etaHistoryY = StrainStateJsonHelper.FiniteRoundedArray(wiring.Y.EtaHistory, 6),
                };
            }

            var calcCrc = task.CalcType is CalcType.N or CalcType.NL ? task.CalcType : CalcType.N;
            var prestress = PrestressActionsJsonModel.From(section.PrestressActions(
                null, calcCrc, settings.ResolveConcreteTension(calcCrc)));
            // Образование трещин — по трёхлинейной диаграмме бетона (п. 6.1.24), раскрытие — по диаграмме области.
            var crcSection = CrackFormationSection.For(section, settings.Sp63DescEtaMin,
                ctx?.Database?.Diagrams, settings.RebarDifferentialDiagram, settings.EkbDescEtaMin);
            var solver = new CrackWidthSolver(section,
                calcCrc: calcCrc, calcService: CalcType.N,
                calcServiceLong: p.LongPartUseNL ? CalcType.NL : (CalcType?)null,
                phi2: p.Phi2,
                acrcUltLong: p.AcrcUltLong, acrcUltShort: p.AcrcUltShort,
                sp63EtaMin: settings.Sp63DescEtaMin,
                psiSMethod: settings.ResolvePsiSMethod(), ekbEtaMin: settings.EkbDescEtaMin,
                crackFormationSection: crcSection);

            var res = solver.Compute(N: nTotal, mxLong: mxLong, mxTotal: mxTotal, myLong: myLong, myTotal: myTotal);
            var plane = res.PlaneLong ?? res.PlaneTotal;
            // Центральное растяжение (ни полного, ни длительного момента): Mcrc при заданной N
            // вырожден — образование трещин проверяется по N > N_crc (ф. 8.117).
            var axial = CentralTensionCracking.TryRun(crcSection, calcCrc, nTotal,
                Math.Abs(mxTotal) + Math.Abs(mxLong), Math.Abs(myTotal) + Math.Abs(myLong));

            var data = new
            {
                N = nTotal,
                Mx_long = Math.Round(mxLong, 4),
                Mx_total = Math.Round(mxTotal, 4),
                My_long = Math.Round(myLong, 4),
                My_total = Math.Round(myTotal, 4),
                Mx_long_input = Math.Round(mxLongIn, 4),
                Mx_total_input = Math.Round(mxTotalIn, 4),
                My_long_input = Math.Round(myLongIn, 4),
                My_total_input = Math.Round(myTotalIn, 4),
                cracked = res.Cracked,
                acrc_long = Math.Round(res.AcrcLong, 4),
                acrc_short = Math.Round(res.AcrcShort, 4),
                acrc_ult_long = res.AcrcUltLong,
                acrc_ult_short = res.AcrcUltShort,
                passed_long = res.PassedLong,
                passed_short = res.PassedShort,
                Mcrc = Math.Round(res.Mcrc, 4),
                Mx_crc = Math.Round(res.MxCrc, 4),
                My_crc = Math.Round(res.MyCrc, 4),
                crc_converged = res.CrcConverged,
                eps_max_tension = Math.Round(res.EpsMaxTension, 8),
                eps_tension_limit = Math.Round(res.EpsTensionLimit, 8),
                h0 = Math.Round(res.H0 * 1000.0, 1),
                a = Math.Round(res.A * 1000.0, 1),
                h = Math.Round(res.H * 1000.0, 1),
                xt = StrainStateJsonHelper.FiniteRounded(res.Xt * 1000.0, 1),
                xt_eff = StrainStateJsonHelper.FiniteRounded(res.XtEff * 1000.0, 1),
                onset_by_axial_force = res.OnsetByAxialForce,
                central_tension = axial != null,
                N_crc = axial is { Converged: true } ? axial.NCrc : Math.Round(res.NCrc, 4),
                sigma_s_total = Math.Round(res.SigmaSTotal / 1000.0, 2),
                rs_ser = Math.Round(res.RsSer / 1000.0, 2),
                util_steel = Math.Round(res.UtilSteel, 4),
                passed_steel = res.PassedSteel,
                util_concrete = Math.Round(res.UtilConcrete, 4),
                sigma_s = Math.Round(res.SigmaS / 1000.0, 2),
                sigma_s_crc = Math.Round(res.SigmaSCrc / 1000.0, 2),
                sigma_s_crc2 = Math.Round(res.SigmaSCrc2 / 1000.0, 2),
                psi_s = Math.Round(res.PsiS, 4),
                psi_s2 = Math.Round(res.PsiS2, 4),
                acrc1 = Math.Round(res.Acrc1, 4),
                acrc2 = Math.Round(res.Acrc2, 4),
                acrc3 = Math.Round(res.Acrc3, 4),
                ls = Math.Round(res.Ls * 1000.0, 2),
                ds_eq = Math.Round(res.DsEq * 1000.0, 2),
                As_tens = Math.Round(res.AsTens * 1e4, 4),
                Abt = Math.Round(res.Abt * 1e4, 2),
                // Плоскость длительной нагрузки; если трещины образует только полная — полной.
                e0 = plane.HasValue ? Math.Round(plane.Value.e0, 8) : (double?)null,
                ky = plane.HasValue ? Math.Round(plane.Value.ky, 8) : (double?)null,
                kz = plane.HasValue ? Math.Round(plane.Value.kz, 8) : (double?)null,
                plane_is_total = !res.PlaneLong.HasValue && res.PlaneTotal.HasValue,
                plane_converged = plane.HasValue,
                total_converged = res.TotalConverged,
                acrc_by_rebar = res.AcrcByRebar.Select(e => new
                {
                    x = Math.Round(e.X * 1000.0, 2),
                    y = Math.Round(e.Y * 1000.0, 2),
                    psi_s = Math.Round(e.PsiS, 4),
                    acrc_long_mm = Math.Round(e.AcrcLongMm, 4),
                    psi_s2 = Math.Round(e.PsiS2, 4),
                    acrc_short_mm = Math.Round(e.AcrcShortMm, 4)
                }).ToArray(),
                eta = etaData,
                prestress
            };

            return new CalcResult
            {
                TaskId = task.Id,
                TaskKind = task.Kind,
                TaskTag = task.Tag,
                Created = created,
                // Трещины есть, а НДС с трещиной не найден — ширина не определена: «не сошлось», а не «не проходит».
                Status = res.Cracked && !plane.HasValue ? "not_converged"
                    : (res.PassedLong && res.PassedShort && res.PassedSteel) ? "ok" : "not_passed",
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
}
