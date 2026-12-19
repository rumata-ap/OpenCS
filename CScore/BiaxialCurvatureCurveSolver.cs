using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace CScore;

/// <summary>Режим продольной силы при скане диаграммы кривизна-момент.</summary>
public enum CurvatureNMode { Constant, Proportional }

/// <summary>
/// Способ расстановки вспомогательных точек участка диаграммы. На САМ путь не влияет —
/// он в обоих режимах идёт по лучу нагружения Mx:My = const — влияет только на то, где
/// на этом луче окажутся точки.
/// </summary>
public enum CurveStepMode
{
    /// <summary>Равномерно по модулю кривизны (по умолчанию).</summary>
    ByCurvature,
    /// <summary>Равномерно по целевому вектору усилий.</summary>
    ByMoment
}

/// <summary>Одна точка составной диаграммы кривизна-момент.</summary>
public sealed class BiaxialCurveScanPoint
{
    public double N { get; set; }
    public double Mx { get; set; }
    public double My { get; set; }
    public double E0 { get; set; }
    public double Ky { get; set; }
    public double Kz { get; set; }
    /// <summary>
    /// Значение параметра скана в ЭТОЙ точке: величина кривизны |κ| вдоль луча (режим
    /// Constant) или коэффициент нагрузки λ (режим Proportional). Используется как единая
    /// точка отсчёта для продолжения скана после контрольных точек — критично для режима
    /// Proportional, где λ_crc, как правило, НЕ равен 1.0 (см. блокер 2 ревью плана
    /// 2026-08-17-biaxial-moment-curvature-plan-review.md).
    /// </summary>
    public double T { get; set; }
    /// <summary>1 — до трещины, 2 — пересчётная точка, 3 — до текучести, 4 — до предела.</summary>
    public int Segment { get; set; }
    public bool Converged { get; set; }
    public bool PsiActive { get; set; }
    /// <summary>true, если |Mx| или |My| превышают эталонный предел без ψs (UltimateReference) —
    /// значение точки НЕ изменяется, это только визуальная маркировка "посчитано, но не имеет
    /// физического смысла".</summary>
    public bool NonPhysical { get; set; }
}

/// <summary>Результат расчёта составной диаграммы кривизна-момент для двухплоскостного изгиба.</summary>
public sealed class BiaxialCurvatureCurveResult
{
    public bool HasMx { get; set; }
    public bool HasMy { get; set; }
    public CurvatureNMode NMode { get; set; }
    public bool UsePsi { get; set; }
    public List<BiaxialCurveScanPoint> Points { get; } = [];

    public BiaxialCurveScanPoint? Cracking { get; set; }
    public BiaxialCurveScanPoint? CrackTransitionPoint { get; set; }
    public BiaxialCurveScanPoint? Yield { get; set; }
    public BiaxialCurveScanPoint? Ultimate { get; set; }
    public BiaxialCurveScanPoint? UltimateReference { get; set; }

    public double Ea0 { get; set; }
    public double B0x { get; set; }
    public double B0y { get; set; }

    /// <summary>
    /// true, если крайняя растягивающая деформация бетона превышает предел уже в состоянии
    /// без внешнего момента (точка "0") — сечение треснуло от одного обжатия. Участка "1"
    /// у такого сечения нет, а найденная точка трещинообразования относится к
    /// противоположной грани и физического смысла не имеет.
    /// </summary>
    public bool CrackedAtZeroLoad { get; set; }

    /// <summary>Начальное состояние найдено только по осевому равновесию.</summary>
    public bool AxialStartOnly { get; set; }
    /// <summary>Вместо несошедшейся конечной точки использован эталон без ψs.</summary>
    public bool ReferenceFallback { get; set; }
    /// <summary>Порог и фактическая деформация бетона на загружаемой грани.</summary>
    public double? TensionLimit { get; set; }
    public double? TensionAtCracking { get; set; }
    /// <summary>Порог и максимальная полная деформация растянутой арматуры в точке текучести.</summary>
    public double? YieldLimit { get; set; }
    public double? StrainAtYield { get; set; }

    /// <summary>"ok" | "partial" | "error" — см. спеку, раздел "Технические примечания".</summary>
    public string Status { get; set; } = "error";
}

/// <summary>
/// Строит составную диаграмму кривизна-момент (участки: до трещины / пересчётная точка /
/// до текучести / до предела несущей способности) по нелинейной деформационной модели
/// СП 63.13330 п. 8.2.23-8.2.32, для произвольного (в т.ч. двухплоскостного) направления
/// изгиба и в двух режимах продольной силы. Обобщение StrainTest/Example47Curvature.cs
/// (диагностический прототип для одноосного случая при N=0). Единицы: кН, кН·м, м, 1/м.
/// </summary>
public sealed class BiaxialCurvatureCurveSolver
{
    readonly CrossSection _section;
    readonly CalcType _calcCrc;
    readonly CalcType _calcService;
    readonly double _solverTol;
    readonly int _solverMaxIter;
    readonly double _solverH;
    readonly bool _centralJacobian;
    readonly int _auxPointsPerSegment;
    readonly CurveStepMode _stepMode;
    readonly bool _elasticBaseWithoutRebar;
    readonly CancellationToken _cancellationToken;

    const double DirectionEps = 1e-9;

    /// <param name="elasticBaseWithoutRebar">
    /// База упругой жёсткости (Ea0/B0x/B0y), на которую нормируются коэффициенты снижения
    /// жёсткости. `true` — только неарматурные области (голое упругое бетонное сечение):
    /// так база совпадает с линейными жёсткостями стержня в упругом МКЭ, где арматура не
    /// задаётся. `false` — приведённое сечение бетон + арматура.
    /// </param>
    public BiaxialCurvatureCurveSolver(
        CrossSection section,
        CalcType calcCrc = CalcType.N,
        CalcType calcService = CalcType.N,
        double solverTol = 0.5,
        int solverMaxIter = 80,
        double solverH = 1e-7,
        bool centralJacobian = true,
        int auxPointsPerSegment = 10,
        CurveStepMode stepMode = CurveStepMode.ByCurvature,
        bool elasticBaseWithoutRebar = true,
        CancellationToken cancellationToken = default)
    {
        _section = section ?? throw new ArgumentNullException(nameof(section));
        _calcCrc = calcCrc;
        _calcService = calcService;
        _solverTol = solverTol;
        _solverMaxIter = solverMaxIter;
        _solverH = solverH;
        _centralJacobian = centralJacobian;
        _auxPointsPerSegment = auxPointsPerSegment < 0 ? 0 : auxPointsPerSegment;
        _stepMode = stepMode;
        _elasticBaseWithoutRebar = elasticBaseWithoutRebar;
        _cancellationToken = cancellationToken;
    }

