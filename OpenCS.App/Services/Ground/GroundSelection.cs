using System.Text.Json;
using CSground.Calculations;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;
using CSground.Loads;
using static OpenCS.Services.Ground.GroundCalculationService;

namespace OpenCS.Services.Ground;

public sealed record SelectionCase(string Name, Dictionary<int, int> Loads,
    HashSet<int>? AdjustBaseWeight = null, HashSet<int>? DerivedPressure = null);
public sealed record SettlementPair(int A, int B, double Limit);
public sealed record SelectionSettings(Sp22Options Options, double SettlementMm, double Tilt,
    double Clearance, Dictionary<int, double> PadWeights, Dictionary<int, PreparationMaterial> Materials,
    SettlementPair[] Pairs, double SurveyStep = .5);
public sealed record SelectionLine(string Situation, int Id, int? Other, string Key, double? Value = null,
    double? Limit = null, LayoutStatus Status = LayoutStatus.Passed, double? Step = null, GroundWorkKind? Work = null, string? Material = null);
public sealed record SelectionIssue(string Situation, int Id, int? Other, string Key, LayoutStatus Status, double? Step);
public sealed record SelectionResult(CheckedLayout<SelectionLine[]> Original, LayoutResults<SelectionLine[]> Search,
    IReadOnlyDictionary<SelectionIssue, long> Issues);

/// <summary>Проверка полных раскладок на отдельных снимках площадки без обращения к БД.</summary>
public sealed class GroundSelection
{
    readonly IReadOnlySet<int>? verificationGroup;
    readonly GroundSiteBundle source;
    readonly FootChoices[] group;
    readonly SelectionCase[] cases;
    readonly SelectionSettings input;
    readonly Dictionary<int, double> pads;
    readonly Dictionary<int, GroundFoundation> all;
    readonly Dictionary<int, int> indices;

    static bool Positive(double x) => x > 0 && double.IsFinite(x);
    public static FootSize Original(GroundFoundation f)
    {
        if (f.Kind != GroundFoundationKind.Column || f.Basement || SldMesh.Read(f) != null ||
            !double.IsFinite((f.X + f.Y + f.Fl + (f.AlfaDeg ?? 0)) ?? double.NaN) ||
            !(f.B is > 0 and <= 1000 && f.L is > 0 and <= 1000))
            throw new GroundInputException("SelShape");
        var size = new FootSize((int)Math.Round(f.B.Value * 1000), (int)Math.Round(f.L.Value * 1000));
        if (size.B <= 0 || size.L <= 0 || Math.Abs(size.B - f.B.Value * 1000) > 1e-5 || Math.Abs(size.L - f.L.Value * 1000) > 1e-5)
            throw new GroundInputException("SelShape");
        var pts = FoundationCentroid.ParseContour(f.ContourJson);
        if (!string.IsNullOrWhiteSpace(f.ContourJson) && f.ContourJson.Trim() != "[]" &&
            (pts.Count is not (4 or 5) || (pts.Count == 5 && pts[0] != pts[4]) ||
            Math.Abs(FoundationCentroid.PolygonArea(pts.Select(p => new Point2d(p.X - f.X!.Value, p.Y - f.Y!.Value)).ToArray())
                - f.B.Value * f.L.Value) > 1e-5 * f.B.Value * f.L.Value ||
            Corners(f, size).Any(p => !pts.Any(q => Math.Abs(q.X - p.X) < 1e-5 && Math.Abs(q.Y - p.Y) < 1e-5))))
            throw new GroundInputException("SelShape");
        return size;
    }

    public static Point2d[] Corners(GroundFoundation f, FootSize size)
    {
        double a = (f.AlfaDeg ?? 0) * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        Point2d P(double x, double y) => new(f.X!.Value + (x * c - y * s) / 2000, f.Y!.Value + (x * s + y * c) / 2000);
        return [P(-size.B, -size.L), P(size.B, -size.L), P(size.B, size.L), P(-size.B, size.L)];
    }

