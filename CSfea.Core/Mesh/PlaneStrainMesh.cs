using System.Diagnostics;
using CSfea.Materials;
using CSfea.Sparse;

namespace CSfea.Core;

/// <summary>Диагностика попытки. Номер точки равен e·число точек элемента + q, −1 означает отсутствие локального отказа.</summary>
public readonly record struct PlaneAttempt(double Target, int Depth, NewtonStatus Result, int Iterations,
    double Residual, int FailedPoint, Status MaterialStatus);

/// <summary>Один пропорциональный путь сил и предписанных перемещений (плоская деформация, единичная толщина).
/// Экземпляр принадлежит одному расчёту и управляется из одного потока; материал должен допускать параллельные пробы.
/// Для допредельного монотонного пути используется <see cref="Advance"/> (включая <c>directional:true</c>),
/// для предельных точек, срыва симметрии и обхода складок — <see cref="CreatePath"/> (<see cref="EquilibriumPath"/>).</summary>
public sealed class PlaneStrainMesh<T> where T : unmanaged
{
    private readonly IMaterial3D<T> material;
    private readonly bool projectVolume;
    private readonly PlaneElement[] elements;
    private readonly int width, points;
    private readonly int[][] dofs, colors;
    private readonly int[] free, slots, failures;
    private readonly int[] unknown;
    private readonly (int Left, int Right)? opening;
    private readonly int[] moving = [];
    private readonly Status[] statuses;
    private readonly double[] load, prescribed, residual, backup;
    private CscMatrix matrix;
    private double[]? boundaryColumn;
    private readonly SupernodalCholeskySolver? chol;
    private SparseLuSolver? lu;
    private readonly double[] correction, work, linearResidual;
    /// <summary>Максимальная покомпонентная обратная ошибка, включая отвергнутые решения.</summary>
    public double MaxBackwardError { get; private set; }
    private readonly ParallelOptions parallel;
    private readonly Action<int> assembleElement;
    private bool withTangent;
    private bool restarting;
    private bool pathOwned;
    private bool[]? active;
    private double previousFactor;
    private double[]? previous;
    private double[] u, candidate, forces, trialForces;
    private T[] states, trial;
    private Stress6[] stresses, trialStresses;
    private double target, scale, norm;
    private int iterations, failed;
    private Status status;
    private long assemblyTicks, solveTicks, factorTicks;
    private readonly List<PlaneAttempt> attempts = new();

    /// <summary>Принятая цель Advance. При управлении раскрытием это разность перемещений в мм.</summary>
    public double Factor { get; private set; }
    /// <summary>Принятый множитель предписанных перемещений.</summary>
    public double BoundaryFactor => opening == null ? Factor : u[moving[0]] / prescribed[moving[0]];
    /// <summary>Число принятых шагов.</summary>
    public int Steps { get; private set; }
    /// <summary>Временное представление принятых перемещений (2n, мм). Для снимка до следующего шага применять <c>ToArray()</c>.</summary>
    public ReadOnlySpan<double> Displacements => u;
    /// <summary>Временное представление принятых внутренних узловых сил (2n, Н).
    /// Реакция на закреплённой степени <c>d</c> равна <c>InternalForces[d] − Factor * load[d]</c>.</summary>
    public ReadOnlySpan<double> InternalForces => forces;
    /// <summary>Временное представление принятых состояний точек интегрирования с индексом <c>e · числоТочекЭлемента + q</c>.</summary>
    public ReadOnlySpan<T> States => states;

    // Только для диагностики последней пробы без Commit.
    internal ReadOnlySpan<T> TrialStates => trial;
    internal ReadOnlySpan<double> TrialForces => trialForces;
    internal ReadOnlySpan<double> TrialDisplacements => candidate;

