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
    /// <summary>Координаты контрольной вертикали и причина остановки проверки.</summary>
    public static string FormatContact(ContactIssue issue)
    {
        string gap = issue.Gap is double dz ? string.Format(Loc.S("GeoGapMm"), dz * 1000) + " " : "";
        return string.Format(Loc.S("GeoContactPoint"), issue.Point.X, issue.Point.Y, gap, Loc.S(issue.Key));
    }

    /// <summary>Формирует общее для интерфейса и CLI сообщение с группировкой одинаковых разрезов.</summary>
    public static string FormatError(GroundInputException error)
    {
        if (error.ContactError is { } issue) return FormatContact(issue);
        if (error.SoilIssues.Count == 0) return Loc.S(error.Issue.MessageKey);
        string Layer(SoilInputIssue i) => string.Format(Loc.S("GroundSoilInterval"),
            string.IsNullOrWhiteSpace(i.Layer) ? $"#{i.IgeId}" : i.Layer, i.Top, i.Bottom,
            string.Join(", ", i.Properties.Select(k => Loc.S("GroundSoilProp" + k))));
        var lines = new List<string>
        {
            string.Format(Loc.S("GroundSoilReview"), error.SoilIssues[0].Foundation)
        };
        var points = error.SoilIssues.GroupBy(i => i.Point);
        foreach (var group in points.GroupBy(p => string.Join(Environment.NewLine, p.Select(Layer))))
        {
            lines.Add(group.Key);
            // Центр и средняя точка сетки могут отличаться в последних разрядах координат.
            lines.Add(string.Join(" · ", group.Select(p =>
                string.Format(Loc.S("GroundSoilPoint"), p.Key.X, p.Key.Y)).Distinct()));
        }
        return string.Join(Environment.NewLine, lines);
    }

    public static string Snapshot(GroundSiteBundle b, Sp22Options options)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            b.Site.Id,
            b.Site.InterpStrategy,
            b.Site.IdwPower,
            b.Site.S3Dz,
            b.Site.UseTerrain,
            Natural = b.Site.UseTerrain ? b.NaturalSurvey?.Triangles : null,
            Design = b.Site.UseTerrain ? b.DesignSurvey?.Triangles : null,
            b.Iges,
            b.Bores,
            b.Structures,
            b.PlanningByStructure,
            b.FoundationsByStructure,
            b.LoadsByFoundation,
            b.PilesByFoundation
        });
        if (options.PitIds is { Length: > 0 } ids)
            data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Base = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)),
                Pits = b.Pits.Where(p => ids.Contains(p.Id)).OrderBy(p => p.Id)
                    .Select(p => new { p.Id, p.StructureId, p.Name, p.Bottom, p.Margin })
            });
        if (options.VariantId is Guid id)
        {
            var variant = b.Variants.SingleOrDefault(v => v.Id == id);
            var used = variant?.Works.Select(w => w.PitId).ToHashSet();
            data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Base = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)),
                Variant = variant, Pits = b.Pits.Where(p => used?.Contains(p.Id) == true).OrderBy(p => p.Id),
                Natural = b.NaturalSurvey?.Triangles, Design = b.DesignSurvey?.Triangles
            });
        }
        return JsonSerializer.Serialize(new
        {
            // Для контакта по усилиям сохраняется полная точность координат, давлений и равнодействующей.
            Version = 12,
            options,
            Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))
        });
    }

    /// <summary>Предварительная ведомость не требует нагрузок сооружения и не сохраняет результат.</summary>
    public static BackfillSchedule PreviewBackfill(GroundSiteBundle b, int target, Sp22Options options, CancellationToken token = default)
    {
        var f = b.AllFoundations.SingleOrDefault(x => x.Id == target)
            ?? throw new GroundInputException("GroundErrFoundationNotFound");
        var variant = b.Variants.SingleOrDefault(v => v.Id == options.VariantId)
            ?? throw new GroundInputException("GeoMissing");
        if (variant.Draft) throw new GroundInputException("GeoDraftBlocked");
        if (options.BackfillStep is not double step || !variant.Works.Any(w => w.Kind == GroundWorkKind.Backfill))
            throw new GroundInputException("GeoLoadInvalid");
        var floors = Floors(b, f, options) ?? [ShallowCalculation.UnloadingRectangle(f, options.PitMargin)];
        var (bores, settings) = b.Geology();
        if (bores.Count == 0 || bores.Any(m => m.Layers.Count == 0)) throw new GroundInputException("GroundCalcDepth");
        return b.Design(variant).Schedule(f, settings.Prepare(bores), floors, step, token);
    }

    /// <summary>При выходе любой сетки за разгрузку оставляем обе ведомости для диагностики.</summary>
    public static (BackfillSchedule Coarse, BackfillSchedule? Fine, double? CoarseMm, double? FineMm)
        CompareBackfill(GroundSiteBundle b, int target, Sp22Options options, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var coarse = PreviewBackfill(b, target, options, token);
        var refined = options with { BackfillStep = coarse.Step / 2 };
        BackfillSchedule fine;
        try { fine = PreviewBackfill(b, target, refined, token); }
        catch (GroundInputException ex) when (ex.Message == "GeoGrid") { return (coarse, null, null, null); }
        if (coarse.OutsideArea > 0 || fine.OutsideArea > 0) return (coarse, fine, null, null);

        const GroundCalcKind kind = GroundCalcKind.Sp22Settlement;
        if (options.Method == 3) throw new GroundInputException("GroundCalcCross");
        var f = b.AllFoundations.Single(t => t.Id == target);
        var field = ContactField(b, ResolveLoads(b, f, kind, options), options, kind);
        var (mapped, settings) = b.Geology();
        var column = b.Columns(options.VariantId, mapped, settings, [f]);
        var floors = Floors(b, f, options);
        double Settlement(Sp22Options opt, BackfillSchedule plan) =>
            ShallowCalculation.CenterSettlementMm(f, field, column, b.PlanningByStructure[f.StructureId],
                opt, floors, plan, token);
        return (coarse, fine, Settlement(options, coarse), Settlement(refined, fine));
    }

    public static string BackfillSummary(BackfillSchedule plan) =>
        string.Format(Loc.S("GeoAutoResult"), plan.Contact, plan.Step, plan.Area, plan.Volume, plan.Force,
            plan.Cells.Select(c => c.Pressure).DefaultIfEmpty().Max(), plan.OutsideArea);

    static Point2d[][]? Backfill(GroundSiteBundle b, Sp22Options options)
    {
        if (options.BackfillKpa is not > 0) return null;
        var variant = b.Variants.Single(v => v.Id == options.VariantId);
        return b.Design(variant).BackfillCells();
    }

    // Расчёт на контакте под подготовкой разрешён только при явном задании давления на этом уровне.
    internal static Dictionary<int, double> PreparationDepths(GeologyVariant variant)
    {
        var depths = new Dictionary<int, double>();
        foreach (var work in variant.Works.Where(w => w.Kind == GroundWorkKind.Preparation))
            if (work.FoundationId is not int id || work.Thickness is not double h ||
                !(h > 0 && double.IsFinite(h)) || !depths.TryAdd(id, h))
                throw new GroundInputException("GeoContactRequired");
        return depths;
    }

    internal static SiteLoadField ContactField(GroundSiteBundle b, SiteLoadField field, Sp22Options options, GroundCalcKind kind)
    {
        bool stress = kind is GroundCalcKind.Sp22Settlement or GroundCalcKind.SubgradeField;
        if (options.SideGamma is double gamma && (kind is not (GroundCalcKind.Sp22RP or GroundCalcKind.Sp22Settlement) || options.VariantId == null ||
                !(gamma > 0 && double.IsFinite(gamma))))
            throw new GroundInputException("GeoOverburden");
        if (options.BackfillStep.HasValue && (!stress || options.VariantId == null ||
            options.BackfillKpa.HasValue || options.UniformKpa is not (null or 0)))
            throw new GroundInputException("GeoDuplicate");
        bool omitBackfill = kind == GroundCalcKind.Pasternak && options.BackfillKpa == 0 && options.UniformKpa == null;
        if ((options.BackfillKpa.HasValue || options.UniformKpa.HasValue) && ((!stress && !omitBackfill) || options.VariantId == null))
            throw new GroundInputException("GeoLoadInvalid");
        if (options.Preparation != PreparationMaterial.Unspecified &&
            (!options.ContactAtPreparation || kind is not (GroundCalcKind.Sp22RP or GroundCalcKind.Sp22Settlement)))
            throw new GroundInputException("GeoContactRequired");
        if (options.VariantId == null && !options.ContactAtPreparation) return field;
        var variant = b.Variants.SingleOrDefault(v => v.Id == options.VariantId)
            ?? throw new GroundInputException("GeoMissing");
        if (variant.Draft) throw new GroundInputException("GeoDraftBlocked");
        bool backfill = variant.Works.Any(w => w.Kind == GroundWorkKind.Backfill);
        if (kind == GroundCalcKind.Sp22RP && backfill && options.SideGamma == null)
            throw new GroundInputException("GeoOverburden");
        if (stress && backfill != (options.BackfillKpa.HasValue || options.BackfillStep.HasValue))
            throw new GroundInputException("GeoLoadInvalid");
        if (kind == GroundCalcKind.Pasternak && backfill != omitBackfill)
            throw new GroundInputException("GeoBackfillBed");
        if (kind == GroundCalcKind.Pasternak && (options.Pasternak?.C1 != null || options.Pasternak?.C2 != null))
            throw new GroundInputException("GeoManual");
        var offsets = PreparationDepths(variant);
        if (offsets.Count == 0 && !options.ContactAtPreparation) return field;
        if (offsets.Count == 0 || !options.ContactAtPreparation ||
            kind is not (GroundCalcKind.Sp22RP or GroundCalcKind.Sp22Settlement or GroundCalcKind.SubgradeField) ||
            options.ReactionsFrom.HasValue)
            throw new GroundInputException("GeoContactRequired");
        ContactPressurePatch Shift(ContactPressurePatch patch) =>
            patch with { BaseElevationZ = patch.BaseElevationZ - offsets.GetValueOrDefault(patch.FoundationId) };
        var all = field.AllPatches.Select(Shift).ToArray();
        return field with
        {
            AllPatches = all,
            Summary = LoadFieldSummary.FromPatches(all, field.Summary.FootprintArea),
            Foundations = field.Foundations.Select(f => f with
            {
                Patches = f.Patches.Select(Shift).ToArray(),
                Summary = f.Summary with { BaseElevationZ = f.Summary.BaseElevationZ - offsets.GetValueOrDefault(f.FoundationId) }
            }).ToArray()
        };
    }

    internal static CSgeometry.Vec2d[][]? Floors(GroundSiteBundle b, GroundFoundation f, Sp22Options options)
    {
        if (options.PitIds is not { Length: > 0 } ids) return null;
        var pits = new List<Earthworks.Excavation>();
        foreach (int id in ids.Distinct().Order())
        {
            var pit = b.Pits.SingleOrDefault(p => p.Id == id);
            if (pit == null || !b.PlanningByStructure.TryGetValue(pit.StructureId, out var vertices))
                throw new GroundInputException("GroundPitInvalid");
            var variant = b.Variants.FirstOrDefault(v => v.Id == options.VariantId);
            var margins = variant?.Works.Where(w => w.PitId == id && w.Kind == GroundWorkKind.Excavation)
                .Select(w => w.Margin).ToArray();
            double pad = variant?.Works.FirstOrDefault(w => w.FoundationId == f.Id &&
                w.Kind == GroundWorkKind.Preparation)?.Thickness ?? 0;
            if (f.Fl is not double fl || (margins is { Length: > 0 }
                ? pit.Bottom > fl - pad + 1e-6 : Math.Abs(pit.Bottom - (fl - pad)) > 1e-6))
                throw new GroundInputException("GroundPitLevel");
            var boundary = StructureVertex.Boundary(StructureVertex.Combine(vertices))
                ?? throw new GroundInputException("GroundPitInvalid");
            pits.Add(new(boundary, fl - pad, pit.Margin + (margins?.DefaultIfEmpty().Max() ?? 0)));
        }
        try { return Earthworks.FloorUnion(pits); }
        catch (ArgumentException) { throw new GroundInputException("GroundPitInvalid"); }
    }

    public static (GroundCalcResult Result, GroundReport Report) Calculate(GroundSiteBundle b, int target,
        GroundCalcKind kind, Sp22Options options)
    {
        if (options.PitIds is { Length: > 0 } &&
            kind is not (GroundCalcKind.Sp22Settlement or GroundCalcKind.SubgradeField))
            throw new GroundInputException("GroundPitKind");
        if (options.Method == 3) throw new GroundInputException("GroundCalcCross");
        var f = b.AllFoundations.SingleOrDefault(t => t.Id == target)
            ?? throw new GroundInputException("GroundErrFoundationNotFound");
        var st = b.Structures.Single(t => t.Id == f.StructureId);
        var site = b.Site;
        var (mapped, settings) = b.Geology();
        bool coupled = kind == GroundCalcKind.Pasternak;
        var field = ContactField(b, ResolveLoads(b, f, kind, options), options, kind);
        string suffix = options.VariantId is Guid variantId ? " · " + b.Variants.Single(v => v.Id == variantId).Name : "";
        if (coupled)
        {
            var pSettings = options.Pasternak ?? new();
            if (pSettings.BedMode is 3 or 4 || pSettings.CoupledNeighbors)
                pSettings = pSettings with { IterateReactions = true };
            options = options with { Method = pSettings.BedMode == 4 ? 1 : 2, Pasternak = pSettings };
            if (pSettings.IterateReactions)
            {
                var iterReport = PasternakSiteSolver.Solve(b, field, options, target)[target];
                return (new GroundCalcResult
                {
                    SiteId = site.Id,
                    TargetId = f.Id,
                    CalcKind = kind,
                    Name = $"{f.Name} · {Loc.S(Key(kind))}" + suffix,
                    InputSnapshotJson = Snapshot(b, iterReport.Options),
                    ResultJson = JsonSerializer.Serialize(iterReport)
                }, iterReport);
            }
        }
        var Column = b.Columns(options.VariantId, mapped, settings, [f]);
        bool fromLayers = !coupled || options.Pasternak is not { C1: not null } and not { C2: not null } ||
            field.AllPatches.Any(p => p.FoundationId != target && Math.Abs(p.BaseElevationZ - (f.Fl ?? 0)) >= 1e-5);
        if (fromLayers && (mapped.Count == 0 || mapped.Any(m => m.Layers.Count == 0))) throw new GroundInputException("GroundCalcDepth");
        var profile = fromLayers ? ShallowCalculation.Run(coupled ? GroundCalcKind.SubgradeField : kind,
            f, st, field, b.Iges, Column, b.PlanningByStructure[st.Id], options, Floors(b,f,options), Backfill(b, options),
            options.BackfillStep.HasValue ? PreviewBackfill(b, target, options) : null) : null;
        var report = coupled ? PasternakAnalysis.Run(f, field, options, profile, Column) : profile!;
        if (options.PitIds is { Length: > 0 } ids)
            report = report with { PitNames = b.Pits.Where(p => ids.Contains(p.Id)).Select(p => p.Name).ToArray() };
        if (options.ReactionsFrom != null) report = report with { Warnings = [.. report.Warnings, "GroundCalcReactionInfo"] };
        return (new GroundCalcResult
        {
            SiteId = site.Id,
            TargetId = f.Id,
            CalcKind = kind,
            Name = $"{f.Name} · {Loc.S(Key(kind))}" + suffix,
            InputSnapshotJson = Snapshot(b, options),
            ResultJson = JsonSerializer.Serialize(report)
        }, report);
    }

    static SiteLoadField ResolveLoads(GroundSiteBundle b, GroundFoundation f, GroundCalcKind kind, Sp22Options options)
    {
        int target = f.Id;
        SiteLoadFieldOptions? settings = null;
        if (options.ContactAtPreparation && b.Variants.SingleOrDefault(v => v.Id == options.VariantId) is { } variant)
            settings = new() { PreparationDepths = PreparationDepths(variant) };
        var field = GroundLoadFieldService.BuildSiteField(b, settings);
        if (field.Diagnostics.Any(d => d.Code == "LOAD_TRANSFER_HEIGHT"))
            throw new GroundInputException("GeoTransferHeight");
        if (options.ReactionsFrom is int source)
        {
            var saved = b.CalcResults.SingleOrDefault(r => r.Id == source && r.SiteId == b.Site.Id &&
                r.TargetType == GroundCalcTargetType.Foundation && r.CalcKind == GroundCalcKind.Pasternak && r.TargetId == target);
            if (saved == null || kind is not (GroundCalcKind.Sp22Settlement or GroundCalcKind.SubgradeField))
                throw new GroundInputException("GroundCalcReactionSource");
            var data = JsonSerializer.Deserialize<GroundReport>(saved.ResultJson);
            if (data?.Coupled == null || data.Options == null || data.Options.VariantId != options.VariantId || Snapshot(b, data.Options) != saved.InputSnapshotJson)
                throw new GroundInputException("GroundCalcStale");
            field = ReplaceReactions(field, f, data.Coupled);
        }

        return field;
    }


    /// <summary>Проверяет снимок, идентичность открытого результата и его источника реакций.</summary>
    public static bool IsCurrent(GroundSiteBundle? current, GroundSiteBundle opened, int id, Sp22Options options)
    {
        if (current == null || current.Site.Id != opened.Site.Id) return false;
        GroundCalcResult? Match(int key)
        {
            var old = opened.CalcResults.SingleOrDefault(r => r.Id == key);
            return old == null ? null : current.CalcResults.SingleOrDefault(r => r.Id == key &&
                r.SiteId == current.Site.Id && r.TargetType == GroundCalcTargetType.Foundation &&
                r.TargetId == old.TargetId && r.CalcKind == old.CalcKind &&
                r.InputSnapshotJson == old.InputSnapshotJson && r.ResultJson == old.ResultJson);
        }
        var saved = Match(id);
        if (saved == null || Snapshot(current, options) != saved.InputSnapshotJson) return false;
        if (options.ReactionsFrom is not int source) return true;
        var reactions = Match(source);
        if (reactions?.CalcKind != GroundCalcKind.Pasternak || reactions.TargetId != saved.TargetId) return false;
        try
        {
            var data = JsonSerializer.Deserialize<GroundReport>(reactions.ResultJson);
            return data?.Coupled != null && data.Options != null && Snapshot(current, data.Options) == reactions.InputSnapshotJson;
        }
        catch (JsonException) { return false; }
    }

    public static string? ProbeRestriction(GroundCalcKind kind, GroundReport report)
    {
        if (kind == GroundCalcKind.Pasternak && report.Options.Pasternak?.IterateReactions == true)
            return "GrIteration";
        return kind is GroundCalcKind.SubgradeField or GroundCalcKind.Sp22Settlement or GroundCalcKind.Pasternak
            && report.Layers.Length > 0 ? null : "GrNoLayers";
    }

    /// <summary>Воспроизводит поле нагрузок исходного расчёта без повторного решения плиты.</summary>
    public static GroundVertical Probe(GroundSiteBundle current, GroundSiteBundle opened, int id,
        Point2d point, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var saved = opened.CalcResults.SingleOrDefault(r => r.Id == id) ?? throw new GroundInputException("GroundCalcStale");
        var report = JsonSerializer.Deserialize<GroundReport>(saved.ResultJson) ?? throw new GroundInputException("GroundCalcStale");
        if (!IsCurrent(current, opened, id, report.Options)) throw new GroundInputException("GroundCalcStale");
        if (ProbeRestriction(saved.CalcKind, report) is { } reason) throw new GroundInputException(reason);
        var f = current.AllFoundations.SingleOrDefault(t => t.Id == saved.TargetId)
            ?? throw new GroundInputException("GroundErrFoundationNotFound");
        var (mapped, settings) = current.Geology();
        var interpolate = current.Columns(report.Options.VariantId, mapped, settings);
        var field = ContactField(current, ResolveLoads(current, f, saved.CalcKind, report.Options),
            report.Options, saved.CalcKind);
        if (mapped.Count == 0 || mapped.Any(m => m.Layers.Count == 0)) throw new GroundInputException("GroundCalcDepth");
        return ShallowCalculation.Probe(f, field, interpolate,
            current.PlanningByStructure[f.StructureId], report.Options, point, token, Floors(current,f,report.Options), Backfill(current, report.Options), report.Schedule);
    }

    /// <summary>Выполняет совместный итерационный расчёт Пастернака для всех активных мелкозаглублённых фундаментов площадки.</summary>
    public static List<(GroundCalcResult Result, GroundReport Report)> CalculateSitePasternak(
        GroundSiteBundle b, Sp22Options options)
    {
        var pSettings = (options.Pasternak ?? new()) with { IterateReactions = true, CoupledNeighbors = true };
        var opts = options with { Method = pSettings.BedMode == 4 ? 1 : 2, Pasternak = pSettings };
        var field = GroundLoadFieldService.BuildSiteField(b);
        _ = ContactField(b, field, opts, GroundCalcKind.Pasternak);
        var reports = PasternakSiteSolver.Solve(b, field, opts, targetFoundationId: null);
        var byId = b.AllFoundations.ToDictionary(f => f.Id);
        var output = new List<(GroundCalcResult, GroundReport)>(reports.Count);
        foreach (var (fid, report) in reports.OrderBy(kv => kv.Key))
        {
            var f = byId[fid];
            var calcResult = new GroundCalcResult
            {
                SiteId = b.Site.Id,
                TargetId = fid,
                CalcKind = GroundCalcKind.Pasternak,
                Name = $"{f.Name} · {Loc.S(Key(GroundCalcKind.Pasternak))}" +
                    (opts.VariantId is Guid id ? " · " + b.Variants.Single(v => v.Id == id).Name : ""),
                InputSnapshotJson = Snapshot(b, report.Options),
                ResultJson = JsonSerializer.Serialize(report)
            };
            output.Add((calcResult, report));
        }
        return output;
    }

    readonly record struct ReactionTri(Point2d A, Point2d B, Point2d C, double Qa, double Qb, double Qc);

    static bool Solve3x3(double[,] a, double[] b, out double[] x)
    {
        x = new double[3];
        var m = new double[3, 4];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++) m[i, j] = a[i, j];
            m[i, 3] = b[i];
        }
        for (int col = 0; col < 3; col++)
        {
            int pivot = col;
            double best = Math.Abs(m[col, col]);
            for (int r = col + 1; r < 3; r++)
                if (Math.Abs(m[r, col]) > best) { best = Math.Abs(m[r, col]); pivot = r; }
            if (best < 1e-18) return false;
            if (pivot != col)
                for (int j = col; j < 4; j++) (m[col, j], m[pivot, j]) = (m[pivot, j], m[col, j]);
            double diag = m[col, col];
            for (int r = col + 1; r < 3; r++)
            {
                double factor = m[r, col] / diag;
                for (int j = col; j < 4; j++) m[r, j] -= factor * m[col, j];
            }
        }
        for (int i = 2; i >= 0; i--)
        {
            double s = m[i, 3];
            for (int j = i + 1; j < 3; j++) s -= m[i, j] * x[j];
            x[i] = s / m[i, i];
            if (!double.IsFinite(x[i])) return false;
        }
        return true;
    }

    static List<ReactionTri> Subdivide(List<ReactionTri> items)
    {
        var result = new List<ReactionTri>(items.Count * 4);
        foreach (var t in items)
        {
            Point2d ab = new(0.5 * (t.A.X + t.B.X), 0.5 * (t.A.Y + t.B.Y));
            Point2d bc = new(0.5 * (t.B.X + t.C.X), 0.5 * (t.B.Y + t.C.Y));
            Point2d ca = new(0.5 * (t.C.X + t.A.X), 0.5 * (t.C.Y + t.A.Y));
            double qab = 0.5 * (t.Qa + t.Qb), qbc = 0.5 * (t.Qb + t.Qc), qca = 0.5 * (t.Qc + t.Qa);
            result.Add(new(t.A, ab, ca, t.Qa, qab, qca));
            result.Add(new(ab, t.B, bc, qab, t.Qb, qbc));
            result.Add(new(ca, bc, t.C, qca, qbc, t.Qc));
            result.Add(new(ab, bc, ca, qab, qbc, qca));
        }
        return result;
    }

    static bool TryBalanceWeights(List<ReactionTri> tris, double refN, double xR, double yR, double charLen, out double[]? weights)
    {
        int m = tris.Count;
        weights = null;
        if (m == 0) return false;

        var f = new double[m];
        var u = new double[m];
        var v = new double[m];
        for (int i = 0; i < m; i++)
        {
            var t = tris[i];
            double dx = t.B.X - t.A.X, dy = t.B.Y - t.A.Y, ex = t.C.X - t.A.X, ey = t.C.Y - t.A.Y;
            double det = dx * ey - dy * ex;
            double area = Math.Abs(det) / 2;
            double avg = (t.Qa + t.Qb + t.Qc) / 3;
            double force = area * avg;
            f[i] = force;
            if (force <= 1e-14 || Math.Abs(det) <= 1e-18) continue;
            double gx = ((t.Qb - t.Qa) * ey - (t.Qc - t.Qa) * dy) / det;
            double gy = ((t.Qc - t.Qa) * dx - (t.Qb - t.Qa) * ex) / det;
            var props = PolygonMoments.Compute([t.A, t.B, t.C], []);
            double my = force * props.CentroidX + props.Iyy * gx + props.Ixy * gy;
            double mx = force * props.CentroidY + props.Ixy * gx + props.Ixx * gy;
            u[i] = my / force - xR;
            v[i] = mx / force - yR;
        }

        var active = new bool[m];
        for (int i = 0; i < m; i++) active[i] = f[i] > 1e-14;

        for (int iter = 0; iter < 15; iter++)
        {
            double s00 = 0, s01 = 0, s02 = 0, s11 = 0, s12 = 0, s22 = 0;
            int activeCount = 0;
            for (int i = 0; i < m; i++)
            {
                if (!active[i]) continue;
                activeCount++;
                double fi = f[i];
                s00 += fi; s01 += fi * u[i]; s02 += fi * v[i];
                s11 += fi * u[i] * u[i]; s12 += fi * u[i] * v[i]; s22 += fi * v[i] * v[i];
            }
            if (activeCount == 0 || s00 <= 1e-14) return false;

            double[] c;
            var mat = new double[,] { { s00, s01, s02 }, { s01, s11, s12 }, { s02, s12, s22 } };
            if (!Solve3x3(mat, [refN, 0, 0], out c))
            {
                double reg = 1e-10 * s00 * charLen * charLen;
                mat[1, 1] += reg; mat[2, 2] += reg;
                if (!Solve3x3(mat, [refN, 0, 0], out c)) return false;
            }

            var w = new double[m];
            var neg = new List<(int Idx, double Val)>();
            for (int i = 0; i < m; i++)
            {
                if (!active[i]) continue;
                double wi = c[0] + c[1] * u[i] + c[2] * v[i];
                w[i] = wi;
                if (wi < -1e-9) neg.Add((i, wi));
            }

            if (neg.Count == 0)
            {
                double sumN = 0, sumDu = 0, sumDv = 0;
                for (int i = 0; i < m; i++)
                {
                    if (!active[i]) continue;
                    w[i] = Math.Max(0, w[i]);
                    sumN += w[i] * f[i];
                    sumDu += w[i] * f[i] * u[i];
                    sumDv += w[i] * f[i] * v[i];
                }
                double nErr = Math.Abs(sumN - refN) / Math.Max(1, refN);
                double mErr = Math.Max(Math.Abs(sumDu), Math.Abs(sumDv)) / Math.Max(1, refN * charLen);
                if (nErr < 1e-4 && mErr < 1e-4)
                {
                    weights = w;
                    return true;
                }
                return false;
            }

            if (neg.Count < activeCount)
            {
                foreach (var (idx, _) in neg) active[idx] = false;
            }
            else
            {
                int worst = neg.OrderBy(t => t.Val).First().Idx;
                active[worst] = false;
            }
        }
        return false;
    }

    /// <summary>Консервативно строит полигональные патчи контактных давлений из узловых реакций
    /// с точным сохранением суммарной силы N и обоих моментов Mx, My (при q &gt;= 0).</summary>
    public static List<ContactPressurePatch> BuildReactionPatches(GroundFoundation f, PasternakReport result,
        double[]? nodePressuresKpa = null)
    {
        if (nodePressuresKpa == null && result.Nodes.Any(n => n.ContactKpa < -1e-4))
            throw new GroundInputException("GroundCalcReactionTension");
        var qNodes = new double[result.Nodes.Length];
        double refN = 0, refMy = 0, refMx = 0, plateArea = 0;
        for (int i = 0; i < result.Nodes.Length; i++)
        {
            var n = result.Nodes[i];
            if (n.Area <= 0) continue;
            double q = nodePressuresKpa != null ? Math.Max(0, nodePressuresKpa[i]) : Math.Max(0, n.ContactKpa ?? 0);
            qNodes[i] = q;
            double r = q * n.Area;
            refN += r;
            refMy += n.X * r;
            refMx += n.Y * r;
            plateArea += n.Area;
        }
        if (!(refN > 0 && plateArea > 0)) throw new GroundInputException("GroundCalcTransfer");
        double xR = refMy / refN, yR = refMx / refN, charLen = Math.Sqrt(plateArea);

        var tris = new List<ReactionTri>();
        foreach (var cell in result.Cells.Where(c => c.Plate))
        {
            double qa = qNodes[cell.A], qb = qNodes[cell.B], qc = qNodes[cell.C];
            if (qa + qb + qc <= 1e-12) continue;
            var a = result.Nodes[cell.A]; var b = result.Nodes[cell.B]; var c = result.Nodes[cell.C];
            tris.Add(new(new(a.X, a.Y), new(b.X, b.Y), new(c.X, c.Y), qa, qb, qc));
        }

        double[]? weights = null;
        for (int level = 0; level <= 2; level++)
        {
            if (TryBalanceWeights(tris, refN, xR, yR, charLen, out weights)) break;
            if (level < 2) tris = Subdivide(tris);
        }

        if (weights == null)
        {
            double rawSum = tris.Sum(t =>
                0.5 * Math.Abs((t.B.X - t.A.X) * (t.C.Y - t.A.Y) - (t.C.X - t.A.X) * (t.B.Y - t.A.Y)) * (t.Qa + t.Qb + t.Qc) / 3);
            double scale = rawSum > 0 ? refN / rawSum : 0;
            weights = Enumerable.Repeat(scale, tris.Count).ToArray();
        }

        var patches = new List<ContactPressurePatch>(tris.Count);
        for (int i = 0; i < tris.Count; i++)
        {
            double w = weights[i];
            if (w <= 1e-12) continue;
            var t = tris[i];
            double qa = t.Qa * w, qb = t.Qb * w, qc = t.Qc * w;
            double dx = t.B.X - t.A.X, dy = t.B.Y - t.A.Y, ex = t.C.X - t.A.X, ey = t.C.Y - t.A.Y, det = dx * ey - dy * ex;
            double avg = (qa + qb + qc) / 3, area = Math.Abs(det) / 2;
            if (area <= 1e-14 || avg <= 1e-12) continue;
            patches.Add(new(f.Id, f.StructureId, f.Name, f.Kind, patches.Count + 1,
                [t.A, t.B, t.C], [], f.Fl!.Value,
                (t.A.X + t.B.X + t.C.X) / 3, (t.A.Y + t.B.Y + t.C.Y) / 3, area, avg,
                Math.Min(qa, Math.Min(qb, qc)), Math.Max(qa, Math.Max(qb, qc)),
                ((qb - qa) * ey - (qc - qa) * dy) / det, ((qc - qa) * dx - (qb - qa) * ex) / det,
                area * avg, false));
        }

        double totalForce = patches.Sum(p => p.ForceN);
        if (Math.Abs(totalForce - refN) > 1e-4 * Math.Max(1, refN))
            throw new GroundInputException("GroundCalcTransfer");
        return patches;
    }

    /// <summary>Заменяет исходную нагрузку расчётными реакциями плиты с сохранением силы и моментов.</summary>
    public static SiteLoadField ReplaceReactions(SiteLoadField site, GroundFoundation f, PasternakReport result)
    {
        var original = site.Foundations.Single(t => t.FoundationId == f.Id);
        var patches = BuildReactionPatches(f, result);
        var summary = LoadFieldSummary.FromPatches(patches, original.Summary.FootprintArea);
        double refN = result.Nodes.Where(n => n.Area > 0).Sum(n => n.Area * Math.Max(0, n.ContactKpa ?? 0));
        double Resultant(Func<PasternakNode, double> coordinate) => result.Nodes
            .Where(n => n.Area > 0)
            .Sum(n => coordinate(n) * n.Area * Math.Max(0, n.ContactKpa ?? 0)) / refN;
        var revised = original with
        {
            Patches = patches,
            SourceKind = LoadFieldSourceKind.FemReactions,
            Summary = summary with
            {
                ResultantX = Resultant(n => n.X),
                ResultantY = Resultant(n => n.Y),
                HasPartialLiftOff = result.LiftOffRatio > 1e-6
            }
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
            string contactKind = Loc.S(c.LiftOffEnabled ? "GroundCalcUnilateral" : "GroundCalcBilateralShort");
            string conv = Loc.S(c.Converged ? "GroundCalcPass" : "GroundCalcFail");
            string statusLine = string.Format(Loc.S("GroundCalcPStatus"), contactKind, c.LiftOffRatio,
                c.MomentBalance, c.ContactIterations, c.OuterIterations, c.OuterResidual, conv, c.BedMode);
            return string.Join(Environment.NewLine, new[] { line, statusLine }.Concat(r.Warnings.Select(k => Loc.S(k))));
        }
        string Status(bool ok) => Loc.S(ok ? "GroundCalcPass" : "GroundCalcFail");
        string Comparison(bool ok) => Loc.S(ok ? "GeoRAtMost" : "GeoRGreater");
        string result = r.Resistance is { } a
            ? string.Format(Loc.S("GroundCalcRSummary"), a.R, a.P, Status(a.MeanOk), a.Edge, Status(a.EdgeOk),
                a.Max, Status(a.CornerOk), a.Min, Status(a.FullContact), a.Gamma1, a.Gamma2, a.K, a.Kz, a.D1, a.Db,
                a.GammaBelow, a.GammaAbove, a.Phi, a.Cohesion, a.Mg, a.Mq, a.Mc,
                Comparison(a.MeanOk), Comparison(a.EdgeOk), Comparison(a.CornerOk))
            : r.PitNames is { Length: > 0 } names
            ? string.Format(Loc.S("GroundPitSummary"), r.Smm, r.Hc, r.TiltX, r.TiltY, r.Options.EeRatio, string.Join(", ",names))
            : string.Format(Loc.S("GroundCalcSSummary"), r.Smm, r.Hc, r.TiltX, r.TiltY, r.Options.EeRatio, r.Options.PitMargin);
        if (r.WeakLayers is { } check)
        {
            string Label(WeakStatus status) => Loc.S("GeoWeak" + status);
            string verdict = check.Status switch
            {
                WeakStatus.Unsupported when r.Options.ContactAtPreparation && !r.Warnings.Contains("GeoNeighborPad") => Loc.S("GeoWeakPreparation"),
                WeakStatus.Review => Loc.S("GeoWeakReviewTitle"),
                _ => Label(check.Status)
            };
            result += Environment.NewLine + string.Format(Loc.S("GeoWeakTitle"), verdict);
            if (check.Rows.Select(row => row.Status).Distinct().Skip(1).Any())
                result += " " + string.Format(Loc.S("GeoWeakCounts"),
                    check.Rows.Count(row => row.Status == WeakStatus.Failed),
                    check.Rows.Count(row => row.Status == WeakStatus.Missing),
                    check.Rows.Count(row => row.Status == WeakStatus.Review),
                    check.Rows.Count(row => row.Status == WeakStatus.Passed));
            foreach (var row in check.Rows)
            {
                result += Environment.NewLine + string.Format(Loc.S("GeoWeakRow"), row.IgeId, row.Name,
                    row.Z, row.Elevation, row.SigmaP, row.SigmaY, row.SigmaG, row.SigmaZ,
                    row.Status == WeakStatus.Review && row.Issue != null ? Loc.S("GeoWeakReviewTitle") : Label(row.Status));
                if (row.Bz.HasValue)
                    result += " " + string.Format(Loc.S("GeoWeakWidth"), row.N, row.OwnP, row.Bz);
                if (row.Rz.HasValue)
                    result += " " + string.Format(Loc.S("GeoWeakMargin"), row.Rz, row.Margin);
                if (row.Issue != null) result += Environment.NewLine + Loc.S(row.Issue);
            }
            if (check.Rows.Any(row => row.Rz.HasValue) && r.Options.VariantId.HasValue)
                result += Environment.NewLine + Loc.S(r.Options.SideGamma.HasValue ? "GeoSideManual" : "GeoSideColumn");
        }
        else if (r.Points.Length == 0)
            result += Environment.NewLine + Loc.S("GeoWeakAbsent");
        if (r.Options.VariantId.HasValue && r.AtBase is { } start)
            result += Environment.NewLine + string.Format(Loc.S("GeoStressBase"),
                start.Fl, start.SigmaG, start.SigmaY, start.SigmaP);
        if (r.Schedule != null)
            result += Environment.NewLine + BackfillSummary(r.Schedule) + Environment.NewLine + Loc.S("GeoAutoNote");
        if (r.Options.BackfillKpa is double q)
            result += Environment.NewLine + (q == 0 ? Loc.S("GeoFillZero") :
                string.Format(Loc.S("GeoFillResult"), q, r.BackfillArea, q * r.BackfillArea));
        if (r.PreparationThickness is double h)
        {
            string material = Loc.S(r.Options.Preparation == PreparationMaterial.Concrete ? "GeoPadConcrete" : "GeoPadStone");
            result += Environment.NewLine + string.Format(Loc.S(r.ResistanceWidth.HasValue ? "GeoPadR" : "GeoPadRoof"),
                material, h, r.Options.SideGamma, r.ResistanceWidth);
        }
        if (r.Options.UniformKpa is double uniform)
            result += Environment.NewLine + string.Format(Loc.S("GeoUniformResult"), uniform);
        if (r.Points.Length > 0) result += Environment.NewLine + string.Format(Loc.S("GroundCalcRange"), r.Options.Method, r.Points.Length,
            r.Points.Min(p => p.C1), r.Points.Max(p => p.C1), r.Points.Min(p => p.C2), r.Points.Max(p => p.C2));
        return string.Join(Environment.NewLine, new[] { result }.Concat(r.Warnings.Select(k => Loc.S(k))));
    }

    public static void Export(GroundReport r, string path, bool layers, bool depthProfile = false)
    {
        if (Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase))
        {
            var doc = new DxfDocument();
            void Point(string name, double x, double y, double z) => doc.Entities.Add(
                new netDxf.Entities.Point(x, y, z) { Layer = new netDxf.Tables.Layer(name) });
            if (depthProfile && r.Coupled?.DepthProfile is { Length: > 0 } dp)
                foreach (var t in dp)
                {
                    Point("SigmaZp", t.SigmaZpKpa, -t.Z, 0);
                    Point("SigmaX", t.SigmaXKpa, -t.Z, 0);
                    Point("W_depth_mm", t.WMm, -t.Z, 0);
                }
            else if (r.Coupled is { } field)
                foreach (var t in field.Nodes)
                {
                    Point("W_mm", t.X, t.Y, t.Wmm);
                    if (t.ContactKpa is double q) Point("Contact_kPa", t.X, t.Y, q);
                    if (t.GapMm > 0) Point("Gap_mm", t.X, t.Y, t.GapMm);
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
        if (depthProfile && r.Coupled?.DepthProfile is { Length: > 0 } profileRows) Write(profileRows);
        else if (r.Coupled is { } mesh) Write(mesh.Nodes);
        else if (r.Resistance is { } resistance) Write(new[] { resistance });
        else if (layers && r.WeakLayers is { Rows.Length: > 0 } check)
        {
            var roofs = check.Rows.ToDictionary(t => t.Z);
            Write(r.Layers.Select(t =>
            {
                var roof = roofs.GetValueOrDefault(t.Z);
                return new { t.Z, t.H, t.SigmaG, t.SigmaP, t.SigmaY, t.E, t.Nu, t.SiMm, t.MeanP,
                    IgeId = roof?.IgeId, Elevation = roof?.Elevation, N = roof?.N, OwnP = roof?.OwnP,
                    Bz = roof?.Bz, SigmaZ = roof?.SigmaZ, Rz = roof?.Rz, Margin = roof?.Margin,
                    Check5625 = roof?.Status, Issue = roof?.Issue };
            }));
        }
        else if (layers) Write(r.Layers);
        else Write(r.Points);
    }
}
