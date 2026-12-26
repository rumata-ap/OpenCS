using CSfea.Sparse;

namespace CSfea.Core;

public enum NewtonStatus { Converged, IterationLimit, SearchFailed, InvalidResidual, LinearFailure }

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
            double work = workResidual == null ? 0 : Math.Abs(Dense.Dot(workResidual, du));
            bool accepted = false;
            for (int ls = 0; ls < (search ? searches : 1); ls++, alpha *= .5)
            {
                for (int i = 0; i < free.Length; i++) u[free[i]] = backup[i] + alpha * du[i];
                if (!search) { accepted = true; break; }
                last = evaluate(false);
                if (ls == 0) first = last;
                if (double.IsFinite(last) && (last < tolerance || (workResidual == null ? last < norm
                    : Math.Abs(Dense.Dot(workResidual, du)) < work))) { accepted = true; break; }
            }
            trace?.Add(new(step, it, norm, accepted ? alpha : 0, accepted, first, last,
                Dense.Norm(du) / Math.Max(Dense.Norm(backup), 1e-300), null));
            if (!accepted) return NewtonStatus.SearchFailed;
        }
    }
}