    /// <summary>Физическая хорда последнего принятого подшага Advance с retryChord.
    /// Последняя компонента — приращение опоры, в том числе при управлении раскрытием.</summary>
    internal double[] BoundarySecant()
    {
        if (previous == null || moving.Length == 0 || pathOwned) throw new InvalidOperationException();
        var result = new double[free.Length + 1];
        for (int i = 0; i < free.Length; i++) result[i] = u[free[i]] - previous[free[i]];
        result[free.Length] = (u[moving[0]] - previous[moving[0]]) / prescribed[moving[0]];
        return result;
    }
    /// <summary>Временное представление принятых напряжений точек интегрирования (МПа, индекс <c>e · числоТочекЭлемента + q</c>).</summary>
    public ReadOnlySpan<Stress6> Stresses => stresses;
    /// <summary>Журнал попыток методов <see cref="Advance"/> (включая отброшенные пробы при делении шага).</summary>
    public IReadOnlyList<PlaneAttempt> Attempts => attempts;
    /// <summary>Суммарное число сборок внутренних сил.</summary>
    public int Assemblies { get; private set; }
    /// <summary>Суммарное число сборок касательной матрицы.</summary>
    public int Tangents { get; private set; }
    /// <summary>Суммарное число решений линейных систем.</summary>
    public int Solves { get; private set; }
    /// <summary>Суммарное число обращений к несимметричной разреженной LU.</summary>
    public int LuSolves { get; private set; }
    /// <summary>Суммарное время сборок, с.</summary>
    public double AssemblySeconds => (double)assemblyTicks / Stopwatch.Frequency;
    /// <summary>Суммарное время численных факторизаций, с.</summary>
    public double FactorSeconds => (double)factorTicks / Stopwatch.Frequency;
    /// <summary>Суммарное время решений линейных систем, с.</summary>
    public double SolveSeconds => (double)solveTicks / Stopwatch.Frequency;

