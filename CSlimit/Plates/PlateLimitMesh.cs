using CSlimit.Geometry;

namespace CSlimit.Plates;

public enum MeshEdgeKind { Interior, FreeBoundary, SimpleBoundary, ClampedBoundary }

/// <summary>Сторона разбивки: A→B идёт против часовой стрелки в треугольнике Left; Right — сосед (−1 на краю).</summary>
public readonly record struct MeshEdge(int A, int B, int Left, int Right, MeshEdgeKind Kind);

/// <summary>Внутренняя разбивка плиты на жёсткие треугольные диски (не сетка КЭ: без жёсткостей).</summary>
public sealed class PlateLimitMesh
{
    public required Pt[] Vertices { get; init; }
    /// <summary>Треугольники против часовой стрелки.</summary>
    public required (int A, int B, int C)[] Triangles { get; init; }
    public required bool[] FixedVertex { get; init; }
    /// <summary>Треугольник внутри следа колонны.</summary>
    public required bool[] RigidTriangle { get; init; }
    /// <summary>Индекс зоны армирования, −1 — армирование плиты.</summary>
    public required int[] TriangleZone { get; init; }
    /// <summary>Предельные моменты треугольника; null — у жёсткого треугольника (внутри следа колонны).</summary>
    public required PlateMoments?[] TriangleMoments { get; init; }
    /// <summary>Эталонная нагрузка по площади на треугольник, кПа.</summary>
    public required double[] TriangleLoad { get; init; }
    /// <summary>Эталонные сосредоточенные силы в вершинах, кН.</summary>
    public required double[] VertexForce { get; init; }
    public required MeshEdge[] Edges { get; init; }
    public required double H { get; init; }
    public required double Scale { get; init; }
    /// <summary>Края разбивки, не совпавшие с контуром (считаются свободными); в норме 0.</summary>
    public int UnmatchedBoundaryEdges { get; init; }
    /// <summary>Стороны, на которых разрешён излом; null — на всех (иначе — схема излома пользователя).</summary>
    public bool[]? HingeAllowed { get; init; }

    public double TriangleArea(int t)
    {
        var (a, b, c) = Triangles[t];
        return 0.5 * Geom2D.Cross(Vertices[b] - Vertices[a], Vertices[c] - Vertices[a]);
    }

    public Pt Centroid(int t)
    {
        var (a, b, c) = Triangles[t];
        return new((Vertices[a].X + Vertices[b].X + Vertices[c].X) / 3, (Vertices[a].Y + Vertices[b].Y + Vertices[c].Y) / 3);
    }
}
