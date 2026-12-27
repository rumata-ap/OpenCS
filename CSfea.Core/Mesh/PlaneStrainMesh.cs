using System.Diagnostics;
using CSfea.Materials;
using CSfea.Sparse;

namespace CSfea.Core;

/// <summary>Диагностика попытки. Номер точки равен 4e+q, −1 означает отсутствие локального отказа.</summary>
public readonly record struct PlaneAttempt(double Target, int Depth, NewtonStatus Result, int Iterations,
    double Residual, int FailedPoint, Status MaterialStatus);

/// <summary>Один пропорциональный путь сил и предписанных перемещений. Экземпляр принадлежит одному расчёту.</summary>
public sealed class PlaneStrainMesh<T> where T : unmanaged
{
    private readonly IMaterial3D<T> material;
    private readonly bool projectVolume;
    private readonly PlaneQ4[] elements;
    private readonly int[][] dofs, colors;
    private readonly int[] free, slots, failures;
    private readonly Status[] statuses;
    private readonly double[] load, prescribed, residual, backup;
    private readonly CscMatrix matrix;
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
    private double[] u, candidate, forces, trialForces;
    private T[] states, trial;
    private Stress6[] stresses, trialStresses;
    private double target, scale, norm;
    private int iterations, failed;
    private Status status;
    private long assemblyTicks, solveTicks, factorTicks;
    private readonly List<PlaneAttempt> attempts = new();

    public double Factor { get; private set; }
    public int Steps { get; private set; }
    public ReadOnlySpan<double> Displacements => u;
    public ReadOnlySpan<double> InternalForces => forces;
    public ReadOnlySpan<T> States => states;
    public ReadOnlySpan<Stress6> Stresses => stresses;
    public IReadOnlyList<PlaneAttempt> Attempts => attempts;
    public int Assemblies { get; private set; }
    public int Tangents { get; private set; }
    public int Solves { get; private set; }
    public int LuSolves { get; private set; }
    public double AssemblySeconds => (double)assemblyTicks / Stopwatch.Frequency;
    public double FactorSeconds => (double)factorTicks / Stopwatch.Frequency;
    public double SolveSeconds => (double)solveTicks / Stopwatch.Frequency;

    /// <summary>Две степени свободы на узел. Ключи prescribed — закреплённые степени, значения при множителе 1.</summary>
    public PlaneStrainMesh(IMaterial3D<T> material, (double X, double Y)[] nodes, int[][] cells,
        double[] load, IReadOnlyDictionary<int,double> prescribed, bool projectVolume = false, int threads = -1)
    {
        ArgumentNullException.ThrowIfNull(material);
        if (projectVolume && material is not VonMises) throw new NotSupportedException();
        this.material = material;
        this.projectVolume = projectVolume;
        parallel = new() { MaxDegreeOfParallelism = threads };
        assembleElement = AssembleElement;
        int n = nodes.Length * 2, count = cells.Length;
        if (count == 0 || load.Length != n || !load.All(double.IsFinite)) throw new ArgumentException();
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
        u = new double[n];
        candidate = new double[n];
        forces = new double[n];
        trialForces = new double[n];
        residual = new double[m];
        correction = new double[m];
        work = new double[m];
        linearResidual = new double[m];
        backup = new double[m];
        states = new T[4*count];
        Array.Fill(states, material.Initial);
        trial = new T[4*count];
        stresses = new Stress6[4*count];
        trialStresses = new Stress6[4*count];
        failures = new int[count];
        statuses = new Status[count];
        elements = new PlaneQ4[count];
        dofs = new int[count][];
        var pattern = new CooMatrix(m,m,64*count);
        var groups = new List<List<int>>();
        var used = new HashSet<int>[nodes.Length];
        for (int i = 0; i < nodes.Length; i++) used[i] = new();
        for (int e = 0; e < count; e++)
        {
            int[] cell = cells[e];
            if (cell.Length != 4 || cell.Any(i => (uint)i >= nodes.Length)) throw new ArgumentException(nameof(cells));
            elements[e] = new(Array.ConvertAll(cell, i => nodes[i]));
            var map = dofs[e] = cell.SelectMany(i => new[] {2*i, 2*i+1}).ToArray();
            foreach (int i in map)
                foreach (int j in map)
                    if (index[i] >= 0 && index[j] >= 0) pattern.Add(index[i],index[j],1);
            int color = 0;
            while (cell.Any(i => used[i].Contains(color))) color++;
            if (color == groups.Count) groups.Add(new());
            groups[color].Add(e);
            foreach (int i in cell) used[i].Add(color);
        }
        colors = groups.Select(g => g.ToArray()).ToArray();
        matrix = pattern.ToCsc();
        slots = new int[count*64];
        Array.Fill(slots, -1);
        for (int e = 0; e < count; e++)
            for (int j = 0; j < 8; j++)
            {
                int col = index[dofs[e][j]];
                if (col < 0) continue;
                for (int i = 0; i < 8; i++)
                {
                    int row = index[dofs[e][i]];
                    if (row < 0) continue;
                    int p = matrix.ColPtr[col];
                    while (matrix.RowIdx[p] != row) p++;
                    slots[64*e+8*i+j] = p;
                }
            }
        // Только для заведомо симметричной линеаризации. Неизвестный закон идёт через полную LU.
        if (m > 0 && material is VonMises or IsotropicElasticity)
        {
            // На малых системах создание выделенных потоков дороже самой факторизации.
            int workers = threads == -1 ? Environment.ProcessorCount : threads;
            chol = new() { MaxDegreeOfParallelism = m <= 2048 ? 1 : workers };
            chol.AnalyzePattern(matrix);
        }
    }

