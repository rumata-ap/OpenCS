using CSfea.Sparse;

namespace CSfea.Core;

/// <summary>Свободные координаты. Каждая проба пересчитывает силы и временную историю
/// из принятой. Портрет полной CSC постоянен. Commit фиксирует последнюю пробу.</summary>
internal interface IPathModel
{
    CscMatrix Tangent { get; }
    bool Trial(ReadOnlySpan<double> u, Span<double> forces, bool tangent);
    void Commit(double lambda);

    /// <summary>Уточнить касательную принятой точки по физическому направлению.
    /// Возвращает true при смене активного набора относительно последней сборки.</summary>
    bool Redirect(ReadOnlySpan<double> direction) => false;

    /// <summary>Число точек, изменивших статус на последнем Redirect (0, если модель не ведёт учёт).</summary>
    int RedirectChanged => 0;

    /// <summary>Период точного повтора активного набора на последнем Redirect (0 при отсутствии повтора).</summary>
    int RedirectPeriod => 0;
}

/// <summary>Параметр пути задаёт перемещение опор. Последний столбец равен ∂Fвнутр/∂λ.</summary>
internal interface IBoundaryPathModel : IPathModel
{
    double[] BoundaryColumn { get; }
    void SetBoundary(double value);
}

/// <summary>Модель гарантирует гладкость ветви на исследуемом участке.
/// Для истории с переключением ветвей такой гарантии в общем случае нет.</summary>
internal interface ISmoothPathModel : IPathModel { }

/// <summary>Линейная кинематика. Минимальный положительный параметр луча
/// из принятой базы (+∞ при отсутствии). При проверке хорды подтвердить
/// выход наружу первой точки в последней пробе. Буферы пробы не менять.</summary>
internal interface IYieldPathModel : IPathModel
{
    double FirstYield(ReadOnlySpan<double> origin, ReadOnlySpan<double> direction,
        out bool onTransition);
}

internal enum YieldScanStatus { Unresolved, Budget, Failed, Contact, Sampled, Excluded }
internal readonly record struct YieldScan(YieldScanStatus Status, int Probes, PathStep LastProbe);

internal enum TurnStatus { NotApplicable, NoBracket, ProbeFailed, RefinementLimit, Found }

internal readonly record struct TurnSearch(TurnStatus Status, int Probes,
    LoadTurn? Turn = null, NewtonStatus? Failure = null);

internal readonly record struct LoadTurn(double Size, double[] U, double Lambda,
    double Slope, double Width, int Probes);

/// <summary>Итог шага <see cref="EquilibriumPath.Advance"/>.
/// <c>Status</c>, <c>Size</c>, <c>NextSize</c> (рекомендация для следующего вызова), <c>Cuts</c>, <c>Iterations</c>,
/// <c>ForceError</c>, <c>DirectionCosine</c> и <c>Probes</c> описывают последнюю попытку.
/// <c>PredictorForceError</c> и <c>PredictorConstraintError</c> — невязки до первой поправки последней попытки
/// (<c>NaN</c> при отсутствии оценки прогноза). При сходимости за одну итерацию принят сам прогноз.
/// Для дуги <c>ConstraintError</c> измеряется на локальном приращении, <c>ChordError</c> — после сложения с базой
/// при выходе корректора по допуску (без такой проверки равна <c>NaN</c>).
/// <c>ApproximatePredictor</c> равен <see langword="true"/>, если под управлением перемещением корректор запущен
/// после остановки согласования <c>Redirect</c> (по циклу либо по исчерпанию бюджета).
/// <c>Redirects</c> — число смен активного набора при согласовании направления;
/// <c>RedirectPeriod</c> и <c>RedirectChanged</c> относятся к последнему несогласованному <c>Redirect</c>
/// (0 при согласовании; <c>RedirectPeriod &gt; 0</c> — ранний выход при точном повторе полного набора;
/// 0 при исчерпании лимита не-циклических переоценок);
/// <c>DirectionError</c> — нормированная невязка равновесия <c>[K_new, −P]·(t/‖t‖)</c> до корректора
/// (0 при согласовании, <c>NaN</c> если согласование не дошло до <c>Redirect</c>).</summary>
public readonly record struct PathStep(NewtonStatus Status, double Size, double NextSize,
    int Cuts, int Iterations, double ForceError, double ConstraintError, double DirectionCosine,
    bool AtYield = false, int Probes = 0, bool ApproximatePredictor = false,
    double PredictorForceError = double.NaN, double PredictorConstraintError = double.NaN,
    double ChordError = double.NaN,
    int Redirects = 0, int RedirectPeriod = 0, int RedirectChanged = 0,
    double DirectionError = double.NaN);

