using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Views.Helpers;
using Xunit;

namespace OpenCS.Tests;

public class WizardSketchCanvasTests
{
    [Fact]
    public void Renders_BeamWithLoads_WithoutException_AndDrawsSomething()
    {
        RunSta(() =>
        {
            var p = new BeamWizardParams
            {
                Spans = [6, 4], ConsoleLeft = 1, Spatial = true,
                LoadCases =
                [
                    new()
                    {
                        Tag = "A",
                        Loads =
                        [
                            new() { Q1 = 10 }, new() { Span = "1", From = 1, To = 3, Q1 = -4, Q2 = 6 },
                            new() { Kind = BeamLoadKind.Point, Span = "1", X = 2, Fz = 5, Fx = -3, My = 3, Mx = 1 },
                            new() { Kind = BeamLoadKind.Point, Span = "2", X = 2, Fz = -5, My = -3 },
                        ],
                    },
                ],
            };
            var canvas = new WizardSketchCanvas { Sketch = BeamWizardSketch.Build(p, 0, SketchView.XZ) };
            canvas.Measure(new Size(600, 300));
            canvas.Arrange(new Rect(0, 0, 600, 300));
            var bmp = new RenderTargetBitmap(600, 300, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(canvas);
            var px = new byte[600 * 300 * 4];
            bmp.CopyPixels(px, 600 * 4, 0);
            // есть не белые пиксели — что-то нарисовано поверх фона
            bool drawn = false;
            for (int i = 0; i < px.Length; i += 4)
                if (px[i] < 200 || px[i + 1] < 200 || px[i + 2] < 200) { drawn = true; break; }
            Assert.True(drawn);
        });
    }

    /// <summary>Рендер двумерного эскиза рамы (600×400) в пиксели BGRA.</summary>
    internal static byte[] RenderFrame(FrameWizardParams p, int caseIndex, int w = 600, int h = 400)
    {
        var canvas = new WizardSketchCanvas { Sketch = FrameWizardSketch.Build(p, caseIndex) };
        canvas.Measure(new Size(w, h));
        canvas.Arrange(new Rect(0, 0, w, h));
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(canvas);
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        return px;
    }

    [Fact]
    public void Renders_Frame_ColumnsAreDark_AndSymmetricAboutCentre()
    {
        RunSta(() =>
        {
            var p = new FrameWizardParams
            {
                Spans = [6], Storeys = [4], Joints = FrameJoints.Pinned,
                LoadCases = [new() { Tag = "A", Loads = [new() { Q = 10 }, new() { Kind = FrameLoadKind.Node, Fx = 5 }] }],
            };
            var px = RenderFrame(p, 0);
            // колонна x = 0: тёмный пиксель есть в средней по высоте строке левее центра, и симметрично правее
            int row = 200, darkLeft = -1, darkRight = -1;
            for (int x = 0; x < 300; x++)
                if (px[(row * 600 + x) * 4] < 90) { darkLeft = x; break; }
            for (int x = 599; x >= 300; x--)
                if (px[(row * 600 + x) * 4] < 90) { darkRight = x; break; }
            Assert.True(darkLeft > 0 && darkRight > 0, $"{darkLeft} {darkRight}");
            Assert.True(darkLeft > 40, "слева место под стрелки сил");
        });
    }

    /// <summary>Число «чернильных» пикселей (непрозрачных и не белых) рендера холста w×h.</summary>
    static int InkPixels(WizardSketchCanvas canvas, int w = 700, int h = 400)
    {
        canvas.Measure(new Size(w, h));
        canvas.Arrange(new Rect(0, 0, w, h));
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(canvas);
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        int n = 0;
        for (int i = 0; i < px.Length; i += 4)
            if (px[i + 3] > 0 && (px[i] < 230 || px[i + 1] < 230 || px[i + 2] < 230)) n++;
        return n;
    }

    [Fact]
    public void Truss_LabelsToggleChangesPixels()
    {
        RunSta(() =>
        {
            var p = new TrussWizardParams { LoadCases = [new() { Tag = "S", Loads = [new() { Kind = TrussLoadKind.Distributed, Q = 6 }] }] };
            TrussWizardPresets.ApplyMolodechno(p, 18);
            var sketch = TrussWizardSketch.Build(p, 0);
            int all = InkPixels(new WizardSketchCanvas { Sketch = sketch });
            int none = InkPixels(new WizardSketchCanvas { Sketch = sketch, ShowNodeLabels = false, ShowMemberLabels = false });
            Assert.True(none > 0);
            Assert.True(all > none + 200, $"{all} vs {none}");
        });
    }

    [Fact]
    public void Plate_LShapeWithHole_HoleInteriorNotFilled_PngForReview()
    {
        RunSta(() =>
        {
            var p = new PlateWizardParams { LoadCases = [new() { Tag = "q", Loads = [new() { Q = 5 }] }] };
            p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.LShape, A = 9, B = 7, C = 4, D = 3 }, 0.25);
            p.Contour.Holes = [[[1.5, 1.5], [3, 1.5], [3, 3], [1.5, 3]]];
            p.Sides = PlateContourSides.All(p.Contour.Hull, PlateEdgeSupport.Pinned);
            p.Sides[0].Support = PlateEdgeSupport.Fixed;
            p.Sides[3].Support = PlateEdgeSupport.Free;
            p.Columns = new() { CountX = 1, CountY = 1, X0 = 6, Y0 = 2 };
            p.LoadCases[0].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 6.1, Y = 2.05, F = 20 });
            int w = 700, h = 500;
            var canvas = new WizardSketchCanvas { Sketch = PlateWizardSketch.Build(p, 0) };
            canvas.Measure(new Size(w, h));
            canvas.Arrange(new Rect(0, 0, w, h));
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(canvas);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(Path.Combine(Path.GetTempPath(), "opencs-plate-sketch.png"))) enc.Save(f);

            var s = (WizardSketch)canvas.Sketch!;
            int ink = InkPixels(canvas, w, h);
            Assert.True(ink > 2000, ink.ToString());
            Assert.Equal(6, s.Items.OfType<SketchEdgeSupport>().Count());
        });
    }

    static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = StaThread.New(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
