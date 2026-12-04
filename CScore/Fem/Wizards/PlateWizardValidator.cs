using CScore.Planar;

namespace CScore.Fem.Wizards;

/// <summary>
/// Проверка параметров мастера плиты до генерации: топология контура и отверстий, шаг сетки, поля сечения пластины, колонны внутри плиты,
/// неизменяемость, загружения и точки сил. Существование сечения пластины проекта и классов материалов проверяет служба.
/// </summary>
public static class PlateWizardValidator
{
    public static List<FemWizardIssue> Validate(PlateWizardParams p)
    {
        var e = new List<FemWizardIssue>();
        var contour = p.Contour;
        bool sizeOk = Contour(e, contour);
        int before = e.Count;
        FemWizardRules.Positive(e, "meshStepM", p.MeshStepM);
        if (sizeOk && e.Count == before)
        {
            var (minX, minY, maxX, maxY) = PlateContourGeometry.Bounds(contour);
            if (p.MeshStepM > Math.Min(maxX - minX, maxY - minY) / 2) e.Add(new("meshStepM", "WizardErrPlateMeshCoarse"));
            else if (PlateContourGeometry.Area(contour) / (p.MeshStepM * p.MeshStepM) > PlateWizard.ElementEstimateLimit)
                e.Add(new("meshStepM", "WizardErrPlateMeshFine", PlateWizard.ElementEstimateLimit));
        }

        var plate = p.Plate;
        if (plate.Kind == FemWizardPlateKind.Existing)
        {
            if (string.IsNullOrWhiteSpace(plate.Tag)) e.Add(new("plate.tag", "WizardErrRequired"));
        }
        else
        {
            FemWizardRules.Positive(e, "plate.h", plate.H);
            if (string.IsNullOrWhiteSpace(plate.Concrete)) e.Add(new("plate.concrete", "WizardErrRequired"));
            if (string.IsNullOrWhiteSpace(plate.Rebar)) e.Add(new("plate.rebar", "WizardErrRequired"));
        }

        bool columnsOk = ColumnGroups(e, p, sizeOk);
        if (sizeOk && columnsOk && !PlateWizard.IsStable(p)) e.Add(new("sides", "WizardErrPlateMechanism"));

        if (p.LoadCases.Count == 0) e.Add(new("loadCases", "WizardErrLoadCasesEmpty"));
        var tags = FemWizardRules.NewTagSet();
        for (int i = 0; i < p.LoadCases.Count; i++)
        {
            var lc = p.LoadCases[i];
            FemWizardRules.CaseHeader(e, i, lc, tags);
            for (int j = 0; j < lc.Loads.Count; j++)
            {
                var l = lc.Loads[j];
                string path = $"loadCases[{i}].loads[{j}]";
                if (l.Kind == PlateLoadKind.Uniform)
                {
                    FemWizardRules.Finite(e, $"{path}.q", l.Q);
                    continue;
                }
                FemWizardRules.Finite(e, $"{path}.f", l.F);
                bool xOk = double.IsFinite(l.X), yOk = double.IsFinite(l.Y);
                if (!xOk) e.Add(new($"{path}.x", "WizardErrNumber"));
                if (!yOk) e.Add(new($"{path}.y", "WizardErrNumber"));
                if (xOk && yOk && sizeOk && !PlateWizard.Inside(p, l.X, l.Y))
                    e.Add(new($"{path}.x", "WizardErrPlatePointOutside"));
            }
        }
        return e;
    }

    /// <summary>Допуск совпадения колонн, м.</summary>
    public const double ColumnDuplicateM = 1e-3;

