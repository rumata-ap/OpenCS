using System.CommandLine;
using System.Globalization;
using CScore.Grids;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Cli;

/// <summary>
/// Узлы продавливания проекта: <c>list punching-joints</c>, <c>add punching-joint</c>, <c>delete punching-joint</c>,
/// <c>extract punching-joint</c>; у <c>add tasks</c> — <c>--joint</c>.
/// </summary>
sealed partial class CliApp
{
    readonly Option<string> _pjGeometry = new("--geometry") { Required = true };
    readonly Option<string?> _pjName = new("--name");
    readonly Option<string?> _pjGrid = new("--grid");
    readonly Option<string?> _pjAxes = new("--axes");
    readonly Option<string?> _pjLevel = new("--level");
    readonly Option<double> _pjDx = new("--dx");
    readonly Option<double> _pjDy = new("--dy");
    readonly Option<double> _pjRot = new("--rot");
    readonly Argument<string> _pjRef = new("joint");
    readonly Option<string> _pjTask = new("--task") { Required = true };
    readonly Option<string?> _taskJoint = new("--joint");

    void DescribePunchingJointOptions()
    {
        _pjGeometry.Description = Loc.S("CliOptPjGeometry");
        _pjName.Description = Loc.S("CliOptPjName");
        _pjGrid.Description = Loc.S("CliOptPjGrid");
        _pjAxes.Description = Loc.S("CliOptPjAxes");
        _pjLevel.Description = Loc.S("CliOptPjLevel");
        _pjDx.Description = Loc.S("CliOptPjDx");
        _pjDy.Description = Loc.S("CliOptPjDy");
        _pjRot.Description = Loc.S("CliOptPjRot");
        _pjRef.Description = Loc.S("CliArgPjRef");
        _pjTask.Description = Loc.S("CliOptPjTask");
        _taskJoint.Description = Loc.S("CliOptTaskJoint");
    }

    Command ListPunchingJointsCommand()
    {
        var command = new Command("punching-joints", Loc.S("CliCmdListPunchingJoints")) { _project };
        command.SetAction((p, ct) => Handle(p, ct, ListPunchingJointsAsync));
        return command;
    }

    Command AddPunchingJointCommand() => EditCommand("punching-joint", "CliCmdAddPunchingJoint", AddPunchingJointAsync,
        _pjGeometry, _pjName, _pjGrid, _pjAxes, _pjLevel, _pjDx, _pjDy, _pjRot);

    Command DeletePunchingJointCommand() => EditCommand("punching-joint", "CliCmdDeletePunchingJoint", DeletePunchingJointAsync, _pjRef);

    Command ExtractPunchingJointCommand() => EditCommand("punching-joint", "CliCmdExtractPunchingJoint", ExtractPunchingJointAsync, _pjTask);

    /// <summary>Узел по id или имени.</summary>
    /// <summary>
    /// Id, имя, иначе подпись как в дереве и списке («В/1, +7,200»; у потерянной привязки — сохранённая),
    /// положение или одна пара осей («В/1» — если на других отметках такой пары нет).
    /// </summary>
    static PunchingJoint FindPunchingJoint(DatabaseService db, string spec)
    {
        var grids = db.GetCoordinateGrids(null).ToDictionary(g => g.Id);
        CoordinateGrid? GridOf(PunchingJoint j) => j.GridId is { } g ? grids.GetValueOrDefault(g) : null;
        IEnumerable<string> Aliases(PunchingJoint j)
        {
            var g = GridOf(j);
            yield return PunchingJointLabel.Display(j, g);
            if (!string.IsNullOrWhiteSpace(j.LabelCache)) yield return j.LabelCache;
            string pos = PunchingJointLabel.Position(j, g);
            yield return pos;
            int comma = pos.IndexOf(", ", StringComparison.Ordinal);
            string axes = comma < 0 ? pos : pos[..comma];
            int paren = axes.IndexOf(" (", StringComparison.Ordinal);
            yield return paren < 0 ? axes : axes[..paren];
        }
        return CliRefs.Resolve(db.GetPunchingJoints(), spec, j => j.Id, j => j.Name, "CliKindPunchingJoint",
            aliases: Aliases, describe: j => $"«{PunchingJointLabel.Display(j, GridOf(j))}»");
    }

    Task<int> ListPunchingJointsAsync(CliCall call)
    {
        using var session = call.OpenProject();
        var db = session.Context.Db;
        var grids = db.GetCoordinateGrids(null).ToDictionary(g => g.Id);
        var rows = db.GetPunchingJoints().Select(j =>
        {
            var g = j.GridId is { } id ? grids.GetValueOrDefault(id) : null;
            bool lost = PunchingJointLabel.IsLost(j, g);
            string? AxisName(Guid? a) => a is null ? null : g?.Axes.FirstOrDefault(x => x.Id == a)?.Name;
            return new
            {
                j.Id, j.Name, Title = PunchingJointLabel.Display(j, g),
                Position = lost ? j.LabelCache : PunchingJointLabel.Position(j, g),
                j.GridId, Axis1 = AxisName(j.Axis1Id), Axis2 = AxisName(j.Axis2Id),
                Level = j.LevelId is null ? null : g?.Levels.FirstOrDefault(l => l.Id == j.LevelId)?.Name,
                j.Dx, j.Dy, j.RotationDeg, Tasks = PunchingJointService.Tasks(db, j.Id).Count, Lost = lost,
            };
        }).ToList();

        if (call.Json) CliOutput.WriteJson(call.Out, rows);
        else
            CliOutput.WriteTable(call.Out,
                [Loc.S("CliColId"), Loc.S("CliColTag"), Loc.S("CliColPjPosition"), Loc.S("CliColPjTasks")],
                rows.Select(r => new[]
                {
                    r.Id.ToString(CultureInfo.InvariantCulture), r.Title,
                    r.Position.Length == 0 ? Loc.S("CliNone") : r.Position + (r.Lost ? $" ({Loc.S("PunchingJointLost")})" : ""),
                    r.Tasks.ToString(CultureInfo.InvariantCulture),
                }));
        return Task.FromResult(CliExitCode.Ok);
    }

