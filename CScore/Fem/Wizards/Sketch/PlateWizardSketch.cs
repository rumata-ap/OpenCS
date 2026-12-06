using System.Globalization;

namespace CScore.Fem.Wizards.Sketch;

/// <summary>Эскиз мастера плиты — план XY: контур, опёртые кромки, колонны, сетка КЭ, номера узлов, размеры, нагрузки.</summary>
public static class PlateWizardSketch
{
    /// <summary>Предел числа линий сетки КЭ по стороне: мельче сетка на эскизе не рисуется.</summary>
    public const int MeshGridMaxLines = 120;

    /// <summary>Доля наибольшего габарита плана — наименьшее расстояние между разведёнными подписями узлов.</summary>
    public const double LabelGapShare = 0.08;

    /// <summary>
    /// Сцена по проверенным параметрам (<see cref="WizardSketch.IsPlan"/>): U = X, V = Y, рамка — габарит внешнего контура.
    /// Контур с отверстиями, сетка КЭ (если линий не больше <see cref="MeshGridMaxLines"/> на сторону), все стороны
    /// контура с номерами (как <see cref="PlateContourSides.Split"/>) и условиями, колонны, номера узлов схемы (как у
    /// <see cref="PlateWizard.Generate"/>, разведены <see cref="SpreadLabels"/>), размеры габарита по X снизу (ряд 0 —
    /// привязка колонн, если они есть) и по Y справа, нагрузки загружения <paramref name="loadCaseIndex"/> (вне списка —
    /// без нагрузок).
    /// </summary>
    public static WizardSketch Build(PlateWizardParams p, int loadCaseIndex)
    {
        var hull = p.Contour.Hull;
        var (u0, v0, u1, v1) = PlateContourGeometry.Bounds(p.Contour);
        double a = u1 - u0, b = v1 - v0;
        var s = new WizardSketch { IsPlan = true, UMin = u0, UMax = u1, VMin = v0, VMax = v1 };
        if (Math.Max(a, b) / p.MeshStepM <= MeshGridMaxLines) s.Items.Add(new SketchMeshGrid(p.MeshStepM));

        bool hasLoad = loadCaseIndex >= 0 && loadCaseIndex < p.LoadCases.Count;
        double q = hasLoad ? p.LoadCases[loadCaseIndex].Loads.Where(l => l.Kind == PlateLoadKind.Uniform).Sum(l => l.Q) : 0;
        if (q != 0) s.Items.Add(new SketchAreaLoad(q));
        static List<(double U, double V)> Pts(IEnumerable<double[]> loop) => [.. loop.Select(v => (v[0], v[1]))];
        s.Items.Add(new SketchPlate(Pts(hull), [.. p.Contour.Holes.Select(h => (IReadOnlyList<(double, double)>)Pts(h))]));

        double sign = PlateContourGeometry.SignedArea(hull) >= 0 ? 1 : -1;   // внешняя нормаль: справа от обхода против часовой
        foreach (var side in PlateContourSides.Split(hull))
        {
            var support = PlateContourSides.SupportOf(side, p.Sides);
            var points = new List<(double U, double V)> { (hull[side.StartVertex][0], hull[side.StartVertex][1]) };
            var normals = new List<(double NU, double NV)>();
            double half = side.Length / 2, run = 0, lu = 0, lv = 0, lnu = 0, lnv = 0;
            bool labelSet = false;
            foreach (int e in PlateContourSides.Edges(side, hull.Count))
            {
                var c0 = hull[e]; var c1 = hull[(e + 1) % hull.Count];
                double dx = c1[0] - c0[0], dy = c1[1] - c0[1], len = Math.Sqrt(dx * dx + dy * dy);
                var n = len > 0 ? (sign * dy / len, -sign * dx / len) : (0.0, 0.0);
                normals.Add(n);
                points.Add((c1[0], c1[1]));
                if (!labelSet && run + len >= half - 1e-12)
                {
                    double t = len > 0 ? (half - run) / len : 0;
                    (lu, lv, lnu, lnv) = (c0[0] + t * dx, c0[1] + t * dy, n.Item1, n.Item2);
                    labelSet = true;
                }
                run += len;
            }
            var kind = support switch
            {
                PlateEdgeSupport.Fixed => SketchPlanSupport.Fixed,
                PlateEdgeSupport.Pinned => SketchPlanSupport.Pinned,
                _ => SketchPlanSupport.Free,
            };
            s.Items.Add(new SketchEdgeSupport(points, kind, (side.Index + 1).ToString(CultureInfo.InvariantCulture), normals,
                lu, lv, lnu, lnv));
        }

        // зоны и линии нагрузок: все верные по геометрии; q — нагрузки выбранного загружения по ним
        for (int zi = 0; zi < p.Zones.Count; zi++)
        {
            var z = p.Zones[zi];
            bool area = z.Kind == PlateZoneKind.Area;
            if (z.Points.Count < (area ? 3 : 2) || z.Points.Any(v => v is not { Length: 2 } || !double.IsFinite(v[0]) || !double.IsFinite(v[1])))
                continue;
            var kind = area ? PlateLoadKind.Zone : PlateLoadKind.Line;
            double qz = hasLoad ? p.LoadCases[loadCaseIndex].Loads
                .Where(l => l.Kind == kind && PlateWizardValidator.SameName(l.Zone, z.Name)).Sum(l => l.Q) : 0;
            var pts = Pts(z.Points);
            s.Items.Add(area ? new SketchZone(pts, PlateWizard.ZoneName(p, zi), qz) : new SketchLoadLine(pts, PlateWizard.ZoneName(p, zi), qz));
        }

        // оси сеток групп «сетка» (каждая сетка один раз, со сдвигом контура из DXF) — под колоннами; рамка их охватывает
        var (sdx, sdy) = PlateColumnSources.DxfShift(p);
        var drawn = new HashSet<CScore.Grids.CoordinateGrid>();
        foreach (var g in p.ColumnGroups)
            if (g.Source == PlateColumnSource.Grid && PlateColumnSources.FindGrid(p, g.Grid?.Name) is { } grid && drawn.Add(grid))
                foreach (var ax in grid.Axes)
                {
                    var (x1, y1, _) = grid.ToOwner(ax.X1, ax.Y1);
                    var (x2, y2, _) = grid.ToOwner(ax.X2, ax.Y2);
                    s.Items.Insert(0, new SketchGridAxis(x1 + sdx, y1 + sdy, x2 + sdx, y2 + sdy, ax.Name));
                    s.UMin = Math.Min(s.UMin, Math.Min(x1, x2) + sdx); s.UMax = Math.Max(s.UMax, Math.Max(x1, x2) + sdx);
                    s.VMin = Math.Min(s.VMin, Math.Min(y1, y2) + sdy); s.VMax = Math.Max(s.VMax, Math.Max(y1, y2) + sdy);
                }

        var resolved = PlateWizard.Columns(p);
        var columns = resolved.Select(c => (c.X, c.Y)).ToList();
        foreach (var c in resolved)
        {
            var g = p.ColumnGroups[c.Group];
            var kind = g.Support == PlateColumnSupport.Fixed ? SketchPlanSupport.Fixed : SketchPlanSupport.Pinned;
            s.Items.Add(new SketchColumn(c.X, c.Y, kind, g.Kind == PlateColumnKind.Bar ? Trace(g.Section, c) : null));
        }
        for (int gi = 0; gi < p.ColumnGroups.Count; gi++)
            if (resolved.FirstOrDefault(c => c.Group == gi) is { } first)
                s.Items.Add(new SketchLabel(first.X, first.Y, PlateWizard.GroupName(p, gi), SketchLabelKind.Member, Below: true));

        // стены (куски в плите) и балки (отрезки ломаных); подпись группы — у середины первого куска
        var pieces = PlateWallLayout.Pieces(p.Contour, p.Walls).Pieces;
        foreach (var w in pieces)
        {
            var g = p.Walls[w.Group];
            bool plate = g.Kind == PlateWallKind.Plate;
            s.Items.Add(new SketchPlanLine(w.X1, w.Y1, w.X2, w.Y2, plate ? SketchPlanLineKind.WallPlate : SketchPlanLineKind.WallLine,
                plate && g.Plate.Kind == FemWizardPlateKind.New ? g.Plate.H : 0,
                g.Support == PlateWallSupport.Fixed ? SketchPlanSupport.Fixed : SketchPlanSupport.Pinned));
        }
        for (int gi = 0; gi < p.Walls.Count; gi++)
            if (pieces.FirstOrDefault(w => w.Group == gi) is { } first)
                s.Items.Add(new SketchLabel((first.X1 + first.X2) / 2, (first.Y1 + first.Y2) / 2, PlateWizard.WallName(p, gi), SketchLabelKind.Member));
        var beamEnd = p.Beams.Select(g => g.EndSupport switch
        {
            PlateBeamEndSupport.Fixed => SketchPlanSupport.Fixed,
            PlateBeamEndSupport.Pinned => SketchPlanSupport.Pinned,
            _ => SketchPlanSupport.Free,
        }).ToList();
        for (int gi = 0; gi < p.Beams.Count; gi++)
        {
            var g = p.Beams[gi];
            double width = g.Section.Kind == FemWizardSectionKind.RcRectangle && g.Section.B > 0 ? g.Section.B : 0;
            bool labelled = false;
            foreach (var line in g.Lines)
            {
                if (line.Points.Count < 2 || line.Points.Any(v => v is not { Length: 2 } || !double.IsFinite(v[0]) || !double.IsFinite(v[1]))) continue;
                for (int k = 0; k + 1 < line.Points.Count; k++)
                {
                    var (a0, a1) = (line.Points[k], line.Points[k + 1]);
                    s.Items.Add(new SketchPlanLine(a0[0], a0[1], a1[0], a1[1], SketchPlanLineKind.Beam, width, beamEnd[gi]));
                    if (labelled) continue;
                    s.Items.Add(new SketchLabel((a0[0] + a1[0]) / 2, (a0[1] + a1[1]) / 2, PlateWizard.BeamName(p, gi), SketchLabelKind.Member));
                    labelled = true;
                }
            }
        }

        // номера узлов — как у генератора: опорные вершины A, B, колонны, вершины балок, точки сил всех загружений по порядку
        var nodes = new List<(double U, double V)>();
        void Node(double u, double v)
        {
            if (!nodes.Any(n => Math.Abs(n.U - u) < 1e-9 && Math.Abs(n.V - v) < 1e-9)) nodes.Add((u, v));
        }
        foreach (var (u, v, _) in PlateWizard.AnchorPoints(p)) Node(u, v);
        foreach (var (u, v) in columns) Node(u, v);
        foreach (var g in p.Beams)
            foreach (var line in g.Lines)
                foreach (var v in line.Points)
                    if (v is { Length: 2 } && double.IsFinite(v[0]) && double.IsFinite(v[1])) Node(v[0], v[1]);
        foreach (var lc in p.LoadCases)
            foreach (var l in lc.Loads)
                if (l.Kind == PlateLoadKind.Point && l.F != 0) Node(l.X, l.Y);
        var texts = nodes.Select((n, i) => (n.U, n.V, (i + 1).ToString(CultureInfo.InvariantCulture))).ToList();
        var spread = SpreadLabels(texts, LabelGapShare * Math.Max(a, b));
        for (int i = 0; i < nodes.Count; i++)
        {
            bool moved = Math.Abs(spread[i].X - nodes[i].U) > 1e-12 || Math.Abs(spread[i].Y - nodes[i].V) > 1e-12;
            s.Items.Add(new SketchLabel(nodes[i].U, nodes[i].V, texts[i].Item3, SketchLabelKind.Node,
                AtU: moved ? spread[i].X : null, AtV: moved ? spread[i].Y : null));
        }

        // цепочки размеров — по первой группе шагами
        if (p.ColumnGroups.FirstOrDefault(g => g.Source == PlateColumnSource.Steps) is { Steps: { } st }
            && PlateColumnSources.ParseSteps(st.StepsX) is { } sx && PlateColumnSources.ParseSteps(st.StepsY) is { } sy)
        {
            AddChain(s, ColumnChain(PlateColumnSources.Coordinates(st.X0, sx), u0, u1), horizontal: true);
            AddChain(s, ColumnChain(PlateColumnSources.Coordinates(st.Y0, sy), v0, v1), horizontal: false);
        }
        s.Items.Add(new SketchDimension(u0, u1, s.Items.OfType<SketchDimension>().Any() ? 1 : 0, a));
        s.Items.Add(new SketchDimensionV(v0, v1, s.Items.OfType<SketchDimensionV>().Any() ? 1 : 0, b));

        if (hasLoad)
            foreach (var l in p.LoadCases[loadCaseIndex].Loads)
                if (l.Kind == PlateLoadKind.Point && l.F != 0) s.Items.Add(new SketchNormalForce(l.X, l.Y, l.F));

        // смещения опор выбранного загружения: точки полей (со сдвигом) с подписью ненулевых компонент
        if (hasLoad)
            foreach (var d in p.Displacements.Where(d => PlateWizardValidator.SameName(d.LoadCase, p.LoadCases[loadCaseIndex].Tag)))
                foreach (var dp in d.Points)
                {
                    var (x, y) = PlateWizard.DisplacementAt(d, dp);
                    if (double.IsFinite(x) && double.IsFinite(y)) s.Items.Add(new SketchDisplacement(x, y, DisplacementLabel(dp)));
                }
        return s;
    }