/// <summary>Продолжение пути при пропорциональной нагрузке <c>λP</c> (управление перемещением либо сферическая дуга).
/// Для сил <see cref="PlaneStrainMesh{T}.CreatePath"/> стартует из нуля.
/// Для подвижных опор <see cref="PlaneStrainMesh{T}.CreateBoundaryArc"/> стартует из принятого
/// равновесия, вместо −P используется сумма столбцов касательной по подвижным опорам.
/// Размер шага безразмерный. У дуги начальное направление задаёт знак приращения выбранной координаты,
/// затем ориентацию задаёт предыдущая реализованная хорда.
/// В отличие от допредельного <see cref="PlaneStrainMesh{T}.Advance"/> (лимит 8 переоценок без отслеживания циклов),
/// обслуживает предельные точки, обход складок и срыв симметрии: останавливает <c>Redirect</c> сразу при точном
/// повторе полного набора активных точек (<see cref="PathStep.RedirectPeriod"/> &gt; 0) и даёт бюджет 48 проходов
/// для не-циклической релаксации. При остановке <c>Redirect</c> под управлением перемещением запускает корректор
/// с <see cref="PathStep.ApproximatePredictor"/>; для дуги возвращает <see cref="NewtonStatus.SearchFailed"/>.</summary>
public sealed class EquilibriumPath
{
    private const int MaxRedirects = 48;

    private readonly IPathModel model;
    private readonly int n;
    private readonly IBoundaryPathModel? boundary;
    private int control;
    private bool arc;
    private readonly double[] units, forceUnits, load, u, forces, trialU;
    private readonly double[] x, trial, increment, chord, predictor, rhs, solution, backup, residual, scale;
    private readonly int[] free;
    private readonly CscMatrix border;
    private readonly SparseLuSolver lu = new();
    private readonly Action<int, double, bool> record;
    private readonly Func<bool, double> evaluate;
    private readonly Func<double[]> solve;
    private double size, forceError, constraintError;
    private double predictorForceError, predictorConstraintError;
    private int iterations;

    /// <summary>Принятые свободные перемещения в физических единицах (действительны до следующего успешного шага).</summary>
    public ReadOnlySpan<double> U => u;
    internal ReadOnlySpan<double> Normalized => x;
    /// <summary>Принятая амплитуда нагрузки или смещение опор <c>λ</c>.</summary>
    public double Lambda => x[n] * units[n];
    internal int Assemblies { get; private set; }
    internal int Factorizations { get; private set; }
    /// <summary>Максимальная покомпонентная обратная ошибка окаймлённой LU, включая отвергнутые пробы.</summary>
    public double MaxBackwardError { get; private set; }

    // Только для исследований. Значения CSC в порядке неизменного портрета каймы.
    internal enum SystemKind { Predictor, Correction, Slope }
    internal sealed record LinearSample(SystemKind Kind, int Iteration, double Size,
        double ForceError, double ConstraintError, double[] Point, double[] Values,
        double[] Rhs, double[]? Solution = null, double Eta = double.NaN);
    internal List<LinearSample>? Samples { get; set; }

    /// <summary>Независимая копия системы для численной проверки сохранённой поправки.</summary>
    internal CscMatrix SampleMatrix(LinearSample sample) =>
        new(n+1,n+1,(int[])border.ColPtr.Clone(),(int[])border.RowIdx.Clone(),(double[])sample.Values.Clone());

    /// <summary>Масштабы координат включают λ последним. Масштабы сил задаются построчно.</summary>
    internal EquilibriumPath(IPathModel model, double[] referenceLoad, double[] coordinateUnits,
        double[] forceUnits, int control, bool arc, int direction = 1)
    {
        this.model = model;
        boundary = model as IBoundaryPathModel;
        n = referenceLoad.Length;
        var k = model.Tangent;
        if (k.Rows != n || k.Cols != n || coordinateUnits.Length != n + 1 || forceUnits.Length != n ||
            coordinateUnits.Any(InvalidUnit) || forceUnits.Any(InvalidUnit) ||
            !referenceLoad.All(double.IsFinite) || (boundary == null && referenceLoad.All(v => v == 0)))
            throw new ArgumentException();
        static bool InvalidUnit(double v) => !(v > 0 && double.IsFinite(v));

        units = (double[])coordinateUnits.Clone();
        this.forceUnits = (double[])forceUnits.Clone();
        load = (double[])referenceLoad.Clone();
        u = new double[n];
        forces = new double[n];
        trialU = new double[n];
        int m = n + 1;
        x = new double[m];
        trial = new double[m];
        increment = new double[m];
        chord = new double[m];
        SetControl(control, arc, direction);
        predictor = new double[m];
        rhs = new double[m];
        solution = new double[m];
        backup = new double[m];
        residual = new double[m];
        scale = new double[m];
        free = Enumerable.Range(0, m).ToArray();
        record = Record;
        evaluate = Evaluate;
        solve = Solve;

        // Последняя строка и столбец присутствуют и при нулевых значениях.
        int[] ptr = new int[m + 1], rows = new int[checked(k.Nnz + 2*n + 1)];
        for (int j = 0; j < n; j++)
        {
            ptr[j+1] = k.ColPtr[j+1] + j + 1;
            Array.Copy(k.RowIdx, k.ColPtr[j], rows, ptr[j], k.ColPtr[j+1] - k.ColPtr[j]);
            rows[ptr[j+1]-1] = n;
        }
        ptr[m] = rows.Length;
        free.CopyTo(rows, ptr[n]);
        border = new(m, m, ptr, rows, new double[rows.Length]);
    }

