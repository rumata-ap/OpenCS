using System.Globalization;
using CScore.Import.Cad;
using CScore.Sp63Punching.Fem;
using static CScore.Sp63Punching.Plan.PunchingPlanGeometry;

namespace CScore.Sp63Punching.Plan;

/// <summary>
/// Разбор плана перекрытия из снимка чертежа: каждая опора (колонна, пилон, торец стены, угол стен) — кандидат в узел
/// продавливания с грузовой площадью, капителью, краями и отверстиями плиты в осях узла и поперечной арматурой.
/// Фрагмент с одной колонной — один кандидат; без контура плиты — без краёв. Правила — спека
/// `2026-11-30-punching-joints-dxf-design.md`, раздел «Распознавание».
/// </summary>
public static class PunchingPlanAnalyzer
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Совпадение точек, м.</summary>
    internal const double Tol = 0.001;

    /// <summary>Форма чертежа в метрах: контур (против часовой) и, у окружности, центр и радиус.</summary>
    internal sealed record Shape(List<PlanPoint> Poly, PlanPoint? CircleCenter = null, double CircleR = 0)
    {
        public bool IsCircle => CircleCenter is not null;
    }

    public static PunchingPlanResult Analyze(CadSnapshot snapshot, PunchingPlanLayers layers, PunchingPlanOptions options)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(options);
        var ctx = new Context(snapshot, layers, options);
        return ctx.Run();
    }

    static string F(double v, string format = "0.###") => v.ToString(format, Ru);

    sealed class Context
    {
        readonly CadSnapshot _s;
        readonly PunchingPlanLayers _layers;
        readonly PunchingPlanOptions _o;
        readonly List<PunchingWarning> _warnings = [];
        readonly List<Shape> _slabs = [];
        readonly List<Shape> _holes = [];
        readonly List<Shape> _capitals = [];
        readonly HashSet<Shape> _usedCapitals = [];

        public Context(CadSnapshot s, PunchingPlanLayers layers, PunchingPlanOptions o)
        {
            _s = s;
            _layers = layers;
            _o = o;
        }

        PlanPoint W(double x, double y) => new(x * _o.MetersPerUnit, y * _o.MetersPerUnit);

        List<Shape> Shapes(IReadOnlySet<string> set, bool circles = true)
        {
            var list = _s.Polygons.Where(p => set.Contains(p.Layer))
                .Select(p => new Shape(Ccw(p.Points.Select(q => W(q.X, q.Y)).ToList()))).ToList();
            if (circles)
                foreach (var c in _s.Circles.Where(c => set.Contains(c.Layer)))
                {
                    var center = W(c.X, c.Y);
                    double r = c.R * _o.MetersPerUnit;
                    list.Add(new Shape(CirclePolygon(center, r), center, r));
                }
            return list;
        }

        public PunchingPlanResult Run()
        {
            _slabs.AddRange(Shapes(_layers.Slab, circles: false));
            _holes.AddRange(Shapes(_layers.Holes));
            _capitals.AddRange(Shapes(_layers.Capitals));

            var joints = new List<PunchingPlanJoint>();
            var wallPolys = Shapes(_layers.Walls, circles: false).Select(s => s.Poly).ToList();
            var columns = Shapes(_layers.Columns);

            // Пересекающиеся контуры колонн — ошибка чертежа: обе пропускаются.
            var overlap = new HashSet<Shape>();
            for (int i = 0; i < columns.Count; i++)
            for (int j = i + 1; j < columns.Count; j++)
                if (Bounds(columns[i].Poly).Intersects(Bounds(columns[j].Poly)) && PolygonsDistance(columns[i].Poly, columns[j].Poly) == 0)
                {
                    overlap.Add(columns[i]);
                    overlap.Add(columns[j]);
                }
            if (overlap.Count > 0)
                _warnings.Add(new("plan_columns_overlap", string.Create(Ru,
                    $"Пересекающиеся контуры колонн ({overlap.Count}) — пропущены, исправьте чертёж."), [overlap.Count.ToString(Ru)]));

            var columnPolys = new List<List<PlanPoint>>();
            foreach (var col in columns.Where(c => !overlap.Contains(c)))
            {
                var j = Column(col, out bool isWall);
                if (isWall) wallPolys.Add(col.Poly);
                else if (j != null) { joints.Add(j); columnPolys.Add(col.Poly); }
            }

            joints.AddRange(Walls(wallPolys, columnPolys));

            foreach (var cap in _capitals.Where(c => !_usedCapitals.Contains(c)))
            {
                var c = Centroid(cap.Poly);
                _warnings.Add(new("plan_capital_orphan", string.Create(Ru,
                    $"Капитель у точки ({F(c.X)}; {F(c.Y)}) не охватывает ни одну колонну — пропущена."), [F(c.X), F(c.Y)]));
            }

            AssignRebar(joints);

            var sorted = joints.OrderBy(j => Math.Round(j.Origin.Y, 3)).ThenBy(j => Math.Round(j.Origin.X, 3)).ToList();
            return new PunchingPlanResult(sorted, _warnings);
        }

        static CadBounds Bounds(IReadOnlyList<PlanPoint> p) =>
            new(p.Min(q => q.X) - Tol, p.Min(q => q.Y) - Tol, p.Max(q => q.X) + Tol, p.Max(q => q.Y) + Tol);

        /// <summary>Колонна по контуру или окружности; вытянутый прямоугольник (больше WallRatio) — стена.</summary>
        PunchingPlanJoint? Column(Shape col, out bool isWall)
        {
            isWall = false;
            var warnings = new List<PunchingWarning>();
            PunchingLoadArea area;
            PlanPoint origin;
            double rot = 0;
            if (col.IsCircle)
            {
                area = new PunchingLoadArea.Circle(2 * col.CircleR);
                origin = col.CircleCenter!.Value;
            }
            else
            {
                var fp = col.Poly.Select(_o.Frame.ToFrame).ToList();
                if (TryRectangle(fp, out var c, out double ang, out double a, out double b))
                {
                    if (Math.Max(a, b) > _o.WallRatio * Math.Min(a, b))
                    {
                        isWall = true;
                        return null;
                    }
                    rot = NormalizeQuarter(ang);
                    if (Math.Abs(rot) < 0.5) rot = 0;
                    bool swap = Math.Abs(Math.Abs(NormalizeHalf(ang - rot)) - 90) < 1;
                    area = new PunchingLoadArea.Rectangle(swap ? b : a, swap ? a : b);
                    origin = _o.Frame.ToWorld(c);
                }
                else
                {
                    var hull = ConvexHull(fp);
                    var cen = Centroid(hull);
                    area = PunchingFemJointFinder.Recognize(hull.Select(p => p - cen).ToList(), out _);
                    origin = _o.Frame.ToWorld(cen);
                    if (Math.Abs(PunchingPlanEdges.SignedArea(fp)) < Math.Abs(PunchingPlanEdges.SignedArea(hull)) * (1 - 1e-3))
                        warnings.Add(new("plan_column_concave", string.Create(Ru,
                            $"Колонна у точки ({F(origin.X)}; {F(origin.Y)}) невыпуклая — принята по выпуклой оболочке."), [F(origin.X), F(origin.Y)]));
                }
            }

            var joint = new PunchingPlanJoint { Kind = PunchingPlanJointKind.Column, Origin = origin, RotationDeg = rot, Area = area, Warnings = warnings };
            joint.Outlines.Add(col.Poly);
            var capital = Capital(joint, col.IsCircle);
            joint = joint with { Capital = capital };
            if (capital is not null)
                joint.Outlines.Add(_capitals.First(s => _usedCapitals.Contains(s) && Inside(s.Poly, origin)).Poly);
            return WithSlab(joint, null);
        }

        /// <summary>Капитель, охватывающая начало осей колонны.</summary>
        PunchingPlanCapital? Capital(PunchingPlanJoint joint, bool roundColumn)
        {
            var cap = _capitals.Where(c => Inside(c.Poly, joint.Origin)).OrderBy(c => Math.Abs(PunchingPlanEdges.SignedArea(c.Poly))).FirstOrDefault();
            if (cap is null) return null;
            _usedCapitals.Add(cap);
            var o = _o.Frame;
            PunchingLoadArea area;
            PlanPoint offset;
            if (cap.IsCircle)
            {
                area = new PunchingLoadArea.Circle(2 * cap.CircleR);
                offset = joint.ToLocal(cap.CircleCenter!.Value, o);
            }
            else
            {
                var local = cap.Poly.Select(p => joint.ToLocal(p, o)).ToList();
                if (TryRectangle(local, out var c, out double ang, out double a, out double b) && Math.Abs(NormalizeQuarter(ang)) < 0.5)
                {
                    bool swap = Math.Abs(Math.Abs(NormalizeHalf(ang)) - 90) < 1;
                    area = new PunchingLoadArea.Rectangle(swap ? b : a, swap ? a : b);
                    offset = c;
                }
                else
                {
                    double x0 = local.Min(p => p.X), x1 = local.Max(p => p.X), y0 = local.Min(p => p.Y), y1 = local.Max(p => p.Y);
                    area = new PunchingLoadArea.Rectangle(x1 - x0, y1 - y0);
                    offset = new PlanPoint((x0 + x1) / 2, (y0 + y1) / 2);
                    joint.Warnings.Add(new("plan_capital_bbox", string.Create(Ru,
                        $"Капитель не прямоугольная в осях узла — принята по габариту {F(x1 - x0, "0.##")}×{F(y1 - y0, "0.##")} м."),
                        [F(x1 - x0, "0.##"), F(y1 - y0, "0.##")]));
                }
            }
            if (roundColumn && (area is not PunchingLoadArea.Circle || offset.Length > Tol))
            {
                double d = area is PunchingLoadArea.Circle k ? k.D
                    : PunchingContourBuilder.AreaPolygon(area).Max(p => (p + offset).Length) * 2;
                joint.Warnings.Add(new("plan_capital_round_column", string.Create(Ru,
                    $"У круглой колонны капитель только круглая и без смещения — принята D = {F(d, "0.##")} м."), [F(d, "0.##")]));
                area = new PunchingLoadArea.Circle(d);
                offset = default;
            }
            return new PunchingPlanCapital(area, offset);
        }

        /// <summary>Края и отверстия плиты у узла.</summary>
        PunchingPlanJoint WithSlab(PunchingPlanJoint joint, PunchingWall? wall)
        {
            var frame = _o.Frame;
            var test = TestPoint(joint);
            var outer = _slabs.Where(s => Inside(s.Poly, test)).OrderBy(s => Math.Abs(PunchingPlanEdges.SignedArea(s.Poly))).FirstOrDefault();
            if (outer is null && _slabs.Count > 0)
                joint.Warnings.Add(new("plan_outside_slab", string.Create(Ru,
                    $"Узел у точки ({F(joint.Origin.X)}; {F(joint.Origin.Y)}) вне контуров плиты — края не учтены."),
                    [F(joint.Origin.X), F(joint.Origin.Y)]));

            var loops = new List<IReadOnlyList<PlanPoint>>();
            var loopShapes = new List<Shape?>();
            if (outer is not null)
            {
                loops.Add(outer.Poly.Select(p => joint.ToLocal(p, frame)).ToList());
                loopShapes.Add(null);
                foreach (var s in _slabs.Where(s => s != outer && s.Poly.All(p => Inside(outer.Poly, p))))
                {
                    loops.Add(Enumerable.Reverse(s.Poly).Select(p => joint.ToLocal(p, frame)).ToList());
                    loopShapes.Add(s);
                }
            }
            foreach (var s in _holes)
            {
                loops.Add(Enumerable.Reverse(s.Poly).Select(p => joint.ToLocal(p, frame)).ToList());
                loopShapes.Add(s);
            }

            var capital = joint.Capital is { } c ? new PunchingCapital(c.Area, _o.Hc, c.Offset) : null;
            var r = PunchingPlanEdges.Find(loops, joint.Area, wall, capital, _o.H, _o.H0, _o.EdgeInfluence, _o.HoleInfluence);
            if (r.SkippedEdges > 0)
                joint.Warnings.Add(new("plan_edges_skipped", string.Create(Ru,
                    $"Ближе {_o.EdgeInfluence:0.#}h0 к площади ещё {r.SkippedEdges} участков края плиты (с той же или противоположной стороны) — учтены два ближайших с соседних сторон."),
                    [r.SkippedEdges.ToString(Ru)]));
            var holes = new List<PunchingPlanHole>();
            for (int i = 0; i < r.Holes.Count; i++)
            {
                var poly = r.Holes[i].Polygon;
                var shape = loopShapes[r.HoleLoops[i]];
                if (shape is { IsCircle: true })
                    holes.Add(new PunchingPlanHole(poly, 2 * shape.CircleR, joint.ToLocal(shape.CircleCenter!.Value, frame)));
                else
                {
                    double x0 = poly.Min(p => p.X), x1 = poly.Max(p => p.X), y0 = poly.Min(p => p.Y), y1 = poly.Max(p => p.Y);
                    holes.Add(new PunchingPlanHole(poly, null, new PlanPoint((x0 + x1) / 2, (y0 + y1) / 2)));
                }
            }
            return joint with { Edges = r.Edges, Holes = holes };
        }

        /// <summary>Стены: торцы и углы; вне контуров плиты — пропуск с предупреждением.</summary>
        IEnumerable<PunchingPlanJoint> Walls(List<List<PlanPoint>> wallPolys, List<List<PlanPoint>> columns)
        {
            var walls = PunchingPlanWalls.FromPolygons(wallPolys, _warnings);
            foreach (var wj in PunchingPlanWalls.Joints(walls, columns, _warnings))
            {
                var xf = _o.Frame.ToFrame(wj.Origin + wj.AxisX) - _o.Frame.ToFrame(wj.Origin);
                double rot = NormalizeHalf(Math.Atan2(xf.Y, xf.X) * 180 / Math.PI);
                if (Math.Abs(rot) < 1e-6) rot = 0;
                var area = new PunchingLoadArea.Polygon(PunchingWallGeometry.AreaPolygon(wj.Wall, _o.H0));
                var joint = new PunchingPlanJoint
                {
                    Kind = wj.Kind, Origin = wj.Origin, RotationDeg = rot, Area = area, Wall = wj.Wall,
                };
                if (_slabs.Count > 0 && !_slabs.Any(s => Inside(s.Poly, TestPoint(joint))))
                {
                    _warnings.Add(new("plan_wall_outside_slab", string.Create(Ru,
                        $"{(wj.Kind == PunchingPlanJointKind.WallEnd ? "Торец" : "Угол")} стены у точки ({F(wj.Origin.X)}; {F(wj.Origin.Y)}) вне контуров плиты — пропущен."),
                        [F(wj.Origin.X), F(wj.Origin.Y)]));
                    continue;
                }
                joint.Outlines.AddRange(wj.Pieces);
                yield return WithSlab(joint, wj.Wall);
            }
        }

        /// <summary>Точка внутри опоры для поиска контура плиты: у стены — центр площадки передачи нагрузки (начало осей на грани).</summary>
        PlanPoint TestPoint(PunchingPlanJoint joint) =>
            joint.Wall is { } w ? joint.ToWorld(PunchingWallGeometry.LoadCenter(w, _o.H0), _o.Frame) : joint.Origin;

        /// <summary>Тело опоры в чертеже для приписки арматуры: колонна — её контур, стена — участки у узла.</summary>
        static IEnumerable<IReadOnlyList<PlanPoint>> Body(PunchingPlanJoint j) =>
            j.Kind == PunchingPlanJointKind.Column ? j.Outlines.Take(1) : j.Outlines;

        static double BodyDistance(PunchingPlanJoint j, PlanPoint p) => Body(j).Min(b => DistanceToPolygon(b, p));

        /// <summary>
        /// Поперечная арматура: объекты слоя арматуры — ближайшей опоре (не дальше 2 м от её грани), затем распознавание в
        /// осях узла. Ничьи объекты — одно предупреждение файла.
        /// </summary>
        void AssignRebar(List<PunchingPlanJoint> joints)
        {
            var bars = _s.Circles.Where(c => _layers.Rebar.Contains(c.Layer)).Select(c => W(c.X, c.Y))
                .Concat(_s.Points.Where(m => _layers.Rebar.Contains(m.Layer)).Select(m => W(m.X, m.Y))).ToList();
            var lines = _s.Paths.Where(l => _layers.Rebar.Contains(l.Layer) && l.Points.Count >= 2)
                .Select(l => (Pts: l.Points.Select(q => W(q.X, q.Y)).ToList(), l.Closed)).ToList();
            var texts = _s.Texts.Where(t => _layers.Rebar.Contains(t.Layer)).Select(t => (P: W(t.X, t.Y), t.Text)).ToList();
            if (joints.Count == 0 || bars.Count + lines.Count == 0) return;

            int? Owner(IEnumerable<PlanPoint> pts)
            {
                int best = -1;
                double bd = double.MaxValue;
                for (int i = 0; i < joints.Count; i++)
                {
                    double d = pts.Min(p => BodyDistance(joints[i], p));
                    if (d < bd) { bd = d; best = i; }
                }
                return bd <= 2.0 ? best : null;
            }

            int orphans = 0;
            var barsOf = joints.Select(_ => new List<PlanPoint>()).ToList();
            var linesOf = joints.Select(_ => new List<(List<PlanPoint> Pts, bool Closed)>()).ToList();
            var marksOf = joints.Select(_ => new List<string>()).ToList();
            foreach (var b in bars)
                if (Owner([b]) is { } i) barsOf[i].Add(b); else orphans++;
            foreach (var l in lines)
                if (Owner(l.Pts) is { } i) linesOf[i].Add(l); else orphans++;
            foreach (var t in texts)
                if (Owner([t.P]) is { } i) marksOf[i].Add(t.Text);
            if (orphans > 0)
                _warnings.Add(new("plan_rebar_orphan", string.Create(Ru,
                    $"Объектов слоя поперечной арматуры дальше 2 м от опор: {orphans} — не учтены."), [orphans.ToString(Ru)]));

            for (int i = 0; i < joints.Count; i++)
            {
                if (barsOf[i].Count == 0 && linesOf[i].Count == 0) continue;
                var j = joints[i];
                var body = j.Kind == PunchingPlanJointKind.Column
                    ? PunchingPlanRebarBody.Of(j.Area)
                    : PunchingPlanRebarBody.OfPieces(j.Outlines.Select(o => (IReadOnlyList<PlanPoint>)o.Select(p => j.ToLocal(p, _o.Frame)).ToList()).ToList());
                var rebar = PunchingPlanRebarRecognizer.Recognize(body,
                    barsOf[i].Select(p => j.ToLocal(p, _o.Frame)).ToList(),
                    linesOf[i].Select(l => (IReadOnlyList<PlanPoint>)l.Pts.Select(p => j.ToLocal(p, _o.Frame)).ToList()).ToList(),
                    linesOf[i].Select(l => l.Closed).ToList(), marksOf[i], _o.DefaultStep, _o.DefaultRowStep, j.Warnings);
                joints[i] = j with { Rebar = rebar };
            }
        }
    }
}