    /// <summary>Однородная сетка Q4, T6 или T15. Порядок узлов треугольника см. <see cref="PlaneTriangle"/>.
    /// <paramref name="projectVolume"/> — только для Q4 Мизеса.
    /// <paramref name="bBar"/> — экспериментальная проекция следа на P2 для T15 (несовместима по состоянию с обычной T15;
    /// исследовалась на задачах локализации, требует отдельной проверки сходимости/устойчивости).
    /// <paramref name="compositeTriangles"/> — составная квадратура только для треугольников (12/48 точек вместо 3/12):
    /// на каждую исходную точку идут три угловые (A, B, C) и одна центральная копии.
    /// Две степени свободы на узел. Ключи <paramref name="prescribed"/> — закреплённые степени, значения при множителе 1.
    /// При заданном <paramref name="opening"/> цель Advance равна u[Right] − u[Left] двух свободных
    /// координат. Допустимы только нулевые внешние узловые нагрузки и пропорциональные ненулевые предписания с общей неизвестной амплитудой.</summary>
    public PlaneStrainMesh(IMaterial3D<T> material, (double X, double Y)[] nodes, int[][] cells,
        double[] load, IReadOnlyDictionary<int,double> prescribed, bool projectVolume = false, int threads = -1, bool compositeTriangles = false,
        bool bBar = false, (int Left, int Right)? opening = null)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(cells);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(prescribed);
        if (projectVolume && material is not VonMises) throw new NotSupportedException();
        this.material = material;
        this.projectVolume = projectVolume;
        parallel = new() { MaxDegreeOfParallelism = threads };
        assembleElement = AssembleElement;
        int n = nodes.Length * 2, count = cells.Length;
        if (count == 0 || cells[0] == null || load.Length != n || !load.All(double.IsFinite)) throw new ArgumentException();
        this.load = (double[])load.Clone();
        this.prescribed = new double[n];
        foreach (var (i, value) in prescribed)
        {
            if ((uint)i >= n || !double.IsFinite(value)) throw new ArgumentException(nameof(prescribed));
            this.prescribed[i] = value;
        }
        free = Enumerable.Range(0,n).Where(i => !prescribed.ContainsKey(i)).ToArray();
        int m = free.Length;
        var index = new int[n];
        Array.Fill(index, -1);
        for (int i = 0; i < m; i++) index[free[i]] = i;
        this.opening = opening;
        unknown = free;
        var column = index;
        moving = prescribed.Where(pair => pair.Value != 0).Select(pair => pair.Key).ToArray();
        if (opening is { } gap)
        {
            if (moving.Length == 0 || load.Any(x => x != 0))
                throw new NotSupportedException();
            if ((uint)gap.Left >= n || (uint)gap.Right >= n || gap.Left == gap.Right ||
                index[gap.Left] < 0 || index[gap.Right] < 0) throw new ArgumentException(nameof(opening));
            // Строки равновесия сохраняем. В столбцах δuR = δuL, место R занимает
            // общая поправка подвижных опор. Даже упругая система требует полной LU.
            unknown = (int[])free.Clone();
            unknown[index[gap.Right]] = moving[0];
            column = (int[])index.Clone();
            column[gap.Right] = index[gap.Left];
            foreach (int d in moving) column[d] = index[gap.Right];
        }
        u = new double[n];
        candidate = new double[n];
        forces = new double[n];
        trialForces = new double[n];
        residual = new double[m];
        correction = new double[m];
        work = new double[m];
        linearResidual = new double[m];
        backup = new double[m];
        width = 2*cells[0].Length;
        if (bBar && width != 30) throw new NotSupportedException();
        if (width == 8 && compositeTriangles) throw new NotSupportedException();
        points = width == 8 ? 4 : PlaneTriangle.PointCount(width/2,compositeTriangles);
        if (width != 8 && projectVolume) throw new NotSupportedException();
        states = new T[checked(points*count)];
        Array.Fill(states, material.Initial);
        trial = new T[points*count];
        stresses = new Stress6[points*count];
        trialStresses = new Stress6[points*count];
        failures = new int[count];
        statuses = new Status[count];
        elements = new PlaneElement[count];
        dofs = new int[count][];
        var groups = new List<List<int>>();
        var used = new HashSet<int>[nodes.Length];
        for (int i = 0; i < nodes.Length; i++) used[i] = new();
        for (int e = 0; e < count; e++)
        {
            int[] cell = cells[e];
            if (cell == null || 2*cell.Length != width || cell.Any(i => (uint)i >= nodes.Length)) throw new ArgumentException(nameof(cells));
            var coordinates = Array.ConvertAll(cell, i => nodes[i]);
            elements[e] = width == 8 ? new PlaneQ4(coordinates) : new PlaneTriangle(coordinates,compositeTriangles,bBar);
            dofs[e] = cell.SelectMany(i => new[] {2*i, 2*i+1}).ToArray();
            int color = 0;
            while (cell.Any(i => used[i].Contains(color))) color++;
            if (color == groups.Count) groups.Add(new());
            groups[color].Add(e);
            foreach (int i in cell) used[i].Add(color);
        }
        colors = groups.Select(g => g.ToArray()).ToArray();
        slots = new int[checked(count*width*width)];
        matrix = BuildMatrix(index, column);
        // Только для заведомо симметричной линеаризации. Неизвестный закон идёт через полную LU.
        if (opening == null && m > 0 && material is VonMises or IsotropicElasticity)
        {
            // На малых системах создание выделенных потоков дороже самой факторизации.
            int workers = threads == -1 ? Environment.ProcessorCount : threads;
            chol = new() { MaxDegreeOfParallelism = m <= 2048 ? 1 : workers };
            chol.AnalyzePattern(matrix);
        }
    }

    private CscMatrix BuildMatrix(int[] index, int[] column)
    {
        int count = elements.Length, m = free.Length;
        var pattern = new CooMatrix(m,m,checked(width*width*count));
        foreach (var map in dofs)
            foreach (int i in map)
                foreach (int j in map)
                    if (index[i] >= 0 && column[j] >= 0) pattern.Add(index[i],column[j],1);
        var result = pattern.ToCsc();
        Array.Fill(slots, -1);
        for (int e = 0; e < count; e++)
            for (int j = 0; j < width; j++)
            {
                int col = column[dofs[e][j]];
                bool support = boundaryColumn != null && prescribed[dofs[e][j]] != 0;
                if (col < 0 && !support) continue;
                for (int i = 0; i < width; i++)
                {
                    int row = index[dofs[e][i]];
                    if (row < 0) continue;
                    if (support)
                    {
                        // −1 пропускаем, −2−row адресует столбец общей опоры.
                        slots[width*width*e+width*i+j] = -2-row;
                        continue;
                    }
                    int p = result.ColPtr[col];
                    while (result.RowIdx[p] != row) p++;
                    slots[width*width*e+width*i+j] = p;
                }
            }
        return result;
    }

    private void AssembleElement(int e)
    {
        Span<double> v = stackalloc double[width], f = stackalloc double[width], k = stackalloc double[width*width];
        var map = dofs[e];
        for (int i = 0; i < width; i++) v[i] = candidate[map[i]];
        statuses[e] = elements[e].Evaluate(material, v, states.AsSpan(points*e,points), trial.AsSpan(points*e,points),
            trialStresses.AsSpan(points*e,points), f, withTangent ? k : default, out failures[e], projectVolume,
            restarting ? active.AsSpan(points*e,points) : default);
        if (statuses[e] != Status.Success) return;
        for (int i = 0; i < width; i++) trialForces[map[i]] += f[i];
        if (!withTangent) return;
        for (int i = 0; i < width*width; i++)
        {
            int p = slots[width*width*e+i];
            if (p >= 0)
            {
                double weight = opening != null && prescribed[map[i % width]] != 0
                    ? prescribed[map[i % width]] / prescribed[moving[0]] : 1;
                matrix.Values[p] += k[i] * weight;
            }
            else if (p < -1) boundaryColumn![-2-p] += k[i] * prescribed[map[i % width]];
        }
    }

    private bool Assemble(bool tangent)
    {
        failed = -1;
        status = Status.Success;
        long start = Stopwatch.GetTimestamp();
        Assemblies++;
        withTangent = tangent;
        Array.Clear(trialForces);
        if (tangent)
        {
            Tangents++;
            Array.Clear(matrix.Values);
            if (boundaryColumn != null) Array.Clear(boundaryColumn);
        }
        // Внутри цвета нет общих узлов. Порядок сложения не зависит от числа потоков.
        foreach (var group in colors)
        {
            if (parallel.MaxDegreeOfParallelism == 1 || group.Length < 64)
                foreach (int e in group) AssembleElement(e);
            else Parallel.ForEach(group, parallel, assembleElement);
        }
        assemblyTicks += Stopwatch.GetTimestamp() - start;
        for (int e = 0; e < elements.Length; e++)
            if (statuses[e] != Status.Success)
            {
                failed = points*e + failures[e];
                status = statuses[e];
                return false;
            }
        foreach (double value in trialForces)
            if (!double.IsFinite(value)) return false;
        return true;
    }

    private double Evaluate(bool tangent)
    {
        if (opening is { } gap)
        {
            candidate[gap.Right] = candidate[gap.Left] + target;
            double scaleMove = candidate[moving[0]] / prescribed[moving[0]];
            foreach (int d in moving) candidate[d] = prescribed[d] * scaleMove;
        }
        if (!Assemble(tangent)) return double.PositiveInfinity;
        for (int i = 0; i < free.Length; i++)
        {
            int d = free[i];
            residual[i] = target * load[d] - trialForces[d];
        }
        return ForceNorm(residual) / scale;
    }

    // Быстрый путь для обычных масштабов. При выходе суммы квадратов за
    // нормальный диапазон повторяем с нормировкой на максимальную компоненту.
    private static double ForceNorm(double[] values)
    {
        double sum = 0;
        foreach (double x in values) sum += x*x;
        if (sum >= 2.2250738585072014e-308 && double.IsFinite(sum)) return Math.Sqrt(sum);
        double max = 0;
        foreach (double x in values) max = Math.Max(max, Math.Abs(x));
        if (max == 0 || !double.IsFinite(max)) return max;
        sum = 0;
        foreach (double x in values)
        {
            double y = x/max;
            sum += y*y;
        }
        return max*Math.Sqrt(sum);
    }

    private int Redirect(ReadOnlySpan<double> direction)
    {
        var law = (IRestartMaterial<T>)material;
        // На неподвижных опорах нули, на подвижных направление задаёт BoundaryModel.
        for (int i = 0; i < free.Length; i++) candidate[free[i]] = direction[i];
        int changed = 0;
        Span<double> v = stackalloc double[width];
        for (int e = 0; e < elements.Length; e++)
        {
            for (int i = 0; i < width; i++) v[i] = candidate[dofs[e][i]];
            changed += elements[e].Redirect(law,states.AsSpan(points*e,points),v,active.AsSpan(points*e,points));
        }
        u.CopyTo(candidate,0);
        return changed;
    }

    private double[] Solve()
    {
        if (!restarting) return SolveLinear();
        try
        {
            for (int pass = 0; pass < 8; pass++)
            {
                var du = SolveLinear();
                if (Redirect(du) == 0) return du;
                if (!double.IsFinite(Evaluate(true))) break;
            }
            throw new InvalidOperationException("Не удалось согласовать направление нагружения.");
        }
        finally { restarting = false; }
    }

    private double[] SolveLinear()
    {
        long start = Stopwatch.GetTimestamp();
        long startFactor = start;
        Solves++;
        try
        {
            if (chol != null)
            {
                chol.Factorize(matrix);
                if (chol.LastFactorizationSpd)
                {
                    factorTicks += Stopwatch.GetTimestamp() - start;
                    chol.SolveInto(residual, correction, work);
                    if (Accurate()) return correction;
                    startFactor = Stopwatch.GetTimestamp();
                }
            }
            LuSolves++;
            lu ??= new SparseLuSolver();
            lu.Factorize(matrix);
            factorTicks += Stopwatch.GetTimestamp() - startFactor;
            lu.SolveInto(residual, correction);
            if (!Accurate()) throw new InvalidOperationException("LU: велика обратная ошибка.");
            return correction;
        }
        finally { solveTicks += Stopwatch.GetTimestamp() - start; }

        bool Accurate()
        {
            double error = matrix.BackwardError(residual, correction, linearResidual, work);
            MaxBackwardError = Math.Max(MaxBackwardError, error);
            return error <= 1e-10;
        }
    }

    /// <summary>Дойти до множителя нагрузки (возможна разгрузка). При отказе сохраняются все сошедшиеся подшаги.
    /// Масштаб <paramref name="forceScale"/> (Н) задаёт нижнюю границу знаменателя относительной невязки.
    /// <paramref name="retrySecant"/> разрешает второй старт по секущей из начала координат при
    /// отказе поиска на первой итерации — только для монотонного пропорционального пути.
    /// <paramref name="retryChord"/> разрешает после отказа поиска повтор с экстраполяцией
    /// последней принятой хорды в том же направлении. Включать с начала пути.
    /// <paramref name="chordPerturbation"/> задаёт необязательное возмущение наклона хорды
    /// на единицу множителя (по полной нумерации). Если поиск по хорде не удался,
    /// пробуем оба знака до первого успеха. Меняются только стартовые свободные координаты.
    /// <paramref name="directional"/> согласует ветви первой поправки через <see cref="IRestartMaterial{T}"/>
    /// при неподвижных опорах: рассчитан строго на допредельный монотонный путь (до 8 переоценок без отслеживания циклов;
    /// при несогласовании шаг откатывается и делится). Для предельных точек, срыва симметрии, циклических смен активного набора
    /// и не-циклической релаксации до 48 проходов использовать <see cref="CreatePath"/> (<see cref="EquilibriumPath"/>).</summary>
    public bool Advance(double factor, int steps = 1, double tolerance = 1e-9, int maxIterations = 30,
        int searches = 15, int maxCuts = 6, double forceScale = 1, bool retrySecant = false,
        bool directional = false, bool retryChord = false, double[]? chordPerturbation = null)
    {
        if (pathOwned) throw new InvalidOperationException();
        if (chordPerturbation != null && (!retryChord || chordPerturbation.Length != u.Length ||
            !Array.TrueForAll(chordPerturbation, double.IsFinite)))
            throw new ArgumentException(nameof(chordPerturbation));
        if (directional && (material is not IRestartMaterial<T> || prescribed.Any(x => x != 0)))
            throw new NotSupportedException();
        if (!double.IsFinite(factor) || steps < 1 || maxCuts is < 0 or > 30 ||
            !(forceScale > 0 && double.IsFinite(forceScale))) throw new ArgumentOutOfRangeException();
        double begin = Factor;
        for (int i = 1; i <= steps; i++)
            if (!Try(i == steps ? factor : begin + (factor-begin)*i/steps, 0)) return false;
        return true;

        bool Try(double end, int depth)
        {
            target = end;
            for (int i = 0; i < candidate.Length; i++)
            {
                candidate[i] = prescribed[i]*end;
                if (!double.IsFinite(candidate[i])) throw new ArgumentOutOfRangeException(nameof(factor));
            }
            for (int i = 0; i < unknown.Length; i++)
            {
                int d = unknown[i];
                candidate[d] = u[d];
                residual[i] = end*load[d];
            }
            scale = Math.Max(ForceNorm(residual), forceScale);
            if (!double.IsFinite(scale)) throw new ArgumentOutOfRangeException(nameof(factor));
            restarting = directional && Steps > 0;
            if (restarting) Array.Clear(active ??= new bool[states.Length]);
            var result = NewtonStep.Run(candidate, unknown, backup, Evaluate, Solve, tolerance,
                maxIterations, true, searches, Record, workResidual: opening == null && material is VonMises ? residual : null);
            restarting = false;
            attempts.Add(new(end, depth, result, iterations, norm, failed, status));
            // На изломе начальная касательная со стороны разгрузки может дать
            // направление роста нормы при любом уменьшении поправки. Один
            // повтор с прогнозом по секущей от начала пропорционального пути.
            if (retrySecant && result == NewtonStatus.SearchFailed && iterations == 1 && searches > 0 &&
                Factor != 0 && end != Factor &&
                end/Factor is > 1 and <= 2)
            {
                foreach (int d in unknown) candidate[d] = u[d]*(end/Factor);
                result = NewtonStep.Run(candidate,unknown,backup,Evaluate,Solve,tolerance,
                    maxIterations,true,searches,Record);
                attempts.Add(new(end,depth,result,iterations,norm,failed,status));
            }
            if (retryChord && result == NewtonStatus.SearchFailed && searches > 0 &&
                previous != null && Factor != previousFactor)
            {
                double ratio = (end - Factor) / (Factor - previousFactor);
                if (ratio is > 0 and <= 2)
                {
                    Retry(0);
                    if (chordPerturbation != null && result == NewtonStatus.SearchFailed) Retry(1);
                    if (chordPerturbation != null && result == NewtonStatus.SearchFailed) Retry(-1);
                }

                void Retry(int sign)
                {
                    foreach (int d in unknown)
                    {
                        candidate[d] = u[d] + (u[d] - previous[d]) * ratio;
                        if (sign != 0) candidate[d] += sign * chordPerturbation![d] * (end - Factor);
                    }
                    result = NewtonStep.Run(candidate, unknown, backup, Evaluate, Solve, tolerance,
                        maxIterations, true, searches, Record);
                    attempts.Add(new(end, depth, result, iterations, norm, failed, status));
                }
            }
            if (result != NewtonStatus.Converged)
            {
                double mid = Factor + (end-Factor)*.5;
                return depth < maxCuts && mid != end && mid != Factor && Try(mid, depth+1) && Try(end, depth+1);
            }
            if (retryChord)
            {
                previousFactor = Factor;
                u.CopyTo(previous ??= new double[u.Length], 0);
            }
            else previous = null;
            Commit(end);
            return true;
        }
    }

    private void Commit(double factor)
    {
        (u, candidate) = (candidate, u);
        (states, trial) = (trial, states);
        (stresses, trialStresses) = (trialStresses, stresses);
        (forces, trialForces) = (trialForces, forces);
        Factor = factor;
        Steps++;
    }

    /// <summary>Перевести полную степень свободы (0..2n−1) в индекс свободной координаты для <see cref="EquilibriumPath.SetControl"/>.</summary>
    public int PathCoordinate(int control)
    {
        int index = Array.BinarySearch(free, control);
        return index >= 0 ? index : throw new ArgumentOutOfRangeException(nameof(control));
    }

    /// <summary>Передать новую сетку (<c>Steps == 0</c>) в исключительное владение одному <see cref="EquilibriumPath"/>
    /// для расчёта предельных точек, обхода складок и срыва симметрии (после вызова <see cref="Advance"/> недоступен).
    /// Управляющая степень <paramref name="control"/> задаётся в полной нумерации узловых степеней свободы.
    /// Ограничения: неподвижные опоры (<c>prescribed == 0</c>), пропорциональные силы, без автоматического поиска первого события.
    /// Для <see cref="IRestartMaterial{T}"/> согласование активного набора на базе (с ранним выходом по циклу и бюджетом 48) включается автоматически.
    /// При <paramref name="areaWeighted"/> (только для Q4 в режиме дуги) квадрат нормы перемещений усредняется по площади.</summary>
    public EquilibriumPath CreatePath(int control, bool arc, double displacementUnit,
        double loadUnit, double forceUnit, int direction = 1, bool areaWeighted = false)
    {
        if (pathOwned || Steps != 0) throw new InvalidOperationException();
        if (prescribed.Any(x => x != 0)) throw new NotSupportedException();
        int index = PathCoordinate(control);
        var units = PathUnits(displacementUnit, loadUnit, areaWeighted, arc);
        var path = new EquilibriumPath(new PathModel(this),free.Select(i => load[i]).ToArray(),
            units,Enumerable.Repeat(forceUnit,free.Length).ToArray(),index,arc,direction);
        pathOwned = true;
        return path;
    }

    /// <summary>Продолжить от принятой базы по сфере. λ — общее смещение опор 1, остальные
    /// закрепления нулевые, внешних узловых сил нет. При переходе с раскрытия связь снимается,
    /// Factor становится смещением опор. Дальше сеткой владеет только путь.</summary>
    public EquilibriumPath CreateBoundaryArc(double displacementUnit, double boundaryUnit,
        double forceUnit, int direction = 1, bool areaWeighted = false)
    {
        if (pathOwned) throw new InvalidOperationException();
        if (moving.Length == 0 || load.Any(x => x != 0))
            throw new NotSupportedException();
        var units = PathUnits(displacementUnit, boundaryUnit, areaWeighted, true);
        if (direction is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(direction));
        if (units.Any(x => !double.IsFinite(x) || x <= 0) || !double.IsFinite(forceUnit) || forceUnit <= 0)
            throw new ArgumentException();
        var index = new int[u.Length];
        Array.Fill(index, -1);
        for (int i = 0; i < free.Length; i++) index[free[i]] = i;
        boundaryColumn = new double[free.Length];
        matrix = BuildMatrix(index, index);
        var path = new EquilibriumPath(new BoundaryModel(this), new double[free.Length], units,
            Enumerable.Repeat(forceUnit, free.Length).ToArray(), free.Length, true, direction);
        Factor = BoundaryFactor;
        path.StartAt(free.Select(d => u[d]).ToArray(), Factor);
        pathOwned = true;
        return path;
    }

    private double[] PathUnits(double displacementUnit, double loadUnit, bool areaWeighted, bool arc)
    {
        var units = Enumerable.Repeat(displacementUnit,free.Length+1).ToArray();
        if (areaWeighted)
        {
            if (width != 8) throw new NotSupportedException();
            if (!arc) throw new ArgumentException(nameof(areaWeighted));
            var weights = new double[u.Length/2];
            Span<double> local = stackalloc double[4];
            for (int e = 0; e < elements.Length; e++)
            {
                ((PlaneQ4)elements[e]).NodalAreas(local);
                for (int i = 0; i < 4; i++) weights[dofs[e][2*i]/2] += local[i];
            }
            double total = weights.Sum();
            for (int i = 0; i < free.Length; i++)
                units[i] /= Math.Sqrt(weights[free[i]/2]/total);
        }
        units[^1] = loadUnit;
        return units;
    }

    private sealed class BoundaryModel(PlaneStrainMesh<T> owner) : PathModel(owner), IBoundaryPathModel
    {
        public double[] BoundaryColumn => Mesh.boundaryColumn!;
        public void SetBoundary(double value)
        {
            foreach (int d in Mesh.moving) Mesh.candidate[d] = Mesh.prescribed[d] * value;
        }
    }

    private class PathModel(PlaneStrainMesh<T> mesh) : IPathModel
    {
        protected PlaneStrainMesh<T> Mesh => mesh;
        private ulong[]? history;
        private int words, historyCount, changed, period;

        public CscMatrix Tangent => mesh.matrix;
        public int RedirectChanged => changed;
        public int RedirectPeriod => period;
        public void Commit(double lambda) => mesh.Commit(lambda);

        private int RecordMask()
        {
            var bits = mesh.active!;
            words = (bits.Length + 63) >> 6;
            int need = (historyCount + 1) * words;
            if (history == null || history.Length < need)
                Array.Resize(ref history, Math.Max(need, 9 * words));
            int offset = historyCount * words;
            Array.Clear(history, offset, words);
            for (int i = 0; i < bits.Length; i++)
                if (bits[i]) history[offset + (i >> 6)] |= 1UL << (i & 63);
            var current = history.AsSpan(offset, words);
            int found = 0;
            for (int prev = historyCount - 1; prev >= 0; prev--)
                if (current.SequenceEqual(history.AsSpan(prev * words, words)))
                {
                    found = historyCount - prev;
                    break;
                }
            historyCount++;
            return found;
        }

        public bool Trial(ReadOnlySpan<double> point, Span<double> forces, bool tangent)
        {
            bool atBase = tangent && mesh.material is IRestartMaterial<T>;
            for (int i = 0; i < mesh.free.Length; i++)
            {
                int d = mesh.free[i];
                mesh.candidate[d] = point[i];
                atBase &= point[i] == mesh.u[d];
            }
            if (atBase && mesh.boundaryColumn != null)
                atBase = mesh.candidate[mesh.moving[0]] == mesh.prescribed[mesh.moving[0]] * mesh.BoundaryFactor;
            mesh.restarting = atBase;
            if (atBase)
            {
                Array.Clear(mesh.active ??= new bool[mesh.states.Length]);
                historyCount = 0;
                changed = 0;
                period = 0;
                RecordMask();
            }
            if (!mesh.Assemble(tangent)) return false;
            for (int i = 0; i < mesh.free.Length; i++) forces[i] = mesh.trialForces[mesh.free[i]];
            return true;
        }

        public bool Redirect(ReadOnlySpan<double> direction)
        {
            if (!mesh.restarting) return false;
            changed = mesh.Redirect(direction);
            if (changed == 0)
            {
                period = 0;
                return false;
            }
            period = RecordMask();
            if (!mesh.Assemble(true)) throw new InvalidOperationException();
            return true;
        }
    }

    private void Record(int it, double residualNorm, bool ok)
    {
        iterations = it;
        norm = residualNorm;
    }
}
