using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace OpenCS.Views.Helpers;

/// <summary>
/// Значки 16×16 объектов дерева «Проект»: сетка осей и узлы продавливания по виду опоры. Опора — тёмная заливка,
/// контур продавливания — синий пунктир (как у узла «Узлы продавливания»): колонна, колонна с капителью, круглая,
/// пилон (контур разорван у торцов), многоугольник, торец стены (П-контур), угол стен (Г-контур с диагональю).
/// </summary>
public static class TreeObjectIcons
{
    static readonly Brush Body = Frozen(new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)));
    static readonly Brush CapitalFill = Frozen(new SolidColorBrush(Color.FromRgb(0xBF, 0xDB, 0xFE)));
    static readonly Brush Blue = Frozen(new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)));

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    static Pen Contour => Frozen(new Pen(Blue, 1) { DashStyle = new DashStyle([2, 1], 0) });

    static DrawingImage Image(params Drawing[] parts)
    {
        var g = new DrawingGroup();
        // Прозрачная рамка 16×16 — чтобы все значки были одного размера и не растягивались.
        g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        foreach (var p in parts) g.Children.Add(p);
        return Frozen(new DrawingImage(Frozen(g)));
    }

    static GeometryDrawing Fill(Brush b, string data) => new(b, null, Geometry.Parse(data));
    static GeometryDrawing Dashed(string data) => new(null, Contour, Geometry.Parse(data));

    static readonly Dictionary<string, DrawingImage> Joints = new()
    {
        ["column"] = Image(Fill(Body, "M6,6 H10 V10 H6 Z"), Dashed("M2,2 H14 V14 H2 Z")),
        ["capital"] = Image(Fill(CapitalFill, "M3.5,3.5 H12.5 V12.5 H3.5 Z"), Fill(Body, "M6.5,6.5 H9.5 V9.5 H6.5 Z"),
            Dashed("M1,1 H15 V15 H1 Z")),
        ["round"] = Image(new GeometryDrawing(Body, null, new EllipseGeometry(new Point(8, 8), 2.6, 2.6)),
            new GeometryDrawing(null, Contour, new EllipseGeometry(new Point(8, 8), 6.3, 6.3))),
        ["pylon"] = Image(Fill(Body, "M6.8,2.5 H9.2 V13.5 H6.8 Z"), Dashed("M3.5,3 V13 M12.5,3 V13")),
        ["polygon"] = Image(Fill(Body, "M8,5 L10.6,6.5 V9.5 L8,11 L5.4,9.5 V6.5 Z"), Dashed("M8,1.5 L13.6,4.75 V11.25 L8,14.5 L2.4,11.25 V4.75 Z")),
        ["end"] = Image(Fill(Body, "M0,6.7 H8.5 V9.3 H0 Z"), Dashed("M2,3 H12.5 V13 H2")),
        ["corner"] = Image(Fill(Body, "M3,10.5 H15 V13 H3 Z M3,1 H5.5 V13 H3 Z"), Dashed("M1,1 V15 H15 M7.5,1.5 L14.5,8.5")),
    };

    /// <summary>Значок узла продавливания по виду (<c>PunchingJointItem.IconKind</c>).</summary>
    public static ImageSource Joint(string? kind) => Joints.TryGetValue(kind ?? "", out var i) ? i : Joints["column"];

    /// <summary>Значок сетки осей: оси с кружком марки.</summary>
    public static readonly ImageSource Grid = Image(
        new GeometryDrawing(null, Frozen(new Pen(Blue, 1)), Geometry.Parse("M5,5 V16 M12,5 V16 M1,9 H16 M1,14 H16")),
        new GeometryDrawing(Brushes.White, Frozen(new Pen(Blue, 1)), new EllipseGeometry(new Point(5, 2.6), 2.2, 2.2)));
}

/// <summary>Вид узла продавливания → значок дерева.</summary>
public sealed class PunchingJointIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => TreeObjectIcons.Joint(value as string);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
