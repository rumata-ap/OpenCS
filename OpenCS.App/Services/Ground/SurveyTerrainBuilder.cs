using CSground.Geometry;
using CSground.Domain;
using CSTriangulation;
using OpenCS.Services.Cad;

namespace OpenCS.Services.Ground;

/// <summary>Причина исключения подписи из набора вершин.</summary>
public enum SurveyIssueKind { NonNumeric, InvalidCoordinate, Duplicate, Conflict }

/// <summary>Индексы в переданной выборке, начиная с нуля. Для совпадения XY указан первый пикет.</summary>
public sealed record SurveyIssue(SurveyIssueKind Kind, int Index, int? FirstIndex = null);

/// <summary>Ключ грани не зависит от порядка вершин или нумерации в триангуляторе.</summary>
public readonly record struct SurveyFace(Point2d A, Point2d B, Point2d C)
{
    public static SurveyFace From(Triangle2d t)
    {
        static bool After(Point2d p, Point2d q) => p.X > q.X || (p.X == q.X && p.Y > q.Y);
        var (a, b, c) = (t.A, t.B, t.C);
        if (After(a, b)) (a, b) = (b, a);
        if (After(b, c)) (b, c) = (c, b);
        if (After(a, b)) (a, b) = (b, a);
        return new(a, b, c);
    }
}

/// <summary>Для интерполяции доступна только подтверждённая часть предварительной триангуляции.</summary>
public sealed record SurveyTerrainResult(IReadOnlyList<Triangle2d> Candidates, IReadOnlyList<SurveyIssue> Issues)
{
    public SurfaceMesh? Mesh { get; private init; }

    public SurveyTerrainResult WithCoverage(IEnumerable<SurveyFace>? coverage)
    {
        var keys = coverage?.ToHashSet() ?? [];
        var faces = Candidates.Where(t => keys.Contains(SurveyFace.From(t))).ToArray();
        return this with { Mesh = faces.Length == 0 ? null : new SurfaceMesh(faces) };
    }
}

/// <summary>Построение поверхности по выбранным подписям без изменения чертежа, скважин и ИГЭ.</summary>
public static class SurveyTerrainBuilder
{
    /// <summary>По команде пользователя дополняет только пустые отметки в пределах соответствующей сетки.</summary>
    public static int FillMissing(IEnumerable<StructureVertex> vertices, SurfaceMesh? natural, SurfaceMesh? design)
    {
        int count = 0;
        foreach (var v in vertices)
        {
            if (v.Black == null && natural?.TrySampleElevation(v.X, v.Y) is double black)
            {
                v.Black = black;
                count++;
            }
            if (v.Red == null && design?.TrySampleElevation(v.X, v.Y) is double red)
            {
                v.Red = red;
                count++;
            }
        }
        return count;
    }

    public static SurveyTerrainResult Build(SurveyDrawing survey) =>
        survey.Registration is { } transform
            ? Build(survey.Labels, transform, 1).WithCoverage(survey.CoverageV1)
            : new([], []);

