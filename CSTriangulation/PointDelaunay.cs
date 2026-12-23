using TriangleNet.Geometry;
using TriangleMesh = TriangleNet.Meshing;

namespace CSTriangulation
{
   /// <summary>Триангуляция Делоне облака точек (выпуклая оболочка, без сегментов) на Triangle.NET.</summary>
   public static class PointDelaunay
   {
      /// <summary>
      /// Тройки индексов входных точек (длина кратна 3) или null — меньше трёх точек, все на одной прямой или
      /// Triangle.NET не справился. Совпадающие точки дают индекс первой из них.
      /// </summary>
      public static int[]? Triangulate(IReadOnlyList<(double X, double Y)> points, IReadOnlyList<(int A, int B)>? edges = null)
      {
         if (points.Count < 3) return null;
         var index = new Dictionary<(double, double), int>();
         for (int i = 0; i < points.Count; i++) index.TryAdd(points[i], i);
         // Свой экземпляр предикатов: общий RobustPredicates.Default ломается при параллельных триангуляциях.
         var config = new TriangleNet.Configuration(
            () => new TriangleNet.RobustPredicates(),
            () => new TriangleNet.TrianglePool());
         TriangleMesh.IMesh mesh;
         try
         {
            var vertices = points.Select(p => new Vertex(p.X, p.Y)).ToList();
            var mesher = new TriangleMesh.GenericMesher(config);
            if (edges is not { Count: > 0 }) mesh = mesher.Triangulate(vertices);
            else
            {
               var polygon = new Polygon();
               foreach (var v in vertices) polygon.Add(v);
               foreach (var (a, b) in edges) polygon.Add(new Segment(vertices[a], vertices[b]));
               mesh = mesher.Triangulate(polygon, new TriangleMesh.ConstraintOptions { Convex = true });
               // Пересечения ограничений с новыми вершинами требуют явного разрешения высот.
               if (mesh.Vertices.Count != vertices.Count) return null;
            }
         }
         catch (Exception) { return null; }
         var tri = new List<int>();
         var ids = new int[3];
         foreach (var t in mesh.Triangles)
         {
            bool ok = true;
            for (int k = 0; k < 3 && ok; k++)
            {
               var v = t.GetVertex(k);
               ok = index.TryGetValue((v.X, v.Y), out ids[k]);
            }
            if (ok) tri.AddRange(ids);
         }
         if (edges is { Count: > 0 })
         {
            // Не отдаём поверхность, если ограничение потеряно или разбито посторонним пикетом.
            var missing = edges.Select(e => (Math.Min(e.A, e.B), Math.Max(e.A, e.B))).ToHashSet();
            for (int i = 0; i < tri.Count; i += 3)
               for (int j = 0; j < 3; j++)
               {
                  int a = tri[i + j], b = tri[i + (j + 1) % 3];
                  missing.Remove((Math.Min(a, b), Math.Max(a, b)));
               }
            if (missing.Count > 0) return null;
         }
         return tri.Count == 0 ? null : tri.ToArray();
      }
   }
}
