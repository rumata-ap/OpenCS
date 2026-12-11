using CSlimit.Lp;

namespace CSlimit.Frames;

/// <summary>Шаг уточняется удвоением числа участков на каждом нагруженном стержне.</summary>
public sealed record FrameLimitOptions(int InitialDivisions = 4, int MaxDivisions = 32, double RelativeGap = 0.01);

/// <summary>Положение шарнира и скачки удлинения (м) и поворотов (рад), нормированные работой Q;
/// <see cref="Displacement"/> — перемещение точки шарнира перед скачком (со стороны начала стержня).</summary>
public sealed record FrameHinge(int MemberTag, double Distance, FrameVector Position,
    double Extension, double RotationY, double RotationZ, FrameVector Displacement = default);

/// <summary>Оценки множителя, шарниры механизма верхней оценки и перемещения (повороты)
/// его узлов в порядке <see cref="FrameModel.Nodes"/>; null — механизма нет.</summary>
public sealed record FrameLimitResult(LpStatus Status, double? Lower, double? Upper,
    IReadOnlyList<FrameHinge> Hinges, int Divisions, string Message,
    IReadOnlyList<FrameVector>? NodeDisplacements = null, IReadOnlyList<FrameVector>? NodeRotations = null);

/// <summary>МПР стержневых систем первого порядка. Срез и кручение передаются из равновесия.</summary>
public static class FrameLimitSolver
{
    static readonly ILinearProgramSolver DefaultLp = new HighsLinearProgramSolver();

    public static FrameLimitResult Solve(FrameModel model, FrameLimitOptions? options = null,
        CancellationToken cancel = default) => Solve(model, options ?? new(), DefaultLp, cancel);

    public static FrameLimitResult Solve(FrameModel model, FrameLimitOptions options, ILinearProgramSolver solver,
        CancellationToken cancel = default)
    {
        string? error = Validate(model, options);
        if (error != null) return new(LpStatus.Failed, null, null, [], 0, error);

        double? bestLower = null;
        double bestUpper = double.PositiveInfinity;
        IReadOnlyList<FrameHinge> hinges = [];
        IReadOnlyList<FrameVector>? displacements = null;
        IReadOnlyList<FrameVector>? rotations = null;
        bool permanent = model.Nodes.Any(n => n.Permanent != default) || model.Members.Any(m => m.Permanent != default);
        bool initialCertified = !permanent;
        for (int divisions = options.InitialDivisions; ; divisions = Math.Min(2 * divisions, options.MaxDivisions))
        {
            cancel.ThrowIfCancellationRequested();
            var inner = FrameLimitLp.Build(model, divisions, inner: true);
            var lower = inner.Solve(solver, cancel);
            if (lower.Status == LpStatus.Optimal)
            {
                bestLower = Math.Max(bestLower ?? 0, lower.X[0]);
                if (!initialCertified) initialCertified = inner.Solve(solver, cancel, atZero: true).Status == LpStatus.Optimal;
            }

            var outer = FrameLimitLp.Build(model, divisions, inner: false);
            if (!initialCertified && outer.Solve(solver, cancel, atZero: true).Status == LpStatus.Infeasible)
                return new(LpStatus.Infeasible, null, null, [], divisions, "Постоянная нагрузка исчерпывает несущую способность до приложения эталонной.");
            var upper = outer.Solve(solver, cancel);
            if (upper.Status != LpStatus.Optimal)
                return new(upper.Status, bestLower, null, [], divisions, upper.Message);
            if (upper.X[0] <= bestUpper)
            {
                bestUpper = upper.X[0];
                (displacements, rotations) = outer.ExtractDisplacements(upper);
                hinges = outer.ExtractHinges(upper, displacements, rotations);
            }

            double tolerance = 1e-7 * Math.Max(1, bestUpper);
            if (bestLower > bestUpper + tolerance)
                return new(LpStatus.Failed, null, null, [], divisions, "Нижняя оценка превышает верхнюю.");
            if (bestLower > bestUpper) bestLower = bestUpper; // допуск ЛП
            double gap = options.RelativeGap * Math.Abs(bestUpper) + tolerance;
            if ((initialCertified && bestLower is double lo && bestUpper - lo <= gap) || divisions == options.MaxDivisions)
            {
                if (!initialCertified)
                    return new(LpStatus.Optimal, null, bestUpper, hinges, divisions,
                        "Статическая допустимость постоянной нагрузки не подтверждена.", displacements, rotations);
                return new(LpStatus.Optimal, bestLower, bestUpper, hinges, divisions,
                    bestLower == null ? "Статически допустимое решение внутри области прочности не найдено."
                    : bestUpper - bestLower > gap ? "Ширина вилки превышает заданный допуск." : "", displacements, rotations);
            }
        }

    }

