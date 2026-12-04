using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Cli;

/// <summary>Мастера схем: <c>wizard beam|frame|truss|plate</c> — схема по файлу параметров; <c>describe wizard</c> — поля и образец.</summary>
sealed partial class CliApp
{
    readonly Option<string> _wizardParams = new("--params") { Required = true };
    readonly Option<string?> _wizardTag = new("--tag");
    readonly Option<bool> _wizardRun = new("--run");
    readonly Argument<string?> _describeWizardKind = new("kind") { Arity = ArgumentArity.ZeroOrOne };
    readonly Option<string?> _wizardDxf = new("--dxf");
    readonly Option<string?> _wizardLayers = new("--layers");
    readonly Option<string?> _wizardDxfUnits = new("--units");
    readonly Option<bool> _wizardShift = new("--shift");

    /// <summary>Мастера: вид → тип параметров, ключ описания, образец.</summary>
    static readonly (string Kind, Type Type, string DescriptionKey, Func<object> Example)[] Wizards =
    [
        ("beam", typeof(BeamWizardParams), "CliDescribeWizardBeam", () => FemWizardDefaults.Beam()),
        ("frame", typeof(FrameWizardParams), "CliDescribeWizardFrame", () => FemWizardDefaults.Frame()),
        ("truss", typeof(TrussWizardParams), "CliDescribeWizardTruss", () => FemWizardDefaults.Truss()),
        ("plate", typeof(PlateWizardParams), "CliDescribeWizardPlate", () => FemWizardDefaults.Plate()),
    ];

    void DescribeWizardOptions()
    {
        _wizardParams.Description = Loc.S("CliOptWizardParams");
        _wizardTag.Description = Loc.S("CliOptWizardTag");
        _wizardRun.Description = Loc.S("CliOptWizardRun");
        _describeWizardKind.Description = Loc.S("CliArgDescribeWizardKind");
        _wizardDxf.Description = Loc.S("CliOptWizardDxf");
        _wizardLayers.Description = Loc.S("CliOptWizardLayers");
        _wizardDxfUnits.Description = Loc.S("CliOptDxfUnits");
        _wizardDxfUnits.AcceptOnlyFromAmong("mm", "cm", "m");
        _wizardShift.Description = Loc.S("CliOptWizardShift");
    }

    Command WizardCommand() => new("wizard", Loc.S("CliCmdWizard"))
    {
        EditCommand("beam", "CliCmdWizardBeam", c => WizardAsync<BeamWizardParams>(c,
            p => p.Section.Kind == FemWizardSectionKind.SteelCatalog, FemWizardAuthoring.CreateBeamAsync),
            _wizardParams, _wizardTag, _wizardRun),
        EditCommand("frame", "CliCmdWizardFrame", c => WizardAsync<FrameWizardParams>(c,
            p => p.Columns.Kind == FemWizardSectionKind.SteelCatalog || p.Beams.Kind == FemWizardSectionKind.SteelCatalog,
            FemWizardAuthoring.CreateFrameAsync),
            _wizardParams, _wizardTag, _wizardRun),
        EditCommand("truss", "CliCmdWizardTruss", c => WizardAsync<TrussWizardParams>(c,
            p => p.Chords.Kind == FemWizardSectionKind.SteelCatalog || p.Web.Kind == FemWizardSectionKind.SteelCatalog,
            FemWizardAuthoring.CreateTrussAsync),
            _wizardParams, _wizardTag, _wizardRun),
        EditCommand("plate", "CliCmdWizardPlate", c => WizardAsync<PlateWizardParams>(c, FemWizardAuthoring.NeedsSortament,
            FemWizardAuthoring.CreatePlateAsync, PlateFromDxf),
            _wizardParams, _wizardTag, _wizardRun, _wizardDxf, _wizardLayers, _wizardDxfUnits, _wizardShift),
    };

