using System.CommandLine;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Loads;
using OpenCS.Services;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Cli;

/// <summary>
/// Команды подсистемы «Грунт»: <c>ground list</c>, <c>ground import-sld</c>, <c>ground export-sld</c>,
/// <c>ground import-csv</c>, <c>ground import-dxf</c>, <c>ground export-csv</c>, <c>ground interpolate</c>.
/// </summary>
sealed partial class CliApp
{
    readonly Argument<string> _groundFile = new("file");
    readonly Option<string?> _groundSite = new("--site");
    readonly Option<string?> _groundSiteName = new("--site-name");
    readonly Option<string> _groundKind = new("--kind") { Required = true };
    readonly Option<string?> _groundOutFile = new("--out");
    readonly Option<double?> _groundX = new("--x");
    readonly Option<double?> _groundY = new("--y");
    readonly Option<bool> _groundAllFoundations = new("--all-foundations");
    readonly Option<int?> _groundTarget = new("--target");
    readonly Option<int?> _groundStructure = new("--structure");
    readonly Option<int?> _groundFoundation = new("--foundation");
    readonly Option<string?> _groundLayer = new("--layer");
    readonly Option<int?> _groundMethod = new("--method");
    readonly Option<double?> _pitMargin = new("--pit-margin");
    readonly Option<double?> _eeRatio = new("--ee-ratio");
    readonly Option<bool> _tabStrength = new("--tabulated-strength");
    readonly Option<int?> _fieldGrid = new("--grid");
    readonly Option<string?> _bedC1 = new("--c1");
    readonly Option<string?> _bedC2 = new("--c2");
    readonly Option<string?> _plateModulus = new("--plate-e");
    readonly Option<string?> _plateHeight = new("--plate-h");
    readonly Option<string?> _platePoisson = new("--plate-nu");
    readonly Option<string?> _soilPadding = new("--padding");
    readonly Option<int?> _soilReactions = new("--reactions-from");
    readonly Option<bool> _noLiftOff = new("--no-lift-off");
    readonly Option<bool> _iterate = new("--iterate");
    readonly Option<bool> _coupledSite = new("--coupled-site");
    readonly Option<int?> _bedMode = new("--bed-mode");
    readonly Option<int?> _maxIter = new("--max-iter");
    readonly Option<string?> _tol = new("--tol");
    readonly Option<string?> _relax = new("--relax");
    readonly Option<string?> _settlementModel = new("--settlement-model");
    readonly Option<string?> _bedFormula = new("--bed-formula");

    void DescribeGroundOptions()
    {
        _groundFile.Description = Loc.S("CliArgGroundFile");
        _groundSite.Description = Loc.S("CliOptGroundSite");
        _groundSiteName.Description = Loc.S("CliOptGroundSiteName");
        _groundKind.Description = Loc.S("CliOptGroundKind");
        _groundOutFile.Description = Loc.S("CliOptGroundOutFile");
        _groundX.Description = Loc.S("CliOptGroundX");
        _groundY.Description = Loc.S("CliOptGroundY");
        _groundAllFoundations.Description = Loc.S("CliOptGroundAllFoundations");
        _groundTarget.Description = Loc.S("CliOptGroundTarget");
        _groundStructure.Description = Loc.S("CliOptGroundStructure");
        _groundFoundation.Description = Loc.S("CliOptGroundFoundation");
        _groundLayer.Description = Loc.S("CliOptGroundLayer");
    }