    internal void StartAt(ReadOnlySpan<double> point, double lambda)
    {
        point.CopyTo(u);
        for (int i = 0; i < n; i++) x[i] = u[i] / units[i];
        x[n] = lambda / units[n];
    }

    /// <summary>Сменить управление в принятой точке без изменения истории и масштабов.
    /// Индекс <paramref name="coordinate"/> относится к свободным координатам (для сетки — через <see cref="PlaneStrainMesh{T}.PathCoordinate"/>).
    /// Для дуги с подвижными опорами индекс U.Length задаёт общее перемещение опор.
    /// Для дуги знак задаёт ориентацию первого прогноза, далее её задаёт принятая хорда.</summary>
    public void SetControl(int coordinate, bool arc, int direction = 1)
    {
        if (coordinate < 0 || coordinate >= n + (boundary != null && arc ? 1 : 0)) throw new ArgumentOutOfRangeException(nameof(coordinate));
        if (direction is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(direction));
        control = coordinate;
        this.arc = arc;
        Array.Clear(chord);
        chord[control] = direction;
    }

    /// <summary>Развернуть ориентацию без изменения принятой истории.</summary>
    public void Reverse()
    {
        for (int i = 0; i <= n; i++) chord[i] = -chord[i];
    }

    /// <summary>Одна принятая точка или отказ без изменения принятого состояния.
    /// При отказе корректора повторяем от той же базы с половиной шага.</summary>
    public PathStep Advance(double requested, double maximum, int maxCuts = 8,
        int maxIterations = 12, double tolerance = 1e-10)
        => Step(requested, maximum, maxCuts, maxIterations, tolerance, true);

    /// <summary>Остановиться на первом выходе либо на запрошенном шаге.
    /// Требуется локально однозначная ветвь без скрытых выходов и возвратов.
    /// При криволинейном пути уточняем длину по равновесной хорде от той же базы.</summary>
    internal PathStep AdvanceToYield(double requested, double maximum, int maxCuts = 8,
        int maxIterations = 12, double tolerance = 1e-10)
        => Step(requested, maximum, maxCuts, maxIterations, tolerance, true,
            model as IYieldPathModel ?? throw new InvalidOperationException());

    /// <summary>После события пройти до следующего выхода или исходной сферы.
    /// Центр — копия нормированных координат до первого шага. Требуется
    /// монотонный рост расстояния на локальной ветви. Если база уже на сфере
    /// в пределах допуска, возвращаем нулевой шаг без пробы и фиксации.</summary>
    internal PathStep ContinueToSphere(ReadOnlySpan<double> center, double radius,
        out int calls, out bool reached)
    {
        if (!arc || model is not IYieldPathModel events) throw new InvalidOperationException();
        if (center.Length != x.Length || !(radius > 0 && double.IsFinite(radius)))
            throw new ArgumentOutOfRangeException();
        double Distance(double[] point, ReadOnlySpan<double> origin)
        {
            double distance = 0;
            for (int i = 0; i <= n; i++) distance = double.Hypot(distance,point[i]-origin[i]);
            return distance;
        }
        double initial = Distance(x,center);
        if (!(initial <= radius && double.IsFinite(radius+initial)))
            throw new ArgumentOutOfRangeException(nameof(center));
        var bracket = new Crossing(radius+initial);
        double local = radius-initial;
        PathStep step = default;
        calls = 0;
        if (local <= radius*1e-11 && acceptedForceError < 1e-10)
        {
            reached = true;
            return new(NewtonStatus.Converged,0,0,0,0,acceptedForceError,local/radius,
                double.NaN,Probes:0);
        }
        if (local == 0) throw new ArgumentOutOfRangeException(nameof(center));
        reached = false;
        while (calls < 64)
        {
            calls++;
            step = Step(local,radius+initial,0,16,1e-10,false,events);
            if (step.Status != NewtonStatus.Converged) return step;
            double gap = Distance(trial,center)-radius;
            if (!double.IsFinite(gap)) break;
            reached = Math.Abs(gap) <= radius*1e-11;
            if (reached || (step.AtYield && gap < 0))
            {
                Accept();
                return step;
            }
            local = bracket.Next(step.Size,gap,radius+initial);
            if (local == step.Size) break;
        }
        return step with { Status = NewtonStatus.SearchFailed, AtYield = false };
    }

