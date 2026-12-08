namespace CSlimit.Lp;

/// <summary>Задача ЛП: min cᵀx при RowLower ≤ Ax ≤ RowUpper, ColLower ≤ x ≤ ColUpper.
/// A хранится по строкам (CSR). Бесконечные границы — double.±Infinity.</summary>
public sealed class LinearProgram
{
    public required double[] Cost { get; init; }
    public required double[] ColLower { get; init; }
    public required double[] ColUpper { get; init; }
    public required double[] RowLower { get; init; }
    public required double[] RowUpper { get; init; }
    /// <summary>Начало строки i в ColIndex/Values; длина — число строк + 1.</summary>
    public required int[] RowStart { get; init; }
    public required int[] ColIndex { get; init; }
    public required double[] Values { get; init; }
    public int Columns => Cost.Length;
    public int Rows => RowLower.Length;
}

/// <summary>Построитель задачи ЛП по строкам.</summary>
public sealed class LinearProgramBuilder
{
    readonly List<double> _cost = [], _colLo = [], _colHi = [], _rowLo = [], _rowHi = [], _val = [];
    readonly List<int> _rowStart = [0], _colIdx = [];

    public int Columns => _cost.Count;
    public int Rows => _rowLo.Count;

    public int AddColumn(double cost, double lower, double upper)
    {
        _cost.Add(cost); _colLo.Add(lower); _colHi.Add(upper);
        return _cost.Count - 1;
    }

    /// <summary>Строка lower ≤ Σ a·x ≤ upper; повторные столбцы суммируются, нули отбрасываются.</summary>
    public int AddRow(double lower, double upper, IEnumerable<(int Col, double A)> terms)
    {
        // Строки короткие (до десятка членов): сортировка буфера дешевле словаря на каждую строку.
        _buf.Clear();
        foreach (var t in terms)
        {
            if ((uint)t.Col >= (uint)_cost.Count)
                throw new ArgumentOutOfRangeException(nameof(terms), $"столбец {t.Col} не создан");
            _buf.Add(t);
        }
        _buf.Sort(static (x, y) => x.Col.CompareTo(y.Col));
        for (int i = 0; i < _buf.Count;)
        {
            int c = _buf[i].Col;
            double a = 0;
            for (; i < _buf.Count && _buf[i].Col == c; i++) a += _buf[i].A;
            if (a != 0) { _colIdx.Add(c); _val.Add(a); }
        }
        _rowLo.Add(lower); _rowHi.Add(upper); _rowStart.Add(_colIdx.Count);
        return _rowLo.Count - 1;
    }

    readonly List<(int Col, double A)> _buf = [];

    public LinearProgram Build() => new()
    {
        Cost = [.. _cost], ColLower = [.. _colLo], ColUpper = [.. _colHi],
        RowLower = [.. _rowLo], RowUpper = [.. _rowHi],
        RowStart = [.. _rowStart], ColIndex = [.. _colIdx], Values = [.. _val],
    };
}

public enum LpStatus { Optimal, Infeasible, Unbounded, Failed }

/// <summary>Результат ЛП. RowDual — двойственные цены строк (знак — по соглашению HiGHS).</summary>
public sealed record LpResult(LpStatus Status, double Objective, double[] X, double[] RowDual,
    TimeSpan Time, int Iterations, string Message);

public interface ILinearProgramSolver
{
    LpResult Solve(LinearProgram lp, CancellationToken cancel = default);
}