    Task<int> AddPunchingJointAsync(CliCall call)
    {
        var p = call.Parse;
        string file = p.GetValue(_pjGeometry)!;
        string path = Path.GetFullPath(file);
        if (!File.Exists(path)) throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrFileNotFound"), file));
        PunchingJointGeometry geometry;
        try { geometry = DatabaseService.PunchingJointGeometryFromJson(File.ReadAllText(path)); }
        catch (System.Text.Json.JsonException ex)
        {
            throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrPjGeometry"), file, ex.Message));
        }
        var joint = new PunchingJoint
        {
            Name = p.GetValue(_pjName)?.Trim() ?? "", Geometry = geometry,
            Dx = p.GetValue(_pjDx), Dy = p.GetValue(_pjDy), RotationDeg = p.GetValue(_pjRot),
        };

        var code = Edit(call, session =>
        {
            var db = session.Context.Db;
            CoordinateGrid? grid = null;
            string? axes = p.GetValue(_pjAxes), level = p.GetValue(_pjLevel);
            if (p.GetValue(_pjGrid) is { } gridRef) grid = FindGrid(db, null, gridRef);
            else if (axes is not null || level is not null)
                throw new CliException(CliExitCode.Usage, Loc.S("CliErrPjNeedGrid"));
            if (grid is not null)
            {
                joint.GridId = grid.Id;
                if (axes is not null)
                {
                    var names = axes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (names.Length != 2) throw new CliException(CliExitCode.Usage, Loc.S("PunchingJointErr_axis_single"));
                    Guid Axis(string n) => grid.Axes.FirstOrDefault(a => string.Equals(a.Name.Trim(), n, StringComparison.CurrentCultureIgnoreCase))?.Id
                        ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrPjAxis"), n, grid.Name,
                            string.Join(", ", grid.Axes.Select(a => a.Name))));
                    joint.Axis1Id = Axis(names[0]);
                    joint.Axis2Id = Axis(names[1]);
                }
                if (level is not null)
                    joint.LevelId = grid.Levels.FirstOrDefault(l => string.Equals(l.Name.Trim(), level.Trim(), StringComparison.CurrentCultureIgnoreCase))?.Id
                        ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrPjLevel"), level, grid.Name,
                            string.Join("; ", grid.Levels.Select(l => l.Name))));
                if (joint.Axis1Id is null && joint.LevelId is null) joint.GridId = null;
            }
            var errors = joint.Validate(grid);
            if (errors.Count > 0)
                throw new CliException(CliExitCode.Usage, string.Join("; ", errors.Select(e => Loc.S("PunchingJointErr_" + e))));
            PunchingJointService.Save(db, joint, deleteResults: false);
            if (call.Json) CliOutput.WriteJson(call.Out, new { joint.Id, joint.Name, Title = PunchingJointLabel.Display(joint, grid), Position = joint.LabelCache });
            else call.Out.WriteLine(string.Format(Loc.S("CliPunchingJointSaved"), PunchingJointLabel.Display(joint, grid), joint.Id));
        });
        return code;
    }

    Task<int> DeletePunchingJointAsync(CliCall call) => Edit(call, session =>
    {
        var db = session.Context.Db;
        var joint = FindPunchingJoint(db, call.Parse.GetValue(_pjRef)!);
        string title = PunchingJointLabel.Display(joint, PunchingJointService.GridOf(db, joint));
        int tasks = PunchingJointService.Delete(db, joint);
        if (call.Json) CliOutput.WriteJson(call.Out, new { joint.Id, Title = title, Tasks = tasks });
        else call.Out.WriteLine(string.Format(Loc.S("CliPunchingJointDeleted"), title, tasks));
    });

    Task<int> ExtractPunchingJointAsync(CliCall call) => Edit(call, session =>
    {
        var db = session.Context.Db;
        var task = CliRefs.Resolve(db.CalcTasks, call.Parse.GetValue(_pjTask)!, t => t.Id, t => t.Tag, "CliKindTask");
        if (!PunchingBatchRunner.IsPunchingKind(task.Kind))
            throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrJointKind"), task.Kind));
        if (PunchingJointService.JointIdOf(task) is not null)
            throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrPjTaskHasJoint"), task.Tag));
        var joint = PunchingJointService.Extract(db, task);
        if (call.Json) CliOutput.WriteJson(call.Out, new { joint.Id, joint.Name, TaskId = task.Id });
        else call.Out.WriteLine(string.Format(Loc.S("CliPunchingJointExtracted"), task.Tag, joint.Id));
    });
}