    private void AssembleElement(int e)
    {
        Span<double> v = stackalloc double[8], f = stackalloc double[8], k = stackalloc double[64];
        var map = dofs[e];
        for (int i = 0; i < 8; i++) v[i] = candidate[map[i]];
        statuses[e] = elements[e].Evaluate(material, v, states.AsSpan(4*e,4), trial.AsSpan(4*e,4),
            trialStresses.AsSpan(4*e,4), f, withTangent ? k : default, out failures[e], projectVolume,
            restarting ? active.AsSpan(4*e,4) : default);
        if (statuses[e] != Status.Success) return;
        for (int i = 0; i < 8; i++) trialForces[map[i]] += f[i];
        if (!withTangent) return;
        for (int i = 0; i < 64; i++)
        {
            int p = slots[64*e+i];
            if (p >= 0) matrix.Values[p] += k[i];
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
        if (tangent) { Tangents++; Array.Clear(matrix.Values); }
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
                failed = 4*e + failures[e];
                status = statuses[e];
                return false;
            }
        foreach (double value in trialForces)
            if (!double.IsFinite(value)) return false;
        return true;
    }

    private double Evaluate(bool tangent)
    {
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

    private bool Redirect(ReadOnlySpan<double> direction)
    {
        var law = (IRestartMaterial<T>)material;
        // На неподвижных опорах компоненты направления нулевые.
        for (int i = 0; i < free.Length; i++) candidate[free[i]] = direction[i];
        bool changed = false;
        Span<double> v = stackalloc double[8];
        for (int e = 0; e < elements.Length; e++)
        {
            for (int i = 0; i < 8; i++) v[i] = candidate[dofs[e][i]];
            changed |= elements[e].Redirect(law,states.AsSpan(4*e,4),v,active.AsSpan(4*e,4));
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
                if (!Redirect(du)) return du;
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

    /// <summary>Дойти до множителя (возможна разгрузка). При отказе сохраняются все сошедшиеся подшаги.
    /// Масштаб в Н задаёт нижнюю границу знаменателя относительной невязки.
    /// retrySecant разрешает второй старт по секущей из начала координат при
    /// отказе поиска на первой итерации. Для монотонного пропорционального пути.
    /// directional согласует ветви первой поправки при неподвижных опорах.</summary>
    public bool Advance(double factor, int steps = 1, double tolerance = 1e-9, int maxIterations = 30,
        int searches = 15, int maxCuts = 6, double forceScale = 1, bool retrySecant = false,
        bool directional = false)
    {
        if (pathOwned) throw new InvalidOperationException();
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
            for (int i = 0; i < free.Length; i++)
            {
                int d = free[i];
                candidate[d] = u[d];
                residual[i] = end*load[d];
            }
            scale = Math.Max(ForceNorm(residual), forceScale);
            if (!double.IsFinite(scale)) throw new ArgumentOutOfRangeException(nameof(factor));
            restarting = directional && Steps > 0;
            if (restarting) Array.Clear(active ??= new bool[states.Length]);
            var result = NewtonStep.Run(candidate, free, backup, Evaluate, Solve, tolerance,
                maxIterations, true, searches, Record, workResidual: material is VonMises ? residual : null);
            restarting = false;
            attempts.Add(new(end, depth, result, iterations, norm, failed, status));
            // На изломе начальная касательная со стороны разгрузки может дать
            // направление роста нормы при любом уменьшении поправки. Один
            // повтор с прогнозом по секущей от начала пропорционального пути.
            if (retrySecant && result == NewtonStatus.SearchFailed && iterations == 1 && searches > 0 &&
                Factor != 0 && end != Factor &&
                end/Factor is > 1 and <= 2)
            {
                foreach (int d in free) candidate[d] = u[d]*(end/Factor);
                result = NewtonStep.Run(candidate,free,backup,Evaluate,Solve,tolerance,
                    maxIterations,true,searches,Record);
                attempts.Add(new(end,depth,result,iterations,norm,failed,status));
            }
            if (result != NewtonStatus.Converged)
            {
                double mid = Factor + (end-Factor)*.5;
                return depth < maxCuts && mid != end && mid != Factor && Try(mid, depth+1) && Try(end, depth+1);
            }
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

    /// <summary>Передать новую сетку одному пути. Управляющая степень в полной нумерации.
    /// Неподвижные опоры, пропорциональные силы, без автоматического поиска событий.
    /// При areaWeighted квадрат нормы перемещений усредняется по площади с диагональными весами.</summary>
    internal EquilibriumPath CreatePath(int control, bool arc, double displacementUnit,
        double loadUnit, double forceUnit, int direction = 1, bool areaWeighted = false)
    {
        if (pathOwned || Steps != 0) throw new InvalidOperationException();
        if (prescribed.Any(x => x != 0)) throw new NotSupportedException();
        int index = Array.IndexOf(free,control);
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(control));
        var units = Enumerable.Repeat(displacementUnit,free.Length+1).ToArray();
        if (areaWeighted)
        {
            if (!arc) throw new ArgumentException(nameof(areaWeighted));
            var weights = new double[u.Length/2];
            Span<double> local = stackalloc double[4];
            for (int e = 0; e < elements.Length; e++)
            {
                elements[e].NodalAreas(local);
                for (int i = 0; i < 4; i++) weights[dofs[e][2*i]/2] += local[i];
            }
            double total = weights.Sum();
            for (int i = 0; i < free.Length; i++)
                units[i] /= Math.Sqrt(weights[free[i]/2]/total);
        }
        units[^1] = loadUnit;
        var path = new EquilibriumPath(new PathModel(this),free.Select(i => load[i]).ToArray(),
            units,Enumerable.Repeat(forceUnit,free.Length).ToArray(),index,arc,direction);
        pathOwned = true;
        return path;
    }

    private sealed class PathModel(PlaneStrainMesh<T> mesh) : IPathModel
    {
        public CscMatrix Tangent => mesh.matrix;
        public void Commit(double lambda) => mesh.Commit(lambda);

        public bool Trial(ReadOnlySpan<double> point, Span<double> forces, bool tangent)
        {
            bool atBase = tangent && mesh.material is IRestartMaterial<T>;
            for (int i = 0; i < mesh.free.Length; i++)
            {
                int d = mesh.free[i];
                mesh.candidate[d] = point[i];
                atBase &= point[i] == mesh.u[d];
            }
            mesh.restarting = atBase;
            if (atBase) Array.Clear(mesh.active ??= new bool[mesh.states.Length]);
            if (!mesh.Assemble(tangent)) return false;
            for (int i = 0; i < mesh.free.Length; i++) forces[i] = mesh.trialForces[mesh.free[i]];
            return true;
        }

        public bool Redirect(ReadOnlySpan<double> direction)
        {
            if (!mesh.restarting || !mesh.Redirect(direction)) return false;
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
