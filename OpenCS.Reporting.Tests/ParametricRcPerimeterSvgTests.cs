using System.Globalization;
using System.Xml.Linq;
using CScore.ParametricRc;
using OpenCS.Reporting;
using Xunit;

namespace OpenCS.Reporting.Tests;

/// <summary>Схема отчёта показывает стержни контурной раскладки с диаметрами отдельных граней.</summary>
public sealed class ParametricRcPerimeterSvgTests
{
    [Fact]
    public void Perimeter_per_edge_bars_render_with_their_own_diameters()
    {
        var definition = ParametricRcSectionDefinition.Rectangle(0.30, 0.50) with
        {
            PerimeterRebar = new ParametricPerimeterRebar(0.020, 0.016, 0.04, 0, 0)
            {
                TopCount = 2,
                BottomCount = 1,
                LeftCount = 1,
                RightCount = 1,
                TopIntermediateDiameterM = 0.025,
                BottomIntermediateDiameterM = 0.012,
                LeftIntermediateDiameterM = 0.018,
                RightIntermediateDiameterM = 0.014,
            },
        };

        string svg = new ParametricRcSectionSvgRenderer().Render(definition);
        var bars = XDocument.Parse(svg).Descendants()
            .Where(element => element.Name.LocalName == "circle" &&
                              (string?)element.Attribute("class") == "rebar")
            .ToList();

        // 4 угла Ø20 + 2 Ø25 сверху + 1 Ø12 снизу + 1 Ø18 слева + 1 Ø14 справа.
        Assert.Equal(9, bars.Count);
        Assert.Equal(4, bars.Count(bar => Near(bar, "r", 6.6)));
        Assert.Equal(2, bars.Count(bar => Near(bar, "cy", 131.4) && Near(bar, "r", 8.25)));
        Assert.Single(bars, bar => Near(bar, "cx", 300) && Near(bar, "cy", 408.6) && Near(bar, "r", 3.96));
        Assert.Single(bars, bar => Near(bar, "cx", 227.4) && Near(bar, "cy", 270) && Near(bar, "r", 5.94));
        Assert.Single(bars, bar => Near(bar, "cx", 372.6) && Near(bar, "cy", 270) && Near(bar, "r", 4.62));
    }

    static bool Near(XElement element, string attribute, double expected)
        => double.TryParse((string?)element.Attribute(attribute), NumberStyles.Float,
               CultureInfo.InvariantCulture, out double value) &&
           Math.Abs(value - expected) < 0.01;
}
