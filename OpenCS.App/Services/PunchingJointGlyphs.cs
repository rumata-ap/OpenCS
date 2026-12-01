using System.Text.Json;
using CScore.Grids;
using CScore.Sp63Punching;
using CScore.Sp63Punching.Plan;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>Точка глифа в глобальных координатах схемы, м.</summary>
public readonly record struct PunchingGlyphPoint(double X, double Y, double Z);

/// <summary>Что изображает линия глифа узла.</summary>
public enum PunchingGlyphLineKind { Support, Capital, Contour }

/// <summary>Ломаная глифа узла; у расчётного контура — id варианта ядра (closed, open_edge_0…).</summary>
public sealed record PunchingGlyphLine(PunchingGlyphLineKind Kind, IReadOnlyList<PunchingGlyphPoint> Points, string? VariantId = null);

/// <summary>
/// Свод сохранённых результатов задач узла: наибольший Кисп и наибольшая требуемая Asw/sw (см²/м), их определяющие
/// варианты и число задач с учтёнными результатами; <see cref="QswReq"/> (кН/м) — той же задачи, что и Asw/sw.
/// null — нет данных, +∞ — «не обеспечить».
/// </summary>
public sealed record PunchingJointResultSummary(double? Utilization, string? UtilizationGoverning, double? QswReq, string? QswGoverning,
    int TaskCount, double? AswReq = null)
{
    public static PunchingJointResultSummary None { get; } = new(null, null, null, null, 0);
}

/// <summary>
/// Глиф узла продавливания в 3D-виде схемы: линии на отметке узла, прежняя точка подписи (за габаритом контуров и выше
/// плиты; 3D-вид её больше не использует — подпись ставит экранный отбор в свободном от контуров месте), якорь выноски
/// у угла опоры, результаты.
/// </summary>
public sealed record PunchingJointGlyph(int JointId, string Title, IReadOnlyList<PunchingGlyphLine> Lines,
    PunchingGlyphPoint LabelPoint, PunchingJointResultSummary Results, PunchingGlyphPoint LabelAnchor = default);

/// <summary>Глифы всех показываемых узлов проекта и число пропущенных по причинам.</summary>
public sealed record PunchingJointGlyphSet(IReadOnlyList<PunchingJointGlyph> Glyphs, int Total, int SkippedNoPosition, int SkippedLost, int SkippedGeometry)
{
    public static PunchingJointGlyphSet Empty { get; } = new([], 0, 0, 0, 0);
}

/// <summary>
/// Данные слоя узлов продавливания 3D-вида схемы (без WPF): положение по сетке проекта, контуры без усилий в
/// глобальных координатах и свод сохранённых результатов задач узла.
/// </summary>
public static class PunchingJointGlyphs
{
    /// <summary>Отступ подписи от угла габарита контуров, м.</summary>
    const double LabelGap = 0.1;
    /// <summary>Подъём подписи над отметкой узла, м.</summary>
    public const double LabelLift = 0.5;

