using System.CommandLine;
using System.Globalization;
using CScore.Grids;
using OpenCS.Services;
using OpenCS.Services.Cad;
using OpenCS.Utilites;

namespace OpenCS.Cli;

/// <summary>
/// Сетки осей проекта и схем: <c>list grids</c>, <c>add grid</c>, <c>copy grid</c>, <c>import grid-dxf</c>,
/// <c>delete grid</c>. Владелец — <c>--schema</c>, без него проект.
/// </summary>
sealed partial class CliApp
{
    readonly Option<string?> _gridSchema = new("--schema");
    readonly Option<string> _gridName = new("--name") { Required = true };
    readonly Option<string?> _gridXSteps = new("--x-steps");
    readonly Option<string?> _gridYSteps = new("--y-steps");
    readonly Option<string?> _gridLevels = new("--levels");
    readonly Option<string?> _gridToSchema = new("--to-schema");
    readonly Option<bool> _gridReplace = new("--replace");
    readonly Option<string[]> _gridAxisLayers = new("--axis-layers") { AllowMultipleArgumentsPerToken = true };
    readonly Option<string[]> _gridLabelLayers = new("--label-layers") { AllowMultipleArgumentsPerToken = true };
    readonly Option<string[]> _gridLevelLayers = new("--level-layers") { AllowMultipleArgumentsPerToken = true };

    void DescribeGridOptions()
    {
        _gridSchema.Description = Loc.S("CliOptGridSchema");
        _gridName.Description = Loc.S("CliOptGridName");
        _gridXSteps.Description = Loc.S("CliOptGridXSteps");
        _gridYSteps.Description = Loc.S("CliOptGridYSteps");
        _gridLevels.Description = Loc.S("CliOptGridLevels");
        _gridToSchema.Description = Loc.S("CliOptGridToSchema");
        _gridReplace.Description = Loc.S("CliOptGridReplace");
        _gridAxisLayers.Description = Loc.S("CliOptGridAxisLayers");
        _gridLabelLayers.Description = Loc.S("CliOptGridLabelLayers");
        _gridLevelLayers.Description = Loc.S("CliOptGridLevelLayers");
    }

    Command ListGridsCommand()
    {
        var command = new Command("grids", Loc.S("CliCmdListGrids")) { _project, _gridSchema };
        command.SetAction((p, ct) => Handle(p, ct, ListGridsAsync));
        return command;
    }

    Command AddGridCommand() => EditCommand("grid", "CliCmdAddGrid", AddGridAsync,
        _gridName, _gridSchema, _gridXSteps, _gridYSteps, _gridLevels);

    Command CopyGridCommand() => EditCommand("grid", "CliCmdCopyGrid", CopyGridAsync,
        _gridName, _gridSchema, _gridToSchema, _gridReplace);

    Command ImportGridDxfCommand() => EditCommand("grid-dxf", "CliCmdImportGridDxf", ImportGridDxfAsync,
        _geometryFile, _gridName, _gridSchema, _gridAxisLayers, _gridLabelLayers, _gridLevelLayers, _dxfUnits);

    Command DeleteGridCommand() => EditCommand("grid", "CliCmdDeleteGrid", DeleteGridAsync, _gridName, _gridSchema);

    static int? GridOwner(DatabaseService db, string? schemaRef) => schemaRef is null
        ? null
        : CliRefs.Resolve(db.FemSchemas, schemaRef, s => s.Id, s => s.Tag, "CliKindSchema").Id;

    static CoordinateGrid FindGrid(DatabaseService db, int? owner, string spec) =>
        CliRefs.Resolve(db.GetCoordinateGrids(owner), spec, g => g.Id, g => g.Name, "CliKindGrid");