    public BiaxialCurvatureCurveResult Compute(
        double N0, double Mx0, double My0, CurvatureNMode nMode, bool usePsi)
    {
        var result = new BiaxialCurvatureCurveResult
        {
            HasMx = Math.Abs(Mx0) > DirectionEps,
            HasMy = Math.Abs(My0) > DirectionEps,
            NMode = nMode,
            UsePsi = usePsi
        };

        if (!result.HasMx && !result.HasMy)
        {
            result.Status = "error";
            return result;
        }

        (result.Ea0, result.B0x, result.B0y) = ComputeElasticStiffness();

        // Зона догружения — точки, которые РАСТЯГИВАЕТ внешняя нагрузка. Нужна как для поиска
        // точки трещинообразования, так и для предпроверки "предел раньше трещины": у сильно
        // обжатого сечения выгиб от преднапряжения растягивает противоположную грань, и она
        // может треснуть ещё до приложения нагрузки. Без этого фильтра критерий (максимум
        // растяжения по всему контуру) садился на уже треснувшую грань, и трещинообразованием
        // объявлялся момент, при котором нагрузка ВОЗВРАЩАЕТ её деформацию к пределу.
        var loadedTensionZone = CrackingSolver.LoadedTensionZone(
            _section, N0, Mx0, My0, nAtZeroMoment: nMode == CurvatureNMode.Constant ? N0 : 0.0);

        // Предпроверка "предел раньше трещины" (ten=true LimitForceSolverFast) — точный
        // event-solve, см. спеку "Обнаружение нет трещины / предел раньше трещины".
        var tensionCracker = new CrackingSolver(_section, _calcCrc, solverTol: _solverTol, solverMaxIter: _solverMaxIter, solverH: _solverH,
            tensionZone: loadedTensionZone);
        double tensionLimit;
        try { tensionLimit = tensionCracker.TensionLimit(); }
        catch (InvalidOperationException)
        {
            result.Status = "error";
            return result;
        }

        if (double.IsFinite(tensionLimit)) result.TensionLimit = tensionLimit;
        LimitForceResult? ultTen = null;
        try
        {
            var tenSolver = new LimitForceSolverFast(_section, _calcCrc, ten: true);
            ultTen = nMode == CurvatureNMode.Constant
                ? tenSolver.MomentFactor(N0, Mx0, My0)
                : tenSolver.AllFactor(N0, Mx0, My0);
        }
        catch (InvalidOperationException) { ultTen = null; }

        // Точка "0" (t=0) — состояние БЕЗ внешнего момента: равновесие (N_target, 0, 0) при
        // полностью свободной плоскости деформаций. N_target = N0 (Constant) или 0.0
        // (Proportional, т.к. в этом режиме t=0 соответствует λ=0).
        //
        // Прежняя реализация фиксировала Ky=Kz=0 и решала одномерно только N(e0)=N_target.
        // Для преднапряжённого сечения это НЕ точка "без нагрузки": нулевая кривизна там
        // удерживается внешним моментом, равным моменту обжатия, и Integral() честно
        // возвращает его как Mx≠0 (преднапряжение входит в модель собственной деформацией
        // Fiber.Eps_p, поэтому Mx из Integral — это уже ВНЕШНИЙ момент). Кривая стартовала
        // из точки с большим ненулевым моментом, которая вдобавок не лежала на луче
        // нагружения (My=0 при заданном My0≠0).
        double zeroTargetN = nMode == CurvatureNMode.Constant ? N0 : 0.0;
        var zeroPoint = SolveFreeStatePoint(zeroTargetN, out bool zeroPointIsFallback);
        if (zeroPoint == null)
        {
            result.Status = "error";
            return result;
        }
        result.Points.Add(zeroPoint);

        // Точка "0", полученная fallback-ветвью, физически неверна (см. SolveFreeStatePoint):
        // кривая стартует не из состояния без момента. Результат в целом остаётся полезным
        // (трещинообразование, текучесть, предел считаются), но «ok» ему уже не полагается.
        bool degradedStart = zeroPointIsFallback;
        result.AxialStartOnly = degradedStart;

        // Сечение, треснувшее от одного обжатия: крайняя растягивающая деформация уже в
        // состоянии без внешнего момента превышает предел бетона на растяжение. Участка "1"
        // (до трещины) у такого сечения нет, а точка трещинообразования, которую всё равно
        // найдёт пин-решатель, относится к ПРОТИВОПОЛОЖНОЙ грани и физического смысла не
        // имеет. Расчёт не прерываем (нужны точки текучести и предела), но помечаем.
        //
        // Когда точка "0" получена fallback-ветвью (Ky=Kz=0), проверять по ней нельзя: там
        // выгиб от обжатия подавлен, и растяжения на грани нет по построению. Для этого
        // случая берём УПРУГУЮ плоскость свободного состояния — она считается в замкнутом
        // виде и от сходимости Ньютона не зависит. Ровно эта ситуация и возникает у
        // треснувшего от обжатия сечения: полный Ньютон там расходится, потому что бетон
        // уже на нисходящей ветви диаграммы растяжения.
        var zeroPlaneForCheck = zeroPointIsFallback
            ? _section.Guess(new Load { N = zeroTargetN, Mx = 0.0, My = 0.0 })
            : new Kurvature { e0 = zeroPoint.E0, ky = zeroPoint.Ky, kz = zeroPoint.Kz };
        result.CrackedAtZeroLoad = tensionCracker.MaxTensionStrain(zeroPlaneForCheck) >= tensionLimit;

        // Предпроверка идёт по ВСЕМУ контуру, не по зоне догружения: у сечения с трещиной от
        // обжатия предельная плоскость модели ten=true — это исчерпание уже при Mx≈0 (грань,
        // растянутая обжатием, стоит на нисходящей ветви диаграммы растяжения). По зоне
        // догружения растяжения там ещё нет, и ветка «предел раньше трещины» срабатывала бы
        // ложно, обрывая расчёт одной точкой.
        if (ultTen is { Converged: true, StrainPlane: Kurvature ultTenPlane } &&
            tensionCracker.MaxTensionStrain(ultTenPlane) < tensionLimit)
        {
            // Сечение исчерпывает несущую способность раньше образования трещины — единственный
            // узел результата. Развёртка — СЖАТЫЙ пин (не растянутый), "аналогично петле":
            // TensionPinSolverFast здесь физически неприменим (тот же аргумент, что и для
            // точки 0 — целевой момент несовместим с epsPin вблизи нуля на растянутой стороне).
            var load = _section.Integral(ultTenPlane, _calcCrc, ten: true, ca: true);
            var single = new BiaxialCurveScanPoint
            {
                N = load.N, Mx = load.Mx, My = load.My,
                E0 = ultTenPlane.e0, Ky = ultTenPlane.ky, Kz = ultTenPlane.kz,
                T = nMode == CurvatureNMode.Constant
                    ? Math.Sqrt(ultTenPlane.ky * ultTenPlane.ky + ultTenPlane.kz * ultTenPlane.kz)
                    : ultTen!.Factor,
                Segment = 1, Converged = true
            };
            result.Cracking = null;
            result.CrackTransitionPoint = null;
            result.Yield = null;
            result.Ultimate = single;
            result.UltimateReference = single;

            double epsCompressAtZero = ExtremeContourConcreteStrain(
                new Kurvature { e0 = zeroPoint.E0, ky = zeroPoint.Ky, kz = zeroPoint.Kz });
            double epsCompressAtUlt = ExtremeContourConcreteStrain(ultTenPlane);
            var compressionPinNoCrack = new CompressionPinSolverFast(_section, _calcCrc, ten: true,
                hDiff: _solverH, newtonMaxIter: _solverMaxIter);
            result.Points.AddRange(BuildCompressionSweep(
                compressionPinNoCrack, N0, Mx0, My0, nMode, zeroPoint, epsCompressAtZero, epsCompressAtUlt, single));
            MarkNonPhysicalPoints(result);
            result.Status = degradedStart ? "partial" : "ok";
            return result;
        }

        // Обычный путь: точка 1 через развёртку растянутого пина.
        var tensionPin = new TensionPinSolverFast(_section, _calcCrc, solverTol: _solverTol, newtonMaxIter: _solverMaxIter, hDiff: _solverH,
            tensionZone: loadedTensionZone);
        double dNdkCrack = nMode == CurvatureNMode.Constant ? 0.0 : N0;
        var crack = tensionPin.Solve(tensionLimit, N0, Mx0, My0, dNdkCrack, seed: null);
        if (!crack.Converged)
        {
            result.Status = "error";
            return result;
        }

        double crackT = nMode == CurvatureNMode.Constant
            ? Math.Sqrt(crack.Plane.ky * crack.Plane.ky + crack.Plane.kz * crack.Plane.kz)
            : SolveLambdaForCrack(crack, N0, Mx0, My0);
        var crackPoint = new BiaxialCurveScanPoint
        {
            N = crack.Load.N, Mx = crack.Load.Mx, My = crack.Load.My,
            E0 = crack.Plane.e0, Ky = crack.Plane.ky, Kz = crack.Plane.kz,
            T = crackT, Segment = 1, Converged = true
        };
        result.Cracking = crackPoint;
        double tension = tensionCracker.MaxTensionStrain(crack.Plane);
        if (double.IsFinite(tension)) result.TensionAtCracking = tension;
        result.Points.AddRange(BuildTensionSweep(zeroPoint, crackPoint));
        _cancellationToken.ThrowIfCancellationRequested();

        // Точка 2 — прямое равновесие на векторе усилий точки 1, ten=false, без ψs, без поиска.
        var point2Solver = new StrainSolver(_section, _calcService, ten: false, ca: true,
            tol: _solverTol, maxIter: _solverMaxIter, h: _solverH, centralJacobian: _centralJacobian);
        var plane2 = point2Solver.Solve(crackPoint.N, crackPoint.Mx, crackPoint.My,
            new Kurvature { e0 = crackPoint.E0, ky = crackPoint.Ky, kz = crackPoint.Kz });
        if (!point2Solver.Converged)
        {
            result.Status = "partial";
            return result;
        }
        var load2 = _section.Integral(plane2, _calcService, ten: false, ca: true);
        var transition = new BiaxialCurveScanPoint
        {
            N = load2.N, Mx = load2.Mx, My = load2.My,
            E0 = plane2.e0, Ky = plane2.ky, Kz = plane2.kz,
            T = 0.0, // T точки 2 — не в единицах уч.1/петли (офф-рэй), не используется как
                     // t-граница для уч.3/4 (там используется μ, не T)
            Segment = 2, Converged = true
        };
        result.CrackTransitionPoint = transition;

        // Петля нужна как отдельная диагностическая ветвь только для режима без ψs.
        // При включённом ψs точка 2 всё равно рассчитывается ниже: из неё берутся εs,crc,
        // но основная кривая должна продолжаться от точки образования трещины, как в
        // Example47Curvature, а не рисовать вспомогательный участок 1→2.
        if (!usePsi)
            result.Points.AddRange(BuildCrackLoopSweep(crackPoint, transition, nMode));
        _cancellationToken.ThrowIfCancellationRequested();

        // Точка 4 — LimitForceSolverFast, направление ОТ ТОЧКИ 2 (не от исходного (Mx0,My0)).
        LimitForceResult ult4;
        double n2ForUltimate;
        double mx2 = transition.Mx, my2 = transition.My;
        // Для одноосного входа (Mx0=0 или My0=0) соответствующая компонента точки 2 — чистый
        // численный шум порядка 1e-13 (StrainSolver сошёлся к цели, включающей такой же шум
        // из точки 1, а не к точному нулю). Downstream-солверы (LimitForceSolverFast,
        // GoverningPinSolverFast) трактуют (mx2,my2) как НАПРАВЛЕНИЕ через отношение Mx/My —
        // почти-нулевая, но не точно нулевая компонента делает это отношение вырожденным и
        // приводит к сходимости в паразитный корень (кривизна отличается в разы, появляется
        // ложная Kz≠0 у симметричного сечения). Обнуляем по known-input HasMx/HasMy, а не по
        // произвольному эпсилону — так корректно и для истинно малых, но НЕ нулевых входных
        // моментов двухплоскостного изгиба.
        if (!result.HasMx) mx2 = 0.0;
        if (!result.HasMy) my2 = 0.0;
        try
        {
            var ult4Solver = new LimitForceSolverFast(_section, _calcService, ten: false);
            if (nMode == CurvatureNMode.Constant)
            {
                n2ForUltimate = N0;
                ult4 = ult4Solver.MomentFactor(N0, mx2, my2);
            }
            else
            {
                n2ForUltimate = transition.N;
                ult4 = ult4Solver.AllFactor(transition.N, mx2, my2);
            }
        }
        catch (InvalidOperationException)
        {
            result.Status = "partial";
            return result;
        }

        if (!ult4.Converged || ult4.StrainPlane is not Kurvature ult4Plane)
        {
            result.Status = "partial";
            return result;
        }

        var ultimateReference = new BiaxialCurveScanPoint
        {
            N = ult4.NLimit, Mx = ult4.MxLimit, My = ult4.MyLimit,
            E0 = ult4Plane.e0, Ky = ult4Plane.ky, Kz = ult4Plane.kz,
            T = 1.0, Segment = 4, Converged = true
        };
        result.UltimateReference = ultimateReference;

        // Точка 3 (текучесть) — если существует.
        double yieldStrain = MinRebarYieldStrain();
        var governingSolver = new GoverningPinSolverFast(_section, _calcService, ten: false,
            hDiff: _solverH, newtonMaxIter: _solverMaxIter);
        var epsCrcForMain = usePsi ? EpsCrcByFiber(transition) : null;
        double dNdk34 = nMode == CurvatureNMode.Constant ? 0.0 : n2ForUltimate;

        var mainStartPoint = usePsi ? crackPoint : transition;
        var seedAtMainStart = new Kurvature
        {
            e0 = mainStartPoint.E0, ky = mainStartPoint.Ky, kz = mainStartPoint.Kz
        };
        var ultimatePoint = FlagNonPhysical(
            BuildUltimatePoint(governingSolver, n2ForUltimate, mx2, my2, dNdk34, seedAtMainStart, epsCrcForMain, ultimateReference, out bool fallback),
            ultimateReference, usePsi);
        result.ReferenceFallback = fallback;

        // Участки "3"/"4" идут по ЛУЧУ нагружения: mainStartPoint, yieldPoint и ultimatePoint
        // лежат на луче Mx:My = const, а линейная интерполяция между двумя точками одного
        // луча снова даёт луч. Поэтому и поиск точки текучести ведётся вдоль интерполяции
        // УСИЛИЙ — по кривизне он уводил точку 3 с луча (при косом изгибе направление
        // кривизны поворачивается), и через неё с луча съезжал весь участок.
        BiaxialCurveScanPoint? yieldPoint = null;
        if (!double.IsPositiveInfinity(yieldStrain))
            yieldPoint = FindYieldPointAlongMomentPath(
                mainStartPoint, ultimatePoint, yieldStrain, epsCrcForMain);
        result.Yield = yieldPoint;
        if (double.IsFinite(yieldStrain)) result.YieldLimit = yieldStrain;
        if (yieldPoint != null) result.StrainAtYield = MaxTensileRebarStrain(yieldPoint);

        if (yieldPoint != null)
            result.Points.AddRange(BuildMomentPathSweep(mainStartPoint, yieldPoint, epsCrcForMain,
                segment: 3, flagReference: ultimateReference, usePsi: usePsi));

        var seg4StartPoint = yieldPoint ?? mainStartPoint;
        result.Points.AddRange(BuildMomentPathSweep(seg4StartPoint, ultimatePoint, epsCrcForMain,
            segment: 4, flagReference: ultimateReference, usePsi: usePsi));
        result.Ultimate = ultimatePoint;
        MarkNonPhysicalPoints(result);

        result.Status = result.Ultimate is { Converged: true } && !degradedStart ? "ok" : "partial";
        return result;
    }

