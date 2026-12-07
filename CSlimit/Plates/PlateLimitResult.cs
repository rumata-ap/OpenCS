using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>H — шаг разбивки, м; Pattern и Jitter — узор разбивки (экспериментально).</summary>
public sealed record PlateLimitOptions(double H, MeshPattern Pattern = MeshPattern.CrissCross, double Jitter = 0);

public enum PlateLimitStatus { Ok, InvalidModel, NoMechanism, ZeroCapacity, SolverFailure }

/// <summary>Линия излома — ломаная одного знака: Sign = +1 — растяжение снизу, −1 — сверху.
/// Повороты — у нормированного механизма (работа эталонной нагрузки = 1).</summary>
public sealed record YieldLine(int Sign, IReadOnlyList<Pt> Points, double Length,
    double MeanRotation, double MaxRotation, double Work, double WorkShare);

/// <summary>Результат: Lambda — множитель эталонной нагрузки (оценка сверху для данной разбивки).</summary>
public sealed class PlateLimitResult
{
    public PlateLimitStatus Status { get; init; }
    public IReadOnlyList<string> Messages { get; init; } = [];
    public double Lambda { get; init; } = double.NaN;
    public PlateLimitMesh? Mesh { get; init; }
    public double[] Deflection { get; init; } = [];
    public double[] EdgeRotation { get; init; } = [];
    public double[] EdgeWork { get; init; } = [];
    /// <summary>Двойственные цены строк связи по сторонам — задел для оценки снизу (срез 3).</summary>
    public double[] EdgeDual { get; init; } = [];
    public IReadOnlyList<YieldLine> YieldLines { get; init; } = [];
    public int Variables { get; init; }
    public int Constraints { get; init; }
    public int Iterations { get; init; }
    public TimeSpan DiscretizationTime { get; init; }
    public TimeSpan SolverTime { get; init; }

    internal static PlateLimitResult Fail(PlateLimitStatus status, IReadOnlyList<string> messages, PlateLimitMesh? mesh = null) =>
        new() { Status = status, Messages = messages, Mesh = mesh };
}