    // До обнаружения верхней границы используем оценку по хорде.
    // Затем секущая двух последних проб с возвратом к делению пополам.
    private struct Crossing(double maximum)
    {
        private double lo, hi, previous, value;

        public double Next(double s, double gap, double estimate)
        {
            if (gap > 0) hi = s;
            else if (gap < 0) lo = s;
            else return s;
            double next = Math.Min(estimate,maximum);
            if (hi > 0)
            {
                if (previous > 0) next = s-gap/(gap-value)*(s-previous);
                if (!(next > lo && next < hi)) next = lo+(hi-lo)*.5;
            }
            previous = s;
            value = gap;
            return next;
        }
    }

    /// <summary>Ищет внутреннюю смену знака производной нормированной нагрузки
    /// в одном регулярном шаге. Пробы от общей базы, без фиксации.
    /// Требуется одна гладкая ветвь с изолированным поворотом внутри шага.
    /// Отсутствие скобки и неудачная проба не доказывают отсутствие экстремума.</summary>
    internal TurnSearch LocateLoadTurn(double requested, double width = 1e-9)
    {
        if (model is not ISmoothPathModel) return new(TurnStatus.NotApplicable,0);
        if (!(width > 0 && double.IsFinite(width))) throw new ArgumentOutOfRangeException(nameof(width));
        double lo = 0, hi = requested;
        int sign = 0;
        for (int probe = 1; probe <= 64; probe++)
        {
            double s = probe == 1 ? hi : lo + (hi-lo)*.5;
            var step = Step(s,s,0,16,1e-12,false);
            if (step.Status != NewtonStatus.Converged)
                return new(TurnStatus.ProbeFailed,probe,Failure:step.Status);
            if (probe == 1)
            {
                sign = Math.Sign(predictor[n]);
                if (sign == 0) return new(TurnStatus.NoBracket,probe);
            }
            // Последняя сборка корректора относится к пробной точке.
            // Строка сферы ориентирована от базы, у перемещения знак фиксирован.
            Array.Clear(rhs);
            rhs[n] = 1;
            try { Solve(SystemKind.Slope); }
            catch (InvalidOperationException) { return new(TurnStatus.ProbeFailed,probe,Failure:NewtonStatus.LinearFailure); }
            double length = Norm(solution);
            if (!(length > 0 && double.IsFinite(length)))
                return new(TurnStatus.ProbeFailed,probe,Failure:NewtonStatus.LinearFailure);
            double slope = solution[n]/length;
            if (probe == 1 && sign*slope >= 0) return new(TurnStatus.NoBracket,probe);
            if (slope == 0 || (hi-lo <= width && Math.Abs(slope) <= 1e-8))
                return new(TurnStatus.Found,probe,
                    new(s, (double[])trialU.Clone(), trial[n]*units[n], slope,
                        slope == 0 ? 0 : hi-lo, probe));
            if (sign*slope > 0) lo = s;
            else hi = s;
        }
        return new(TurnStatus.RefinementLimit,64);
    }

    /// <summary>Диагностика развилки с той же базы. Сдвиг свободных перемещений на единицу
    /// радиуса в физических единицах. Ориентацию проверяем по исходному прогнозу.</summary>
    internal PathStep AdvanceShifted(double radius, double[] shift, int maxIterations, double tolerance)
    {
        if (!arc || boundary == null) throw new InvalidOperationException();
        if (shift.Length != n || !shift.All(double.IsFinite)) throw new ArgumentException(nameof(shift));
        return Step(radius, radius, 0, maxIterations, tolerance, true, shift: shift);
    }

    private sealed record BoundaryStart(double[]? Secant, Func<byte[]>? Activity, double Epsilon);

    /// <summary>Диагностика старта дуги без фиксации результата. Секущая задаётся в физических
    /// координатах вместе с опорой. При заданной маске согласуем стороны по пробам на расстоянии
    /// epsilon в метрике дуги. Каждая маска должна быть отдельным снимком истории.</summary>
    internal PathStep ProbeBoundary(double radius, double[]? secant = null,
        Func<byte[]>? activity = null, double epsilon = 1e-9, double[]? shift = null)
        => BoundaryStep(false, radius, secant, activity, epsilon, shift);

