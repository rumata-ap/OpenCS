using CScore.Grids;
using netDxf;
using netDxf.Entities;

namespace OpenCS.Services.Cad;

/// <summary>Плоские записи чертежа для разбора осей и отметок.</summary>
public sealed record GridDxfDrawing(List<GridDxfSegment> Segments, List<GridDxfText> Texts,
    List<string> Layers, double? MetersPerUnit, List<string> SkippedArcLayers)
{
    /// <summary>Пропущенные дуги на выбранных слоях (дуги дверей на прочих слоях не в счёт).</summary>
    public int ArcsSkippedOn(IReadOnlySet<string> layers) => SkippedArcLayers.Count(layers.Contains);
}

/// <summary>
/// Читает из пространства модели отрезки (в том числе прямые сегменты полилиний и из блоков), тексты и атрибуты
/// блоков в мировых координатах и единицах чертежа. Разбор — <see cref="GridDxfAnalyzer"/>.
/// </summary>
public static class DxfGridReader
{
    const int MaxDepth = 16;

    sealed class Sink
    {
        public List<GridDxfSegment> Segments = [];
        public List<GridDxfText> Texts = [];
        public List<string> Arcs = [];

        public void Segment(string layer, Vector3 a, Vector3 b)
            => Segments.Add(new(layer, a.X, a.Y, a.Z, b.X, b.Y, b.Z));

        public void Text(string layer, Vector3 p, string? value, bool attribute = false)
        {
            value = (value ?? "").Replace("%%p", "±").Replace("%%P", "±").Trim();
            if (value.Length > 0) Texts.Add(new(layer, p.X, p.Y, p.Z, value, attribute));
        }
    }

    public static GridDxfDrawing Read(string path) => Read(DxfFile.Load(path));

    public static GridDxfDrawing Read(DxfDocument doc)
    {
        var sink = new Sink();
        // Только пространство модели: Entities.All отдаёт и объекты листов.
        foreach (var e in doc.Layouts[netDxf.Objects.Layout.ModelSpaceName].AssociatedBlock.Entities) Add(sink, e, null, 0);
        var layers = sink.Segments.Select(s => s.Layer).Concat(sink.Texts.Select(t => t.Layer))
            .Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        return new(sink.Segments, sink.Texts, layers,
            DxfSnapshotReader.MetersPerUnit(doc.DrawingVariables.InsUnits), sink.Arcs);
    }

    static string LayerOf(EntityObject e, string? insertLayer)
    {
        string layer = e.Layer?.Name ?? "0";
        return insertLayer != null && layer == "0" ? insertLayer : layer;
    }

    static void Add(Sink sink, EntityObject e, string? insertLayer, int depth)
    {
        string layer = LayerOf(e, insertLayer);
        switch (e)
        {
            case Line l:
                sink.Segment(layer, l.StartPoint, l.EndPoint);
                break;
            case Polyline2D p:
            {
                // Вершины — в OCS на высоте Elevation.
                var v = p.Vertexes;
                int n = p.IsClosed ? v.Count : v.Count - 1;
                Vector3 World(Polyline2DVertex x) => MathHelper.Transform(
                    new Vector3(x.Position.X, x.Position.Y, p.Elevation), p.Normal, CoordinateSystem.Object, CoordinateSystem.World);
                for (int i = 0; i < n; i++)
                    if (v[i].Bulge == 0) sink.Segment(layer, World(v[i]), World(v[(i + 1) % v.Count]));
                    else sink.Arcs.Add(layer);
                break;
            }
            case Polyline3D p:
            {
                var v = p.Vertexes;
                int n = p.IsClosed ? v.Count : v.Count - 1;
                for (int i = 0; i < n; i++) sink.Segment(layer, v[i], v[(i + 1) % v.Count]);
                break;
            }
            case Arc:
                sink.Arcs.Add(layer);
                break;
            case Text t:
                sink.Text(layer, t.Position, t.Value);
                break;
            case MText m:
                sink.Text(layer, m.Position, m.PlainText());
                break;
            case Insert ins when depth < MaxDepth:
                foreach (var a in ins.Attributes)
                    sink.Text(LayerOf(a.Layer?.Name, layer), a.Position, a.Value, attribute: true);
                // Explode добавляет атрибуты ещё и обычными текстами — их пропускаем.
                foreach (var x in ins.Explode())
                    if (x is not Text copy || !ins.Attributes.Any(a => string.Equals(a.Value?.ToString(), copy.Value) && Vector3.Distance(a.Position, copy.Position) < 1e-6))
                        Add(sink, x, layer, depth + 1);
                break;
        }
    }

    static string LayerOf(string? own, string insertLayer) => own is null or "0" ? insertLayer : own;
}