    /// <summary>Глифы узлов проекта.</summary>
    public static PunchingJointGlyphSet Build(DatabaseService db)
    {
        var joints = db.GetPunchingJoints();
        if (joints.Count == 0) return PunchingJointGlyphSet.Empty;
        var grids = db.GetCoordinateGrids(null).ToDictionary(g => g.Id);
        var tasksByJoint = db.CalcTasks
            .Select(t => (Task: t, Joint: PunchingJointService.JointIdOf(t)))
            .Where(x => x.Joint is not null)
            .GroupBy(x => x.Joint!.Value)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Task.Id).ToHashSet());
        // «not_passed» — тоже результат (узел не проходит); не учитываются только сбои расчёта.
        var resultsByTask = db.CalcResults.Where(r => r.Status != "error").GroupBy(r => r.TaskId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.DataJson).ToList());

        // Rsw пересчёта qsw в Asw/sw у результатов, записанных до него, — по классу по умолчанию из настроек.
        double defaultRsw = OpenCS.Tasks.PunchingSwConversion.ClassRsw(db.LoadCalcSettings().PunchingSwClass);
        var glyphs = new List<PunchingJointGlyph>();
        int noPos = 0, lost = 0, geom = 0;
        foreach (var j in joints)
        {
            var grid = j.GridId is { } gid ? grids.GetValueOrDefault(gid) : null;
            if (PunchingJointLabel.IsLost(j, grid)) { lost++; continue; }
            if (Placement(j, grid) is not { } place) { noPos++; continue; }
            List<PunchingGlyphLine> lines;
            PlanPoint labelLocal, anchorLocal;
            try { (lines, labelLocal, anchorLocal) = Lines(j, place); }
            catch (ArgumentException) { geom++; continue; }
            catch (InvalidOperationException) { geom++; continue; }
            var results = tasksByJoint.TryGetValue(j.Id, out var ids)
                ? Summarize(ids.SelectMany(id => resultsByTask.GetValueOrDefault(id, []).Select(json => (id, json))), defaultRsw)
                : PunchingJointResultSummary.None;
            var label = ToWorld(labelLocal, place);
            glyphs.Add(new(j.Id, PunchingJointLabel.Display(j, grid), lines, label with { Z = label.Z + LabelLift }, results,
                ToWorld(anchorLocal, place)));
        }
        return new(glyphs, joints.Count, noPos, lost, geom);
    }

    /// <summary>
    /// Начало осей узла (глобальные X, Y), отметка Z и поворот оси x узла против часовой, град; null — нет пары
    /// пересекающихся осей или отметки. Смещение Dx, Dy — по осям сетки (как при импорте DXF).
    /// </summary>
    public static (PlanPoint Origin, double Z, double AngleDeg)? Placement(PunchingJoint j, CoordinateGrid? grid)
    {
        if (grid is null || j.Axis1Id is not { } a1 || j.Axis2Id is not { } a2 || j.LevelId is not { } l) return null;
        var x = grid.Axes.FirstOrDefault(a => a.Id == a1);
        var y = grid.Axes.FirstOrDefault(a => a.Id == a2);
        var level = grid.Levels.FirstOrDefault(v => v.Id == l);
        if (x is null || y is null || level is null || CoordinateGrid.Intersect(x, y) is not var (ix, iy)) return null;
        var p = grid.ToOwner(ix + j.Dx, iy + j.Dy, level.Z);
        return (new PlanPoint(p.X, p.Y), p.Z, grid.RotationDeg + j.RotationDeg);
    }

    static PunchingGlyphPoint ToWorld(PlanPoint local, (PlanPoint Origin, double Z, double AngleDeg) place)
    {
        var w = PunchingPlanGeometry.Rotate(local, place.AngleDeg) + place.Origin;
        return new(w.X, w.Y, place.Z);
    }

    /// <summary>
    /// Опора, капитель и расчётные контуры на h0/2 (все варианты, у капители — и за ней) + в осях узла точка подписи
    /// (угол габарита всех линий) и начало выноски (угол габарита опоры).
    /// </summary>
    static (List<PunchingGlyphLine> Lines, PlanPoint Label, PlanPoint Anchor) Lines(PunchingJoint j, (PlanPoint Origin, double Z, double AngleDeg) place)
    {
        // Прочности — заглушки, как в окне импорта DXF: геометрия от них не зависит.
        var input = j.Geometry.ApplyTo(new PunchingTaskParams()).ToInput(1000, 300000);
        var scene = PunchingScene.FromInput(input);
        var lines = new List<PunchingGlyphLine>();
        double xmax = double.MinValue, ymax = double.MinValue;
        void Add(PunchingGlyphLineKind kind, IEnumerable<PlanPoint> pts, bool closed, string? id = null)
        {
            var list = new List<PunchingGlyphPoint>();
            foreach (var p in pts)
            {
                xmax = Math.Max(xmax, p.X); ymax = Math.Max(ymax, p.Y);
                var w = ToWorld(p, place);
                if (list.Count == 0 || list[^1] != w) list.Add(w);
            }
            if (closed && list.Count > 2 && list[0] != list[^1]) list.Add(list[0]);
            if (list.Count >= 2) lines.Add(new(kind, list, id));
        }
        var area = scene.AreaOutline();
        Add(PunchingGlyphLineKind.Support, area, closed: true);
        Add(PunchingGlyphLineKind.Support, scene.AreaInnerOutline(), closed: true);
        Add(PunchingGlyphLineKind.Capital, scene.CapitalOutline(), closed: true);
        var cache = PunchingGeometryCache.Prepare(input);
        foreach (var v in cache.Build.Variants.Concat(cache.CapitalPart?.Build.Variants ?? []))
            foreach (var piece in v.Contour.Pieces)
                Add(PunchingGlyphLineKind.Contour, piece.Elements.SelectMany(PunchingScene.Tessellate), closed: false, v.Id);
        var anchor = area.Count > 0 ? new PlanPoint(area.Max(p => p.X), area.Max(p => p.Y)) : new PlanPoint(0, 0);
        var label = xmax > double.MinValue ? new PlanPoint(xmax + LabelGap, ymax + LabelGap) : anchor + new PlanPoint(LabelGap, LabelGap);
        return (lines, label, anchor);
    }

    /// <summary>
    /// Свод результатов (id задачи, DataJson): наибольшие Кисп и Asw/sw с их определяющими вариантами. Asw/sw = qsw / Rsw
    /// пересчёта задачи (<c>design.rsw_conv</c>); у результатов без него — <paramref name="defaultRsw"/>, кПа (A240).
    /// </summary>
    public static PunchingJointResultSummary Summarize(IEnumerable<(int TaskId, string DataJson)> results, double defaultRsw = 170_000)
    {
        double? util = null, qsw = null, asw = null;
        string? utilGov = null, qswGov = null;
        var tasks = new HashSet<int>();
        foreach (var (taskId, json) in results)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                double? u; string? ug;
                if (root.TryGetProperty("utilization", out var bu) || root.TryGetProperty("utilization_inf", out _))
                {
                    // Пакет: Кисп определяющей строки (наибольший по строкам).
                    u = bu.ValueKind == JsonValueKind.Number ? bu.GetDouble()
                        : root.TryGetProperty("utilization_inf", out var inf) && inf.ValueKind == JsonValueKind.True ? double.PositiveInfinity : null;
                    ug = Str(root, "governing_variant");
                }
                else
                {
                    u = root.TryGetProperty("ratio", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetDouble()
                        : Str(root, "status") == "not_ensured" ? double.PositiveInfinity : null;
                    ug = Str(root, "governing");
                }
                double? q = null, a = null; string? qg = null;
                if (root.TryGetProperty("design", out var d) && d.ValueKind == JsonValueKind.Object)
                {
                    qg = Str(d, "governing");
                    q = Str(d, "state") is "not_ensured" or "layout_ineffective" ? double.PositiveInfinity
                        : Str(d, "layout") == "cross" ? Math.Max(Req(d, "qsw_x_req"), Req(d, "qsw_y_req"))
                        : Req(d, "qsw_req");
                    double rsw = d.TryGetProperty("rsw_conv", out var rc) && rc.ValueKind == JsonValueKind.Number && rc.GetDouble() > 0
                        ? rc.GetDouble() : defaultRsw;
                    a = q / rsw * 1e4;
                }
                else if (u is not null) { q = 0; a = 0; } // подбора нет — бетона достаточно
                if (u is null && q is null) continue;
                tasks.Add(taskId);
                if (u is double uv && (util is null || uv > util)) { util = uv; utilGov = ug; }
                if (a is double av && (asw is null || av > asw)) { asw = av; qsw = q; qswGov = qg; }
            }
        }
        return tasks.Count == 0 ? PunchingJointResultSummary.None : new(util, utilGov, qsw, qswGov, tasks.Count, asw);
    }

    /// <summary>Требуемая qsw подбора; null или нет ключа — «не обеспечить» (∞ пишется в JSON как null).</summary>
    static double Req(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.PositiveInfinity;

    static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