    /// <summary>Имя свободно у владельца и сетка проходит проверку модели.</summary>
    static void SaveNewGrid(DatabaseService db, CoordinateGrid grid)
    {
        var errors = grid.Validate().ToList();
        if (db.GetCoordinateGrids(grid.OwnerSchemaId).Any(g => string.Equals(g.Name, grid.Name, StringComparison.CurrentCultureIgnoreCase)))
            errors.Add("name_duplicate");
        if (errors.Count > 0)
            throw new CliException(CliExitCode.Usage, string.Join("; ", errors.Select(e => Loc.S("GridErr_" + e))));
        db.SaveCoordinateGrid(grid);
    }

    void WriteGrid(CliCall call, CoordinateGrid grid, string key)
    {
        if (call.Json) CliOutput.WriteJson(call.Out, grid);
        else call.Out.WriteLine(string.Format(Loc.S(key), grid.Name, grid.Axes.Count, grid.Levels.Count));
    }

    Task<int> ListGridsAsync(CliCall call)
    {
        using var session = call.OpenProject();
        var db = session.Context.Db;
        string? schemaRef = call.Parse.GetValue(_gridSchema);
        var grids = schemaRef is null ? db.GetAllCoordinateGrids() : db.GetCoordinateGrids(GridOwner(db, schemaRef));
        string Owner(CoordinateGrid g) => g.OwnerSchemaId is { } id
            ? db.FemSchemas.FirstOrDefault(s => s.Id == id)?.Tag ?? $"#{id}"
            : Loc.S("GridOwnerProject");

        if (call.Json)
            CliOutput.WriteJson(call.Out, grids.Select(g => new
            {
                g.Id, g.Name, g.OwnerSchemaId, Owner = Owner(g), g.X0, g.Y0, g.Z0, g.RotationDeg, g.Axes, g.Levels
            }));
        else
            CliOutput.WriteTable(call.Out,
                [Loc.S("CliColId"), Loc.S("CliColTag"), Loc.S("CliColGridOwner"), Loc.S("GridTabAxes"), Loc.S("GridTabLevels")],
                grids.Select(g => new[]
                {
                    g.Id.ToString(), g.Name, Owner(g),
                    g.Axes.Count == 0 ? Loc.S("CliNone") : string.Join(", ", g.Axes.Select(a => a.Name)),
                    g.Levels.Count == 0 ? Loc.S("CliNone") : string.Join("; ", g.Levels.Select(l => l.Name))
                }));
        return Task.FromResult(CliExitCode.Ok);
    }

    static List<double> GridSteps(string? text) =>
        GridBuilder.TryParseSteps(text, out var steps, out var bad)
            ? steps
            : throw new CliException(CliExitCode.Usage, string.Format(Loc.S("GridErr_steps"), bad));

    Task<int> AddGridAsync(CliCall call)
    {
        var x = GridSteps(call.Parse.GetValue(_gridXSteps));
        var y = GridSteps(call.Parse.GetValue(_gridYSteps));
        var grid = new CoordinateGrid { Name = call.Parse.GetValue(_gridName)!.Trim() };
        if (x.Count > 0 || y.Count > 0) grid.Axes = GridBuilder.Orthogonal(x, y);
        // Высоты через «;», запятая — десятичная.
        foreach (var token in (call.Parse.GetValue(_gridLevels) ?? "")
                     .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!double.TryParse(token.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var z)
                || !double.IsFinite(z))
                throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrGridLevel"), token));
            grid.Levels.Add(new(Guid.NewGuid(), GridNaming.Level(z), z));
        }
        grid.Levels = [.. grid.Levels.OrderBy(l => l.Z)];