    /// <summary>
    /// Группы колонн: источник точек (<see cref="PlateColumnSources.Raw"/>), высоты и сечение стержня; при верном
    /// контуре — в группе есть колонны в плите, колонны не совпадают (в группе и между группами). Пропуски вне плиты —
    /// не ошибка (<see cref="PlateWizard.ColumnNotes"/>). Возвращает «колонны верны».
    /// </summary>
    static bool ColumnGroups(List<FemWizardIssue> e, PlateWizardParams p, bool contourOk)
    {
        int before = e.Count;
        var sourcesOk = new bool[p.ColumnGroups.Count];
        for (int i = 0; i < p.ColumnGroups.Count; i++)
        {
            var g = p.ColumnGroups[i];
            string path = $"columnGroups[{i}]";
            int n = e.Count;
            FemWizardRules.Finite(e, $"{path}.angle", g.Angle);
            var (_, err) = PlateColumnSources.Raw(p, i);
            if (err != null) e.Add(new($"{path}.{err.Path}", err.Key, err.Args));
            sourcesOk[i] = e.Count == n;
            if (g.Kind != PlateColumnKind.Bar) continue;
            FemWizardRules.Positive(e, $"{path}.heightBelow", g.HeightBelow);
            if (g.Above) FemWizardRules.Positive(e, $"{path}.heightAbove", g.HeightAbove);
            FemWizardRules.Section(e, $"{path}.section", g.Section);
        }
        if (!contourOk) return e.Count == before;

        var columns = PlateWizard.Columns(p);
        for (int i = 0; i < p.ColumnGroups.Count; i++)
            if (sourcesOk[i] && !columns.Any(c => c.Group == i)) e.Add(new($"columnGroups[{i}]", "WizardErrPlateColumnsNone"));
        var reported = new HashSet<int>();
        for (int a = 0; a < columns.Count; a++)
            for (int b = a + 1; b < columns.Count; b++)
            {
                var (ca, cb) = (columns[a], columns[b]);
                if (Math.Abs(ca.X - cb.X) > ColumnDuplicateM || Math.Abs(ca.Y - cb.Y) > ColumnDuplicateM || !reported.Add(cb.Group)) continue;
                e.Add(new($"columnGroups[{cb.Group}]", "WizardErrPlateColumnsDuplicate",
                    PlateWizard.GroupName(p, ca.Group), cb.X, cb.Y));
            }
        return e.Count == before;
    }

    /// <summary>
    /// Топология контура: внешний — не меньше трёх вершин-чисел, ненулевая площадь, без самопересечений
    /// (<see cref="PlanarRegionTopologyValidator.ValidateLoop"/>); отверстия — то же, строго внутри плиты, не касаются её
    /// границы и друг друга. Возвращает «внешний контур верен» (отверстия на габарит и площадь почти не влияют, но с
    /// ошибкой отверстия генерация всё равно не пойдёт).
    /// </summary>
    static bool Contour(List<FemWizardIssue> e, PlateContourParams c)
    {
        if (LoopError(c.Hull, "внешний контур") is { } hullError)
        {
            e.Add(new("contour.hull", "WizardErrPlateContour", hullError));
            return false;
        }
        var hull = new PlateContourParams { Hull = c.Hull };
        var good = new List<List<double[]>>();
        for (int i = 0; i < c.Holes.Count; i++)
        {
            var h = c.Holes[i];
            string path = $"contour.holes[{i}]";
            if (LoopError(h, $"отверстие {i + 1}") is { } holeError)
            {
                e.Add(new(path, "WizardErrPlateContour", holeError));
                continue;
            }
            bool ok = h.All(v => PlateContourGeometry.Inside(hull, v[0], v[1])) && !PlateContourGeometry.LoopsTouch(h, c.Hull)
                && !good.Any(g => PlateContourGeometry.LoopsTouch(g, h) || PlateContourGeometry.InsideLoop(g, h[0][0], h[0][1])
                                  || PlateContourGeometry.InsideLoop(h, g[0][0], g[0][1]));
            if (!ok) e.Add(new(path, "WizardErrPlateHole"));
            else good.Add(h);
        }
        return true;
    }

    /// <summary>Текст ошибки петли или null.</summary>
    static string? LoopError(List<double[]> loop, string name)
    {
        if (loop.Count < 3) return $"{name}: контур должен содержать не менее 3 вершин.";
        if (loop.Any(v => v is not { Length: 2 } || !double.IsFinite(v[0]) || !double.IsFinite(v[1])))
            return $"{name}: вершина — пара чисел [x, y].";
        // соседние совпадающие вершины (и последняя, равная первой) — ребро нулевой длины: стороны сливаются,
        // в сетке — микроотрезок
        int n = loop.Count;
        for (int i = 0; i < n; i++)
            if (Same(loop[i], loop[(i + 1) % n]))
                return $"{name}: вершины {i + 1} и {(i + 1) % n + 1} совпадают.";
        try
        {
            PlanarRegionTopologyValidator.ValidateLoop(loop.Select(v => v[0]).ToList(), loop.Select(v => v[1]).ToList(), name);
            return null;
        }
        catch (InvalidOperationException ex) { return ex.Message; }
    }

    static bool Same(double[] a, double[] b) =>
        Math.Abs(a[0] - b[0]) <= PlateContourSides.EndTolerance && Math.Abs(a[1] - b[1]) <= PlateContourSides.EndTolerance;
}
