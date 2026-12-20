using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Interpolation;
using CSground.Loads;
using CSground.Geometry;
using netDxf;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

public static class GroundCalculationService
{
    public static string Snapshot(GroundSiteBundle b, Sp22Options options)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            b.Site.Id,
            b.Site.InterpStrategy,
            b.Site.IdwPower,
            b.Site.S3Dz,
            b.Iges,
            b.Bores,
            b.Structures,
            b.PlanningByStructure,
            b.FoundationsByStructure,
            b.LoadsByFoundation,
            b.PilesByFoundation
        });
        return JsonSerializer.Serialize(new
        {
            Version = 2,
            options,
            Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))
        });
    }

    public static (GroundCalcResult Result, GroundReport Report) Calculate(GroundSiteBundle b, int target,
        GroundCalcKind kind, Sp22Options options)
    {
        if (options.Method == 3) throw new GroundInputException("GroundCalcCross");
        var f = b.AllFoundations.SingleOrDefault(t => t.Id == target)
            ?? throw new GroundInputException("GroundErrFoundationNotFound");
        var st = b.Structures.Single(t => t.Id == f.StructureId);
        var site = b.Site;
        var mapped = BoreholeMapper.Map(b.Bores, b.Iges);
        bool coupled = kind == GroundCalcKind.Pasternak;
        var field = GroundLoadFieldService.BuildSiteField(b);
        if (options.ReactionsFrom is int source)
        {
            var saved = b.CalcResults.SingleOrDefault(r => r.Id == source && r.CalcKind == GroundCalcKind.Pasternak && r.TargetId == target);
            if (saved == null || kind is not (GroundCalcKind.Sp22Settlement or GroundCalcKind.SubgradeField))
                throw new GroundInputException("GroundCalcReactionSource");
            var data = JsonSerializer.Deserialize<GroundReport>(saved.ResultJson);
            if (data?.Coupled == null || Snapshot(b, data.Options) != saved.InputSnapshotJson)
                throw new GroundInputException("GroundCalcStale");
            field = ReplaceReactions(field, f, data.Coupled);
        }
        bool fromLayers = !coupled || options.Pasternak is not { C1: not null } and not { C2: not null } ||
            field.AllPatches.Any(p => p.FoundationId != target && Math.Abs(p.BaseElevationZ - (f.Fl ?? 0)) >= 1e-5);
        if (fromLayers && (mapped.Count == 0 || mapped.Any(m => m.Layers.Count == 0))) throw new GroundInputException("GroundCalcDepth");
        VirtualBorehole Column(double x, double y) => site.InterpStrategy == GroundInterpStrategy.S3
            ? InterpolateS3.Evaluate(mapped, x, y, site.IdwPower, site.S3Dz)
            : InterpolateS2.Evaluate(mapped, x, y, site.IdwPower);
        if (coupled) options = options with { Method = 2, Pasternak = options.Pasternak ?? new() };
        var profile = fromLayers ? ShallowCalculation.Run(coupled ? GroundCalcKind.SubgradeField : kind,
            f, st, field, b.Iges, Column, b.PlanningByStructure[st.Id], options) : null;
        var report = coupled ? PasternakAnalysis.Run(f, field, options, profile, Column) : profile!;
        if (options.ReactionsFrom != null) report = report with { Warnings = [.. report.Warnings, "GroundCalcReactionInfo"] };
        return (new GroundCalcResult
        {
            SiteId = site.Id,
            TargetId = f.Id,
            CalcKind = kind,
            Name = $"{f.Name} · {Loc.S(Key(kind))}",
            InputSnapshotJson = Snapshot(b, options),
            ResultJson = JsonSerializer.Serialize(report)
        }, report);
    }

    /// <summary>Заменяет исходную нагрузку расчётными реакциями плиты. Узловые давления
    /// переносятся линейно внутри треугольника, интеграл равен сумме узловых реакций.</summary>
    public static SiteLoadField ReplaceReactions(SiteLoadField site, GroundFoundation f, PasternakReport result)
    {
        var original = site.Foundations.Single(t => t.FoundationId == f.Id);
        if (result.Nodes.Any(n => n.ContactKpa < 0)) throw new GroundInputException("GroundCalcReactionTension");
        var patches = new List<ContactPressurePatch>();
        foreach (var cell in result.Cells.Where(c => c.Plate))
        {
            var a = result.Nodes[cell.A]; var b = result.Nodes[cell.B]; var c = result.Nodes[cell.C];
            double qa = a.ContactKpa!.Value, qb = b.ContactKpa!.Value, qc = c.ContactKpa!.Value;
            double dx = b.X - a.X, dy = b.Y - a.Y, ex = c.X - a.X, ey = c.Y - a.Y, det = dx * ey - dy * ex;
            double avg = (qa + qb + qc) / 3, area = Math.Abs(det) / 2;
            patches.Add(new(f.Id, f.StructureId, f.Name, f.Kind, patches.Count + 1,
                [new(a.X, a.Y), new(b.X, b.Y), new(c.X, c.Y)], [], f.Fl!.Value,
                (a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, area, avg, Math.Min(qa, Math.Min(qb, qc)), Math.Max(qa, Math.Max(qb, qc)),
                ((qb - qa) * ey - (qc - qa) * dy) / det, ((qc - qa) * dx - (qb - qa) * ex) / det, area * avg, false));
        }
        var summary = LoadFieldSummary.FromPatches(patches, original.Summary.FootprintArea);
        if (Math.Abs(summary.TotalForceN - result.ContactKn) > 1e-4 * Math.Max(1, result.ContactKn))
            throw new GroundInputException("GroundCalcTransfer");
        double Resultant(Func<PasternakNode, double> coordinate) => result.Nodes
            .Sum(n => coordinate(n) * n.Area * n.ContactKpa.GetValueOrDefault()) / result.ContactKn;
        var revised = original with
        {
            Patches = patches,
            SourceKind = LoadFieldSourceKind.FemReactions,
            Summary = summary with { ResultantX = Resultant(n => n.X), ResultantY = Resultant(n => n.Y) }
        };
        var all = site.AllPatches.Where(p => p.FoundationId != f.Id).Concat(patches).ToArray();
        return site with
        {
            AllPatches = all,
            Foundations = site.Foundations.Select(t => t.FoundationId == f.Id ? revised : t).ToArray(),
            Summary = LoadFieldSummary.FromPatches(all, site.Summary.FootprintArea)
        };
    }

    public static string Key(GroundCalcKind kind) => kind switch
    {
        GroundCalcKind.Sp22RP => "GroundCalcR",
        GroundCalcKind.Sp22Settlement => "GroundCalcS",
        GroundCalcKind.SubgradeField => "GroundCalcField",
        GroundCalcKind.Pasternak => "GroundCalcPasternak",
        _ => throw new GroundInputException("GroundCalcGeometry")
    };

    public static string Summary(GroundReport r)
    {
        if (r.Coupled is { } c)
        {
            string title = Loc.S(r.Options.Pasternak?.PlateEMPa == null ? "GroundCalcRigid" : "GroundCalcFlexible");
            string line = string.Format(Loc.S("GroundCalcPResult"), title, c.MeanWmm, c.TiltX, c.TiltY,
                c.AppliedKn, c.InsideKn, c.OutsideKn, c.ContactKn, c.Balance, c.PaddingM, c.DomainChange, c.Nodes.Length, c.Cells.Length);
            return string.Join(Environment.NewLine, new[] { line }.Concat(r.Warnings.Select(k => Loc.S(k))));
        }
        string Status(bool ok) => Loc.S(ok ? "GroundCalcPass" : "GroundCalcFail");
        string result = r.Resistance is { } a
            ? string.Format(Loc.S("GroundCalcRSummary"), a.R, a.P, Status(a.MeanOk), a.Edge, Status(a.EdgeOk),
                a.Max, Status(a.CornerOk), a.Min, Status(a.FullContact), a.Gamma1, a.Gamma2, a.K, a.Kz, a.D1, a.Db,
                a.GammaBelow, a.GammaAbove, a.Phi, a.Cohesion, a.Mg, a.Mq, a.Mc)
            : string.Format(Loc.S("GroundCalcSSummary"), r.Smm, r.Hc, r.TiltX, r.TiltY, r.Options.EeRatio, r.Options.PitMargin);
        if (r.Points.Length > 0) result += Environment.NewLine + string.Format(Loc.S("GroundCalcRange"), r.Options.Method, r.Points.Length,
            r.Points.Min(p => p.C1), r.Points.Max(p => p.C1), r.Points.Min(p => p.C2), r.Points.Max(p => p.C2));
        return string.Join(Environment.NewLine, new[] { result }.Concat(r.Warnings.Select(k => Loc.S(k))));
    }

    public static void Export(GroundReport r, string path, bool layers)
    {
        if (Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase))
        {
            var doc = new DxfDocument();
            void Point(string name, double x, double y, double z) => doc.Entities.Add(
                new netDxf.Entities.Point(x, y, z) { Layer = new netDxf.Tables.Layer(name) });
            if (r.Coupled is { } field)
                foreach (var t in field.Nodes)
                {
                    Point("W_mm", t.X, t.Y, t.Wmm);
                    if (t.ContactKpa is double q) Point("Contact_kPa", t.X, t.Y, q);
                }
            else if (layers)
                foreach (var t in r.Layers) { Point("SigmaG", t.SigmaG, -t.Z, 0); Point("SigmaP", t.SigmaP, -t.Z, 0); }
            else foreach (var t in r.Points)
            {
                Point("Q", t.X, t.Y, t.Q); Point("S_mm", t.X, t.Y, t.Smm); Point("Hc", t.X, t.Y, t.Hc);
                Point("C1", t.X, t.Y, t.C1); Point("C2", t.X, t.Y, t.C2);
            }
            if (!doc.Save(path)) throw new IOException(Loc.S("GroundCalcExportError"));
            return;
        }
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        void Write<T>(IEnumerable<T> rows)
        {
            var props = typeof(T).GetProperties();
            writer.WriteLine(string.Join(";", props.Select(p => p.Name)));
            foreach (var row in rows)
                writer.WriteLine(string.Join(";", props.Select(p => Convert.ToString(p.GetValue(row), CultureInfo.InvariantCulture))));
        }
        if (r.Coupled is { } mesh) Write(mesh.Nodes);
        else if (r.Resistance is { } resistance) Write(new[] { resistance });
        else if (layers) Write(r.Layers);
        else Write(r.Points);
    }
}
