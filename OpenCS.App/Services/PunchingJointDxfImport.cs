using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CScore;
using CScore.Grids;
using CScore.Sp63Punching;
using CScore.Sp63Punching.Plan;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>
/// Чего нет в чертеже: плита (h, ax, ay, бетон), μ, hc капители, материал и Ø поперечной арматуры, шаги по умолчанию
/// (для линий без марок), м. Общий для всех узлов одного импорта.
/// </summary>
public sealed record PunchingJointDxfTemplate
{
    public PunchingSlabParams Slab { get; init; } = new();
    public double? Mu { get; init; }
    public double Hc { get; init; } = 0.15;
    public int RebarMaterialId { get; init; }
    public double RebarDiameter { get; init; } = 0.008;
    public double Step { get; init; } = 0.06;
    public double RowStep { get; init; } = 0.06;

    /// <summary>Рабочая высота h0 = h − (ax + ay)/2, м.</summary>
    [JsonIgnore] public double H0 => Slab.H - 0.5 * (Slab.Ax + Slab.Ay);

    /// <summary>Шаблон по узлу: плита, μ, hc капители (если включена), материал, Ø и шаги арматуры.</summary>
    public static PunchingJointDxfTemplate From(PunchingJointGeometry g) => new()
    {
        Slab = g.Slab,
        Mu = g.Mu,
        Hc = g.Capital.Enabled ? g.Capital.Hc : 0.15,
        RebarMaterialId = g.Reinforcement.MaterialId,
        RebarDiameter = g.Reinforcement.Diameter,
        Step = g.Reinforcement.Step,
        RowStep = g.Reinforcement.RowStep,
    };

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Шаблон из JSON настроек; null — пусто или не читается.</summary>
    public static PunchingJointDxfTemplate? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PunchingJointDxfTemplate>(json, Json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>Действие с узлом, у которого в проекте уже есть узел с той же привязкой.</summary>
public enum PunchingDxfConflict { Replace, Copy, Skip }

/// <summary>Строка импорта: кандидат из чертежа, узел для записи, существующий узел с той же привязкой и выбор пользователя.</summary>
public sealed class PunchingJointDxfRow
{
    public required PunchingPlanJoint Plan { get; init; }
    /// <summary>Узел для записи (Id = 0) с привязкой и геометрией по шаблону.</summary>
    public required PunchingJoint Joint { get; init; }
    /// <summary>Узел проекта с той же сеткой, парой осей и отметкой; null — нет.</summary>
    public PunchingJoint? Existing { get; init; }
    public bool Include { get; set; } = true;
    public PunchingDxfConflict Action { get; set; } = PunchingDxfConflict.Replace;
    /// <summary>Предупреждения разбора узла и привязки.</summary>
    public List<PunchingWarning> Warnings { get; } = [];
    /// <summary>Расстояние от начала узла до пересечения осей, м; null — без привязки к осям.</summary>
    public double? OffsetFromIntersection { get; set; }
}

/// <summary>Итог записи: записанные узлы и числа для журнала.</summary>
public sealed record PunchingDxfApplyResult(List<PunchingJoint> Saved, int Created, int Replaced, int Skipped, int ResultsDeleted);

/// <summary>
/// Импорт узлов продавливания из плана DXF: кандидаты разбора (<see cref="PunchingPlanAnalyzer"/>) + шаблон + привязка →
/// строки импорта; конфликты с узлами проекта той же привязки; запись. Общая для окна и консоли.
/// </summary>
public static class PunchingJointDxfImport
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Торец дальше этого от ближайшего пересечения осей по умолчанию не импортируется, м.</summary>
    public const double FreeEndReach = 1.0;

    /// <summary>Узел проекта той же привязки считается тем же, если смещения от пересечения отличаются не больше, м.</summary>
    public const double SameJointReach = 0.5;

    /// <summary>Параметры разбора: координаты чертежа в метрах — координаты проекта (как у импорта сеток).</summary>
    public static PunchingPlanOptions Options(PunchingJointDxfTemplate t, double metersPerUnit, CoordinateGrid? grid) =>
        new(metersPerUnit, t.Slab.H, t.H0, t.Hc, t.Step, t.RowStep,
            grid is null ? PunchingPlanFrame.Identity : new PunchingPlanFrame(grid.X0, grid.Y0, grid.RotationDeg));

    /// <summary>Геометрия узла по кандидату и шаблону (перевод объектов ядра — как у поиска по МКЭ).</summary>
    public static PunchingJointGeometry Geometry(PunchingPlanJoint p, PunchingJointDxfTemplate t)
    {
        var wall = p.Wall is { } w
            ? new PunchingWallParams { Kind = w.Kind == PunchingWallKind.End ? "end" : "corner", A1 = w.A1, A2 = w.T2 }
            : new PunchingWallParams();
        var capital = p.Capital is { } c && !wall.IsWall
            ? PunchingFemService.FromCore(new PunchingCapital(c.Area, t.Hc, c.Offset))
            : new PunchingCapitalParams();
        return new PunchingJointGeometry
        {
            Area = wall.IsWall ? new PunchingAreaParams() : PunchingFemService.AreaParams(p.Area),
            Wall = wall,
            Capital = capital,
            Slab = t.Slab,
            Edges = PunchingFemService.EdgeParams(p.Area, p.Edges),
            Holes = [.. p.Holes.Select(HoleParams)],
            Reinforcement = Reinforcement(p.Rebar, t),
            Mu = t.Mu,
        };
    }

    static PunchingHoleParams HoleParams(PunchingPlanHole h)
    {
        if (h.D is { } d) return new PunchingHoleParams { Shape = "circle", Cx = h.Center.X, Cy = h.Center.Y, D = d };
        if (PunchingPlanGeometry.TryRectangle(h.Polygon, out var c, out double ang, out double a, out double b)
            && Math.Abs(PunchingPlanGeometry.NormalizeQuarter(ang)) < 0.5)
        {
            bool swap = Math.Abs(Math.Abs(PunchingPlanGeometry.NormalizeHalf(ang)) - 90) < 1;
            return new PunchingHoleParams { Shape = "rectangle", Cx = c.X, Cy = c.Y, Bx = swap ? b : a, By = swap ? a : b };
        }
        return new PunchingHoleParams { Shape = "polygon", Points = [.. h.Polygon.Select(q => new[] { q.X, q.Y })] };
    }

    static PunchingReinforcementParams Reinforcement(PunchingPlanRebar? r, PunchingJointDxfTemplate t)
    {
        if (r is null)
            return new PunchingReinforcementParams { Enabled = false, MaterialId = t.RebarMaterialId, Diameter = t.RebarDiameter, Step = t.Step, RowStep = t.RowStep };
        static PunchingCrossArmParams Arm(PunchingPlanCrossArm? a, double step) => a is null
            ? new PunchingCrossArmParams { Lines = 2, Step = step, Positive = false, Negative = false }
            : new PunchingCrossArmParams { Lines = a.Lines, Step = a.Step, Positive = a.Positive, Negative = a.Negative };
        return new PunchingReinforcementParams
        {
            Enabled = true,
            MaterialId = t.RebarMaterialId,
            Diameter = r.Diameter ?? t.RebarDiameter,
            Layout = r.Layout,
            Step = r.Step,
            FirstRow = r.FirstRow,
            RowStep = r.RowStep,
            RowCount = r.RowCount,
            CrossX = Arm(r.CrossX, t.Step),
            CrossY = Arm(r.CrossY, t.Step),
        };
    }

    /// <summary>
    /// Привязка к ближайшему пересечению осей сетки: Δx, Δy вдоль осей сетки, поворот узла, отметка. Ось 1 — более
    /// параллельная оси X сетки (подпись «Б/3»). Без сетки — без привязки, имя по координатам чертежа.
    /// </summary>
    public static double? Bind(PunchingJoint j, PunchingPlanJoint p, CoordinateGrid? grid, Guid? levelId, List<PunchingWarning> warnings)
    {
        j.RotationDeg = Math.Round(p.RotationDeg, 9);
        if (grid is null)
        {
            j.GridId = null;
            j.Name = string.Format(Loc.S("PjDxf_UnboundName", "Узел ({0}; {1})"),
                p.Origin.X.ToString("0.###", Ru), p.Origin.Y.ToString("0.###", Ru));
            return null;
        }
        var frame = new PunchingPlanFrame(grid.X0, grid.Y0, grid.RotationDeg);
        var q = frame.ToFrame(p.Origin);
        j.GridId = grid.Id;
        j.LevelId = levelId;
        (GridAxis A1, GridAxis A2, double X, double Y)? best = null;
        double bestD = double.MaxValue;
        for (int i = 0; i < grid.Axes.Count; i++)
        for (int k = i + 1; k < grid.Axes.Count; k++)
        {
            var a = grid.Axes[i]; var b = grid.Axes[k];
            if (CoordinateGrid.Intersect(a, b) is not var (x, y)) continue;
            double d = Math.Sqrt((q.X - x) * (q.X - x) + (q.Y - y) * (q.Y - y));
            if (d >= bestD) continue;
            bestD = d;
            bool aAlongX = Math.Abs(a.X2 - a.X1) * Math.Abs(b.Y2 - b.Y1) >= Math.Abs(a.Y2 - a.Y1) * Math.Abs(b.X2 - b.X1);
            best = aAlongX ? (a, b, x, y) : (b, a, x, y);
        }
        if (best is not { } bi)
        {
            // Сетка без пересечений осей и без отметки — узел без привязки (как в окне узла).
            if (levelId is null) j.GridId = null;
            return null;
        }
        j.Axis1Id = bi.A1.Id;
        j.Axis2Id = bi.A2.Id;
        j.Dx = Math.Round(q.X - bi.X, 6);
        j.Dy = Math.Round(q.Y - bi.Y, 6);
        double lim = Math.Min(HalfSpacing(grid, bi.A1), HalfSpacing(grid, bi.A2));
        if (bestD > lim + 1e-9)
            warnings.Add(new("dxf_far_from_intersection", string.Format(Loc.S("PjDxf_FarFromIntersection",
                "До пересечения осей {0} м — больше половины шага осей"), bestD.ToString("0.###", Ru))));
        return bestD;
    }

    /// <summary>Половина наименьшего расстояния от оси до параллельной ей другой оси; без параллельных — ∞.</summary>
    static double HalfSpacing(CoordinateGrid grid, GridAxis axis)
    {
        double dx = axis.X2 - axis.X1, dy = axis.Y2 - axis.Y1, len = Math.Sqrt(dx * dx + dy * dy);
        double min = double.MaxValue;
        foreach (var o in grid.Axes)
        {
            if (o.Id == axis.Id) continue;
            double ox = o.X2 - o.X1, oy = o.Y2 - o.Y1, olen = Math.Sqrt(ox * ox + oy * oy);
            if (Math.Abs(dx * oy - dy * ox) > 1e-6 * len * olen) continue;
            double dist = Math.Abs((o.X1 - axis.X1) * dy - (o.Y1 - axis.Y1) * dx) / len;
            if (dist > 1e-9) min = Math.Min(min, dist);
        }
        return min == double.MaxValue ? double.MaxValue : min / 2;
    }

    /// <summary>
    /// Сетка из DXF для привязки: при сетке проекта с тем же именем — её замена (Id и владелец сохраняются, Id осей и
    /// отметок — по именам, как у импорта с заменой), иначе новая (Id = 0).
    /// </summary>
    public static CoordinateGrid PrepareDxfGrid(DatabaseService db, CoordinateGrid imported)
    {
        var same = db.GetCoordinateGrids(null).FirstOrDefault(g => string.Equals(g.Name, imported.Name, StringComparison.CurrentCultureIgnoreCase));
        if (same is null)
        {
            var g = imported.Clone();
            g.Id = 0;
            g.OwnerSchemaId = null;
            return g;
        }
        return GridMerge.Replace(same, imported);
    }

    static bool SameBinding(PunchingJoint a, PunchingJoint b) =>
        a.GridId == b.GridId && a.LevelId == b.LevelId
        && (a.Axis1Id == b.Axis1Id && a.Axis2Id == b.Axis2Id || a.Axis1Id == b.Axis2Id && a.Axis2Id == b.Axis1Id);

    /// <summary>Строки импорта: геометрия по шаблону, привязка, конфликт с узлом проекта той же привязки.</summary>
    public static List<PunchingJointDxfRow> Rows(DatabaseService db, PunchingPlanResult plan, PunchingJointDxfTemplate t,
        CoordinateGrid? grid, Guid? levelId)
    {
        var existing = grid is { Id: > 0 } ? db.GetPunchingJoints().Where(j => j.GridId == grid.Id && !j.RefLost).ToList() : [];
        var built = new List<(PunchingPlanJoint P, PunchingJoint J, List<PunchingWarning> W, double? Off)>();
        foreach (var p in plan.Joints)
        {
            var joint = new PunchingJoint { Geometry = Geometry(p, t) };
            var warnings = new List<PunchingWarning>(p.Warnings);
            double? off = Bind(joint, p, grid, levelId, warnings);
            built.Add((p, joint, warnings, off));
        }

        // Существующий узел — та же привязка и смещение в пределах SameJointReach; достаётся ближайшей строке
        // (дальний торец у того же пересечения не «заменяет» колонну).
        var claim = new Dictionary<int, (int Row, double D)>();
        for (int i = 0; i < built.Count; i++)
        {
            var j = built[i].J;
            if (j.Axis1Id is null && j.LevelId is null) continue;
            foreach (var e in existing.Where(e => SameBinding(e, j)))
            {
                double d = Math.Sqrt((e.Dx - j.Dx) * (e.Dx - j.Dx) + (e.Dy - j.Dy) * (e.Dy - j.Dy));
                if (d <= SameJointReach && (!claim.TryGetValue(e.Id, out var c) || d < c.D)) claim[e.Id] = (i, d);
            }
        }
        var owner = claim.ToDictionary(kv => kv.Value.Row, kv => existing.First(e => e.Id == kv.Key));

        var rows = new List<PunchingJointDxfRow>();
        for (int i = 0; i < built.Count; i++)
        {
            var (p, joint, warnings, off) = built[i];
            var row = new PunchingJointDxfRow
            {
                Plan = p, Joint = joint, Existing = owner.GetValueOrDefault(i),
                Include = !(p.Kind == PunchingPlanJointKind.WallEnd && off is { } o && o > FreeEndReach),
                OffsetFromIntersection = off,
            };
            row.Warnings.AddRange(warnings);
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>
    /// «Заменить»: у существующего узла — то, что даёт чертёж (площадь, стена, капитель без hc, края, отверстия,
    /// поперечная арматура — раскладка, Δ, поворот, привязка); плита, μ, контуры пользователя, hc, материал и Ø остаются
    /// (Ø — из марки, если она есть). Без слоя арматуры поперечная арматура не меняется.
    /// </summary>
    public static PunchingJoint Merge(PunchingJoint existing, PunchingJoint imported, bool rebarLayersChosen, bool diameterFromMark)
    {
        var e = existing.Geometry;
        var i = imported.Geometry;
        var capital = i.Capital.Enabled && e.Capital.Enabled ? i.Capital with { Hc = e.Capital.Hc } : i.Capital;
        var rebar = !rebarLayersChosen ? e.Reinforcement
            : i.Reinforcement with
            {
                MaterialId = e.Reinforcement.MaterialId,
                Diameter = diameterFromMark ? i.Reinforcement.Diameter : e.Reinforcement.Diameter,
                RswOverride = e.Reinforcement.RswOverride,
            };
        var r = existing.Clone();
        r.GridId = imported.GridId; r.Axis1Id = imported.Axis1Id; r.Axis2Id = imported.Axis2Id; r.LevelId = imported.LevelId;
        r.Dx = imported.Dx; r.Dy = imported.Dy; r.RotationDeg = imported.RotationDeg; r.RefLost = false;
        r.Geometry = e with
        {
            Area = i.Area, Wall = i.Wall, Capital = capital, Edges = i.Edges, Holes = i.Holes, Reinforcement = rebar,
        };
        return r;
    }

    /// <summary>Строка будет записана заменой существующего узла.</summary>
    static bool Replaces(PunchingJointDxfRow r) => r.Include && r.Existing is not null && r.Action == PunchingDxfConflict.Replace;

    /// <summary>Число результатов задач, которые затронет «Заменить» с изменением исходных данных расчёта.</summary>
    public static int AffectedResults(DatabaseService db, IEnumerable<PunchingJointDxfRow> rows, bool rebarLayersChosen) =>
        AffectedTasks(db, rows, rebarLayersChosen).Sum(t => t.Results);

    /// <summary>
    /// Задачи с результатами у узлов, которые «Заменить» изменит по исходным данным расчёта: задача и число её
    /// результатов (для вопроса пользователю), по порядку номеров задач.
    /// </summary>
    public static List<(CalcTask Task, int Results)> AffectedTasks(DatabaseService db, IEnumerable<PunchingJointDxfRow> rows, bool rebarLayersChosen)
    {
        var joints = rows.Where(Replaces)
            .Where(r => PunchingJointService.GeometryChanged(r.Existing!, Merge(r.Existing!, r.Joint, rebarLayersChosen, r.Plan.Rebar?.Diameter is not null)))
            .Select(r => r.Existing!.Id).ToHashSet();
        return [.. joints.SelectMany(id => PunchingJointService.Tasks(db, id))
            .Select(t => (Task: t, Results: db.CalcResults.Count(x => x.TaskId == t.Id)))
            .Where(x => x.Results > 0)
            .OrderBy(x => x.Task.Num)];
    }

    /// <summary>Строки «П В/1 — результатов: 1» для вопроса пользователю.</summary>
    public static string DescribeAffected(IEnumerable<(CalcTask Task, int Results)> tasks) =>
        string.Join(Environment.NewLine, tasks.Select(t => string.Format(Loc.S("PjDxf_ResultsLine", "{0} — результатов: {1}"),
            string.IsNullOrWhiteSpace(t.Task.Tag) ? "#" + t.Task.Num : t.Task.Tag, t.Results)));

    /// <summary>
    /// Запись: новая или заменённая сетка из DXF (<paramref name="grid"/> с Id = 0 или подготовленная
    /// <see cref="PrepareDxfGrid"/>; потерю привязки других узлов вызывающий согласовал и передаёт в
    /// <paramref name="gridLoss"/>), затем узлы по одному. При <paramref name="deleteResults"/> у заменённых узлов
    /// с изменившимися исходными данными удаляются результаты задач.
    /// </summary>
    public static PunchingDxfApplyResult Apply(DatabaseService db, IReadOnlyList<PunchingJointDxfRow> rows, CoordinateGrid? grid,
        bool saveGrid, IReadOnlyList<PunchingJointRefLoss>? gridLoss, bool rebarLayersChosen, bool deleteResults)
    {
        if (grid is not null && saveGrid)
        {
            if (gridLoss is { Count: > 0 }) PunchingJointService.ApplyGridRefLoss(db, gridLoss);
            db.SaveCoordinateGrid(grid);
            foreach (var r in rows) if (r.Joint.GridId is not null) r.Joint.GridId = grid.Id;
        }
        var saved = new List<PunchingJoint>();
        int created = 0, replaced = 0, skipped = 0, deleted = 0;
        foreach (var r in rows)
        {
            if (!r.Include || r.Existing is not null && r.Action == PunchingDxfConflict.Skip) { skipped++; continue; }
            if (Replaces(r))
            {
                var current = db.GetPunchingJoint(r.Existing!.Id) ?? r.Existing!;
                var m = Merge(current, r.Joint, rebarLayersChosen, r.Plan.Rebar?.Diameter is not null);
                if (grid is not null && m.GridId is not null) m.GridId = grid.Id;
                bool changed = PunchingJointService.GeometryChanged(current, m);
                int results = changed && deleteResults ? PunchingJointService.ResultCount(db, current.Id) : 0;
                PunchingJointService.Save(db, m, changed && deleteResults);
                deleted += results;
                saved.Add(m);
                replaced++;
            }
            else
            {
                var j = r.Joint.Clone();
                j.Id = 0;
                PunchingJointService.Save(db, j, false);
                saved.Add(j);
                created++;
            }
        }
        return new PunchingDxfApplyResult(saved, created, replaced, skipped, deleted);
    }
}