    /// <summary>Один шаг с выбранным стартом. При отказе база и ориентация сохраняются.
    /// После первого шага можно использовать принятую хорду в качестве секущей.</summary>
    internal PathStep AdvanceBoundary(double radius, double[] secant, Func<byte[]>? activity = null,
        double epsilon = 1e-9, double[]? shift = null)
        => BoundaryStep(true, radius, secant, activity, epsilon, shift);

    /// <summary>Продолжение по секущей с повтором в обе стороны заданной моды.
    /// Приоритет задаёт вызывающий код. Принимаем первый успех на той же сфере.</summary>
    internal PathStep ContinueBoundary(double radius, double[] secant, double[] mode, out int attempt)
    {
        if (mode.Length != n || !mode.All(double.IsFinite)) throw new ArgumentException(nameof(mode));
        attempt = 1;
        var step = AdvanceBoundary(radius, secant);
        if (step.Status == NewtonStatus.Converged) return step;
        attempt = 2;
        step = AdvanceBoundary(radius, secant, shift: mode);
        if (step.Status == NewtonStatus.Converged) return step;
        attempt = 3;
        return AdvanceBoundary(radius, secant, shift: Array.ConvertAll(mode, v => -v));
    }

    /// <summary>Ориентация дуги в физических координатах вместе с опорой.
    /// После принятия шага это нормированная хорда, до первого шага — ось управления.</summary>
    internal double[] BoundaryChord()
    {
        if (!arc || boundary == null) throw new InvalidOperationException();
        var result = new double[n + 1];
        for (int j = 0; j <= n; j++) result[j] = chord[j] * units[j];
        return result;
    }

    private PathStep BoundaryStep(bool commit, double radius, double[]? secant,
        Func<byte[]>? activity, double epsilon, double[]? shift)
    {
        if (!arc || boundary == null) throw new InvalidOperationException();
        if (secant != null && secant.Length != n + 1) throw new ArgumentException(nameof(secant));
        if (shift != null && (shift.Length != n || !shift.All(double.IsFinite)))
            throw new ArgumentException(nameof(shift));
        if (!(epsilon > 0 && double.IsFinite(epsilon))) throw new ArgumentOutOfRangeException(nameof(epsilon));
        return Step(radius, radius, 0, 30, 1e-9, commit, shift: shift,
            start: new(secant, activity, epsilon));
    }

