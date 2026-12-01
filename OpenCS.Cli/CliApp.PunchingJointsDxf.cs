using System.CommandLine;
using CScore;
using CScore.Grids;
using OpenCS.Services;
using OpenCS.Services.Cad;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Cli;

/// <summary>
/// <c>import punching-joints-dxf</c>: узлы продавливания из плана DXF — роли слоёв, сетка проекта или из того же DXF,
/// шаблон (плита, материалы, шаги), действие при существующем узле той же привязки, <c>--dry-run</c>.
/// </summary>
sealed partial class CliApp
{
    static Option<string[]> LayersOption(string name) => new(name) { AllowMultipleArgumentsPerToken = true };

    /// <summary>Число с точкой или запятой (не зависит от культуры системы).</summary>
    static Option<double?> NumberOption(string name) => new(name)
    {
        CustomParser = r =>
        {
            string t = r.Tokens.Count > 0 ? r.Tokens[0].Value.Replace(',', '.') : "";
            if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)) return v;
            r.AddError(string.Format(Loc.S("CliErrPjdNumber"), name, t));
            return null;
        },
    };

    readonly Option<string[]> _pjdColumns = LayersOption("--column-layers");
    readonly Option<string[]> _pjdWalls = LayersOption("--wall-layers");
    readonly Option<string[]> _pjdSlab = LayersOption("--slab-layers");
    readonly Option<string[]> _pjdHoles = LayersOption("--hole-layers");
    readonly Option<string[]> _pjdCapitals = LayersOption("--capital-layers");
    readonly Option<string[]> _pjdRebar = LayersOption("--rebar-layers");
    readonly Option<string?> _pjdGridName = new("--grid-name");
    readonly Option<string?> _pjdTemplate = new("--template");
    readonly Option<double?> _pjdH = NumberOption("--h");
    readonly Option<double?> _pjdAx = NumberOption("--ax");
    readonly Option<double?> _pjdAy = NumberOption("--ay");
    readonly Option<double?> _pjdMu = NumberOption("--mu");
    readonly Option<double?> _pjdHc = NumberOption("--hc");
    readonly Option<double?> _pjdDiameter = NumberOption("--diameter");
    readonly Option<double?> _pjdSw = NumberOption("--sw");
    readonly Option<double?> _pjdSd = NumberOption("--sd");
    readonly Option<string?> _pjdConcrete = new("--concrete");
    readonly Option<string?> _pjdRebarMaterial = new("--rebar-material");
    readonly Option<string> _pjdOnConflict = new("--on-conflict") { DefaultValueFactory = _ => "replace" };
    readonly Option<bool> _pjdDryRun = new("--dry-run");
    readonly Option<bool> _pjdDeleteResults = new("--delete-results");
    readonly Option<bool> _pjdFarEnds = new("--far-ends");

    void DescribePunchingJointsDxfOptions()
    {
        _pjdColumns.Description = Loc.S("CliOptPjdColumns");
        _pjdWalls.Description = Loc.S("CliOptPjdWalls");
        _pjdSlab.Description = Loc.S("CliOptPjdSlab");
        _pjdHoles.Description = Loc.S("CliOptPjdHoles");
        _pjdCapitals.Description = Loc.S("CliOptPjdCapitals");
        _pjdRebar.Description = Loc.S("CliOptPjdRebar");
        _pjdGridName.Description = Loc.S("CliOptPjdGridName");
        _pjdTemplate.Description = Loc.S("CliOptPjdTemplate");
        _pjdH.Description = Loc.S("CliOptPjdH");
        _pjdAx.Description = Loc.S("CliOptPjdAx");
        _pjdAy.Description = Loc.S("CliOptPjdAy");
        _pjdMu.Description = Loc.S("CliOptPjdMu");
        _pjdHc.Description = Loc.S("CliOptPjdHc");
        _pjdDiameter.Description = Loc.S("CliOptPjdDiameter");
        _pjdSw.Description = Loc.S("CliOptPjdSw");
        _pjdSd.Description = Loc.S("CliOptPjdSd");
        _pjdConcrete.Description = Loc.S("CliOptPjdConcrete");
        _pjdRebarMaterial.Description = Loc.S("CliOptPjdRebarMaterial");
        _pjdOnConflict.Description = Loc.S("CliOptPjdOnConflict");
        _pjdDryRun.Description = Loc.S("CliOptPjdDryRun");
        _pjdDeleteResults.Description = Loc.S("CliOptPjdDeleteResults");
        _pjdFarEnds.Description = Loc.S("CliOptPjdFarEnds");
        _pjdOnConflict.AcceptOnlyFromAmong("replace", "copy", "skip");
    }

    Command ImportPunchingJointsDxfCommand() => EditCommand("punching-joints-dxf", "CliCmdImportPunchingJointsDxf", ImportPunchingJointsDxfAsync,
        _geometryFile, _pjdColumns, _pjdWalls, _pjdSlab, _pjdHoles, _pjdCapitals, _pjdRebar,
        _pjGrid, _gridAxisLayers, _gridLabelLayers, _gridLevelLayers, _pjdGridName, _pjLevel,
        _pjdTemplate, _pjdH, _pjdAx, _pjdAy, _pjdMu, _pjdHc, _pjdDiameter, _pjdSw, _pjdSd, _pjdConcrete, _pjdRebarMaterial,
        _dxfUnits, _pjdOnConflict, _pjdDryRun, _pjdDeleteResults, _pjdFarEnds);

    Task<int> ImportPunchingJointsDxfAsync(CliCall call)
    {
        string file = call.Parse.GetValue(_geometryFile)!;
        string path = Path.GetFullPath(file);
        if (!File.Exists(path)) throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrFileNotFound"), file));
        PunchingJointDxfSource source;
        try { source = PunchingJointDxfSource.Load(path); }
        catch (DxfFileException ex) { throw new CliException(CliExitCode.Usage, ex.Message); }

        double mpu = call.Parse.GetValue(_dxfUnits) switch
        {
            "mm" => 0.001,
            "cm" => 0.01,
            "m" => 1.0,
            _ => source.MetersPerUnit
                 ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrDxfUnits"), Path.GetFileName(path))),
        };

        var roles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Role(Option<string[]> option, string role)
        {
            foreach (var l in call.Parse.GetValue(option) ?? [])
            {
                if (!source.Layers.Contains(l, StringComparer.OrdinalIgnoreCase))
                    throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrGridLayer"), l, string.Join(", ", source.Layers)));
                roles[l] = role;
            }
        }
        Role(_pjdColumns, PunchingDxfRoles.Columns);
        Role(_pjdWalls, PunchingDxfRoles.Walls);
        Role(_pjdSlab, PunchingDxfRoles.Slab);
        Role(_pjdHoles, PunchingDxfRoles.Holes);
        Role(_pjdCapitals, PunchingDxfRoles.Capitals);
        Role(_pjdRebar, PunchingDxfRoles.Rebar);
        Role(_gridAxisLayers, PunchingDxfRoles.Axes);
        Role(_gridLabelLayers, PunchingDxfRoles.Labels);
        Role(_gridLevelLayers, PunchingDxfRoles.Levels);
        if (!roles.ContainsValue(PunchingDxfRoles.Columns) && !roles.ContainsValue(PunchingDxfRoles.Walls))
            throw new CliException(CliExitCode.Usage, Loc.S("CliErrPjdNoSupports"));

        bool dry = call.Parse.GetValue(_pjdDryRun);
        var conflict = call.Parse.GetValue(_pjdOnConflict) switch
        {
            "copy" => PunchingDxfConflict.Copy,
            "skip" => PunchingDxfConflict.Skip,
            _ => PunchingDxfConflict.Replace,
        };
        bool rebarChosen = roles.ContainsValue(PunchingDxfRoles.Rebar);
        PunchingDxfApplyResult? result = null;
        List<PunchingJointDxfRow> rows = [];
        CoordinateGrid? grid = null;
        List<string> notes = [];

        void Body(ProjectSession session)
        {
            var db = session.Context.Db;
            var template = Template(session, call.Parse);
            // Сетка: --grid id|имя|dxf|none; по умолчанию — из DXF при слоях осей, иначе единственная сетка проекта.
            string? gridSpec = call.Parse.GetValue(_pjGrid);
            var projectGrids = db.GetCoordinateGrids(null);
            bool fromDxf = gridSpec is "dxf" || gridSpec is null && PunchingDxfRoles.HasAxes(roles);
            bool saveGrid = false;
            IReadOnlyList<PunchingJointRefLoss>? loss = null;
            if (fromDxf)
            {
                string name = call.Parse.GetValue(_pjdGridName)?.Trim() is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(path);
                var (g, issues) = source.AnalyzeGrid(roles, mpu, name);
                string text = string.Join(Environment.NewLine, issues.Select(i => string.Format(Loc.S("GridDxf_" + i.Code), i.Arg)));
                if (g is null) throw new CliException(CliExitCode.Usage, text.Length > 0 ? text : Loc.S("CliErrGridNoLayers"));
                if (text.Length > 0) notes.Add(text);
                grid = PunchingJointDxfImport.PrepareDxfGrid(db, g);
                saveGrid = true;
                if (grid.Id > 0)
                {
                    loss = PunchingJointService.GridRefLoss(db, projectGrids.First(x => x.Id == grid.Id), grid);
                    if (loss.Count > 0) notes.Add(Loc.S("CliPjdGridLoss") + Environment.NewLine + PunchingJointService.DescribeLoss(db, loss));
                }
            }
            else if (gridSpec is "none") grid = null;
            else if (gridSpec is not null) grid = FindGrid(db, null, gridSpec);
            else if (projectGrids.Count == 1) grid = projectGrids[0];

            Guid? levelId = null;
            if (call.Parse.GetValue(_pjLevel) is { } levelName)
            {
                if (grid is null) throw new CliException(CliExitCode.Usage, Loc.S("CliErrPjdLevelNoGrid"));
                levelId = grid.Levels.FirstOrDefault(l => string.Equals(l.Name.Trim(), levelName.Trim(), StringComparison.Ordinal))?.Id
                    ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrPjLevel"), levelName, grid.Name,
                        string.Join(", ", grid.Levels.Select(l => l.Name))));
            }
            else if (grid is { Levels.Count: 1 }) levelId = grid.Levels[0].Id;

            var plan = source.AnalyzePlan(roles, mpu, template, grid);
            notes.AddRange(plan.Warnings.Select(w => w.Text));
            rows = PunchingJointDxfImport.Rows(db, plan, template, grid, levelId);
            bool far = call.Parse.GetValue(_pjdFarEnds);
            foreach (var r in rows)
            {
                if (far) r.Include = true;
                r.Action = conflict;
            }
            if (dry) return;
            result = PunchingJointDxfImport.Apply(db, rows, grid, saveGrid, loss, rebarChosen, call.Parse.GetValue(_pjdDeleteResults));
        }

        Task<int> code;
        if (dry)
        {
            using var session = call.OpenProject();
            Body(session);
            code = Task.FromResult(CliExitCode.Ok);
        }
        else code = Edit(call, Body);

        foreach (var n in notes) call.Err.WriteLine(n);
        WriteDxfRows(call, rows, grid, result);
        return code;
    }

    /// <summary>Шаблон: <c>--template</c> или умолчания, затем ключи; бетон обязателен (единственный бетон проекта — по умолчанию).</summary>
    PunchingJointDxfTemplate Template(ProjectSession session, ParseResult p)
    {
        var db = session.Context.Db;
        var t = p.GetValue(_pjdTemplate) is { } spec
            ? PunchingJointDxfTemplate.From(FindPunchingJoint(db, spec).Geometry)
            : new PunchingJointDxfTemplate();
        var slab = t.Slab with
        {
            H = p.GetValue(_pjdH) ?? t.Slab.H,
            Ax = p.GetValue(_pjdAx) ?? t.Slab.Ax,
            Ay = p.GetValue(_pjdAy) ?? t.Slab.Ay,
        };
        var materials = session.Context.Materials;
        if (p.GetValue(_pjdConcrete) is { } c)
            slab = slab with { ConcreteMaterialId = CliRefs.Resolve(materials, c, m => m.Id, m => m.Tag, "CliKindMaterial", prefix: true).Id };
        else if (slab.ConcreteMaterialId == 0)
        {
            var concretes = materials.Where(m => m.Type == MatType.Concrete).ToList();
            slab = concretes.Count == 1 ? slab with { ConcreteMaterialId = concretes[0].Id }
                : throw new CliException(CliExitCode.Usage, Loc.S("CliErrPjdConcrete"));
        }
        int rebarMat = p.GetValue(_pjdRebarMaterial) is { } rm
            ? CliRefs.Resolve(materials, rm, m => m.Id, m => m.Tag, "CliKindMaterial", prefix: true).Id : t.RebarMaterialId;
        return t with
        {
            Slab = slab,
            Mu = p.GetValue(_pjdMu) ?? t.Mu,
            Hc = p.GetValue(_pjdHc) ?? t.Hc,
            RebarMaterialId = rebarMat,
            RebarDiameter = p.GetValue(_pjdDiameter) ?? t.RebarDiameter,
            Step = p.GetValue(_pjdSw) ?? t.Step,
            RowStep = p.GetValue(_pjdSd) ?? t.RowStep,
        };
    }

    void WriteDxfRows(CliCall call, List<PunchingJointDxfRow> rows, CoordinateGrid? grid, PunchingDxfApplyResult? result)
    {
        var items = rows.Select(r => new
        {
            Title = PunchingJointDxfText.Title(r, grid),
            Kind = PunchingJointDxfText.Kind(r),
            RotationDeg = Math.Round(r.Joint.RotationDeg, 6),
            Edges = PunchingJointDxfText.Edges(r),
            Holes = r.Joint.Geometry.Holes.Count,
            Capital = PunchingJointDxfText.Capital(r),
            Rebar = PunchingJointDxfText.Rebar(r),
            Existing = r.Existing?.Id,
            r.Include,
            Warnings = r.Warnings.Select(w => w.Text).ToList(),
        }).ToList();
        if (call.Json)
        {
            if (result is null) CliOutput.WriteJson(call.Out, items);
            else CliOutput.WriteJson(call.Out, new
            {
                result.Created, result.Replaced, result.Skipped, result.ResultsDeleted,
                Joints = result.Saved.Select(j => new { j.Id, Title = PunchingJointLabel.Display(j, grid), j.RotationDeg }),
            });
            return;
        }
        CliOutput.WriteTable(call.Out,
            [Loc.S("PjDxf_ColPosition"), Loc.S("PjDxf_ColKind"), Loc.S("PjDxf_ColRotation"), Loc.S("PjDxf_ColEdges"),
             Loc.S("PjDxf_ColHoles"), Loc.S("PjDxf_ColCapital"), Loc.S("PjDxf_ColRebar"), Loc.S("PjDxf_ColExisting"), Loc.S("PjDxf_ColImport")],
            items.Select(i => new[]
            {
                i.Title, i.Kind, PunchingJointDxfText.Rotation(rows[items.IndexOf(i)]), i.Edges, i.Holes == 0 ? "" : i.Holes.ToString(),
                i.Capital, i.Rebar, i.Existing is { } e ? "#" + e : "", i.Include ? Loc.S("PjDxf_Yes") : "",
            }));
        if (result is not null)
            call.Out.WriteLine(string.Format(Loc.S("PjDxf_Done"), result.Created, result.Replaced, result.Skipped, result.ResultsDeleted));
    }
}
