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
