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

    static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
