using netDxf;
using netDxf.Blocks;
using netDxf.Entities;
using netDxf.Tables;
using OpenCS.Services.Cad;
using Xunit;

namespace OpenCS.Tests;

public class DxfGridReaderTests
{
    [Fact]
    public void ReadsLinesPolylinesTextsAndBlockAttributesFromModelSpaceOnly()
    {
        var doc = new DxfDocument();
        var a = new Layer("A");
        var t = new Layer("T");
        doc.Entities.Add(new Line(new Vector3(0, 0, 0), new Vector3(0, 1000, 0)) { Layer = a });
        doc.Entities.Add(new Polyline2D([new Polyline2DVertex(0, 0), new Polyline2DVertex(500, 0)], false)
        { Layer = (Layer)a.Clone(), Elevation = 3000 });
        doc.Entities.Add(new Text("%%p0,000", new Vector3(1, 2, 3000), 100) { Layer = t });

        var block = new Block("Bubble");
        block.Entities.Add(new Circle(Vector3.Zero, 400));
        block.AttributeDefinitions.Add(new AttributeDefinition("N") { Value = "?", Height = 100 });
        var insert = new Insert(block, new Vector3(7000, -300, 0)) { Layer = (Layer)t.Clone() };
        insert.Attributes[0].Value = "Б";
        doc.Entities.Add(insert);
        doc.Entities.Add(new Arc(Vector3.Zero, 900, 0, 90) { Layer = (Layer)a.Clone() });

        // Объект на листе не читается.
        doc.Layouts.Add(new netDxf.Objects.Layout("Лист1"));
        doc.Entities.ActiveLayout = "Лист1";
        doc.Entities.Add(new Line(new Vector3(9, 9, 0), new Vector3(99, 9, 0)) { Layer = (Layer)a.Clone() });

        var d = DxfGridReader.Read(doc);

        Assert.Equal(2, d.Segments.Count);
        Assert.Contains(d.Segments, s => s.Layer == "A" && s.Z1 == 3000 && s.Z2 == 3000 && s.X2 == 500);
        Assert.Equal(2, d.Texts.Count);
        Assert.Contains(d.Texts, x => x.Text == "±0,000" && x.Z == 3000 && !x.IsAttribute);
        var attribute = Assert.Single(d.Texts, x => x.IsAttribute);
        Assert.Equal(("Б", "T"), (attribute.Text, attribute.Layer));
        Assert.Equal(7000, attribute.X, 6);
        Assert.Equal(-300, attribute.Y, 6);
        Assert.Equal(["A", "T"], d.Layers);
        Assert.Equal(1, d.ArcsSkippedOn(new HashSet<string> { "A" }));
        Assert.Equal(0, d.ArcsSkippedOn(new HashSet<string> { "T" }));
    }
}
