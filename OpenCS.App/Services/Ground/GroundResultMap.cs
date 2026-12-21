using CSground.Calculations.Sp22;
using CSground.Geometry;
using CSground.Domain;
using CSground.Loads;
using CSground.Formats.Sld;

namespace OpenCS.Services.Ground;

public enum GroundField { Wmm, PlateWmm, BackgroundMm, ContactKpa, ReactionKn, GapMm, C1, C2, Q, Smm, Hc, LocalC1, LocalC2 }
public enum ProbeKind { Node, Center, Cell, Interpolated, Idw }
public sealed record GroundProbe(double X, double Y, double Value, ProbeKind Kind, int Index);
public sealed record GroundFace(GroundProbe A, GroundProbe B, GroundProbe C, int Index, bool Plate);
public sealed record GroundEdge(int A, int B, bool Plate, bool Outer);

/// <summary>Поле одного сохранённого решения. Индексы соответствуют исходным массивам отчёта.</summary>
public sealed class GroundResultMap
{
    /// <summary>Для старого отчёта проверяем снимок и взаимно однозначное соответствие всех центров.
    /// Значения и сам сохранённый результат не изменяются.</summary>
    public static GroundReport RestoreGeometry(GroundReport report, GroundCalcResult saved, GroundSiteBundle bundle)
    {
        if (report.Footprint != null && report.FieldCells != null || report.Points.Length == 0 ||
            report.Options.Pasternak?.IterateReactions == true ||
            saved.InputSnapshotJson != GroundCalculationService.Snapshot(bundle, report.Options)) return report;
        var foundation = bundle.AllFoundations.FirstOrDefault(f => f.Id == saved.TargetId);
        if (foundation == null) return report;
        var ring = SiteLoadFieldBuilder.ResolveShallowFootprint(foundation, SldMesh.Read(foundation), out var holes);
        if (ring.Length < 3) return report;
        report = report with { Footprint = new(ring, holes) };
        if (report.FieldCells != null || report.Options.ReactionsFrom != null) return report;
        var site = GroundLoadFieldService.BuildSiteField(bundle);
        var field = site.Foundations.FirstOrDefault(f => f.FoundationId == saved.TargetId);
        if (field == null || field.Patches.Count == 0) return report;
        var cells = new FieldCell[report.Points.Length];
        bool Matches(int index, double x, double y) =>
            Math.Abs(report.Points[index].X - x) < 1e-8 && Math.Abs(report.Points[index].Y - y) < 1e-8;
        if (field.Patches.Count > 1 || field.SourceKind is LoadFieldSourceKind.SldMeshElements or LoadFieldSourceKind.FemReactions)
        {
            if (field.Patches.Count != cells.Length) return report;
            for (int i = 0; i < cells.Length; i++)
            {
                var p = field.Patches[i];
                if (!Matches(i, p.CentroidX, p.CentroidY)) return report;
                cells[i] = new(p.OuterRing, p.Holes);
            }
            return report with { FieldCells = cells };
        }
        int n = report.Options.Grid;
        if (n is < 2 or > 201 || cells.Length > n * n) return report;
        var patch = field.Patches[0];
        double angle = (foundation.AlfaDeg ?? 0) * Math.PI / 180;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double U(Point2d p) => p.X * cos + p.Y * sin;
        double V(Point2d p) => p.Y * cos - p.X * sin;
        double left = ring.Min(U), bottom = ring.Min(V);
        double dx = (ring.Max(U) - left) / n, dy = (ring.Max(V) - bottom) / n;
        Point2d Global(double i, double j) => new((left + dx * i) * cos - (bottom + dy * j) * sin,
            (left + dx * i) * sin + (bottom + dy * j) * cos);
        // При частичном контакте в отчёте остаётся подмножество исходной сетки.
        int k = 0;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                var center = Global(i + .5, j + .5);
                if (k == cells.Length || !Matches(k, center.X, center.Y)) continue;
                cells[k++] = new([Global(i, j), Global(i + 1, j), Global(i + 1, j + 1), Global(i, j + 1)], []);
            }
        if (k != cells.Length) return report;
        return report with { FieldCells = cells, FieldBoundary = new(patch.OuterRing, patch.Holes) };
    }

    public GroundField Field { get; }
    public GroundProbe[] Vertices { get; }
    public List<GroundFace> Faces { get; } = [];
    public List<GroundEdge> Edges { get; } = [];
    public GroundProbe[] Samples { get; }
    public GroundProbe Min { get; }
    public GroundProbe Max { get; }
    public bool Element => Field is GroundField.C1 or GroundField.C2;
    public FieldCell[] Cells { get; } = [];
    public FieldCell? Boundary { get; }
    public FieldCell? Footprint { get; }
    public bool SeparateBoundary { get; }
    GroundFace[]? recovered;
    public bool CanSmooth { get; }
    public bool Smooth { get; set; }
    public IReadOnlyList<GroundFace> DisplayFaces => Smooth && CanSmooth ?
        recovered ??= GroundCellInterpolation.Build(Cells, Samples) : Faces;
    public bool Discrete => Faces.Count == 0 && Cells.Length == 0;
    public bool PlateOnly => Field is GroundField.ContactKpa or GroundField.PlateWmm or GroundField.GapMm;

    public GroundResultMap(GroundReport report, GroundField field)
    {
        Field = field;
        if (field >= GroundField.Q)
        {
            Vertices = report.Points.Select((p, i) => new GroundProbe(p.X, p.Y, field switch
            {
                GroundField.Q => p.Q,
                GroundField.Smm => p.Smm,
                GroundField.Hc => p.Hc,
                GroundField.LocalC1 => p.C1,
                _ => p.C2
            }, ProbeKind.Center, i)).ToArray();
            Samples = Vertices;
            if (report.FieldCells is { } cells && cells.Length == Vertices.Length &&
                cells.All(c => c?.Outer is { Length: >= 3 } && c.Holes != null))
            {
                Boundary = report.FieldBoundary;
                Footprint = report.Footprint;
                SeparateBoundary = Boundary != null && Footprint != null &&
                    (Boundary.Outer.Length != Footprint.Outer.Length || Boundary.Holes.Length != Footprint.Holes.Length ||
                     Boundary.Outer.Any(p => !Footprint.Outer.Contains(p)));
                Cells = Boundary == null ? cells : CoverMargins(cells, Boundary);
                CanSmooth = Cells.Length > 0 && Cells.Select((c, i) => GroundCellInterpolation.Supports(c, Samples[i])).All(ok => ok);
            }
        }
        else
        {
            var mesh = report.Coupled!;
            Vertices = mesh.Nodes.Select((p, i) => new GroundProbe(p.X, p.Y, field switch
            {
                GroundField.Wmm => p.Wmm,
                GroundField.BackgroundMm => p.BackgroundMm,
                GroundField.PlateWmm => p.PlateWmm ?? double.NaN,
                GroundField.ContactKpa => p.ContactKpa ?? double.NaN,
                GroundField.GapMm => p.PlateWmm.HasValue ? p.GapMm : double.NaN,
                GroundField.ReactionKn => p.ReactionKn,
                _ => 0
            }, ProbeKind.Node, i)).ToArray();
            Dictionary<(int, int), (int Total, int Plate)> counts = [];
            void Count(int a, int b, bool plate)
            {
                var key = a < b ? (a, b) : (b, a);
                var count = counts.GetValueOrDefault(key);
                counts[key] = (count.Total + 1, count.Plate + (plate ? 1 : 0));
            }
            for (int i = 0; i < mesh.Cells.Length; i++)
            {
                var t = mesh.Cells[i];
                Count(t.A, t.B, t.Plate);
                Count(t.B, t.C, t.Plate);
                Count(t.C, t.A, t.Plate);
                if (field == GroundField.ReactionKn || PlateOnly && !t.Plate) continue;
                var a = Vertices[t.A];
                var b = Vertices[t.B];
                var c = Vertices[t.C];
                if (!double.IsFinite(a.Value + b.Value + c.Value)) continue;
                if (Element)
                {
                    var v = field == GroundField.C1 ? t.C1 : t.C2;
                    a = a with { Value = v };
                    b = b with { Value = v };
                    c = c with { Value = v };
                }
                Faces.Add(new(a, b, c, i, t.Plate));
            }
            foreach (var (key, count) in counts)
                Edges.Add(new(key.Item1, key.Item2, count.Plate == 1, count.Total == 1));
            Samples = Element ? Faces.Select(t => new GroundProbe((t.A.X + t.B.X + t.C.X) / 3,
                (t.A.Y + t.B.Y + t.C.Y) / 3, t.A.Value, ProbeKind.Cell, t.Index)).ToArray()
                : Vertices.Where(p => double.IsFinite(p.Value)).ToArray();
        }
        Min = Samples.MinBy(p => p.Value)!;
        Max = Samples.MaxBy(p => p.Value)!;
    }

    // У регулярной сетки крайняя полоса уже половины шага может не иметь расчётного центра.
    // Сдвигаем только наружные стороны отображаемых ячеек в локальных осях сетки.
    // Исходные центры, полигоны и результаты не меняются. Точное отсечение задаёт Boundary.
    static FieldCell[] CoverMargins(FieldCell[] cells, FieldCell boundary)
    {
        if (cells.Length == 0 || cells.Any(c => c.Outer.Length != 4) || boundary.Outer.Length < 3) return cells;
        var q = cells[0].Outer;
        var o = q[0];
        double ux = q[1].X - o.X, uy = q[1].Y - o.Y;
        double vx = q[3].X - o.X, vy = q[3].Y - o.Y;
        double det = ux * vy - uy * vx;
        if (det == 0) return cells;
        double U(Point2d p) => ((p.X - o.X) * vy - (p.Y - o.Y) * vx) / det;
        double V(Point2d p) => ((p.Y - o.Y) * ux - (p.X - o.X) * uy) / det;
        var vertices = cells.SelectMany(c => c.Outer);
        double left = vertices.Min(U), right = vertices.Max(U), bottom = vertices.Min(V), top = vertices.Max(V);
        double Shift(double d) => d > 1e-8 && d <= .50000001 ? d : 0;
        double dl = Shift(left - boundary.Outer.Min(U)), dr = Shift(boundary.Outer.Max(U) - right);
        double db = Shift(bottom - boundary.Outer.Min(V)), dt = Shift(boundary.Outer.Max(V) - top);
        if (dl + dr + db + dt == 0) return cells;
        Point2d Extend(Point2d p)
        {
            double u = U(p), v = V(p);
            double du = u < left + 1e-8 ? -dl : u > right - 1e-8 ? dr : 0;
            double dv = v < bottom + 1e-8 ? -db : v > top - 1e-8 ? dt : 0;
            return new(p.X + du * ux + dv * vx, p.Y + du * uy + dv * vy);
        }
        return cells.Select(c => c with { Outer = c.Outer.Select(Extend).ToArray() }).ToArray();
    }

    /// <summary>Отрезок изолинии по линейным значениям в треугольнике.</summary>
    public static ((double X, double Y) A, (double X, double Y) B)? Contour(GroundFace t, double level)
    {
        (double X, double Y)? first = null, last = null;
        void Cross(GroundProbe a, GroundProbe b)
        {
            if ((a.Value < level) == (b.Value < level)) return;
            double k = (level - a.Value) / (b.Value - a.Value);
            var p = (a.X + k * (b.X - a.X), a.Y + k * (b.Y - a.Y));
            if (first == null) first = p;
            else last = p;
        }
        Cross(t.A, t.B);
        Cross(t.B, t.C);
        Cross(t.C, t.A);
        return first.HasValue && last.HasValue && first != last ? (first.Value, last.Value) : null;
    }

    /// <summary>Радиус привязки в метрах. На общей грани берётся первый КЭ в порядке отчёта.</summary>
    public GroundProbe? Probe(double x, double y, double radius, bool pointsOnly = false)
    {
        if (Cells.Length > 0 && !pointsOnly)
        {
            bool Inside(Point2d[] ring)
            {
                bool inside = false;
                var a = ring[^1];
                foreach (var b in ring)
                {
                    if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
                    a = b;
                }
                return inside;
            }
            bool Contains(FieldCell c) => Inside(c.Outer) && !c.Holes.Any(Inside);
            if (Boundary != null && !Contains(Boundary)) return null;
            if (!Smooth || !CanSmooth)
            {
                for (int i = 0; i < Cells.Length; i++) if (Contains(Cells[i])) return Samples[i];
                return null;
            }
        }
        if (!Element)
        {
            GroundProbe? nearest = null;
            double best = radius * radius;
            foreach (var p in Samples)
            {
                double d = (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);
                if (d <= best) { best = d; nearest = p; }
            }
            if (nearest != null || Discrete || pointsOnly) return nearest;
        }
        foreach (var t in DisplayFaces)
        {
            var a = t.A; var b = t.B; var c = t.C;
            if (x < Math.Min(a.X, Math.Min(b.X, c.X)) || x > Math.Max(a.X, Math.Max(b.X, c.X)) ||
                y < Math.Min(a.Y, Math.Min(b.Y, c.Y)) || y > Math.Max(a.Y, Math.Max(b.Y, c.Y))) continue;
            double det = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (det == 0) continue;
            double u = ((x - a.X) * (c.Y - a.Y) - (y - a.Y) * (c.X - a.X)) / det;
            double v = ((b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X)) / det;
            if (u < -1e-10 || v < -1e-10 || u + v > 1 + 1e-10) continue;
            return new(x, y, Element ? a.Value : a.Value * (1 - u - v) + b.Value * u + c.Value * v,
                Element ? ProbeKind.Cell : Smooth && CanSmooth ? ProbeKind.Idw : ProbeKind.Interpolated, t.Index);
        }
        return null;
    }
}