    /// <summary>
    /// Точка "0" — равновесие при внешнем моменте, равном нулю: <c>Integral(plane) =
    /// (targetN, 0, 0)</c> при свободной плоскости деформаций. Для преднапряжённого сечения
    /// кривизна здесь НЕ нулевая (выгиб от обжатия) — это и есть физическое состояние
    /// "без нагрузки".
    /// </summary>
    /// <remarks>
    /// Fallback на прежнее осевое равновесие при Ky=Kz=0 нужен для сечений, у которых
    /// обжатие уже загнало бетон на нисходящую ветвь диаграммы растяжения: там Ньютон по
    /// трём переменным расходится. Точка при этом остаётся нефизичной, но кривая строится.
    /// </remarks>
    BiaxialCurveScanPoint? SolveFreeStatePoint(double targetN, out bool usedFallback)
    {
        usedFallback = false;
        var freeSolver = new StrainSolver(_section, _calcCrc, ten: true, ca: true,
            tol: _solverTol, maxIter: _solverMaxIter, h: _solverH, centralJacobian: _centralJacobian);
        var plane = freeSolver.Solve(targetN, 0.0, 0.0);
        if (freeSolver.Converged)
        {
            var load = _section.Integral(plane, _calcCrc, ten: true, ca: true);
            return new BiaxialCurveScanPoint
            {
                N = load.N, Mx = load.Mx, My = load.My,
                E0 = plane.e0, Ky = plane.ky, Kz = plane.kz,
                T = 0.0, Segment = 1, Converged = true
            };
        }

        usedFallback = true;
        CurvatureEquilibriumResult axial;
        try
        {
            axial = CurvatureEquilibrium8232.Solve(
                e0 => _section.Integral(new Kurvature { e0 = e0, ky = 0, kz = 0 }, _calcCrc, ten: true, ca: true),
                targetN: targetN, tolerance: _solverTol, maxIterations: 100);
        }
        catch (InvalidOperationException) { return null; }
        if (!axial.Converged) return null;

        return new BiaxialCurveScanPoint
        {
            N = axial.Load.N, Mx = axial.Load.Mx, My = axial.Load.My,
            E0 = axial.E0, Ky = 0.0, Kz = 0.0, T = 0.0, Segment = 1, Converged = true
        };
    }