    /// <summary>
    /// <c>wizard plate --dxf</c>: контур из чертежа заменяет контур параметров (роли слоёв — <c>--layers</c> или по именам),
    /// замечания — в stderr; контура нет — Usage, проект не меняется.
    /// </summary>
    void PlateFromDxf(CliCall call, PlateWizardParams p)
    {
        string? path = call.Parse.GetValue(_wizardDxf);
        if (path == null) return;
        CScore.Import.Cad.CadSnapshot snap;
        double? fileMpu;
        try { (snap, fileMpu) = PlateWizardDxf.Read(path); }
        catch (OpenCS.Services.Cad.DxfFileException ex) { throw new CliException(CliExitCode.Usage, ex.Message); }
        double mpu = call.Parse.GetValue(_wizardDxfUnits) switch
        {
            "mm" => 0.001,
            "cm" => 0.01,
            "m" => 1.0,
            _ => fileMpu ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrDxfUnits"), Path.GetFileName(path))),
        };
        Dictionary<string, PlatePlanLayerRole> roles;
        if (call.Parse.GetValue(_wizardLayers) is { } text)
        {
            try { roles = PlateWizardDxf.ParseRoles(text); }
            catch (FormatException ex) { throw new CliException(CliExitCode.Usage, ex.Message); }
        }
        else
            roles = snap.Layers().Select(l => (l.Name, Role: PlatePlanFromCad.Guess(l.Name)))
                .Where(l => l.Role != PlatePlanLayerRole.None).ToDictionary(l => l.Name, l => l.Role, StringComparer.OrdinalIgnoreCase);
        var options = new PlatePlanCadOptions(roles, mpu, call.Parse.GetValue(_wizardShift));
        var r = PlateWizardDxf.Apply(p, snap, options, out var messages);
        foreach (var m in messages) call.Err.WriteLine(m);
        if (r.Contour == null)
            throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrWizardDxfNoContour"), Path.GetFileName(path)));
        p.Source = PlateWizardDxf.Source(Path.GetFullPath(path), options, r);
        if (r.ShiftX != 0 || r.ShiftY != 0)
            call.Err.WriteLine(string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc.S("CliWizardDxfShift"), r.ShiftX, r.ShiftY));
    }

    /// <summary>Создание схемы мастером: контекст проекта, параметры, имя, расчёт, сортамент, отмена.</summary>
    delegate Task<FemWizardResult> WizardCreate<in T>(IProjectContext ctx, T p, string? tag, bool withAnalysis,
        ISteelSortament? sortament, CancellationToken ct, string? catalogDirectory = null);

    Command DescribeWizardCommand()
    {
        var wizard = new Command("wizard", Loc.S("CliCmdDescribeWizard")) { _describeWizardKind };
        wizard.SetAction((p, ct) => Handle(p, ct, DescribeWizardAsync));
        return wizard;
    }

    /// <summary>
    /// <c>opencs wizard beam|frame|truss|plate</c> — как окно «Мастер схемы»: та же служба <see cref="FemWizardAuthoring"/>. Ошибки
    /// разбора и полей — Usage, проект не меняется; расчёт по <c>--run</c> не удался — Failed, схема остаётся.
    /// </summary>
    Task<int> WizardAsync<T>(CliCall call, Func<T, bool> needsSortament, WizardCreate<T> create,
        Action<CliCall, T>? prepare = null) where T : class
    {
        T p;
        try
        {
            p = FemWizardJson.Read<T>(File.ReadAllText(call.Parse.GetValue(_wizardParams)!));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliWizardParamsBroken"), e.Message));
        }
        prepare?.Invoke(call, p);
        string? tag = call.Parse.GetValue(_wizardTag);
        bool run = call.Parse.GetValue(_wizardRun);
        var sortament = needsSortament(p) ? OpenSortament() : null;

        return EditAsync(call, async session =>
        {
            var ctx = session.Context;
            var db = ctx.Db;
            var r = await create(ctx, p, tag, run, sortament, call.Token);
            if (!r.Ok)
                throw new CliException(CliExitCode.Usage, string.Join(Environment.NewLine, r.Errors.Select(e => $"{e.Path}: {e.Message}")));
            var schema = r.Schema!;
            string? status = null;
            if (r.Analysis is { } a) status = (await FemAnalysisExecutor.RunAndSaveAsync(ctx, a))?.Status ?? "not_run";
            int nodes = db.GetFemNodes(schema.Id).Count, members = db.GetFemMembers(schema.Id).Count;
            int cases = db.GetFemLoadCases(schema.Id).Count;
            int meshNodes = db.GetFemMeshNodes(schema.Id).Count, meshElements = db.GetFemMeshElements(schema.Id).Count;
            if (call.Json)
                CliOutput.WriteJson(call.Out, new
                {
                    Schema = schema.Tag, SchemaId = schema.Id, Nodes = nodes, Members = members, LoadCases = cases,
                    MeshNodes = meshNodes, MeshElements = meshElements, SectionsCreated = r.Created.Sections,
                    SectionsReused = r.Created.ReusedSections, MaterialsCreated = r.Created.Materials,
                    Analysis = r.Analysis?.Tag, Status = status,
                });
            else
            {
                call.Out.WriteLine(string.Format(Loc.S("CliWizardCreated"), schema.Tag, nodes, members, cases, meshNodes, meshElements));
                if (r.Analysis is { } an) call.Out.WriteLine(string.Format(Loc.S("CliWizardAnalysis"), an.Tag, cases, status));
            }
            return status is null || CompletedStatuses.Contains(status) ? CliExitCode.Ok : CliExitCode.Failed;
        });
    }

    /// <summary><c>opencs describe wizard [вид]</c>: список мастеров или поля параметров вида с умолчаниями и образец файла.</summary>
    Task<int> DescribeWizardAsync(CliCall call)
    {
        string? kind = call.Parse.GetValue(_describeWizardKind)?.Trim();
        if (string.IsNullOrEmpty(kind))
        {
            if (call.Json)
                CliOutput.WriteJson(call.Out, Wizards.Select(w => new { w.Kind, Description = Loc.S(w.DescriptionKey) }));
            else
                CliOutput.WriteTable(call.Out, [Loc.S("CliDescribeColKind"), Loc.S("CliDescribeColDescription")],
                    Wizards.Select(w => new[] { w.Kind, Loc.S(w.DescriptionKey) }));
            return Task.FromResult(CliExitCode.Ok);
        }
        var wz = Wizards.FirstOrDefault(w => w.Kind == kind);
        if (wz.Kind == null)
            throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrUnknownWizard"), kind,
                string.Join(", ", Wizards.Select(w => w.Kind))));
        var group = CalcTaskParamsCatalog.DescribeType(wz.Type, FemWizardJson.Options);
        string example = JsonSerializer.Serialize(wz.Example(), wz.Type, FemWizardJson.Options);
        if (call.Json)
        {
            CliOutput.WriteJson(call.Out, new { Kind = wz.Kind, Params = new[] { group }, Example = JsonNode.Parse(example) });
            return Task.FromResult(CliExitCode.Ok);
        }
        var o = call.Out;
        o.WriteLine(Loc.S(wz.DescriptionKey));
        o.WriteLine();
        var rows = new List<string[]>();
        Flatten(group.Fields, "", rows);
        CliOutput.WriteTable(o, [Loc.S("CliDescribeColParam"), Loc.S("CliDescribeColType"), Loc.S("CliDescribeColDefault"),
            Loc.S("CliDescribeColDescription")], rows);
        o.WriteLine();
        o.WriteLine(Loc.S("CliDescribeWizardExample"));
        o.WriteLine(example);
        o.WriteLine();
        o.WriteLine(Loc.S("CliDescribeWizardFooter"));
        return Task.FromResult(CliExitCode.Ok);
    }
}