    Command BuildGroundCommand()
    {
        var list = new Command("list", Loc.S("CliCmdGroundList")) { _project, _groundSite };
        list.SetAction((p, ct) => Handle(p, ct, GroundListAsync));

        var importSld = EditCommand("import-sld", "CliCmdGroundImportSld", GroundImportSldAsync, _groundFile, _groundSiteName);

        var exportSld = new Command("export-sld", Loc.S("CliCmdGroundExportSld")) { _project, _groundSite, _groundOutFile };
        exportSld.SetAction((p, ct) => Handle(p, ct, GroundExportSldAsync));

        var importCsv = EditCommand("import-csv", "CliCmdGroundImportCsv", GroundImportCsvAsync, _groundSite, _groundKind, _groundFile);

        var importDxf = EditCommand("import-dxf", "CliCmdGroundImportDxf", GroundImportDxfAsync, _groundSite, _groundLayer, _groundFile);

        var exportCsv = new Command("export-csv", Loc.S("CliCmdGroundExportCsv"))
        {
            _project, _groundSite, _groundKind, _groundTarget, _groundX, _groundY, _groundOutFile
        };
        exportCsv.SetAction((p, ct) => Handle(p, ct, GroundExportCsvAsync));

        var interp = new Command("interpolate", Loc.S("CliCmdGroundInterpolate"))
        {
            _project, _groundSite, _groundX, _groundY, _groundAllFoundations
        };
        interp.SetAction((p, ct) => Handle(p, ct, GroundInterpolateAsync));

        var loadField = new Command("load-field", Loc.S("CliCmdGroundLoadField"))
        {
            _project, _groundSite, _groundStructure, _groundFoundation
        };
        loadField.SetAction((p, ct) => Handle(p, ct, GroundLoadFieldAsync));

        var calc = EditCommand("calc","GroundCalcRun",GroundCalcAsync,_groundSite,_groundKind,_groundTarget,
            _groundAllFoundations,_groundMethod,_pitMargin,_eeRatio,_tabStrength,_fieldGrid,
            _bedC1,_bedC2,_plateModulus,_plateHeight,_platePoisson,_soilPadding,_soilReactions,
            _noLiftOff,_iterate,_coupledSite,_bedMode,_maxIter,_tol,_relax,_settlementModel,_bedFormula);
        return new Command("ground", Loc.S("CliCmdGround"))
        {
            list, importSld, exportSld, importCsv, importDxf, exportCsv, interp, loadField, calc
        };
    }

    Task<int> GroundCalcAsync(CliCall call) => Edit(call, session =>
    {
        var p=call.Parse;
        var db=session.Context.Db;
        var target=p.GetValue(_groundTarget);
        var allFoundations=p.GetValue(_groundAllFoundations);
        var code=p.GetValue(_groundKind);
        var kind=GroundEnumCodes.ParseCalcKind(code);
        bool validKind = code == kind.ToDbCode() && kind is (GroundCalcKind.Sp22RP or GroundCalcKind.Sp22Settlement or GroundCalcKind.SubgradeField or GroundCalcKind.Pasternak);
        if(!validKind || (!allFoundations && target==null) || (allFoundations && kind != GroundCalcKind.Pasternak))
            throw new CliException(CliExitCode.Usage,Loc.S("GroundCalcUsage"));
        try
        {
            var smCode = (p.GetValue(_settlementModel) ?? "sp22").Trim().ToLowerInvariant();
            var settlementModel = smCode switch
            {
                "" or "sp22" => SettlementModel.Sp22,
                "fb" or "fedorovsky" or "fedorovsky_bezvolev" => SettlementModel.FedorovskyBezvolev,
                _ => throw new GroundInputException("GroundCalcGeometry")
            };
            var bfCode = (p.GetValue(_bedFormula) ?? "pasternak").Trim().ToLowerInvariant();
            var bedFormula = bfCode switch
            {
                "" or "pasternak" => CSground.Calculations.Subgrade.SubgradeFormula.Pasternak,
                "shashkin" => CSground.Calculations.Subgrade.SubgradeFormula.Shashkin,
                _ => throw new GroundInputException("GroundCalcGeometry")
            };
            double defaultEe = settlementModel == SettlementModel.FedorovskyBezvolev ? 8.33 : 5.0;
            var options=new Sp22Options(p.GetValue(_groundMethod)??1,p.GetValue(_tabStrength),
                p.GetValue(_eeRatio)??defaultEe,p.GetValue(_pitMargin)??0,p.GetValue(_fieldGrid)??11,
                ReactionsFrom:p.GetValue(_soilReactions),
                SettlementModel:settlementModel, BedFormula:bedFormula);
            double? Number(Option<string?> flag)
            {
                if(p.GetValue(flag) is not string value) return null;
                return double.TryParse(value.Replace(',','.'),System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,out var number) && double.IsFinite(number)
                    ? number : throw new GroundInputException("GroundCalcGeometry");
            }
            if(kind==GroundCalcKind.Pasternak)
            {
                int bedMode = p.GetValue(_bedMode) ?? 2;
                bool coupled = allFoundations || p.GetValue(_coupledSite);
                bool iterate = coupled || bedMode is 3 or 4 || p.GetValue(_iterate);
                options=options with
                {
                    Pasternak=new(
                        Number(_bedC1), Number(_bedC2), Number(_plateModulus),
                        Number(_platePoisson)??.2, Number(_plateHeight), Number(_soilPadding)??6,
                        AllowLiftOff: !p.GetValue(_noLiftOff),
                        IterateReactions: iterate,
                        CoupledNeighbors: coupled,
                        BedMode: bedMode,
                        MaxIterations: p.GetValue(_maxIter) ?? 15,
                        Tolerance: Number(_tol) ?? 1e-3,
                        Relaxation: Number(_relax) ?? 0.6)
                };
            }
            if(allFoundations)
            {
                var site = RequireGroundSite(db, p.GetValue(_groundSite));
                var items = GroundCalculationService.CalculateSitePasternak(GroundSiteBundle.Load(db, site.Id)!, options);
                foreach (var (res, _) in items) db.InsertGroundCalcResult(res);
                if (call.Json)
                    CliOutput.WriteJson(call.Out, items.Select(t => new { t.Result.Id, t.Result.TargetId, Kind = code, Report = t.Report }).ToArray());
                else
                    CliOutput.WriteTable(call.Out,
                        ["Id", "TargetId", "Name", "MeanW_mm", "LiftOff", "OuterIter", "Converged"],
                        items.Select(t => new[]
                        {
                            t.Result.Id.ToString(),
                            t.Result.TargetId.ToString(),
                            t.Result.Name,
                            $"{t.Report.Coupled!.MeanWmm:F3}",
                            $"{t.Report.Coupled.LiftOffRatio:P1}",
                            t.Report.Coupled.OuterIterations.ToString(),
                            t.Report.Coupled.Converged.ToString()
                        }));
                return;
            }
            var targetSite=p.GetValue(_groundSite) is string id ? RequireGroundSite(db,id) :
                db.GetGroundSites().FirstOrDefault(s=>db.GetGroundFoundationsBySite(s.Id).Any(f=>f.Id==target))
                ?? throw new CliException(CliExitCode.Usage,Loc.S("GroundErrFoundationNotFound"));
            var (result,report)=GroundCalculationService.Calculate(GroundSiteBundle.Load(db,targetSite.Id)!,target!.Value,kind,options);
            db.InsertGroundCalcResult(result);
            if(call.Json) CliOutput.WriteJson(call.Out,new {result.Id,result.TargetId,Kind=code,Report=report});
            else call.Out.WriteLine(GroundCalculationService.Summary(report));
        }
        catch(GroundInputException ex) { throw new CliException(CliExitCode.Usage,GroundCalculationService.FormatError(ex)); }
    });