    static string? Validate(FrameModel model, FrameLimitOptions options)
    {
        if (options.InitialDivisions < 1 || options.MaxDivisions < options.InitialDivisions ||
            options.MaxDivisions > 1024 || !double.IsFinite(options.RelativeGap) || options.RelativeGap <= 0)
            return "Некорректные параметры разбиения стержней.";
        if (model.Members.Count == 0 || model.Nodes.Count == 0)
            return "В схеме отсутствуют стержни.";
        if (!Enum.IsDefined(model.Plane))
            return "Неизвестный тип плоскости стержневой схемы.";
        if (model.Nodes.Select(n => n.Tag).Distinct().Count() != model.Nodes.Count ||
            model.Members.Select(m => m.Tag).Distinct().Count() != model.Members.Count)
            return "Теги узлов и стержней должны быть уникальны.";
        foreach (var n in model.Nodes)
            if (!n.Position.IsFinite || !ValidMask(n.Fixed) || !Finite(n.Permanent) || !Finite(n.Reference))
                return $"Некорректные данные узла {n.Tag}.";
        foreach (var m in model.Members)
        {
            if ((uint)m.I >= model.Nodes.Count || (uint)m.J >= model.Nodes.Count ||
                !ValidMask(m.ReleaseI) || !ValidMask(m.ReleaseJ) || !Finite(m.Permanent) || !Finite(m.Reference))
                return $"Некорректные данные стержня {m.Tag}.";
            var axis = model.Nodes[m.J].Position - model.Nodes[m.I].Position;
            if (!double.IsFinite(axis.Length) || axis.Length <= 1e-10 || !m.LocalY.IsFinite ||
                !double.IsFinite(m.LocalY.Length) || Math.Abs(m.LocalY.Length - 1) > 1e-8 ||
                Math.Abs(axis.Dot(m.LocalY)) > 1e-8 * axis.Length)
                return $"Некорректные длина или локальные оси стержня {m.Tag}.";
            if (!ValidPlanes(m.Section.Inner) || !ValidPlanes(m.Section.Outer ?? m.Section.Inner))
                return $"Некорректные грани области прочности стержня {m.Tag}.";
            if (m.Section.Envelope != null && !ValidPlanes(m.Section.Envelope))
                return $"Некорректные ограничения оболочки области прочности стержня {m.Tag}.";
        }
        if (model.Nodes.All(n => n.Reference == default) && model.Members.All(m => m.Reference == default))
            return "Эталонная нагрузка равна нулю.";
        if (model.NormalIndex >= 0)
        {
            var normal = model.Normal;
            var origin = model.Nodes[0].Position;
            if (model.Nodes.Any(n => Math.Abs((n.Position - origin).Dot(normal)) > 1e-8 ||
                    !InPlane(n.Permanent.Force) || !InPlane(n.Reference.Force) ||
                    !NormalMoment(n.Permanent.Moment) || !NormalMoment(n.Reference.Moment)) ||
                model.Members.Any(m => !InPlane(m.Permanent.Start) || !InPlane(m.Permanent.End) ||
                    !InPlane(m.Reference.Start) || !InPlane(m.Reference.End)))
                return "Геометрия или нагрузки выходят из выбранной плоскости.";

            bool InPlane(FrameVector v) => Math.Abs(normal.Dot(v)) <= 1e-10 * Math.Max(1, v.Length);
            bool NormalMoment(FrameVector v) => normal.Cross(v).Length <= 1e-10 * Math.Max(1, v.Length);
        }
        return null;
    }

    static bool ValidMask(int mask) => (mask & ~63) == 0;
    static bool Finite(FrameAction a) => a.Force.IsFinite && a.Moment.IsFinite;
    static bool Finite(FrameLineLoad a) => a.Start.IsFinite && a.End.IsFinite;
    static bool ValidPlanes(IReadOnlyList<FrameYieldPlane> planes) => planes.Count > 0 && planes.All(p =>
        double.IsFinite(p.A) && double.IsFinite(p.B) && double.IsFinite(p.C) &&
        double.IsFinite(p.Resistance) && (p.A != 0 || p.B != 0 || p.C != 0));
}