    /// <summary>
    /// Находит первое пересечение фактической растягивающей деформации арматуры с Ft/E вдоль
    /// пути `start` → `endpoint` (интерполяция усилий, т.е. движение по лучу нагружения).
    /// Проверяется именно деформация арматуры, поэтому контрольная точка 3 не подменяется
    /// состоянием сжатого бетона.
    /// </summary>
    BiaxialCurveScanPoint? FindYieldPointAlongMomentPath(
        BiaxialCurveScanPoint start, BiaxialCurveScanPoint endpoint, double yieldStrain,
        IReadOnlyDictionary<Fiber, double>? epsCrc)
    {
        if (MaxTensileRebarStrain(start) >= yieldStrain ||
            MaxTensileRebarStrain(endpoint) <= yieldStrain)
            return null;

        var seed = SeedOf(start);
        double lo = 0.0;
        double hi = 1.0;
        BiaxialCurveScanPoint? highPoint = null;
        for (int iteration = 0; iteration < 50; iteration++)
        {
            double fraction = 0.5 * (lo + hi);
            var point = SolveMomentPathPoint(start, endpoint, fraction, epsCrc, segment: 3, seed);
            if (point == null)
            {
                hi = fraction;
                continue;
            }

            if (MaxTensileRebarStrain(point) >= yieldStrain)
            {
                hi = fraction;
                highPoint = point;
            }
            else
            {
                lo = fraction;
                seed = SeedOf(point);
            }
        }

        highPoint ??= SolveMomentPathPoint(start, endpoint, hi, epsCrc, segment: 3, seed);
        if (highPoint == null) return null;

        highPoint.T = hi;
        highPoint.Segment = 3;
        highPoint.Converged = true;
        highPoint.PsiActive = epsCrc != null;
        return highPoint;
    }

    static Kurvature SeedOf(BiaxialCurveScanPoint p) =>
        new() { e0 = p.E0, ky = p.Ky, kz = p.Kz };

    /// <summary>
    /// Решает равновесие в точке пути `start` → `endpoint`, заданной долей `fraction`:
    /// цель (N, Mx, My) интерполируется линейно между усилиями концов. Оба конца лежат на
    /// луче нагружения, поэтому и любая промежуточная цель лежит на нём же — это и делает
    /// участок пропорциональным. Интерполяция N корректна для обоих режимов: при постоянной
    /// N концы равны, при пропорциональной — N уже промасштабирована в самих концах.
    /// </summary>
    /// <param name="ten">Учитывать работу бетона на растяжение: `false` — посттрещинная
    /// модель уч. "3"/"4", `true` — ДОтрещинная модель уч. "1".</param>
    /// <param name="calc">Тип расчёта диаграмм; `null` — <see cref="_calcService"/>.</param>
    BiaxialCurveScanPoint? SolveMomentPathPoint(
        BiaxialCurveScanPoint start, BiaxialCurveScanPoint endpoint, double fraction,
        IReadOnlyDictionary<Fiber, double>? epsCrc, int segment, Kurvature seed,
        bool ten = false, CalcType? calc = null)
    {
        var calcType = calc ?? _calcService;

        Load Evaluate(Kurvature k)
        {
            var raw = _section.Integral(k, calcType, ten: ten, ca: true);
            return epsCrc == null ? raw : Curvature8232.ApplyPsiCorrection(
                _section, k, raw, epsCrc, calcType, requireCurrentPlaneStrain: true);
        }

        var solver = new StrainSolver(_section, calcType, ten: ten, ca: true,
            tol: _solverTol, maxIter: _solverMaxIter, h: _solverH,
            centralJacobian: _centralJacobian, evaluate: epsCrc == null ? null : Evaluate);

        double n = start.N + fraction * (endpoint.N - start.N);
        double mx = start.Mx + fraction * (endpoint.Mx - start.Mx);
        double my = start.My + fraction * (endpoint.My - start.My);

        var plane = solver.Solve(n, mx, my, seed);
        if (!solver.Converged) return null;

        var load = Evaluate(plane);
        return new BiaxialCurveScanPoint
        {
            N = load.N, Mx = load.Mx, My = load.My,
            E0 = plane.e0, Ky = plane.ky, Kz = plane.kz,
            T = fraction, Segment = segment, Converged = true,
            PsiActive = epsCrc != null
        };
    }

    /// <summary>
    /// Доля диапазона (усилий или кривизны) для i-й вспомогательной точки участка.
    /// На участке "3" точки сгущаются к началу: сразу за Mcrc жёсткость обваливается, и при
    /// равномерном шаге вся эта зона рисовалась одним отрезком — первый же шаг перепрыгивал
    /// её целиком.
    /// </summary>
    double StepFraction(int i, int segment)
    {
        double t = (double)i / (_auxPointsPerSegment + 1);
        return segment == 3 ? t * t : t;
    }

    /// <summary>
    /// Строит вспомогательные точки участка вдоль луча нагружения `start` → `endpoint`.
    /// Расстановка зависит от <see cref="CurveStepMode"/>: ByMoment — по доле вектора усилий,
    /// ByCurvature — доля подбирается так, чтобы модуль кривизны шёл равномерно. Путь в обоих
    /// случаях один и тот же (луч), различается только положение точек на нём.
    /// </summary>
    List<BiaxialCurveScanPoint> BuildMomentPathSweep(
        BiaxialCurveScanPoint start, BiaxialCurveScanPoint endpoint,
        IReadOnlyDictionary<Fiber, double>? epsCrc, int segment,
        BiaxialCurveScanPoint flagReference, bool usePsi) =>
        BuildPathSweep(start, endpoint, epsCrc, segment, flagReference, usePsi);