    // Консервативный зазор по разделяющим осям обоих прямоугольников.
    public static bool Separated(Point2d[] a, Point2d[] b, double clearance)
    {
        // По четыре оси на пару, без выделений памяти во внутреннем цикле.
        for (int side = 0; side < 2; side++)
        {
            var p = side == 0 ? a : b;
            for (int i = 0; i < 2; i++)
            {
                double dx = p[i + 1].X - p[i].X, dy = p[i + 1].Y - p[i].Y;
                double Project(Point2d q) => (q.X - p[0].X) * dx + (q.Y - p[0].Y) * dy;
                double minA = double.PositiveInfinity, minB = minA;
                double maxA = double.NegativeInfinity, maxB = maxA;
                foreach (var v in a)
                {
                    double t = Project(v);
                    minA = Math.Min(minA, t);
                    maxA = Math.Max(maxA, t);
                }
                foreach (var v in b)
                {
                    double t = Project(v);
                    minB = Math.Min(minB, t);
                    maxB = Math.Max(maxB, t);
                }
                double gap = Math.Max(minA - maxB, minB - maxA);
                if (gap >= (clearance - 1e-9) * Math.Sqrt(dx * dx + dy * dy)) return true;
            }
        }
        return false;
    }

    public GroundSelection(GroundSiteBundle site, FootChoices[] choices, SelectionCase[] situations, SelectionSettings settings)
        : this(site, choices, situations, settings, null) { }

