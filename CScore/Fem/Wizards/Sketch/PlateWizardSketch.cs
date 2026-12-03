using System.Globalization;

namespace CScore.Fem.Wizards.Sketch;

/// <summary>Эскиз мастера плиты — план XY: контур, опёртые кромки, колонны, сетка КЭ, номера узлов, размеры, нагрузки.</summary>
public static class PlateWizardSketch
{
    /// <summary>Предел числа линий сетки КЭ по стороне: мельче сетка на эскизе не рисуется.</summary>
    public const int MeshGridMaxLines = 120;

    /// <summary>
    /// Сцена по проверенным параметрам (<see cref="WizardSketch.IsPlan"/>): U = X, V = Y. Контур, сетка КЭ (если линий не
    /// больше <see cref="MeshGridMaxLines"/> на сторону), опёртые кромки с внешней нормалью, колонны, номера узлов схемы
    /// (как у <see cref="PlateWizard.Generate"/>), размеры по X снизу (ряд 0 — привязка колонн, если они есть; ряд 1 —
    /// a) и по Y справа, нагрузки загружения <paramref name="loadCaseIndex"/> (вне списка — без нагрузок).
    /// </summary>
    public static WizardSketch Build(PlateWizardParams p, int loadCaseIndex)
    {
        var (a, b) = PlateWizard.Size(p);
        var s = new WizardSketch { IsPlan = true, UMin = 0, UMax = a, VMin = 0, VMax = b };
        if (Math.Max(a, b) / p.MeshStepM <= MeshGridMaxLines) s.Items.Add(new SketchMeshGrid(p.MeshStepM));

        bool hasLoad = loadCaseIndex >= 0 && loadCaseIndex < p.LoadCases.Count;
        double q = hasLoad ? p.LoadCases[loadCaseIndex].Loads.Where(l => l.Kind == PlateLoadKind.Uniform).Sum(l => l.Q) : 0;
        if (q != 0) s.Items.Add(new SketchAreaLoad(q));
        s.Items.Add(new SketchPlate(0, 0, a, b));

        var corners = PlateWizard.Corners(p);
        (double NU, double NV)[] normals = [(0, -1), (1, 0), (0, 1), (-1, 0)];
        var edges = PlateWizard.RectSupports(p);
        for (int i = 0; i < 4; i++)
        {
            if (edges[i] == PlateEdgeSupport.Free) continue;
            var (u1, v1) = corners[i];
            var (u2, v2) = corners[(i + 1) % 4];
            s.Items.Add(new SketchEdgeSupport(u1, v1, u2, v2,
                edges[i] == PlateEdgeSupport.Fixed ? SketchPlanSupport.Fixed : SketchPlanSupport.Pinned, normals[i].NU, normals[i].NV));
        }

        var columns = PlateWizard.ColumnPoints(p);
        if (p.Columns is { } c)
            foreach (var (u, v) in columns)
                s.Items.Add(new SketchColumn(u, v, c.Support == PlateColumnSupport.Fixed ? SketchPlanSupport.Fixed : SketchPlanSupport.Pinned));

        // номера узлов — как у генератора: опорные вершины A, B, колонны, точки сил всех загружений по порядку
        var nodes = new List<(double U, double V)>();
        void Node(double u, double v)
        {
            if (!nodes.Any(n => Math.Abs(n.U - u) < 1e-9 && Math.Abs(n.V - v) < 1e-9)) nodes.Add((u, v));
        }
        foreach (var (u, v, _) in PlateWizard.AnchorPoints(p)) Node(u, v);
        foreach (var (u, v) in columns) Node(u, v);
        foreach (var lc in p.LoadCases)
            foreach (var l in lc.Loads)
                if (l.Kind == PlateLoadKind.Point && l.F != 0) Node(l.X, l.Y);
        for (int i = 0; i < nodes.Count; i++)
            s.Items.Add(new SketchLabel(nodes[i].U, nodes[i].V, (i + 1).ToString(CultureInfo.InvariantCulture), SketchLabelKind.Node));

        if (p.Columns is { } cols)
        {
            AddChain(s, ColumnChain(cols.X0, cols.StepX, cols.CountX, a), horizontal: true);
            AddChain(s, ColumnChain(cols.Y0, cols.StepY, cols.CountY, b), horizontal: false);
        }
        s.Items.Add(new SketchDimension(0, a, s.Items.OfType<SketchDimension>().Any() ? 1 : 0, a));
        s.Items.Add(new SketchDimensionV(0, b, s.Items.OfType<SketchDimensionV>().Any() ? 1 : 0, b));

        if (hasLoad)
            foreach (var l in p.LoadCases[loadCaseIndex].Loads)
                if (l.Kind == PlateLoadKind.Point && l.F != 0) s.Items.Add(new SketchNormalForce(l.X, l.Y, l.F));
        return s;
    }

    /// <summary>Точки цепочки размеров колонн по оси: 0, колонны, длина (без повторов).</summary>
    static List<double> ColumnChain(double first, double step, int count, double length)
    {
        var points = new List<double> { 0 };
        for (int i = 0; i < count; i++) points.Add(first + i * step);
        points.Add(length);
        var result = new List<double>();
        foreach (double x in points.Order())
            if (result.Count == 0 || x - result[^1] > 1e-9) result.Add(x);
        return result;
    }

    static void AddChain(WizardSketch s, List<double> points, bool horizontal)
    {
        if (points.Count < 3) return;   // один участок совпал бы с общим размером
        for (int i = 1; i < points.Count; i++)
        {
            double d = points[i] - points[i - 1];
            s.Items.Add(horizontal ? new SketchDimension(points[i - 1], points[i], 0, d) : new SketchDimensionV(points[i - 1], points[i], 0, d));
        }
    }
}