    private PathStep Step(double requested, double maximum, int maxCuts,
        int maxIterations, double tolerance, bool commit, IYieldPathModel? events = null, double[]? shift = null,
        BoundaryStart? start = null)
    {
        if (!(requested > 0 && requested <= maximum && double.IsFinite(maximum)) ||
            maxCuts < 0 || maxIterations < 1 || !(tolerance > 0 && tolerance < 1))
            throw new ArgumentOutOfRangeException();
        int probes = 0;
        bool atYield = false;
        bool approximate = false;
        int redirects = 0, redirectPeriod = 0, redirectChanged = 0;
        double directionError = double.NaN;
        iterations = 0;
        predictorForceError = predictorConstraintError = double.NaN;
        double chordError = double.NaN;
        size = requested;
        if (arc) Array.Clear(increment);
        x.CopyTo(trial, 0);
        if (!double.IsFinite(Evaluate(true)) || forceError >= (commit || start != null ? tolerance : 1e-10))
            return Result(NewtonStatus.InvalidResidual, 0, double.NaN);

        // [K −P ; cᵀ] t = [0 ; 1]. Даже в простой складке K может быть вырождена.
        Array.Clear(rhs);
        rhs[n] = 1;
        double length;
        var secant = start?.Secant;
        List<byte[]>? masks = start?.Activity == null ? null : new();
        for (int pass = 0; ; pass++)
        {
            if (pass == 0 && secant != null)
            {
                for (int j = 0; j <= n; j++) solution[j] = secant[j] / units[j];
                if (!(Dense.Dot(solution, chord) > 0)) throw new ArgumentException(nameof(secant));
            }
            else
            {
                try { Solve(SystemKind.Predictor); }
                catch (InvalidOperationException) { return Result(NewtonStatus.LinearFailure, 0, double.NaN); }
            }
            length = Norm(solution);
            if (!(length > 0 && double.IsFinite(length)))
                return Result(NewtonStatus.LinearFailure, 0, double.NaN);
            for (int i = 0; i <= n; i++) predictor[i] = arc ? solution[i] / length : solution[i];
            if (masks != null)
            {
                double epsilon = start!.Epsilon;
                // Не меняем правую часть и строку ориентации при пересборке K и каймы.
                for (int j = 0; j < n; j++) trialU[j] = (x[j] + epsilon * predictor[j]) * units[j];
                boundary!.SetBoundary((x[n] + epsilon * predictor[n]) * units[n]);
                Assemblies++;
                if (!model.Trial(trialU, forces, true) || !CopyTangent())
                    return Result(NewtonStatus.InvalidResidual, 0, double.NaN);
                var mask = start.Activity!();
                int prior = masks.FindLastIndex(m => m.AsSpan().SequenceEqual(mask));
                directionError = DirectionResidual(length);
                if (prior >= 0 && prior == pass - 1) break;
                redirects++;
                // При конечном epsilon повтор маски не означает точного повтора матрицы.
                if (prior >= 0 || redirects >= MaxRedirects)
                {
                    if (prior >= 0) redirectPeriod = pass - prior;
                    redirectChanged = masks[^1].Zip(mask).Count(pair => pair.First != pair.Second);
                    return Result(NewtonStatus.SearchFailed, 0, double.NaN);
                }
                masks.Add(mask);
                continue;
            }
            if (secant != null) break;
            for (int i = 0; i < n; i++) trialU[i] = predictor[i] * units[i];
            bool redirected;
            try
            {
                boundary?.SetBoundary(predictor[n] * units[n]);
                redirected = model.Redirect(trialU);
            }
            catch (InvalidOperationException) { return Result(NewtonStatus.InvalidResidual,0,double.NaN); }
            if (!redirected)
            {
                redirectPeriod = 0;
                redirectChanged = 0;
                directionError = 0;
                break;
            }
            redirects++;
            redirectPeriod = model.RedirectPeriod;
            redirectChanged = model.RedirectChanged;
            if (redirectPeriod > 0 || pass >= MaxRedirects - 1)
            {
                directionError = DirectionResidual(length);
                // Наборы могут циклически сменяться независимо от размера шага;
                // при подтверждённом повторе дальнейшие переоценки только повторяют цикл.
                // Для не-циклической релаксации при срыве симметрии бюджет расширен до MaxRedirects.
                // При заданном перемещении последняя касательная даёт старт
                // корректору. Для ориентации дуги и поиска событий она ненадёжна.
                if (arc || events != null || !commit)
                    return Result(NewtonStatus.SearchFailed, 0, double.NaN);
                approximate = true;
                break;
            }
            if (!CopyTangent())
                return Result(NewtonStatus.SearchFailed, 0, double.NaN);
        }

        double estimate = events?.FirstYield(u,trialU,out _) ?? double.PositiveInfinity;
        if (!(estimate > 0)) return Result(NewtonStatus.InvalidResidual,0,double.NaN);
        double cap = requested;
        size = Math.Min(cap,estimate);
        int refinements = 0;
        var crossing = new Crossing(cap);
        for (int cuts = 0; ; )
        {
            probes++;
            chordError = double.NaN;
            var unknown = arc ? increment : trial;
            for (int i = 0; i <= n; i++)
                unknown[i] = arc ? size * predictor[i] : x[i] + size * predictor[i];
            if (shift != null)
            {
                for (int j = 0; j < n; j++) increment[j] += size * shift[j] / units[j];
                double radius = Norm(increment);
                if (!(radius > 0 && double.IsFinite(radius))) throw new ArgumentException(nameof(shift));
                for (int j = 0; j <= n; j++) increment[j] *= size / radius;
            }
            var status = NewtonStep.Run(unknown, free, backup, evaluate, solve, tolerance,
                maxIterations, true, 12, record);
            double cosine = double.NaN;
            if (status == NewtonStatus.Converged)
            {
                for (int i = 0; i <= n; i++) residual[i] = trial[i] - x[i];
                double norm = Norm(residual);
                // Ориентацию задаёт реализованная хорда. Малая локальная
                // невязка не гарантирует представимость шага на текущей базе.
                if (arc) chordError = Math.Abs(norm-size)/size;
                if (norm > 0)
                {
                    for (int i = 0; i <= n; i++) residual[i] /= norm;
                    cosine = Dense.Dot(residual, predictor) / (arc ? 1 : length);
                }
                if (double.IsFinite(cosine) && (!arc || cosine >= .8 && chordError < tolerance))
                {
                    if (events != null)
                    {
                        // Физическая хорда на единицу размера. До Commit не вызываем Trial снова.
                        for (int i = 0; i < n; i++) backup[i] = (trialU[i]-u[i])/size;
                        double hit = events.FirstYield(u,backup.AsSpan(0,n),out bool transition);
                        if (!(hit > 0)) return Result(NewtonStatus.InvalidResidual,cuts,cosine);
                        atYield = transition && double.IsFinite(hit);
                        if (!atYield && (hit <= size || size < cap))
                        {
                            double next = crossing.Next(size,size/hit-1,hit);
                            if (++refinements > 32 || next == size || !(next > 0))
                                return Result(NewtonStatus.SearchFailed,cuts,cosine);
                            size = next;
                            continue;
                        }
                    }
                    if (commit) Accept();
                    return Result(status, cuts, cosine);
                }
                status = NewtonStatus.SearchFailed;
            }
            if (cuts == maxCuts || size * .5 == 0) return Result(status, cuts, cosine);
            cuts++;
            refinements = 0;
            cap = size *= .5;
            crossing = new Crossing(cap);
        }

        PathStep Result(NewtonStatus status, int cuts, double cosine)
        {
            double factor = status != NewtonStatus.Converged || iterations >= 7 || (arc && cosine < .92) ? .5 :
                iterations <= 4 && cuts == 0 ? 1.25 : 1;
            return new(status, size, Math.Min(size * factor, maximum), cuts, iterations,
                forceError, constraintError, cosine, atYield, probes, approximate,
                predictorForceError, predictorConstraintError, chordError,
                redirects, redirectPeriod, redirectChanged, directionError);
        }
    }