    GroundSelection(GroundSiteBundle site, FootChoices[] choices, SelectionCase[] situations, SelectionSettings settings,
        IReadOnlySet<int>? verificationGroup)
    {
        this.verificationGroup = verificationGroup;
        source = site;
        all = site.AllFoundations.ToDictionary(f => f.Id);
        group = choices;
        cases = situations;
        input = settings;
        indices = group.Select((g, i) => (g.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var o = input.Options;
        if ((verificationGroup == null && group.Length is 0 or > 256) || group.Any(g => !all.ContainsKey(g.Id) || g.Allowed.Length == 0 || g.Allowed.Any(s => s.B is <= 0 or > 1000000 || s.L is <= 0 or > 1000000) ||
            g.Original != Original(all[g.Id])) || !Positive(input.SurveyStep) || !Positive(input.SettlementMm) || !Positive(input.Tilt) ||
            !double.IsFinite(input.Clearance) || input.Clearance < 0 ||
            o.ReactionsFrom.HasValue || o.SettlementModel != SettlementModel.Sp22 ||
            o.BackfillKpa.HasValue || o.UniformKpa.HasValue || o.Pasternak != null)
            throw new GroundInputException("SelInput");
        var variant = site.Variants.SingleOrDefault(v => v.Id == o.VariantId);
        if (o.VariantId.HasValue && variant == null) throw new GroundInputException("GeoMissing");
        if (variant?.Draft == true) throw new GroundInputException("GeoDraftBlocked");
        pads = variant == null ? [] : PreparationDepths(variant);
        if (o.ContactAtPreparation != (pads.Count > 0) || pads.Keys.Any(id => !all.ContainsKey(id) ||
            !Positive(input.PadWeights.GetValueOrDefault(id)) ||
            input.Materials.GetValueOrDefault(id) is not (PreparationMaterial.Concrete or PreparationMaterial.CrushedStone)))
            throw new GroundInputException("GeoContactRequired");
        if (cases.Length == 0 || cases.Any(c => string.IsNullOrWhiteSpace(c.Name) || c.Loads.Count != all.Count) ||
            cases.Select(c => c.Name).Distinct().Count() != cases.Length)
            throw new GroundInputException("SelCase");
        foreach (var pair in input.Pairs)
            if (!all.ContainsKey(pair.A) || !all.ContainsKey(pair.B) || !Positive(pair.Limit) || !Positive(Distance(pair)))
                throw new GroundInputException("SelPair");
        foreach (var f in all.Values)
        {
            Original(f);
            foreach (var c in cases)
            {
                if (!c.Loads.TryGetValue(f.Id, out int id) || !site.LoadsByFoundation.TryGetValue(f.Id, out var loads) ||
                    loads.Count(l => l.Id == id && l.FoundationId == f.Id) != 1)
                    throw new GroundInputException("SelCase");
                var load = loads.Single(l => l.Id == id);
                bool changes = indices.TryGetValue(f.Id, out int index) && group[index].Allowed.Any(s => s != group[index].Original);
                double q0 = load.N / (f.B!.Value * f.L!.Value);
                if (!double.IsFinite(load.N + load.Mx + load.My + load.Qx + load.Qy + load.Q) ||
                    (load.Q != 0 && (load.N == 0 || c.DerivedPressure?.Contains(f.Id) != true ||
                        Math.Abs(load.Q - q0) > 1e-3 * Math.Max(1, Math.Abs(q0)))) ||
                    (load.InFoot && changes && c.AdjustBaseWeight?.Contains(f.Id) != true) ||
                    ((!load.InFoot || changes) && !Positive(f.D1 ?? f.H ?? 0)) ||
                    (!load.InFoot && (load.Qx != 0 || load.Qy != 0) && !Positive(f.H ?? 0)))
                    throw new GroundInputException("SelLoad") { Data = { ["Foundation"] = f.Id, ["Case"] = c.Name } };
            }
        }
    }

    double Distance(SettlementPair p)
    {
        var a = all[p.A]; var b = all[p.B];
        return Math.Sqrt(Math.Pow((a.X - b.X) ?? 0, 2) + Math.Pow((a.Y - b.Y) ?? 0, 2));
    }

    GroundSiteBundle Copy(Layout layout, SelectionCase situation)
    {
        GroundFoundation Resize(GroundFoundation f)
        {
            if (!indices.TryGetValue(f.Id, out int i)) return f;
            var size = layout.Sizes[i];
            if (size == group[i].Original) return f;
            var copy = JsonSerializer.Deserialize<GroundFoundation>(JsonSerializer.Serialize(f))!;
            copy.B = size.B / 1000d;
            copy.L = size.L / 1000d;
            copy.ContourJson = JsonSerializer.Serialize(Corners(f, size).Select(p => new[] { p.X, p.Y }));
            return copy;
        }
        var site = new GroundSiteBundle
        {
            Site = source.Site,
            Iges = source.Iges,
            Bores = source.Bores,
            Structures = source.Structures,
            PlanningByStructure = source.PlanningByStructure,
            Pits = source.Pits,
            Variants = source.Variants,
            NaturalSurvey = source.NaturalSurvey,
            DesignSurvey = source.DesignSurvey,
            FoundationsByStructure = source.FoundationsByStructure.ToDictionary(k => k.Key, k => k.Value.Select(Resize).ToList()),
            PilesByFoundation = source.PilesByFoundation
        };
        foreach (var f in site.AllFoundations)
        {
            var load = source.LoadsByFoundation[f.Id].Single(l => l.Id == situation.Loads[f.Id]);
            double area = f.B!.Value * f.L!.Value;
            var old = all[f.Id];
            double delta = area - old.B!.Value * old.L!.Value;
            double pad = pads.TryGetValue(f.Id, out double h) ? input.PadWeights[f.Id] * h : 0;
            if (load.Q != 0 || pad != 0 || delta != 0)
            {
                load = JsonSerializer.Deserialize<GroundFoundationLoad>(JsonSerializer.Serialize(load))!;
                // Производное давление проверено на исходной площади.
                load.Q = 0;
                load.N += load.InFoot ? delta * (20 * (f.D1 ?? f.H ?? 0) + pad) : area * pad;
            }
            site.LoadsByFoundation[f.Id] = [load];
        }
        return site;
    }

    internal static LayoutCheck<SelectionLine[]> CheckOriginal(GroundSiteBundle site, SelectionCase situation,
        SelectionSettings settings, IReadOnlySet<int> members, CancellationToken token) =>
        new GroundSelection(site, [], [situation], settings, members).Check(new([], 0, 0, 0), token);

    public SelectionResult Run(long budget, CancellationToken token = default, IProgress<SearchProgress>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var original = FootingSearch.Describe(group, group.Select(g => g.Original).ToArray());
        var baseline = new CheckedLayout<SelectionLine[]>(original, Check(original, token));
        // По одной записи на раскладку и признак. Превышение на одной сетке
        // ещё не доказывает отказ всей раскладки.
        var issues = new Dictionary<SelectionIssue, long>();
        IEnumerable<int> Problems(CheckedLayout<SelectionLine[]> item)
        {
            var lines = item.Check.Details.Where(l => l.Status != LayoutStatus.Passed);
            foreach (var issue in lines.Select(l => new SelectionIssue(l.Situation, l.Id, l.Other, l.Key, l.Status, l.Step)).Distinct())
            {
                issues[issue] = issues.GetValueOrDefault(issue) + 1;
                yield return issue.Id;
                if (issue.Other.HasValue) yield return issue.Other.Value;
            }
        }
        var result = FootingSearch.Run<SelectionLine[]>(group, group.Length, budget,
            Check, token, progress, problemIds: Problems, originalCheck: baseline.Check);
        return new(baseline, result, issues);
    }

    LayoutCheck<SelectionLine[]> Check(Layout layout, CancellationToken token)
    {
        var lines = new List<SelectionLine>();
        int target = 0;
        string situation = "";
        double? step = null;
        bool failed = false;
        int pending = -1;
        static bool GridCheck(SelectionLine line) => line.Key is "SelS" or "SelI" or "SelDiff" or "SelWeak" or "SelWeakAbsent";
        void Record(string key, double? value = null, double? limit = null, LayoutStatus status = LayoutStatus.Passed, int? other = null)
        {
            if (value is double x && !double.IsFinite(x)) status = LayoutStatus.Unresolved;
            else if (limit.HasValue && value > limit) status = LayoutStatus.Failed;
            lines.Add(new(situation, target, other, key, value, limit, status, step));
        }
        try
        {
            token.ThrowIfCancellationRequested();
            var shapes = all.Values.Select(f => (f.Id, Ring: Corners(f, indices.TryGetValue(f.Id, out int i)
                ? layout.Sizes[i] : Original(f)))).ToArray();
            for (int i = 0; i < shapes.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                for (int j = 0; j < i; j++)
                    if (!Separated(shapes[i].Ring, shapes[j].Ring, input.Clearance))
                    {
                        target = shapes[i].Id;
                        Record("SelOverlap", status: LayoutStatus.Failed, other: shapes[j].Id);
                        return new(LayoutStatus.Failed, [.. lines]);
                    }
            }
            Func<double, double, VirtualBorehole>? column = null;
            foreach (var c in cases)
            {
                token.ThrowIfCancellationRequested();
                target = 0;
                situation = c.Name;
                step = null;
                var b = Copy(layout, c);
                var field = GroundLoadFieldService.BuildSiteField(b, new() { LoadIdOverrides = c.Loads, PreparationDepths = pads });
                var fields = field.Foundations.ToDictionary(x => x.FoundationId);
                foreach (var f in b.AllFoundations)
                {
                    target = f.Id;
                    var actual = fields.GetValueOrDefault(f.Id);
                    if (actual == null || actual.ExcludedFromInteraction || actual.SelectedLoadId != c.Loads[f.Id] ||
                        actual.SelectionMode != LoadSelectionMode.ExplicitOverride || actual.Patches.Count != 1 ||
                        actual.SourceKind != LoadFieldSourceKind.GoverningLoad)
                        throw new GroundInputException("SelCase");
                    if (!Positive(actual.Summary.TotalForceN) || actual.Summary.HasPartialLiftOff) throw new GroundInputException("SelLift");
                }
                target = 0;
                if (field.Diagnostics.Count > 0) throw new GroundInputException("GroundCalcReview");
                if (column == null)
                {
                    var (bores, settings) = b.Geology();
                    if (bores.Count == 0 || bores.Any(m => m.Layers.Count == 0)) throw new GroundInputException("GroundCalcDepth");
                    column = b.Columns(input.Options.VariantId, bores, settings, b.AllFoundations, token);
                    if (input.Options.VariantId is Guid variantId)
                    {
                        var model = b.Design(b.Variants.Single(v => v.Id == variantId));
                        var survey = model.WorkVolumes(settings.Prepare(bores), input.SurveyStep, token);
                        foreach (var issue in survey.Errors.DistinctBy(x => x.Key))
                            lines.Add(new("", 0, null, issue.Key, Status: LayoutStatus.Unresolved));
                        foreach (var row in survey.Rows)
                            lines.Add(new("", 0, null, "SelVolume", row.Volume, Step: input.SurveyStep, Work: row.Kind, Material: row.Material));
                    }
                }
                int caseStart = lines.Count;
                var steps = input.Options.BackfillStep is double h ? new double?[] { h, h / 2 } : [null];
                pending = steps.Length == 2 ? caseStart : -1;
                SiteLoadField? shifted = null, rp = null;
                HashSet<int>? incomplete = null;
                foreach (var grid in steps)
                {
                    step = grid;
                    var settlements = new Dictionary<int, double>();

                    foreach (var f in b.AllFoundations)
                    {
                        token.ThrowIfCancellationRequested();
                        if (verificationGroup != null && !verificationGroup.Contains(f.Id) &&
                            !input.Pairs.Any(p => p.A == f.Id || p.B == f.Id)) continue;
                        target = f.Id;
                        try { CheckSupport(f); }
                        catch (GroundInputException e) when (verificationGroup != null)
                        {
                            // Общее поле уже проверено. Ошибка местной колонки не отменяет другие опоры.
                            Record(e.Message, status: LayoutStatus.Unresolved);
                            if (grid.HasValue && (incomplete ??= []).Add(target))
                                Record("SelGridMissing", status: LayoutStatus.Unresolved);
                            if (e.ContactError is { } issue)
                                lines.Add(new(situation, target, null, "SelPoint", Status: LayoutStatus.Unresolved,
                                    Step: step, Material: $"X={issue.Point.X:G9}, Y={issue.Point.Y:G9}"));
                        }
                    }

                    void CheckSupport(GroundFoundation f)
                    {
                        var st = b.Structures.Single(s => s.Id == f.StructureId);
                        var opt = input.Options with
                        {
                            BackfillStep = grid,
                            Preparation = pads.ContainsKey(f.Id) ? input.Materials[f.Id] : PreparationMaterial.Unspecified
                        };
                        var ro = opt with { BackfillStep = null, PitIds = null };
                        var vertices = b.PlanningByStructure[st.Id];
                        if (grid == steps[0])
                        {
                            rp ??= ContactField(b, field, ro, GroundCalcKind.Sp22RP);
                            var report = ShallowCalculation.Run(GroundCalcKind.Sp22RP, f, st, rp, b.Iges, column, vertices, ro, token: token);
                            var r = report.Resistance!;
                            if (!Positive(r.R) || !r.FullContact) throw new GroundInputException("SelLift");
                            Record("SelMean", r.P, r.R);
                            Record("SelEdge", r.Edge, 1.2 * r.R);
                            Record("SelCorner", r.Max, 1.5 * r.R);
                            foreach (string key in report.Warnings.Where(k => k is "GeoLooseSand" or "GeoLowRatio" or "GroundCalcBounds"))
                                Record(key, status: key == "GeoLowRatio" ? LayoutStatus.Failed : LayoutStatus.Unresolved);
                        }
                        shifted ??= ContactField(b, field, opt, GroundCalcKind.Sp22Settlement);
                        var schedule = grid.HasValue ? PreviewBackfill(b, target, opt, token) : null;
                        if (schedule != null) Record("SelBackfill", schedule.Force);
                        var s = ShallowCalculation.Run(GroundCalcKind.Sp22Settlement, f, st, shifted, b.Iges, column, vertices, opt,
                            Floors(b, f, opt), schedule: schedule, token: token);
                        foreach (string key in s.Warnings.Where(k => k is "GeoOutsidePit" or "GroundCalcFit" or "GroundCalcNoTilt" or "GeoNoFill"))
                            Record(key, status: LayoutStatus.Unresolved);
                        Record("SelHc", s.Hc);
                        if (s.WeakLayers is not { } weak || weak.Status == WeakStatus.Unsupported)
                            Record("SelWeak", status: LayoutStatus.Unresolved);
                        else
                        {
                            if (weak.Status == WeakStatus.NotApplicable) Record("SelWeakAbsent");
                            foreach (var row in weak.Rows)
                            {
                                string layer = $"{row.Name} · z={row.Z:G9}";
                                lines.Add(new(situation, target, null, "SelRoof", row.Z, Step: step, Material: layer));
                                Record("SelWeak", row.SigmaZ, row.Rz, row.Status switch
                                {
                                    WeakStatus.Passed when row.Rz is > 0 => LayoutStatus.Passed,
                                    WeakStatus.Failed => LayoutStatus.Failed,
                                    _ => LayoutStatus.Unresolved
                                });
                                lines[^1] = lines[^1] with { Material = layer };
                            }
                            if (weak.Status is WeakStatus.Missing or WeakStatus.Review)
                                Record("SelWeak", status: LayoutStatus.Unresolved);
                        }
                        settlements[f.Id] = s.Smm;
                        if (verificationGroup != null && !verificationGroup.Contains(f.Id))
                        {
                            Record("DefOutside", s.Smm, status: s.Smm < 0 ? LayoutStatus.Unresolved : LayoutStatus.Passed);
                            return;
                        }
                        Record("SelS", s.Smm, input.SettlementMm, s.Smm < 0 ? LayoutStatus.Unresolved : LayoutStatus.Passed);
                        if (verificationGroup != null && s.Warnings.Any(k => k is "GroundCalcFit" or "GroundCalcNoTilt"))
                        {
                            Record("SelI", status: LayoutStatus.Unresolved);
                            return;
                        }
                        Record("SelI", Math.Sqrt((s.TiltX ?? double.NaN) * (s.TiltX ?? double.NaN) + (s.TiltY ?? double.NaN) * (s.TiltY ?? double.NaN)), input.Tilt);
                    }
                    foreach (var pair in input.Pairs)
                    {
                        target = pair.A;
                        double distance = Distance(pair);
                        if (verificationGroup != null) Record("DefDistance", distance, other: pair.B);
                        if (settlements.TryGetValue(target, out double a) && settlements.TryGetValue(pair.B, out double other))
                            Record("SelDiff", Math.Abs(a - other) / (1000 * distance), pair.Limit, other: pair.B);
                        else
                            Record("SelDiff", limit: pair.Limit, status: LayoutStatus.Unresolved, other: pair.B);
                    }
                }
                if (steps.Length == 2)
                {
                    // Сравниваем одну и ту же проверку на обеих сетках. Независимые
                    // нарушения сохраняют силу даже при смене вывода по другой опоре.
                    var checks = lines.Skip(caseStart).Where(GridCheck)
                        .GroupBy(l => (l.Id, l.Other, l.Key, l.Material)).ToArray();
                    foreach (var check in checks)
                    {
                        var coarse = check.Where(l => l.Step == steps[0]).Select(l => l.Status).ToArray();
                        var fine = check.Where(l => l.Step == steps[1]).Select(l => l.Status);
                        if (incomplete?.Contains(check.Key.Id) == true && (coarse.Length == 0 || !fine.Any()))
                            continue;
                        if (coarse.SequenceEqual(fine))
                        {
                            failed |= coarse.Contains(LayoutStatus.Failed);
                            continue;
                        }
                        lines.Add(new(situation, check.Key.Id, check.Key.Other, "SelGridProblem",
                            Status: LayoutStatus.Unresolved, Material: check.Key.Material));
                    }
                    pending = -1;
                }
            }
        }
        catch (GroundInputException e)
        {
            if (e.Data["Foundation"] is int id) target = id;
            if (pending >= 0 && lines.Skip(pending).Any(l => GridCheck(l) && l.Status == LayoutStatus.Failed))
                Record("SelGridMissing", status: LayoutStatus.Unresolved);
            Record(e.Message, status: LayoutStatus.Unresolved);
            if (e.ContactError is { } issue)
                lines.Add(new(situation, target, null, "SelPoint", null, Status: LayoutStatus.Unresolved,
                    Material: $"X={issue.Point.X:G9}, Y={issue.Point.Y:G9}"));
        }
        // При незавершённом уточнении превышение на одной сетке остаётся в
        // ведомости, но не доказывает невозможность раскладки.
        failed |= lines.Any(l => l.Status == LayoutStatus.Failed && (!input.Options.BackfillStep.HasValue || !GridCheck(l)));
        var status = failed ? LayoutStatus.Failed :
            lines.Any(l => l.Status == LayoutStatus.Unresolved) ? LayoutStatus.Unresolved : LayoutStatus.Passed;
        return new(status, [.. lines]);
    }
}