    /// <summary>Предпросмотр без подтверждения. Масштаб применяется только к XY.</summary>
    public static SurveyTerrainResult Build(IReadOnlyList<SurveyLabel> labels, DxfCoordTransform transform, double metersPerUnit)
    {
        if (!double.IsFinite(metersPerUnit) || metersPerUnit <= 0)
            throw new ArgumentOutOfRangeException(nameof(metersPerUnit));
        if (!double.IsFinite(transform.Scale) || transform.Scale <= 0 ||
            !double.IsFinite(transform.Scale * metersPerUnit) || !double.IsFinite(transform.RotationDeg) ||
            !double.IsFinite(transform.OffsetX) || !double.IsFinite(transform.OffsetY))
            throw new ArgumentOutOfRangeException(nameof(transform));

        var issues = new List<SurveyIssue>();
        var vertices = new List<(Point2d Point, double Height, int Source)>();
        var indices = new Dictionary<Point2d, int>();
        // Из-за округления при выводе в PDF концы смежных штрихов могут образовать
        // микропересечение после поворота. Совмещаем только концы линий, в метрах.
        const double tolerance = 1e-6;
        var endpoints = new Dictionary<(double X, double Y), List<Point2d>>();
        Point2d Endpoint(Point2d p)
        {
            double x = Math.Floor(p.X / tolerance), y = Math.Floor(p.Y / tolerance);
            for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++)
            {
                if (!endpoints.TryGetValue((x + i, y + j), out var nearby)) continue;
                foreach (var other in nearby)
                    if (double.Hypot(p.X - other.X, p.Y - other.Y) <= tolerance) return other;
            }
            if (!endpoints.TryGetValue((x, y), out var bucket)) endpoints.Add((x, y), bucket = []);
            bucket.Add(p);
            return p;
        }
        var edges = new HashSet<(int A, int B)>();
        for (int i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            if (label.Elevation is not double height)
            {
                issues.Add(new(SurveyIssueKind.NonNumeric, i));
                continue;
            }

            if (label.Path != null)
            {
                int previous = -1;
                foreach (var p in label.Path)
                {
                    var v = transform.ToSite(p.X, p.Y, metersPerUnit);
                    if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(height))
                        return new([], [new(SurveyIssueKind.InvalidCoordinate, i)]);
                    if (p == label.Path[0] || p == label.Path[^1]) v = Endpoint(v);
                    if (!indices.TryGetValue(v, out int current))
                    {
                        indices.Add(v, current = vertices.Count);
                        vertices.Add((v, height, i));
                    }
                    else if (vertices[current].Height != height)
                        issues.Add(new(SurveyIssueKind.Conflict, i, vertices[current].Source));
                    if (previous >= 0 && current != previous)
                        edges.Add((Math.Min(previous, current), Math.Max(previous, current)));
                    previous = current;
                }
                continue;
            }
            var point = transform.ToSite(label.X, label.Y, metersPerUnit);
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            {
                issues.Add(new(SurveyIssueKind.InvalidCoordinate, i));
                continue;
            }

            if (indices.TryGetValue(point, out int index))
            {
                var first = vertices[index];
                issues.Add(new(first.Height == height ? SurveyIssueKind.Duplicate : SurveyIssueKind.Conflict, i, first.Source));
                continue;
            }
            indices.Add(point, vertices.Count);
            vertices.Add((point, height, i));
        }

        if (issues.Any(i => i.Kind == SurveyIssueKind.Conflict))
            return new([], issues);

        return Triangulate(vertices, edges.ToArray(), issues);
    }

    /// <summary>Сетка по устьям ограничена выпуклой оболочкой. Противоречивые дубли не усредняются.</summary>
    public static SurfaceMesh? FromBores(IEnumerable<GroundBore> bores)
    {
        var vertices = new List<(Point2d Point, double Height, int Source)>();
        foreach (var group in bores.GroupBy(b => new Point2d(b.X, b.Y)))
        {
            double z = group.First().ZTop + group.First().Dz;
            if (group.Any(b => Math.Abs(b.ZTop + b.Dz - z) > 1e-6)) return null;
            vertices.Add((group.Key, z, vertices.Count));
        }
        if (vertices.Count < 3) return null;
        var faces = Triangulate(vertices, [], []).Candidates;
        return faces.Count == 0 ? null : new SurfaceMesh(faces);
    }

    static SurveyTerrainResult Triangulate(List<(Point2d Point, double Height, int Source)> vertices,
        (int A, int B)[] edges, List<SurveyIssue> issues)
    {
        var faces = PointDelaunay.Triangulate(vertices.Select(v => (v.Point.X, v.Point.Y)).ToArray(), edges);
        if (faces == null)
            return new([], issues);

        var triangles = new Triangle2d[faces.Length / 3];
        for (int i = 0; i < triangles.Length; i++)
        {
            var a = vertices[faces[3 * i]];
            var b = vertices[faces[3 * i + 1]];
            var c = vertices[faces[3 * i + 2]];
            triangles[i] = new Triangle2d
            {
                A = a.Point, B = b.Point, C = c.Point,
                Za = a.Height, Zb = b.Height, Zc = c.Height
            };
        }
        return new(triangles, issues);
    }
}
