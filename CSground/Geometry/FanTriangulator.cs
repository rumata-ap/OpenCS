namespace CSground.Geometry;

/// <summary>Триангуляция выпуклого/простого полигона веером от первой вершины.</summary>
public static class FanTriangulator
{
    /// <summary>Строит <see cref="SurfaceMesh"/> по вершинам на плоскости и их отметкам.</summary>
    public static SurfaceMesh Triangulate(IReadOnlyList<Point2d> vertices, IReadOnlyList<double> elevations)
    {
        if (vertices.Count != elevations.Count)
            throw new ArgumentException("Количество вершин и отметок должно совпадать.", nameof(elevations));

        if (vertices.Count < 3)
            return new SurfaceMesh([]);

        var tris = new List<Triangle2d>(vertices.Count - 2);
        var a = vertices[0];
        var za = elevations[0];
        for (var i = 1; i < vertices.Count - 1; i++)
        {
            tris.Add(new Triangle2d
            {
                A = a,
                B = vertices[i],
                C = vertices[i + 1],
                Za = za,
                Zb = elevations[i],
                Zc = elevations[i + 1]
            });
        }
        return new SurfaceMesh(tris);
    }
}