    // Нормированная невязка [K_new, −P]·(t/‖t‖) по касательной после Redirect.
    private double DirectionResidual(double length)
    {
        var k = model.Tangent;
        Array.Clear(residual, 0, n);
        for (int j = 0; j < n; j++)
        {
            double xj = solution[j] * units[j] / length;
            for (int p = k.ColPtr[j]; p < k.ColPtr[j+1]; p++)
                residual[k.RowIdx[p]] += k.Values[p] * xj;
        }
        double dl = solution[n] * units[n] / length;
        double max = 0;
        for (int i = 0; i < n; i++)
        {
            double value = Math.Abs((residual[i] + Column(i) * dl) / forceUnits[i]);
            if (!double.IsFinite(value)) return double.NaN;
            if (value > max) max = value;
        }
        return max;
    }

    /// <summary>Поиск в порядке роста шага на однозначной ветви. Датчик должен
    /// начинать внутри области или учитывать разгрузку на её границе.
    /// excludes(a,b) гарантирует отсутствие контакта на всём [a,b] с учётом
    /// погрешностей. Без такой гарантии сетка и адаптация эвристические.
    /// Контакт в допуске датчика включает касание. Фиксируется лишь итоговая проба.</summary>
    internal YieldScan ScanToYield(double requested, int depth, int budget,
        bool adaptive = false, Func<double,double,bool>? excludes = null)
    {
        if (model is not IYieldPathModel events) throw new InvalidOperationException();
        if (depth is < 0 or > 30 || budget < 1 || !(requested > 0 && double.IsFinite(requested)))
            throw new ArgumentOutOfRangeException();
        int count = 0;
        double last = 0, gap = -1;
        PathStep step = default;
        YieldScanStatus status = YieldScanStatus.Unresolved;

        bool Probe(double s)
        {
            if (count == budget)
            {
                status = YieldScanStatus.Budget;
                return false;
            }
            count++;
            step = Step(s,requested,0,16,1e-10,false);
            status = YieldScanStatus.Failed;
            if (step.Status != NewtonStatus.Converged) return false;
            for (int i = 0; i < n; i++) backup[i] = trialU[i]-u[i];
            double hit = events.FirstYield(u,backup.AsSpan(0,n),out bool contact);
            if (!(hit > 0)) return false;
            last = s;
            gap = 1/hit-1;
            status = contact && double.IsFinite(hit) ? YieldScanStatus.Contact : YieldScanStatus.Unresolved;
            return status != YieldScanStatus.Contact;
        }

        bool Visit(double a, double b, int level)
        {
            if (excludes?.Invoke(a,b) == true) return true;
            double mid = a+(b-a)*.5;
            if (!(a < mid && mid < b)) return false;
            if (level < depth && !(adaptive && excludes == null && level >= 4 && gap < -.5))
                return Visit(a,mid,level+1) && Visit(mid,b,level+1);

            double lo = a;
            if (!Probe(b)) return false;
            if (gap < 0)
            {
                if (excludes == null) return true;
                // Граница не исключена. Уточняем слева, не перескакивая
                // через возможную узкую пару корней.
                return level < 48 && Visit(a,mid,level+1) && Visit(mid,b,level+1);
            }
            // Локализация уже видимого перехода. В скобке предполагается
            // один выход. Деление пополам не требует гладкости при смене лидера.
            double hi = b;
            for (int i = 0; ; i++)
            {
                double estimate = i < 3 ? last/(1+gap) : 0;
                double s = lo < estimate && estimate < hi ? estimate : lo+(hi-lo)*.5;
                if (!(lo < s && s < hi) || !Probe(s)) return false;
                if (gap < 0) lo = s;
                else hi = s;
            }
        }

        if (Visit(0,requested,0) && (last == requested || Probe(requested)) && gap < 0)
            status = excludes == null ? YieldScanStatus.Sampled : YieldScanStatus.Excluded;
        if (status is YieldScanStatus.Contact or YieldScanStatus.Sampled or YieldScanStatus.Excluded)
            Accept();
        return new(status,count,step with { AtYield = status == YieldScanStatus.Contact });
    }

