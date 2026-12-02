namespace CScore.Fem;

/// <summary>Начальные виды 3D-окна схемы.</summary>
public static class FemViewPresets
{
    /// <summary>
    /// Плоская схема в вертикальной плоскости XZ (балка по X, рама, ферма мастеров): не меньше двух узлов, все на Y = 0
    /// (в пределах <paramref name="tol"/>, м) и есть разброс по X или Z. Такую схему удобно открывать видом сбоку.
    /// </summary>
    public static bool IsPlaneXz(IReadOnlyList<FemNode> nodes, double tol = 1e-6)
    {
        if (nodes.Count < 2) return false;
        double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
        foreach (var n in nodes)
        {
            if (Math.Abs(n.Y) > tol) return false;
            minX = Math.Min(minX, n.X); maxX = Math.Max(maxX, n.X);
            minZ = Math.Min(minZ, n.Z); maxZ = Math.Max(maxZ, n.Z);
        }
        return maxX - minX > tol || maxZ - minZ > tol;
    }
}
