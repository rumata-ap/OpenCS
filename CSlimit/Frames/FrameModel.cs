namespace CSlimit.Frames;

/// <summary>Трёхмерный вектор в правой системе координат.</summary>
public readonly record struct FrameVector(double X, double Y, double Z)
{
    public static FrameVector operator +(FrameVector a, FrameVector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static FrameVector operator -(FrameVector a, FrameVector b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static FrameVector operator *(double k, FrameVector a) => new(k * a.X, k * a.Y, k * a.Z);
    public double Dot(FrameVector b) => X * b.X + Y * b.Y + Z * b.Z;
    public FrameVector Cross(FrameVector b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    internal bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}

/// <summary>Узловые сила и момент в глобальных осях, кН и кН·м.</summary>
public readonly record struct FrameAction(FrameVector Force, FrameVector Moment);

/// <summary>Интенсивность нагрузки, линейная по всей длине расчётного стержня, кН/м, в глобальных осях.</summary>
public readonly record struct FrameLineLoad(FrameVector Start, FrameVector End);

/// <summary>Грань области прочности: A·N + B·My + C·Mz ≤ Resistance в физических осях стержня.</summary>
public readonly record struct FrameYieldPlane(double A, double B, double C, double Resistance);

/// <summary>Многогранники, вписанный и описанный относительно заданной области прочности сечения.</summary>
public sealed record FrameSection(IReadOnlyList<FrameYieldPlane> Inner, IReadOnlyList<FrameYieldPlane>? Outer = null)
{
    /// <summary>Простые ограничения, общие для обеих областей, для последовательного добавления граней.</summary>
    public IReadOnlyList<FrameYieldPlane>? Envelope { get; init; }
}

/// <summary>Узел расчётной схемы. Биты закреплений: Tx, Ty, Tz, Rx, Ry, Rz.</summary>
public sealed record FrameNode(int Tag, FrameVector Position, int Fixed)
{
    public FrameAction Permanent { get; init; }
    public FrameAction Reference { get; init; }
}

/// <summary>Прямой стержень. I и J — индексы узлов. Биты освобождений в местных осях: N, Qy, Qz, T, My, Mz.</summary>
public sealed record FrameMember(int Tag, int I, int J, FrameVector LocalY, FrameSection Section)
{
    public int ReleaseI { get; init; }
    public int ReleaseJ { get; init; }
    public FrameLineLoad Permanent { get; init; }
    public FrameLineLoad Reference { get; init; }
}

/// <summary>Плоскость плоской модели в глобальных координатах либо пространственная постановка.</summary>
public enum FramePlane { Spatial, XY, XZ, YZ }

/// <summary>Стержневая схема на G + λQ.</summary>
public sealed record FrameModel(IReadOnlyList<FrameNode> Nodes, IReadOnlyList<FrameMember> Members)
{
    public FramePlane Plane { get; init; }

    internal int NormalIndex => Plane switch { FramePlane.XY => 2, FramePlane.XZ => 1, FramePlane.YZ => 0, _ => -1 };
    internal FrameVector Normal => Plane switch
    {
        FramePlane.XY => new(0, 0, 1), FramePlane.XZ => new(0, 1, 0), FramePlane.YZ => new(1, 0, 0), _ => default
    };
}