    static GroundSite RequireGroundSite(DatabaseService db, string? siteRef)
    {
        var svc = new GroundProjectService(db);
        var site = svc.ResolveSite(siteRef);
        return site ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrGroundSiteNotFound"), siteRef ?? ""));
    }

    Task<int> GroundListAsync(CliCall call)
    {
        using var session = call.OpenProject();
        var db = session.Context.Db;
        var siteRef = call.Parse.GetValue(_groundSite);
        var sites = string.IsNullOrWhiteSpace(siteRef)
            ? db.GetGroundSites()
            : [RequireGroundSite(db, siteRef)];

        var rows = sites.Select(s =>
        {
            var bundle = GroundSiteBundle.Load(db, s.Id)!;
            return new
            {
                s.Id,
                s.Num,
                s.Name,
                Strategy = s.InterpStrategy.ToString(),
                IgeCount = bundle.Iges.Count,
                BoreCount = bundle.Bores.Count,
                SectionCount = bundle.Sections.Count,
                FoundationCount = bundle.AllFoundations.Count,
                CalcResultCount = bundle.CalcResults.Count
            };
        }).ToList();

        if (call.Json)
            CliOutput.WriteJson(call.Out, rows);
        else
            CliOutput.WriteTable(call.Out,
                [Loc.S("CliColId"), Loc.S("CliColGroundName"), Loc.S("CliColGroundStrategy"), Loc.S("CliColGroundIges"), Loc.S("CliColGroundBores"), Loc.S("CliColGroundFoundations"), Loc.S("CliColGroundSections")],
                rows.Select(r => new[] { r.Id.ToString(), r.Name, r.Strategy, r.IgeCount.ToString(), r.BoreCount.ToString(), r.FoundationCount.ToString(), r.SectionCount.ToString() }));

        return Task.FromResult(CliExitCode.Ok);
    }