    /// <summary>Подпись точки смещений: ненулевые компоненты («Δz −10», «φy 0,5»; мм и мрад) или «0».</summary>
    public static string DisplacementLabel(PlateDisplacementPoint q)
    {
        var parts = new[] { ("Δx", q.Ux), ("Δy", q.Uy), ("Δz", q.Uz), ("φx", q.Rx), ("φy", q.Ry), ("φz", q.Rz) }
            .Where(t => t.Item2 != 0 && double.IsFinite(t.Item2))
            .Select(t => $"{t.Item1} {t.Item2.ToString("0.###", CultureInfo.CurrentCulture).Replace('-', '−')}").ToList();
        return parts.Count == 0 ? "0" : string.Join("; ", parts);
    }

    /// <summary>
    /// Разводит близкие подписи: пары ближе <paramref name="minGapM"/> раздвигаются поровну вдоль соединяющего их вектора
    /// (совпавшие — по направлению, зависящему от номера), не более 20 проходов. Порядок и тексты сохраняются.
    /// </summary>
    public static List<(double X, double Y, string Text)> SpreadLabels(IReadOnlyList<(double X, double Y, string Text)> labels,
        double minGapM)
    {
        var pts = labels.Select(l => (l.X, l.Y)).ToArray();
        for (int pass = 0; pass < 20; pass++)
        {
            bool moved = false;
            for (int i = 0; i < pts.Length; i++)
                for (int j = i + 1; j < pts.Length; j++)
                {
                    double dx = pts[j].X - pts[i].X, dy = pts[j].Y - pts[i].Y, d = Math.Sqrt(dx * dx + dy * dy);
                    if (d >= minGapM - 1e-12) continue;
                    double ux, uy;
                    if (d < 1e-12)
                    {
                        double ang = Math.PI / 4 + j * 2.399963;   // золотой угол — совпавшие расходятся веером
                        (ux, uy) = (Math.Cos(ang), Math.Sin(ang));
                    }
                    else (ux, uy) = (dx / d, dy / d);
                    double push = (minGapM - d) / 2 * (1 + 1e-9);
                    pts[i] = (pts[i].X - ux * push, pts[i].Y - uy * push);
                    pts[j] = (pts[j].X + ux * push, pts[j].Y + uy * push);
                    moved = true;
                }
            if (!moved) break;
        }
        return [.. labels.Select((l, i) => (pts[i].X, pts[i].Y, l.Text))];
    }

    /// <summary>
    /// След сечения колонны-стержня в плане около (x; y): прямоугольник b × h со стороной b по углу колонны, круг —
    /// 24-угольник; сечение проекта и сталь — без следа (null).
    /// </summary>
    public static IReadOnlyList<(double U, double V)>? Trace(FemWizardSectionChoice section, PlateColumnAt c)
    {
        if (section.Kind == FemWizardSectionKind.RcCircle)
        {
            if (!(section.D > 0)) return null;
            double r = section.D / 2;
            return [.. Enumerable.Range(0, 24).Select(i => (c.X + r * Math.Cos(i * Math.PI / 12), c.Y + r * Math.Sin(i * Math.PI / 12)))];
        }
        if (section.Kind != FemWizardSectionKind.RcRectangle || !(section.B > 0) || !(section.H > 0)) return null;
        double a = c.AngleDeg * Math.PI / 180, ux = Math.Cos(a), uy = Math.Sin(a);
        double hb = section.B / 2, hh = section.H / 2;
        (double, double) P(double sb, double sh) => (c.X + sb * hb * ux - sh * hh * uy, c.Y + sb * hb * uy + sh * hh * ux);
        return [P(-1, -1), P(1, -1), P(1, 1), P(-1, 1)];
    }

    /// <summary>Точки цепочки размеров колонн по оси: начало габарита, колонны, конец (без повторов).</summary>
    static List<double> ColumnChain(IReadOnlyList<double> coords, double from, double to)
    {
        var points = new List<double> { from };
        points.AddRange(coords.Where(x => x >= from - 1e-9 && x <= to + 1e-9));
        points.Add(to);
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