    /// <summary>
    /// Общая развёртка участка вдоль луча нагружения `start` -> `endpoint`. ByMoment ставит
    /// точки по доле вектора усилий, ByCurvature — равномерно по ЗНАКОВОЙ проекции кривизны
    /// на хорду участка (см. <see cref="SolvePointAtCurvature"/>).
    /// </summary>
    List<BiaxialCurveScanPoint> BuildPathSweep(
        BiaxialCurveScanPoint start, BiaxialCurveScanPoint endpoint,
        IReadOnlyDictionary<Fiber, double>? epsCrc, int segment,
        BiaxialCurveScanPoint? flagReference, bool usePsi,
        bool ten = false, CalcType? calc = null)
    {
        var points = new List<BiaxialCurveScanPoint>(_auxPointsPerSegment);
        double chordY = endpoint.Ky - start.Ky;
        double chordZ = endpoint.Kz - start.Kz;
        double chord = Magnitude(chordY, chordZ);

        if (_stepMode == CurveStepMode.ByCurvature && chord > 1e-12)
        {
            foreach (var point in BuildCurvatureSpacedPoints(
                         start, endpoint, epsCrc, segment, ten, calc,
                         chordY / chord, chordZ / chord, chord))
                points.Add(Flag(point));
        }
        else
        {
            var seed = SeedOf(start);
            for (int i = 1; i <= _auxPointsPerSegment; i++)
            {
                var point = SolveMomentPathPoint(start, endpoint, StepFraction(i, segment),
                    epsCrc, segment, seed, ten, calc);
                if (point != null)
                {
                    seed = SeedOf(point);
                    points.Add(Flag(point));
                }
                _cancellationToken.ThrowIfCancellationRequested();
            }
        }

        points.Add(Flag(endpoint));
        return points;

        BiaxialCurveScanPoint Flag(BiaxialCurveScanPoint p) =>
            flagReference == null ? p : FlagNonPhysical(p, flagReference, usePsi);
    }

    static double Magnitude(double a, double b) => Math.Sqrt(a * a + b * b);

    /// <summary>
    /// Вспомогательные точки участка, равномерные по ЗНАКОВОЙ проекции кривизны на хорду
    /// участка: <c>proj(κ) = (κ − κ_start)·d̂</c>, где <c>d̂</c> — орт хорды
    /// <c>κ_end − κ_start</c>. Все точки остаются на луче нагружения, потому что параметром
    /// служит доля пути, а не сама плоскость.
    /// </summary>
    /// <remarks>
    /// Прежний параметр — модуль |κ| — у преднапряжённого сечения немонотонен: кривизна по
    /// ходу нагружения проходит через ноль и меняет знак. Проекция на хорду монотонна по
    /// построению, а при неизменном знаке кривизны совпадает с прежним параметром с
    /// точностью до сдвига.
    ///
    /// Доля пути под каждую цель ищется НЕ независимой бисекцией от начала участка: на
    /// сильно нелинейном уч. "4" Ньютон из плоскости начала расходится уже около середины
    /// пути, первая же проба бисекции отсекала весь верхний диапазон, и все вспомогательные
    /// точки вырождались в одну (численно воспроизведено). Поэтому сначала выполняется
    /// проход по лучу с продолжением — каждая следующая доля решается из предыдущего
    /// решения, — и уже по его результатам выбираются и уточняются точки под цели.
    /// </remarks>
    List<BiaxialCurveScanPoint> BuildCurvatureSpacedPoints(
        BiaxialCurveScanPoint start, BiaxialCurveScanPoint endpoint,
        IReadOnlyDictionary<Fiber, double>? epsCrc, int segment, bool ten, CalcType? calc,
        double uy, double uz, double chord)
    {
        double Projection(BiaxialCurveScanPoint p) =>
            (p.Ky - start.Ky) * uy + (p.Kz - start.Kz) * uz;

        // 1. Проход по лучу с продолжением: каждая следующая доля решается из предыдущего
        //    решения. Даёт и готовые точки-кандидаты, и ПРИБЛИЖЕНИЯ для уточнения — Ньютон
        //    на сильно нелинейном участке из плоскости начала расходится уже около середины
        //    пути, и без приближений бисекция упиралась в эту границу, сводя все
        //    вспомогательные точки участка в одну.
        int steps = Math.Max(16, 4 * (_auxPointsPerSegment + 1));
        var marchFractions = new List<double>(steps);
        var marchPoints = new List<BiaxialCurveScanPoint>(steps);
        var seed = SeedOf(start);
        double lastProjection = 0.0;
        for (int j = 1; j <= steps; j++)
        {
            double fraction = (double)j / steps;
            var point = SolveMomentPathPoint(start, endpoint, fraction, epsCrc, segment, seed, ten, calc);
            if (point != null)
            {
                seed = SeedOf(point);

                // Сразу за Mcrc жёсткость обваливается, и Ньютон в этой зоне изредка сходится
                // в посторонний корень: проекция «откатывается» назад. Такие решения годятся
                // как приближение для следующего шага, но кандидатами быть не должны — иначе
                // выбор по цели даёт неупорядоченные вспомогательные точки.
                double projection = Projection(point);
                if (projection > lastProjection)
                {
                    lastProjection = projection;
                    marchFractions.Add(fraction);
                    marchPoints.Add(point);
                }
            }
            _cancellationToken.ThrowIfCancellationRequested();
        }

        // Приближение для доли пути — плоскость ближайшей по доле точки марша.
        Kurvature SeedNear(double fraction)
        {
            var nearestPlane = SeedOf(start);
            double nearestDistance = fraction;
            for (int j = 0; j < marchFractions.Count; j++)
            {
                double distance = Math.Abs(marchFractions[j] - fraction);
                if (distance < nearestDistance) { nearestDistance = distance; nearestPlane = SeedOf(marchPoints[j]); }
            }
            return nearestPlane;
        }

        // 2. Под каждую цель берётся ближайшая точка марша, а затем — уточнение бисекцией по
        //    доле пути. Точка марша выступает гарантированным запасным вариантом: если проба
        //    бисекции не сошлась, результат всё равно останется решением НА пути, а не
        //    пропущенной точкой.
        var result = new List<BiaxialCurveScanPoint>(_auxPointsPerSegment);
        double tolerance = 1e-4 * chord;
        for (int i = 1; i <= _auxPointsPerSegment; i++)
        {
            double target = chord * StepFraction(i, segment);

            BiaxialCurveScanPoint? best = null;
            double bestError = double.MaxValue;
            for (int j = 0; j < marchPoints.Count; j++)
            {
                double error = Math.Abs(Projection(marchPoints[j]) - target);
                if (error < bestError) { bestError = error; best = marchPoints[j]; }
            }

            double lo = 0.0, hi = 1.0;
            for (int iteration = 0; iteration < 40 && bestError > tolerance; iteration++)
            {
                double fraction = 0.5 * (lo + hi);
                var point = SolveMomentPathPoint(start, endpoint, fraction, epsCrc, segment,
                    SeedNear(fraction), ten, calc);
                if (point == null) { hi = fraction; continue; }

                double projection = Projection(point);
                double error = Math.Abs(projection - target);
                if (error < bestError) { bestError = error; best = point; }
                if (projection > target) hi = fraction; else lo = fraction;
            }

            if (best != null) result.Add(best);
            _cancellationToken.ThrowIfCancellationRequested();
        }

        return result;
    }

