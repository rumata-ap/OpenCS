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

        PlateChoice(e, "plate", p.Plate);

        bool columnsOk = ColumnGroups(e, p, sizeOk);
        bool wallsOk = Walls(e, p, sizeOk);
        bool beamsOk = Beams(e, p, sizeOk);
        if (sizeOk && columnsOk && wallsOk && beamsOk && !PlateWizard.IsStable(p)) e.Add(new("sides", "WizardErrPlateMechanism"));

        Zones(e, p);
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
                if (l.Kind is PlateLoadKind.Zone or PlateLoadKind.Line)
                {
                    FemWizardRules.Finite(e, $"{path}.q", l.Q);
                    var kind = l.Kind == PlateLoadKind.Zone ? PlateZoneKind.Area : PlateZoneKind.Line;
                    if (!p.Zones.Any(z => z.Kind == kind && SameName(z.Name, l.Zone)))
                        e.Add(new($"{path}.zone", kind == PlateZoneKind.Area ? "WizardErrPlateLoadZoneMissing" : "WizardErrPlateLoadLineMissing",
                            (l.Zone ?? "").Trim()));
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
        Displacements(e, p);
        return e;
    }

    /// <summary>
    /// Поля смещений: имя обязательно и уникально; загружение — из загружений мастера; хотя бы одна точка, все числа
    /// конечны; радиус &gt; 0. Точки без опоры рядом — замечание (<see cref="PlateWizard.DisplacementNotes"/>).
    /// </summary>
    static void Displacements(List<FemWizardIssue> e, PlateWizardParams p)
    {
        for (int i = 0; i < p.Displacements.Count; i++)
        {
            var d = p.Displacements[i];
            string path = $"displacements[{i}]";
            if (string.IsNullOrWhiteSpace(d.Name) || p.Displacements.Take(i).Any(o => SameName(o.Name, d.Name)))
                e.Add(new($"{path}.name", "WizardErrPlateDispName"));
            if (!p.LoadCases.Any(c => SameName(c.Tag, d.LoadCase)))
                e.Add(new($"{path}.loadCase", "WizardErrPlateDispLoadCase", (d.LoadCase ?? "").Trim()));
            FemWizardRules.Positive(e, $"{path}.radius", d.Radius);
            foreach (var (v, name) in new[] { (d.ShiftX, "shiftX"), (d.ShiftY, "shiftY"), (d.ShiftZ, "shiftZ") })
                FemWizardRules.Finite(e, $"{path}.{name}", v);
            bool ok = d.Points.Count > 0 && d.Points.All(q =>
                new[] { q.X, q.Y, q.Ux, q.Uy, q.Uz, q.Rx, q.Ry, q.Rz, q.Z ?? 0 }.All(double.IsFinite));
            if (!ok) e.Add(new($"{path}.points", "WizardErrPlateDispPoints"));
        }
    }

    /// <summary>Имена зон совпадают (без учёта регистра и пробелов по краям).</summary>
    public static bool SameName(string? a, string? b) =>
        string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Зоны и линии нагрузок: имя обязательно и уникально; зона — петля без самопересечений (как контур), линия — не
    /// меньше двух вершин, соседние не ближе 1 мм. Положение относительно плиты — замечание (<see cref="PlateWizard.ZoneNotes"/>).
    /// </summary>
    static void Zones(List<FemWizardIssue> e, PlateWizardParams p)
    {
        for (int i = 0; i < p.Zones.Count; i++)
        {
            var z = p.Zones[i];
            string path = $"zones[{i}]";
            if (string.IsNullOrWhiteSpace(z.Name) || p.Zones.Take(i).Any(o => SameName(o.Name, z.Name)))
                e.Add(new($"{path}.name", "WizardErrPlateZoneName"));
            if (z.Kind == PlateZoneKind.Area)
            {
                if (LoopError(z.Points, "зона") is { } err) e.Add(new($"{path}.points", "WizardErrPlateZone", err));
                continue;
            }
            var pts = z.Points;
            bool ok = pts.Count >= 2 && pts.All(v => v is { Length: 2 } && double.IsFinite(v[0]) && double.IsFinite(v[1]));
            for (int k = 0; ok && k + 1 < pts.Count; k++)
                ok = Math.Sqrt(Math.Pow(pts[k + 1][0] - pts[k][0], 2) + Math.Pow(pts[k + 1][1] - pts[k][1], 2)) >= PlateWallLayout.MinPieceM;
            if (!ok) e.Add(new($"{path}.points", "WizardErrPlateLine"));
        }
    }

    /// <summary>Поля сечения пластины (<c>{prefix}.tag|h|concrete|rebar</c>): сечение проекта или новое.</summary>
    static void PlateChoice(List<FemWizardIssue> e, string prefix, FemWizardPlateChoice plate)
    {
        if (plate.Kind == FemWizardPlateKind.Existing)
        {
            if (string.IsNullOrWhiteSpace(plate.Tag)) e.Add(new($"{prefix}.tag", "WizardErrRequired"));
            return;
        }
        FemWizardRules.Positive(e, $"{prefix}.h", plate.H);
        if (string.IsNullOrWhiteSpace(plate.Concrete)) e.Add(new($"{prefix}.concrete", "WizardErrRequired"));
        if (string.IsNullOrWhiteSpace(plate.Rebar)) e.Add(new($"{prefix}.rebar", "WizardErrRequired"));
    }

    /// <summary>Ломаные группы: есть хотя бы одна; в каждой не меньше двух вершин-чисел, соседние — не ближе 1 мм.
    /// Возвращает номера верных ломаных.</summary>
    static List<int> Lines(List<FemWizardIssue> e, string path, List<PlateLineParams> lines)
    {
        if (lines.Count == 0) e.Add(new($"{path}.lines", "WizardErrPlateLinesEmpty"));
        var good = new List<int>();
        for (int j = 0; j < lines.Count; j++)
        {
            var pts = lines[j].Points;
            bool ok = pts.Count >= 2 && pts.All(v => v is { Length: 2 } && double.IsFinite(v[0]) && double.IsFinite(v[1]));
            for (int k = 0; ok && k + 1 < pts.Count; k++)
                ok = Math.Sqrt(Math.Pow(pts[k + 1][0] - pts[k][0], 2) + Math.Pow(pts[k + 1][1] - pts[k][1], 2)) >= PlateWallLayout.MinPieceM;
            if (ok) good.Add(j);
            else e.Add(new($"{path}.lines[{j}]", "WizardErrPlateLine"));
        }
        return good;
    }

    /// <summary>
    /// Группы стен: ломаные, у стены-пластины — высота и сечение; при верном контуре — у группы есть куски в плите,
    /// куски линейных опор внутри плиты не накладываются друг на друга. Возвращает «стены верны».
    /// </summary>
    static bool Walls(List<FemWizardIssue> e, PlateWizardParams p, bool contourOk)
    {
        int before = e.Count;
        var groupOk = new bool[p.Walls.Count];
        for (int i = 0; i < p.Walls.Count; i++)
        {
            var g = p.Walls[i];
            string path = $"walls[{i}]";
            int n = e.Count;
            Lines(e, path, g.Lines);
            groupOk[i] = e.Count == n;
            if (g.Kind != PlateWallKind.Plate) continue;
            FemWizardRules.Positive(e, $"{path}.height", g.Height);
            PlateChoice(e, $"{path}.plate", g.Plate);
        }
        if (!contourOk) return e.Count == before;

        var (pieces, _) = PlateWallLayout.Pieces(p.Contour, p.Walls);
        for (int i = 0; i < p.Walls.Count; i++)
            if (groupOk[i] && !pieces.Any(q => q.Group == i)) e.Add(new($"walls[{i}]", "WizardErrPlateWallsNone"));
        var inner = pieces.Where(q => q.Place == PlateWallPlace.Inner && p.Walls[q.Group].Kind == PlateWallKind.Line).ToList();
        var reported = new HashSet<int>();
        for (int a = 0; a < inner.Count; a++)
            for (int b = a + 1; b < inner.Count; b++)
            {
                var (qa, qb) = (inner[a], inner[b]);
                if (reported.Contains(qb.Group) || !Overlap(qa.X1, qa.Y1, qa.X2, qa.Y2, qb.X1, qb.Y1, qb.X2, qb.Y2)) continue;
                reported.Add(qb.Group);
                e.Add(new($"walls[{qb.Group}]", "WizardErrPlateWallsOverlap", PlateWizard.WallName(p, qa.Group)));
            }
        return e.Count == before;
    }

    /// <summary>
    /// Группы балок: ломаные, сечение; при верном контуре — вершины в плите (на кромке — да, в отверстии — нет), отрезок не
    /// идёт по куску линейной опоры внутри плиты. Возвращает «балки верны».
    /// </summary>
    static bool Beams(List<FemWizardIssue> e, PlateWizardParams p, bool contourOk)
    {
        int before = e.Count;
        var inner = contourOk
            ? PlateWallLayout.Pieces(p.Contour, p.Walls).Pieces
                .Where(q => q.Place == PlateWallPlace.Inner && p.Walls[q.Group].Kind == PlateWallKind.Line).ToList()
            : [];
        for (int i = 0; i < p.Beams.Count; i++)
        {
            var g = p.Beams[i];
            string path = $"beams[{i}]";
            var good = Lines(e, path, g.Lines);
            FemWizardRules.Section(e, $"{path}.section", g.Section);
            if (!contourOk) continue;
            foreach (int j in good)
            {
                var pts = g.Lines[j].Points;
                if (pts.FirstOrDefault(v => !PlateWizard.Inside(p, v[0], v[1])) is { } outside)
                {
                    e.Add(new($"{path}.lines[{j}]", "WizardErrPlateBeamOutside", outside[0], outside[1]));
                    continue;
                }
                for (int k = 0; k + 1 < pts.Count; k++)
                    if (inner.FirstOrDefault(q => Overlap(pts[k][0], pts[k][1], pts[k + 1][0], pts[k + 1][1], q.X1, q.Y1, q.X2, q.Y2)) is { } wall)
                    {
                        e.Add(new($"{path}.lines[{j}]", "WizardErrPlateBeamOnWall", PlateWizard.WallName(p, wall.Group)));
                        break;
                    }
            }
        }
        return e.Count == before;
    }

    /// <summary>Отрезки коллинеарны и перекрываются на длине больше <see cref="PlateWallLayout.MinPieceM"/>.</summary>
    static bool Overlap(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
    {
        double ux = bx - ax, uy = by - ay, len = Math.Sqrt(ux * ux + uy * uy);
        if (len < PlateWallLayout.MinPieceM) return false;
        ux /= len; uy /= len;
        double Off(double x, double y) => Math.Abs((x - ax) * uy - (y - ay) * ux);
        if (Off(cx, cy) > PlateWallLayout.Tolerance || Off(dx, dy) > PlateWallLayout.Tolerance) return false;
        double s1 = (cx - ax) * ux + (cy - ay) * uy, s2 = (dx - ax) * ux + (dy - ay) * uy;
        return Math.Min(len, Math.Max(s1, s2)) - Math.Max(0, Math.Min(s1, s2)) > PlateWallLayout.MinPieceM;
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