    private double acceptedForceError = double.NaN;

    private void Accept()
    {
        model.Commit(trial[n]*units[n]);
        acceptedForceError = forceError;
        trial.CopyTo(x, 0);
        trialU.CopyTo(u, 0);
        if (arc) residual.CopyTo(chord, 0);
    }

    private void Record(int iteration, double norm, bool converged)
    {
        iterations = iteration;
        if (iteration != 1) return;
        predictorForceError = forceError;
        predictorConstraintError = constraintError;
    }

    private double Evaluate(bool tangent)
    {
        forceError = constraintError = double.NaN;
        // Уравнение сферы и его производная используют одну локальную
        // переменную. Силы всегда собираются на полных координатах.
        if (arc)
            for (int i = 0; i <= n; i++) trial[i] = x[i] + increment[i];
        for (int i = 0; i < n; i++)
        {
            trialU[i] = trial[i] * units[i];
            if (!double.IsFinite(trialU[i])) return double.NaN;
        }
        double lambda = trial[n] * units[n];
        Assemblies++;
        if (!double.IsFinite(lambda)) return double.NaN;
        boundary?.SetBoundary(lambda);
        if (!model.Trial(trialU, forces, tangent)) return double.NaN;
        forceError = 0;
        for (int i = 0; i < n; i++)
        {
            rhs[i] = (lambda * load[i] - forces[i]) / forceUnits[i];
            forceError = Math.Max(forceError, Math.Abs(rhs[i]));
        }
        double distance = arc ? Norm(increment) : chord[control] * (trial[control] - x[control]);
        rhs[n] = size - distance;
        constraintError = Math.Abs(rhs[n]) / size;
        if (tangent)
        {
            if (!CopyTangent()) return double.NaN;
            if (arc && distance > 0)
            {
                for (int i = 0; i <= n; i++) residual[i] = increment[i] / distance;
                SetRow(residual);
            }
            else SetRow(chord);
        }
        return Math.Max(forceError, constraintError);
    }

    private double Column(int i) => boundary == null ? -load[i] : boundary.BoundaryColumn[i];

    private bool CopyTangent()
    {
        var k = model.Tangent;
        for (int j = 0; j < n; j++)
        {
            for (int p = k.ColPtr[j]; p < k.ColPtr[j+1]; p++)
            {
                border.Values[p+j] = k.Values[p] * units[j] / forceUnits[k.RowIdx[p]];
                if (!double.IsFinite(border.Values[p+j])) return false;
            }
            border.Values[border.ColPtr[n]+j] = Column(j) * units[n] / forceUnits[j];
            if (!double.IsFinite(border.Values[border.ColPtr[n]+j])) return false;
        }
        return true;
    }

    private static double Norm(double[] v)
    {
        double sum = Dense.Dot(v,v);
        if (double.IsNormal(sum)) return Math.Sqrt(sum);
        double norm = 0;
        foreach (double value in v) norm = double.Hypot(norm, value);
        return norm;
    }

    private void SetRow(double[] row)
    {
        for (int j = 0; j <= n; j++) border.Values[border.ColPtr[j+1]-1] = row[j];
    }

    private double[] Solve() => Solve(SystemKind.Correction);

    private double[] Solve(SystemKind kind)
    {
        Samples?.Add(new(kind, iterations, size, forceError, constraintError,
            (double[])trial.Clone(), (double[])border.Values.Clone(), (double[])rhs.Clone()));
        Factorizations++;
        lu.Factorize(border);
        lu.SolveInto(rhs, solution);
        // В строке управления одно неизвестное. После исключения возможна
        // потеря всех знаков крошечной поправки к уже заданной координате.
        // Восстанавливаем её точно и проверяем ВСЕ строки, включая равновесие.
        if (!arc) solution[control] = chord[control] * rhs[n];
        double error = border.BackwardError(rhs, solution, residual, scale);
        if (Samples != null)
            Samples[^1] = Samples[^1] with { Solution = (double[])solution.Clone(), Eta = error };
        MaxBackwardError = Math.Max(MaxBackwardError, error);
        if (!(error <= 1e-10)) throw new InvalidOperationException("Велика обратная ошибка.");
        return solution;
    }
}