    /// <summary>
    /// Точка на интерполяции самой ПЛОСКОСТИ деформаций (ky/kz линейно между концами, e0 из
    /// равновесия по N). Момент при этом получается какой получится — для участков "3"/"4"
    /// это неприемлемо (уводит с луча нагружения, см. <see cref="BuildMomentPathSweep"/>), но
    /// ровно то, что нужно петле уч. "2": она идёт при ПОСТОЯННОМ векторе усилий, и её
    /// параметром может быть только кривизна.
    /// </summary>
    /// <param name="ten">Учитывать работу бетона на растяжение. `false` — посттрещинная
    /// модель уч. "3"/"4"; `true` — ДОтрещинная, продолжение уч. "1" внутри петли уч. "2".</param>
    /// <param name="calc">Тип расчёта диаграмм; `null` — <see cref="_calcService"/>.</param>
    BiaxialCurveScanPoint? SolveCurvaturePathPoint(
        BiaxialCurveScanPoint start, BiaxialCurveScanPoint endpoint, double fraction,
        CurvatureNMode nMode, IReadOnlyDictionary<Fiber, double>? epsCrc, int segment,
        bool ten = false, CalcType? calc = null)
    {
        var calcType = calc ?? _calcService;
        double ky = start.Ky + fraction * (endpoint.Ky - start.Ky);
        double kz = start.Kz + fraction * (endpoint.Kz - start.Kz);
        double initialE0 = start.E0 + fraction * (endpoint.E0 - start.E0);
        double targetN = nMode == CurvatureNMode.Constant
            ? start.N
            : start.N + fraction * (endpoint.N - start.N);

        Load Evaluate(double e0)
        {
            var k = new Kurvature { e0 = e0, ky = ky, kz = kz };
            var raw = _section.Integral(k, calcType, ten: ten, ca: true);
            return epsCrc == null ? raw : Curvature8232.ApplyPsiCorrection(
                _section, k, raw, epsCrc, calcType, requireCurrentPlaneStrain: true);
        }

        CurvatureEquilibriumResult equilibrium;
        try
        {
            equilibrium = CurvatureEquilibrium8232.Solve(
                Evaluate, targetN, initialE0, tolerance: _solverTol, initialBracket: 0.02,
                maxIterations: 120);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (!equilibrium.Converged) return null;
        var plane = new Kurvature { e0 = equilibrium.E0, ky = ky, kz = kz };
        var load = Evaluate(equilibrium.E0);
        return new BiaxialCurveScanPoint
        {
            N = load.N, Mx = load.Mx, My = load.My,
            E0 = plane.e0, Ky = plane.ky, Kz = plane.kz,
            T = fraction, Segment = segment, Converged = true,
            PsiActive = epsCrc != null
        };
    }

    BiaxialCurveScanPoint BuildUltimatePoint(
        GoverningPinSolverFast solver, double n, double mx, double my, double dNdk, Kurvature seed,
        IReadOnlyDictionary<Fiber, double>? epsCrc, BiaxialCurveScanPoint reference, out bool fallback)
    {
        // Терминальная точка должна быть продолжением той же pin-ветви, что и
        // промежуточные точки участка. LimitForceSolverFast решает ту же задачу, но
        // может выбрать другой равновесный корень при нелинейной диаграмме материала;
        // подстановка его плоскости в конец скана создаёт обратный ход по кривизне.
        var pinResult = solver.Solve(1.0, n, mx, my, dNdk, seed, epsCrc);
        fallback = false;
        if (!pinResult.Converged)
        {
            // Seed начала участка — кривизна на порядок-два меньше предельной; пин-Ньютон
            // из неё расходится тем чаще, чем ближе диаграмма к площадке текучести (усилие
            // арматуры перестаёт зависеть от кривизны). Вторая попытка — из эталонной
            // предельной плоскости. Ветвь с ψs страдает этим так же, как и без ψs: при
            // ψs→1 у предельного состояния обе задачи почти совпадают.
            var referenceSeed = new Kurvature { e0 = reference.E0, ky = reference.Ky, kz = reference.Kz };
            pinResult = solver.Solve(1.0, n, mx, my, dNdk, referenceSeed, epsCrc);
        }
        if (!pinResult.Converged)
        {
            fallback = true;
            return new BiaxialCurveScanPoint
            {
                N = reference.N, Mx = reference.Mx, My = reference.My,
                E0 = reference.E0, Ky = reference.Ky, Kz = reference.Kz,
                T = 1.0, Segment = 4, Converged = true, PsiActive = epsCrc != null
            };
        }
        return new BiaxialCurveScanPoint
        {
            N = pinResult.Load.N, Mx = pinResult.Load.Mx, My = pinResult.Load.My,
            E0 = pinResult.Plane.e0, Ky = pinResult.Plane.ky, Kz = pinResult.Plane.kz,
            T = 1.0, Segment = 4, Converged = pinResult.Converged, PsiActive = epsCrc != null
        };
    }

    /// <summary>Заменяет `EpsCrcByFiber` из старой реализации — сигнатура/поведение идентичны.</summary>
    Dictionary<Fiber, double> EpsCrcByFiber(BiaxialCurveScanPoint postCrackPoint)
    {
        var map = new Dictionary<Fiber, double>(ReferenceEqualityComparer.Instance);
        var k = new Kurvature { e0 = postCrackPoint.E0, ky = postCrackPoint.Ky, kz = postCrackPoint.Kz };
        foreach (var (area, ka) in _section.EnumerateAreas(k))
        {
            if (area.Material?.Type is not (MatType.ReSteelF or MatType.ReSteelU)) continue;
            foreach (var fiber in area.Fibers)
            {
                if (fiber.TypeFiber != FiberType.point) continue;
                map[fiber] = ka.e0 + ka.ky * fiber.Y + ka.kz * fiber.X;
            }
        }
        return map;
    }

    /// <summary>
    /// Относительный запас, на который модуль момента точки должен превысить эталонный
    /// предел, чтобы точка считалась нефизичной. Ultimate (пин-Ньютон) и UltimateReference
    /// (LimitForceSolverFast) решают одну задачу разными методами и штатно расходятся на
    /// доли процента; без запаса весь предельный участок кривой помечался бы серым.
    /// </summary>
    const double NonPhysicalMarginRel = 0.01;

    static BiaxialCurveScanPoint FlagNonPhysical(
        BiaxialCurveScanPoint point, BiaxialCurveScanPoint reference, bool usePsi)
    {
        if (!usePsi || !point.Converged || !reference.Converged)
            return point;

        // Сравнение ведётся по МОДУЛЮ вектора момента, а не покомпонентно.
        // Покомпонентное сравнение вырождается при одноосном входе: у эталона обнулённая
        // компонента (см. HasMx/HasMy выше) равна ровно нулю, а у точек кривой в ней остаётся
        // численный шум ~1e-13 — условие |My| > |ref.My| срабатывало для КАЖДОЙ точки, и весь
        // график уходил в серое.
        double referenceMagnitude = Math.Sqrt(
            reference.Mx * reference.Mx + reference.My * reference.My);
        if (!(referenceMagnitude > 0.0))
            return point;

        double magnitude = Math.Sqrt(point.Mx * point.Mx + point.My * point.My);
        if (magnitude > referenceMagnitude * (1.0 + NonPhysicalMarginRel))
            point.NonPhysical = true;
        return point;
    }

    void MarkNonPhysicalPoints(BiaxialCurvatureCurveResult result)
    {
        if (!result.UsePsi || result.UltimateReference is not { Converged: true } reference)
            return;

        foreach (var point in result.Points)
            FlagNonPhysical(point, reference, usePsi: true);
    }

    /// <summary>
    /// Строит уч. "1" — от состояния без внешнего момента (`start`, точка "0") до точки
    /// трещинообразования (`endpoint`) — той же развёрткой по лучу нагружения, что и уч.
    /// "3"/"4", но по ДОтрещинной модели (`ten: true`, <see cref="_calcCrc"/>).
    /// </summary>
    /// <remarks>
    /// Прежняя реализация в режиме ByCurvature гнала <c>epsPin</c> растянутого пина от 0 до
    /// предела растяжения бетона. Для преднапряжённого сечения <c>epsPin = 0</c> — не
    /// разгруженное состояние, а отображение "epsPin -> состояние" вообще неоднозначно:
    /// деформация крайнего волокна по мере роста |M| сначала падает, потом растёт. Развёртка
    /// молча теряла начало кривой (численно: первая её точка приходилась на |Mx| = 57 при
    /// Mcrc = 96, т.е. пропадал участок от нуля до 57 кН*м). Пин-решатель остаётся нужен
    /// только для поиска самой точки трещинообразования, где epsPin = TensionLimit задан
    /// однозначно.
    /// </remarks>
    List<BiaxialCurveScanPoint> BuildTensionSweep(
        BiaxialCurveScanPoint start, BiaxialCurveScanPoint endpoint)
    {
        var points = BuildPathSweep(start, endpoint, epsCrc: null, segment: 1,
            flagReference: null, usePsi: false, ten: true, calc: _calcCrc);

        // T вспомогательных точек уч. "1" измеряется в единицах endpoint.T (модуль кривизны
        // или λ), а BuildPathSweep возвращает в этом поле долю пути.
        for (int i = 0; i < points.Count - 1; i++)
            points[i].T *= endpoint.T;
        return points;
    }

    double SolveLambdaForCrack(PinPointResult crack, double N0, double Mx0, double My0)
    {
        double denom = N0 * N0 + Mx0 * Mx0 + My0 * My0;
        if (denom < 1e-30) return 0.0;
        return (crack.Load.N * N0 + crack.Load.Mx * Mx0 + crack.Load.My * My0) / denom;
    }

    /// <summary>
    /// Строит участок со сжатым пином, `ten=true`, продолжением направления/N-режима уч. "1"
    /// (используется дважды: веткой "предел раньше трещины" в этом же методе, где
    /// <paramref name="fromPoint"/> — точка 0, и петлёй в Task 7, где <paramref name="fromPoint"/>
    /// — точка 1). `endpoint.T` уже известен заранее — этот метод только расставляет внутренние
    /// точки между `fromPoint.T` и `endpoint.T`.
    /// </summary>
    /// <summary>
    /// Развёртка по крайней деформации СЖАТИЯ бетона. Используется только в ветви
    /// «предел раньше трещины» (единственный уч. "1" от нулевой кривизны до предельной):
    /// там сечение не растрескивается, εb монотонна и однозначна. Для петли уч. "2" эта
    /// параметризация непригодна — см. <see cref="BuildCrackLoopSweep"/>.
    /// </summary>
    List<BiaxialCurveScanPoint> BuildCompressionSweep(
        CompressionPinSolverFast solver, double N0, double Mx0, double My0, CurvatureNMode nMode,
        BiaxialCurveScanPoint fromPoint, double epsFrom, double epsTo, BiaxialCurveScanPoint endpoint)
    {
        var points = new List<BiaxialCurveScanPoint>(_auxPointsPerSegment);
        if (_stepMode == CurveStepMode.ByMoment)
        {
            points.Add(endpoint);
            return points;
        }

        double endpointT = Math.Sqrt(endpoint.Ky * endpoint.Ky + endpoint.Kz * endpoint.Kz);
        double dNdk = nMode == CurvatureNMode.Constant ? 0.0 : N0;
        Kurvature? seed = new Kurvature { e0 = fromPoint.E0, ky = fromPoint.Ky, kz = fromPoint.Kz };
        for (int i = 1; i <= _auxPointsPerSegment; i++)
        {
            double frac = (double)i / (_auxPointsPerSegment + 1);
            double epsPin = epsFrom + frac * (epsTo - epsFrom);
            var point = solver.Solve(epsPin, N0, Mx0, My0, dNdk, seed);
            if (!point.Converged) continue;
            seed = point.Plane;
            points.Add(new BiaxialCurveScanPoint
            {
                N = point.Load.N, Mx = point.Load.Mx, My = point.Load.My,
                E0 = point.Plane.e0, Ky = point.Plane.ky, Kz = point.Plane.kz,
                T = fromPoint.T + frac * (endpointT - fromPoint.T),
                Segment = 2, Converged = true
            });
            _cancellationToken.ThrowIfCancellationRequested();
        }
        points.Add(endpoint);
        return points;
    }

    /// <summary>
    /// Строит уч. "2" — петлю между точкой трещинообразования и точкой восстановления
    /// момента — равномерной развёрткой ПО КРИВИЗНЕ, ДОтрещинной моделью
    /// (`ten=true`, `_calcCrc`): уч. "2" физически продолжает уч. "1" за κcrc.
    /// </summary>
    /// <remarks>
    /// Прежняя развёртка шла по крайней деформации СЖАТИЯ бетона. В зоне раскрытия трещины
    /// этот параметр почти стационарен и многозначен (одному εb отвечает несколько
    /// равновесий), поэтому пин-Ньютон возвращал точки не по порядку: первая приходилась
    /// сразу на конец петли, следующая — левее самой точки трещинообразования. Ломаная
    /// графика пересекала сама себя. Кривизна монотонна по построению, поэтому такой
    /// развёртке перехлёст недоступен в принципе — как и на уч. "3"/"4".
    /// В ByMoment петля не строится вообще (нестабильна) — прямая до `endpoint`.
    /// </remarks>
    List<BiaxialCurveScanPoint> BuildCrackLoopSweep(
        BiaxialCurveScanPoint fromPoint, BiaxialCurveScanPoint endpoint, CurvatureNMode nMode)
    {
        var points = new List<BiaxialCurveScanPoint>(_auxPointsPerSegment + 1);
        if (_stepMode == CurveStepMode.ByMoment)
        {
            points.Add(endpoint);
            return points;
        }

        for (int i = 1; i <= _auxPointsPerSegment; i++)
        {
            double fraction = (double)i / (_auxPointsPerSegment + 1);
            var point = SolveCurvaturePathPoint(fromPoint, endpoint, fraction, nMode,
                epsCrc: null, segment: 2, ten: true, calc: _calcCrc);
            if (point != null) points.Add(point);
            _cancellationToken.ThrowIfCancellationRequested();
        }

        points.Add(endpoint);
        return points;
    }


    /// <summary>Возвращает нормированную степень использования управляющей точки в состоянии.</summary>
    double GoverningUtilization(BiaxialCurveScanPoint point)
    {
        var k = new Kurvature { e0 = point.E0, ky = point.Ky, kz = point.Kz };
        double utilization = double.NegativeInfinity;
        double concreteLimit = ConcreteUltimateStrain();

        foreach (var area in _section.Areas)
        {
            if (IsConcreteArea(area) && area.Hull != null && concreteLimit != 0.0)
            {
                var xs = area.Hull.X;
                var ys = area.Hull.Y;
                for (int i = 0; i < xs.Count; i++)
                {
                    double eps = k.e0 + k.ky * ys[i] + k.kz * xs[i];
                    utilization = Math.Max(utilization, eps / concreteLimit);
                }
            }

            if (area.Material?.Type is not (MatType.ReSteelF or MatType.ReSteelU)) continue;
            var chars = area.Material.GetChars(_calcService);
            double rebarLimit = chars != null && double.IsFinite(chars.Et2) && chars.Et2 > 0.0
                ? chars.Et2 : 0.025;
            if (rebarLimit <= 0.0) continue;
            foreach (var fiber in area.Fibers)
            {
                if (fiber.TypeFiber != FiberType.point) continue;
                double eps = k.e0 + k.ky * fiber.Y + k.kz * fiber.X + fiber.Eps_p;
                utilization = Math.Max(utilization, eps / rebarLimit);
            }
        }

        return Math.Max(0.0, utilization);
    }

    bool IsAtUltimateStrain(BiaxialCurveScanPoint point)
    {
        var k = new Kurvature { e0 = point.E0, ky = point.Ky, kz = point.Kz };
        if (ExtremeContourConcreteStrain(k) <= ConcreteUltimateStrain()) return true;
        return MaxTensileRebarStrain(point) >= RebarUltimateStrain();
    }

    // Совпадает с CrackingSolver.IsConcreteArea — учитывает и MatType.Custom с
    // BaseType==Concrete (пользовательская диаграмма бетона), см. замечание 10 ревью плана.
    static bool IsConcreteArea(MaterialArea area) =>
        area.Material?.Type == MatType.Concrete ||
        (area.Material?.Type == MatType.Custom && area.Material.BaseType == MatType.Concrete);

    double ExtremeContourConcreteStrain(Kurvature k)
    {
        double min = double.PositiveInfinity;
        foreach (var area in _section.Areas)
        {
            if (!IsConcreteArea(area)) continue;
            if (area.Hull == null) continue;
            var xs = area.Hull.X;
            var ys = area.Hull.Y;
            for (int i = 0; i < xs.Count; i++)
            {
                double eps = k.e0 + k.ky * ys[i] + k.kz * xs[i];
                if (eps < min) min = eps;
            }
        }
        return min;
    }

    // Наиболее критичный (самый отрицательный) Ec2 среди всех бетонных областей — при
    // нескольких разных бетонах в сечении предел должен определяться самым слабым из них,
    // не первым попавшимся (см. замечание 9 ревью плана).
    double ConcreteUltimateStrain()
    {
        double min = double.PositiveInfinity;
        foreach (var area in _section.Areas)
        {
            if (!IsConcreteArea(area)) continue;
            var chars = area.Material?.GetChars(_calcService);
            if (chars == null) continue;
            if (chars.Ec2 < min) min = chars.Ec2;
        }
        return double.IsPositiveInfinity(min) ? double.NegativeInfinity : min;
    }

    double RebarUltimateStrain()
    {
        double min = double.PositiveInfinity;
        foreach (var area in _section.Areas)
        {
            if (area.Material?.Type is not (MatType.ReSteelF or MatType.ReSteelU)) continue;
            var chars = area.Material?.GetChars(_calcService);
            if (chars == null) continue;
            if (chars.Et2 < min) min = chars.Et2;
        }
        return min;
    }

    // ИЗВЕСТНОЕ ОГРАНИЧЕНИЕ (см. замечание 8 ревью плана): корректно только для арматуры с
    // физическим пределом текучести (ReSteelF, площадка на диаграмме). Для обоих типов
    // арматуры критерий использует расчетную прочность на растяжение Ft и модуль E:
    // eps_s = Ft/E. Это соответствует принятому в диаграммах арматуры обозначению Rs/Es.
    double MinRebarYieldStrain()
    {
        double min = double.PositiveInfinity;
        foreach (var area in _section.Areas)
        {
            var material = area.Material;
            if (material?.Type is not (MatType.ReSteelF or MatType.ReSteelU)) continue;
            var chars = material.GetChars(_calcService);
            if (chars == null) continue;
            double eps = RebarYieldStrain(material.Type, chars);
            if (!double.IsFinite(eps)) continue;
            if (eps < min) min = eps;
        }
        return min;
    }

    /// <summary>
    /// Возвращает деформацию начала текучести арматуры по формуле <c>Ft/E</c>
    /// (в обозначениях СП — <c>Rs/Es</c>). Поле <c>Ry</c> здесь не используется:
    /// для арматуры расчетная прочность на растяжение хранится в <see cref="MaterialChars.Ft"/>,
    /// а модуль упругости — в <see cref="MaterialChars.E"/>.
    /// </summary>
    static double RebarYieldStrain(MatType type, MaterialChars chars)
    {
        if (type is not (MatType.ReSteelF or MatType.ReSteelU)) return double.PositiveInfinity;
        if (chars.E <= 0.0 || !double.IsFinite(chars.E)) return double.PositiveInfinity;
        if (chars.Ft > 0.0 && double.IsFinite(chars.Ft)) return chars.Ft / chars.E;
        return double.PositiveInfinity;
    }

    double MaxTensileRebarStrain(BiaxialCurveScanPoint point)
    {
        var k = new Kurvature { e0 = point.E0, ky = point.Ky, kz = point.Kz };
        double max = 0.0;
        foreach (var (area, ka) in _section.EnumerateAreas(k))
        {
            if (area.Material?.Type is not (MatType.ReSteelF or MatType.ReSteelU)) continue;
            foreach (var fiber in area.Fibers)
            {
                if (fiber.TypeFiber != FiberType.point) continue;
                double eps = ka.e0 + ka.ky * fiber.Y + ka.kz * fiber.X + fiber.Eps_p;
                if (eps > max) max = eps;
            }
        }
        return max;
    }

    /// <summary>
    /// Область входит в базу упругой жёсткости. При <see cref="_elasticBaseWithoutRebar"/>
    /// арматурные области отбрасываются — база считается по голому бетонному сечению.
    /// Отбор идёт по типу материала, а не по <see cref="AreaCategory"/>: конструкционная
    /// сталь (<see cref="MatType.Steel"/>) — часть несущего сечения и в базе остаётся.
    /// </summary>
    bool InElasticBase(MaterialArea area) =>
        !_elasticBaseWithoutRebar ||
        area.Material?.Type is not (MatType.ReSteelF or MatType.ReSteelU);

    (double ea0, double b0x, double b0y) ComputeElasticStiffness()
    {
        Func<MaterialArea, bool>? include = _elasticBaseWithoutRebar ? InElasticBase : null;
        // preferContour: база должна быть чисто геометрической. По фибрам полосовая сетка
        // из n рядов занижала бы момент инерции в (1 − 1/n²) раз, и коэффициенты снижения
        // жёсткости зависели бы от густоты сетки — при сопоставлении с упругим МКЭ это
        // недопустимо.
        Load Base(Kurvature k) =>
            _section.IntegralOf(k, include, _calcCrc, ten: true, ca: true, preferContour: true);

        var l0 = Base(new Kurvature { e0 = 0.0, ky = 0.0, kz = 0.0 });
        var lN = Base(new Kurvature { e0 = _solverH, ky = 0.0, kz = 0.0 });
        var lY = Base(new Kurvature { e0 = 0.0, ky = _solverH, kz = 0.0 });
        var lX = Base(new Kurvature { e0 = 0.0, ky = 0.0, kz = _solverH });

        double ea0 = (lN.N - l0.N) / _solverH;
        double b0x = (lY.Mx - l0.Mx) / _solverH;
        double b0y = (lX.My - l0.My) / _solverH;
        return (ea0, b0x, b0y);
    }

}