    Task<int> GroundImportSldAsync(CliCall call) => Edit(call, session =>
    {
        var file = call.Parse.GetValue(_groundFile)!;
        var siteName = call.Parse.GetValue(_groundSiteName);
        var db = session.Context.Db;
        var mapped = GroundSldService.ReadAndMapSld(file, siteName);
        var site = new GroundSldService(db).SaveMappedSite(mapped);
        var bundle = GroundSiteBundle.Load(db, site.Id)!;
        var warnings = GroundSldService.FormatImportWarnings(mapped);
        var meshes = bundle.AllFoundations.Select(SldMesh.Read).Where(m => m is not null).Cast<SldMesh>().ToList();
        var calcElementCount = meshes.Sum(m => m.Elements.Length);
        var auxRecordCount = meshes.Sum(m => m.AuxiliaryRecords?.Length ?? 0);
        var totalForceKn = Math.Round(bundle.LoadsByFoundation.Values.SelectMany(x => x).Sum(l => l.N), 4);

        if (call.Json)
            CliOutput.WriteJson(call.Out, new
            {
                site.Id,
                site.Num,
                site.Name,
                IgeCount = bundle.Iges.Count,
                BoreCount = bundle.Bores.Count,
                FoundationCount = bundle.AllFoundations.Count,
                CalculationElementCount = calcElementCount,
                AuxiliaryRecordCount = auxRecordCount,
                TotalForceKn = totalForceKn,
                Warnings = warnings
            });
        else
        {
            call.Out.WriteLine(string.Format(Loc.S("CliGroundImportedSld"), site.Id, site.Name, bundle.Iges.Count, bundle.Bores.Count, bundle.AllFoundations.Count));
            foreach (var warning in warnings)
                call.Out.WriteLine(warning);
        }
    });

    Task<int> GroundExportSldAsync(CliCall call)
    {
        var outPath = call.Parse.GetValue(_groundOutFile);
        if (string.IsNullOrWhiteSpace(outPath))
            throw new CliException(CliExitCode.Usage, Loc.S("CliErrGroundOutRequired"));

        using var session = call.OpenProject();
        var db = session.Context.Db;
        var site = RequireGroundSite(db, call.Parse.GetValue(_groundSite));
        var sldSvc = new GroundSldService(db);
        var warning = sldSvc.BuildSldExportWarning(site.Id);
        sldSvc.ExportSld(site.Id, outPath);

        if (call.Json)
            CliOutput.WriteJson(call.Out, new { site.Id, site.Name, OutPath = Path.GetFullPath(outPath), Warnings = warning is null ? Array.Empty<string>() : new[] { warning } });
        else
        {
            call.Out.WriteLine(string.Format(Loc.S("CliGroundExportedSld"), site.Name, Path.GetFullPath(outPath)));
            if (warning is not null)
                call.Out.WriteLine(warning);
        }
        return Task.FromResult(CliExitCode.Ok);
    }

    Task<int> GroundImportCsvAsync(CliCall call) => Edit(call, session =>
    {
        var db = session.Context.Db;
        var site = RequireGroundSite(db, call.Parse.GetValue(_groundSite));
        var kind = call.Parse.GetValue(_groundKind)!;
        var file = call.Parse.GetValue(_groundFile)!;
        var count = new GroundCsvCodec(db).Import(site.Id, kind, file);

        if (call.Json)
            CliOutput.WriteJson(call.Out, new { site.Id, Kind = kind, ImportedCount = count });
        else
            call.Out.WriteLine(string.Format(Loc.S("CliGroundImportedRows"), kind, count));
    });

    Task<int> GroundImportDxfAsync(CliCall call) => Edit(call, session =>
    {
        var db = session.Context.Db;
        var site = RequireGroundSite(db, call.Parse.GetValue(_groundSite));
        var file = call.Parse.GetValue(_groundFile)!;
        var layer = call.Parse.GetValue(_groundLayer);
        var count = new GroundCadService(db).ImportBores(site.Id, file, new CadBoreImportOptions(LayerFilter: layer));

        if (call.Json)
            CliOutput.WriteJson(call.Out, new { site.Id, Kind = "bores_cad", ImportedCount = count });
        else
            call.Out.WriteLine(string.Format(Loc.S("CliGroundImportedRows"), "bores", count));
    });

    Task<int> GroundExportCsvAsync(CliCall call)
    {
        var outPath = call.Parse.GetValue(_groundOutFile);
        if (string.IsNullOrWhiteSpace(outPath))
            throw new CliException(CliExitCode.Usage, Loc.S("CliErrGroundOutRequired"));

        using var session = call.OpenProject();
        var db = session.Context.Db;
        var site = RequireGroundSite(db, call.Parse.GetValue(_groundSite));
        var kind = call.Parse.GetValue(_groundKind)!;
        var target = call.Parse.GetValue(_groundTarget);
        var x = call.Parse.GetValue(_groundX);
        var y = call.Parse.GetValue(_groundY);
        new GroundCsvCodec(db).Export(site.Id, kind, outPath, target, x, y);

        if (call.Json)
            CliOutput.WriteJson(call.Out, new { site.Id, Kind = kind, OutPath = Path.GetFullPath(outPath) });
        else
            call.Out.WriteLine(string.Format(Loc.S("CliGroundExportedCsv"), kind, Path.GetFullPath(outPath)));
        return Task.FromResult(CliExitCode.Ok);
    }

