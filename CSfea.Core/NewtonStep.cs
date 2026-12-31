using CSfea.Sparse;

namespace CSfea.Core;

/// <summary>Исход одной попытки шага Ньютона.</summary>
public enum NewtonStatus
{
    /// <summary>Относительная невязка стала ниже допуска.</summary>
    Converged,
    /// <summary>Исчерпан предел итераций без достижения допуска.</summary>
    IterationLimit,
    /// <summary>Поиск длины шага не нашёл допустимую точку или не выполнена проверка хорды/ориентации.</summary>
    SearchFailed,
    /// <summary>Вычисленная невязка или материальный отклик некорректны (неконечное значение или отказ точки).</summary>
    InvalidResidual,
    /// <summary>Отказ линейного решателя, невязка по обратной ошибке выше допуска или неконечная поправка.</summary>
    LinearFailure
}

/// <summary>Одна попытка. Владелец передаёт пробные перемещения и фиксирует историю только при сходимости.</summary>
internal static class NewtonStep
{
    internal static NewtonStatus Run(double[] u, int[] free, double[] backup,
        Func<bool, double> evaluate, Func<double[]> solve, double tolerance, int iterations,
        bool search, int searches, Action<int, double, bool> record,
        int step = 0, List<NewtonStepTrace>? trace = null, double[]? workResidual = null)
    {
        if (iterations < 1 || searches < 0 || !(tolerance > 0 && double.IsFinite(tolerance)))
            throw new ArgumentOutOfRangeException();
        for (int it = 1; ; it++)
        {
            double norm = evaluate(true);
            bool ok = double.IsFinite(norm) && norm < tolerance;
            record(it, norm, ok);
            if (ok) return NewtonStatus.Converged;
            if (!double.IsFinite(norm)) return NewtonStatus.InvalidResidual;
            if (it == iterations) return NewtonStatus.IterationLimit;

            double[] du;
            try
            {
                du = solve();
                foreach (double value in du)
                    if (!double.IsFinite(value)) throw new InvalidOperationException("приращение не конечно");
            }
            catch (InvalidOperationException ex)
            {
                trace?.Add(new(step, it, norm, 0, false, double.NaN, double.NaN, double.NaN, ex.Message));
                return NewtonStatus.LinearFailure;
            }

            for (int i = 0; i < free.Length; i++) backup[i] = u[free[i]];
            double first = double.NaN, last = double.NaN, alpha = 1;
            // Для выпуклого потенциала производная вдоль поправки равна −r·du.
            // На изломе поверхности направление может не уменьшать евклидову норму r.
            double work = workResidual == null ? 0 : Dense.Dot(workResidual, du);
            if (search && workResidual != null && (!(work > 0) || !double.IsFinite(work)))
                return NewtonStatus.LinearFailure;
            double previousSlope = double.NaN, previousNorm = double.NaN;
            bool accepted = false;
            for (int ls = 0; ls < (search ? searches : 1); ls++, alpha *= .5)
            {
                for (int i = 0; i < free.Length; i++) u[free[i]] = backup[i] + alpha * du[i];
                if (!search) { accepted = true; break; }
                last = evaluate(false);
                if (ls == 0) first = last;
                if (!double.IsFinite(last))
                {
                    previousSlope = double.NaN;
                    continue;
                }
                if (last < tolerance) { accepted = true; break; }
                if (workResidual == null)
                {
                    if (last < norm) { accepted = true; break; }
                    continue;
                }

                // s(t) = r(u+t·du)·du не возрастает. Нижняя сумма интеграла s
                // на [0,2α] равна α(s(α)+s(2α)). При смене знака одной |s| мало.
                double slope = Dense.Dot(workResidual, du);
                if (double.IsFinite(slope) && slope < work && slope >= 0)
                {
                    if (previousSlope < 0 && slope > -previousSlope)
                    {
                        alpha *= 2;
                        last = previousNorm;
                        // Следующая evaluate(true) заново собирает силы и историю до проверки.
                        for (int i = 0; i < free.Length; i++) u[free[i]] = backup[i] + alpha * du[i];
                    }
                    accepted = true;
                    break;
                }
                previousSlope = slope;
                previousNorm = last;
            }
            trace?.Add(new(step, it, norm, accepted ? alpha : 0, accepted, first, last,
                Dense.Norm(du) / Math.Max(Dense.Norm(backup), 1e-300), null));
            if (!accepted) return NewtonStatus.SearchFailed;
        }
    }
}