        var code = Edit(call, session =>
        {
            var db = session.Context.Db;
            grid.OwnerSchemaId = GridOwner(db, call.Parse.GetValue(_gridSchema));
            SaveNewGrid(db, grid);
        });
        WriteGrid(call, grid, "CliGridSaved");
        return code;
    }

    Task<int> CopyGridAsync(CliCall call)
    {
        CoordinateGrid? written = null;
        var code = Edit(call, session =>
        {
            var db = session.Context.Db;
            int? from = GridOwner(db, call.Parse.GetValue(_gridSchema));
            int? to = GridOwner(db, call.Parse.GetValue(_gridToSchema));
            if (from == to) throw new CliException(CliExitCode.Usage, Loc.S("CliErrGridSameOwner"));
            var source = FindGrid(db, from, call.Parse.GetValue(_gridName)!);
            var mode = call.Parse.GetValue(_gridReplace) ? GridImportMode.Replace : GridImportMode.Skip;
            if (CoordinateGridImportService.Import(db, to, [source], _ => mode) == 0)
                throw new CliException(CliExitCode.Usage, Loc.S("GridErr_name_duplicate"));
            written = db.GetCoordinateGrids(to)
                .First(g => string.Equals(g.Name, source.Name, StringComparison.CurrentCultureIgnoreCase));
        });
        WriteGrid(call, written!, "CliGridSaved");
        return code;
    }

    Task<int> ImportGridDxfAsync(CliCall call)
    {
        string file = call.Parse.GetValue(_geometryFile)!;
        string path = Path.GetFullPath(file);
        if (!File.Exists(path)) throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrFileNotFound"), file));
        GridDxfDrawing drawing;
        try { drawing = DxfGridReader.Read(path); }
        catch (DxfFileException ex) { throw new CliException(CliExitCode.Usage, ex.Message); }

        double mpu = call.Parse.GetValue(_dxfUnits) switch
        {
            "mm" => 0.001,
            "cm" => 0.01,
            "m" => 1.0,
            _ => drawing.MetersPerUnit
                 ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrDxfUnits"), Path.GetFileName(path))),
        };
        HashSet<string> Layers(Option<string[]> option)
        {
            var layers = (call.Parse.GetValue(option) ?? []).ToHashSet(StringComparer.Ordinal);
            var missing = layers.Where(l => !drawing.Layers.Contains(l)).ToList();
            return missing.Count == 0
                ? layers
                : throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrGridLayer"),
                    string.Join(", ", missing), string.Join(", ", drawing.Layers)));
        }
        var options = new GridDxfOptions(Layers(_gridAxisLayers), Layers(_gridLabelLayers), Layers(_gridLevelLayers), mpu);
        if (options.AxisLayers.Count == 0 && options.LevelLayers.Count == 0)
            throw new CliException(CliExitCode.Usage, Loc.S("CliErrGridNoLayers"));

        var result = GridDxfAnalyzer.Analyze(drawing.Segments, drawing.Texts, options);
        var issues = result.Issues.ToList();
        if (result.Grid is not null && drawing.ArcsSkipped > 0 && options.AxisLayers.Count > 0)
            issues.Add(new("arcs_skipped", drawing.ArcsSkipped.ToString()));
        string text = string.Join(Environment.NewLine, issues.Select(i => string.Format(Loc.S("GridDxf_" + i.Code), i.Arg)));
        var grid = result.Grid ?? throw new CliException(CliExitCode.Usage, text);
        grid.Name = call.Parse.GetValue(_gridName)!.Trim();

        var code = Edit(call, session =>
        {
            var db = session.Context.Db;
            grid.OwnerSchemaId = GridOwner(db, call.Parse.GetValue(_gridSchema));
            SaveNewGrid(db, grid);
        });
        if (text.Length > 0) call.Err.WriteLine(text);
        WriteGrid(call, grid, "CliGridSaved");
        return code;
    }

    Task<int> DeleteGridAsync(CliCall call)
    {
        CoordinateGrid? grid = null;
        var code = Edit(call, session =>
        {
            var db = session.Context.Db;
            grid = FindGrid(db, GridOwner(db, call.Parse.GetValue(_gridSchema)), call.Parse.GetValue(_gridName)!);
            db.DeleteCoordinateGrid(grid);
        });
        WriteGrid(call, grid!, "CliGridDeleted");
        return code;
    }
}