    Task<int> GroundInterpolateAsync(CliCall call)
    {
        using var session = call.OpenProject();
        var db = session.Context.Db;
        var site = RequireGroundSite(db, call.Parse.GetValue(_groundSite));
        var interp = new GroundInterpolationService(db);

        var all = call.Parse.GetValue(_groundAllFoundations);
        var x = call.Parse.GetValue(_groundX);
        var y = call.Parse.GetValue(_groundY);

        if (all)
        {
            var results = interp.InterpolateFoundations(site.Id);
            if (call.Json)
                CliOutput.WriteJson(call.Out, results);
            else
                CliOutput.WriteTable(call.Out,
                    ["Foundation", "X", "Y", "ZTop", "Layers"],
                    results.Select(r => new[] { r.FoundationName, $"{r.CentroidX:F2}", $"{r.CentroidY:F2}", $"{r.Borehole.ZTop:F2}", r.Borehole.Layers.Count.ToString() }));
            return Task.FromResult(CliExitCode.Ok);
        }

        if (x is double px && y is double py)
        {
            var vb = interp.InterpolatePoint(site.Id, px, py);
            if (call.Json)
                CliOutput.WriteJson(call.Out, vb);
            else
                CliOutput.WriteTable(call.Out,
                    ["IGE", "AbsTop", "AbsBot", "Thickness"],
                    vb.Layers.Select(l => new[] { l.Name, $"{l.AbsTop:F2}", $"{l.AbsBot:F2}", $"{l.Thickness:F2}" }));
            return Task.FromResult(CliExitCode.Ok);
        }

        throw new CliException(CliExitCode.Usage, Loc.S("CliErrGroundNeedPointOrAll"));
    }

    Task<int> GroundLoadFieldAsync(CliCall call)
    {
        using var session = call.OpenProject();
        var db = session.Context.Db;
        var site = RequireGroundSite(db, call.Parse.GetValue(_groundSite));
        var structureId = call.Parse.GetValue(_groundStructure);
        var foundationId = call.Parse.GetValue(_groundFoundation);

        var options = new SiteLoadFieldOptions
        {
            IncludedStructureIds = structureId.HasValue ? new HashSet<int> { structureId.Value } : null,
            IncludedFoundationIds = foundationId.HasValue ? new HashSet<int> { foundationId.Value } : null
        };

        var field = new GroundLoadFieldService(db).BuildSiteField(site.Id, options);
        var formattedDiagnostics = GroundLoadFieldService.FormatDiagnostics(field.Diagnostics);

        if (call.Json)
        {
            CliOutput.WriteJson(call.Out, new
            {
                field.SiteId,
                field.SiteName,
                field.Summary,
                Foundations = field.Foundations.Select(f => new
                {
                    f.FoundationId,
                    f.StructureId,
                    f.StructureName,
                    f.FoundationName,
                    Kind = f.Kind.ToString(),
                    f.ExcludedFromInteraction,
                    Source = f.SourceKind.ToString(),
                    SelectionMode = f.SelectionMode.ToString(),
                    f.SelectedLoadId,
                    f.SelectedLoadName,
                    f.Summary,
                    ConventionalPile = f.ConventionalPile is { } cp
                        ? new { cp.PileCount, cp.CharacteristicSpacingM, cp.CharacteristicSizeM, cp.MarginM, cp.TipElevationZ, cp.FootprintAreaM2 }
                        : null,
                    Diagnostics = GroundLoadFieldService.FormatDiagnostics(f.Diagnostics)
                }),
                Diagnostics = formattedDiagnostics
            });
        }
        else
        {
            CliOutput.WriteTable(call.Out,
                ["Structure", "Foundation", "Kind", "Source", "Patches", "Area_m2", "Z_m", "N_kN", "qAvg_kPa", "qMax_kPa"],
                field.Foundations.Select(f => new[]
                {
                    f.StructureName,
                    f.FoundationName,
                    f.Kind.ToString(),
                    GroundLoadFieldService.SourceDisplayName(f.SourceKind),
                    f.Summary.PatchCount.ToString(),
                    $"{f.Summary.ActiveArea:F2}",
                    f.Summary.BaseElevationZ.HasValue ? $"{f.Summary.BaseElevationZ.Value:F2}" : "-",
                    $"{f.Summary.TotalForceN:F2}",
                    $"{f.Summary.AvgPressureQ:F2}",
                    $"{f.Summary.MaxPressureQ:F2}"
                }));
            foreach (var msg in formattedDiagnostics)
                call.Out.WriteLine(msg);
        }

        return Task.FromResult(CliExitCode.Ok);
    }
}
