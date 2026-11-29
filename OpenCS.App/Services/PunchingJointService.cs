using CScore;
using CScore.Grids;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>Потеря привязки узла при удалении или замене сетки: что исчезло и сколько задач ссылается на узел.</summary>
public sealed record PunchingJointRefLoss(PunchingJoint Joint, bool LosesAxes, bool LosesLevel, int TaskCount);

/// <summary>Операции с узлами продавливания проекта — общие для окон, дерева и консоли.</summary>
public static class PunchingJointService
{
    /// <summary>Задачи продавливания (одиночные и пакеты), ссылающиеся на узел.</summary>
    public static List<CalcTask> Tasks(DatabaseService db, int jointId) =>
        [.. db.CalcTasks.Where(t => PunchingBatchRunner.IsPunchingKind(t.Kind) && JointIdOf(t) == jointId)];

    /// <summary>Узел задачи продавливания; null — встроенные параметры или не продавливание.</summary>
    public static int? JointIdOf(CalcTask t)
    {
        if (!PunchingBatchRunner.IsPunchingKind(t.Kind)) return null;
        try { return PunchingTaskParams.Parse(t.ParamsJson).JointId; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Число результатов задач, ссылающихся на узел.</summary>
    public static int ResultCount(DatabaseService db, int jointId)
    {
        var ids = Tasks(db, jointId).Select(t => t.Id).ToHashSet();
        return db.CalcResults.Count(r => ids.Contains(r.TaskId));
    }

    /// <summary>Сетка проекта узла по GridId; null — без привязки или сетки нет.</summary>
    public static CoordinateGrid? GridOf(DatabaseService db, PunchingJoint j) =>
        j.GridId is { } id ? db.GetCoordinateGrids(null).FirstOrDefault(g => g.Id == id) : null;

    /// <summary>Изменились ли исходные данные расчёта (геометрия, материалы, арматура, μ, контуры).</summary>
    public static bool GeometryChanged(PunchingJoint before, PunchingJoint after) =>
        DatabaseService.PunchingJointGeometryToJson(before.Geometry) != DatabaseService.PunchingJointGeometryToJson(after.Geometry);

    /// <summary>Запись узла: обновляет кэш подписи положения; при <paramref name="deleteResults"/> — удаляет результаты задач-ссылок.</summary>
    public static void Save(DatabaseService db, PunchingJoint j, bool deleteResults)
    {
        string pos = PunchingJointLabel.Position(j, GridOf(db, j));
        if (pos.Length > 0) j.LabelCache = pos;
        db.SavePunchingJoint(j);
        if (deleteResults)
            foreach (var t in Tasks(db, j.Id)) db.DeleteCalcResultsByTaskId(t.Id);
    }

    /// <summary>Копия узла с той же привязкой, без задач.</summary>
    public static PunchingJoint Duplicate(DatabaseService db, PunchingJoint j)
    {
        var c = j.Clone();
        c.Id = 0;
        db.SavePunchingJoint(c);
        return c;
    }

    /// <summary>Удаление узла: задачи-ссылки получают встроенную копию его данных. Возвращает число таких задач.</summary>
    public static int Delete(DatabaseService db, PunchingJoint j)
    {
        var tasks = Tasks(db, j.Id);
        foreach (var t in tasks)
        {
            t.ParamsJson = (PunchingTaskParams.Parse(t.ParamsJson).Resolve(j) with { JointId = null }).ToJson();
            db.SaveCalcTask(t);
        }
        db.DeletePunchingJoint(j.Id);
        return tasks.Count;
    }

    /// <summary>
    /// Узлы, теряющие привязку при замене сетки <paramref name="oldGrid"/> на <paramref name="newGrid"/> (null — сетка
    /// удаляется). Учитываются только сетки проекта; оси и отметки сравниваются по Id.
    /// </summary>
    public static List<PunchingJointRefLoss> GridRefLoss(DatabaseService db, CoordinateGrid oldGrid, CoordinateGrid? newGrid)
    {
        if (oldGrid.OwnerSchemaId is not null || oldGrid.Id == 0) return [];
        var axes = newGrid?.Axes.Select(a => a.Id).ToHashSet() ?? [];
        var levels = newGrid?.Levels.Select(l => l.Id).ToHashSet() ?? [];
        var list = new List<PunchingJointRefLoss>();
        foreach (var j in db.GetPunchingJoints().Where(j => j.GridId == oldGrid.Id))
        {
            bool losesAxes = newGrid is null
                ? j.Axis1Id is not null || j.Axis2Id is not null
                : j.Axis1Id is { } a1 && !axes.Contains(a1) || j.Axis2Id is { } a2 && !axes.Contains(a2);
            bool losesLevel = j.LevelId is { } l && (newGrid is null || !levels.Contains(l));
            if (losesAxes || losesLevel || newGrid is null)
                list.Add(new(j, losesAxes, losesLevel, Tasks(db, j.Id).Count));
        }
        return list;
    }

    /// <summary>
    /// Обнуляет потерянные ссылки и ставит <see cref="PunchingJoint.RefLost"/> (смещение, поворот и кэш подписи остаются);
    /// одной записью.
    /// </summary>
    public static void ApplyGridRefLoss(DatabaseService db, IReadOnlyList<PunchingJointRefLoss> losses)
    {
        if (losses.Count == 0) return;
        foreach (var (j, axes, level, _) in losses)
        {
            if (axes) { j.Axis1Id = null; j.Axis2Id = null; }
            if (level) j.LevelId = null;
            if (j.Axis1Id is null && j.Axis2Id is null && j.LevelId is null) j.GridId = null;
            // Оставшаяся часть привязки (например, одна отметка) — уже не то место: пометка и подпись из кэша.
            j.RefLost = true;
        }
        db.SavePunchingJoints(losses.Select(l => l.Joint));
    }

    /// <summary>Строки «Б/3, +7,200 — задач: 2» для вопроса пользователю.</summary>
    public static string DescribeLoss(DatabaseService db, IReadOnlyList<PunchingJointRefLoss> losses) =>
        string.Join(Environment.NewLine, losses.Select(l => string.Format(Loc.S("PunchingJointLossLine", "{0} — задач: {1}"),
            PunchingJointLabel.Display(l.Joint, GridOf(db, l.Joint)), l.TaskCount)));

    /// <summary>«Вынести в узел»: встроенные разделы задачи — в новый узел, задача ссылается на него; результаты остаются.</summary>
    public static PunchingJoint Extract(DatabaseService db, CalcTask task)
    {
        var p = PunchingTaskParams.Parse(task.ParamsJson);
        if (p.JointId is not null) throw new InvalidOperationException("task already has a joint");
        var j = new PunchingJoint { Name = task.Tag ?? "", Geometry = PunchingJointGeometry.From(p) };
        db.SavePunchingJoint(j);
        task.ParamsJson = (p with { JointId = j.Id, Options = p.Options with { Mu = null } }).ToJson();
        db.SaveCalcTask(task);
        return j;
    }
}
