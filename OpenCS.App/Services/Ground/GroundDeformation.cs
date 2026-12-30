using CSground.Calculations;
using CSground.Domain;
using CSground.Calculations.Sp22;

namespace OpenCS.Services.Ground;

public sealed record DeformationLoad(int Id, int? LoadId, string Situation, bool Derived);
public sealed record DeformationPair(int A, int B, double? Limit, string Source);
public sealed record DeformationInput(SelectionSettings Settings, DeformationLoad[] Loads,
    DeformationPair[] Pairs, string SettlementSource, string TiltSource, string CaseSource, int[]? Members = null);
public sealed record DeformationReport(DeformationInput Input, string Snapshot, LayoutStatus Status,
    SelectionLine[] Lines, SelectionLine[] Governing, int SkippedLoads, long MissingPairs, int Revision = 0)
{
    public bool Current(GroundSiteBundle site) =>
        Revision == 1 && Snapshot == GroundCalculationService.Snapshot(site, Input.Settings.Options);

    public string Source(SelectionLine line) => line.Key switch
    {
        "SelS" => Input.SettlementSource,
        "SelI" => Input.TiltSource,
        "SelDiff" or "DefExcluded" => Input.Pairs.First(p => p.A == line.Id && p.B == line.Other).Source,
        _ => ""
    };
}

/// <summary>Поверка неизменной площадки. Каждая ситуация имеет собственное поле нагрузок.</summary>
public static class GroundDeformation
{
    public static DeformationReport Run(GroundSiteBundle site, DeformationInput input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var all = site.AllFoundations.OrderBy(f => f.Id).ToDictionary(f => f.Id);
        var ids = all.Keys.ToArray();
        var group = input.Members ?? ids;
        var members = group.ToHashSet();
        if (group.Length == 0 || members.Count != group.Length || group.Any(id => !all.ContainsKey(id)))
            throw new GroundInputException("DefGroupHelp");
        var cfg = input.Settings;
        static bool Positive(double x) => x > 0 && double.IsFinite(x);
        if (ids.Length == 0 || !Positive(cfg.SettlementMm) || !Positive(cfg.Tilt) ||
            new[] { input.SettlementSource, input.TiltSource, input.CaseSource }.Any(string.IsNullOrWhiteSpace))
            throw new GroundInputException("DefSources");
        var pairs = new HashSet<(int, int)>();
        var lines = new List<SelectionLine>();
        foreach (var p in input.Pairs)
        {
            if (!all.ContainsKey(p.A) || !all.ContainsKey(p.B) || p.A == p.B ||
                (!members.Contains(p.A) && !members.Contains(p.B)) ||
                !pairs.Add((Math.Min(p.A,p.B), Math.Max(p.A,p.B))) ||
                string.IsNullOrWhiteSpace(p.Source) || p.Limit is double limit && !Positive(limit))
                throw new GroundInputException("DefPairHelp");
            if (p.Limit == null)
                lines.Add(new("", p.A, p.B, "DefExcluded", Status: LayoutStatus.Unresolved));
        }
        cfg = cfg with { Pairs = input.Pairs.Where(p => p.Limit.HasValue)
            .Select(p => new SettlementPair(p.A, p.B, p.Limit!.Value)).ToArray() };
        long missing = (long)group.Length * (group.Length - 1) / 2 -
            pairs.Count(p => members.Contains(p.Item1) && members.Contains(p.Item2));
        var inside = group.Order().ToArray();
        // Выводим первые пропуски без разворачивания большой площадки в таблицу O(n²).
        int remaining = (int)Math.Min(missing, 100);
        for (int i = 0; i < inside.Length && remaining > 0; i++)
            for (int j = i + 1; j < inside.Length && remaining > 0; j++)
                if (!pairs.Contains((inside[i], inside[j])))
                {
                    lines.Add(new("", inside[i], inside[j], "DefNoPair", Status: LayoutStatus.Unresolved));
                    remaining--;
                }

        var rows = input.Loads;
        var expected = ids.SelectMany(id => (site.LoadsByFoundation.GetValueOrDefault(id) ?? [])
            .DefaultIfEmpty().Select(l => (id, l?.Id))).ToHashSet();
        if (rows.Length != expected.Count || rows.Any(r => !expected.Remove((r.Id, r.LoadId))))
            throw new GroundInputException("SelCase");
        int skipped = 0;
        foreach (var r in rows.Where(r => !r.LoadId.HasValue || string.IsNullOrWhiteSpace(r.Situation)))
        {
            lines.Add(new(r.Situation, r.Id, null, "DefSkipped", Status: LayoutStatus.Unresolved, Material: r.LoadId?.ToString()));
            skipped++;
        }
        var situations = rows.Where(r => !string.IsNullOrWhiteSpace(r.Situation))
            .GroupBy(r => r.Situation.Trim(), StringComparer.OrdinalIgnoreCase).ToArray();
        bool failed = false, open = skipped > 0 || missing > 0 || pairs.Count != cfg.Pairs.Length || situations.Length == 0;
        foreach (var c in situations)
        {
            token.ThrowIfCancellationRequested();
            var loads = c.Where(l => l.LoadId.HasValue).ToLookup(l => l.Id);
            var gaps = ids.Where(id => loads[id].Count() != 1).ToArray();
            if (gaps.Length > 0)
            {
                foreach (int id in gaps)
                    lines.Add(new(c.Key, id, null, loads[id].Any() ? "DefDuplicate" : "DefMissing", Status: LayoutStatus.Unresolved));
                open = true;
                continue;
            }
            var situation = new SelectionCase(c.Key, ids.ToDictionary(id => id, id => loads[id].Single().LoadId!.Value),
                DerivedPressure: c.Where(l => l.Derived).Select(l => l.Id).ToHashSet());
            try
            {
                var result = GroundSelection.CheckOriginal(site, situation, cfg, members, token);
                failed |= result.Status == LayoutStatus.Failed;
                open |= result.Status == LayoutStatus.Unresolved;
                foreach (var line in result.Details)
                {
                    var item = line with { Situation = c.Key };
                    if (item.Value is double v && !double.IsFinite(v)) item = item with { Value = null };
                    lines.Add(item);
                }
            }
            catch (GroundInputException e)
            {
                lines.Add(new(c.Key, e.Data["Foundation"] as int? ?? 0, null, e.Message, Status: LayoutStatus.Unresolved));
                open = true;
            }
        }
        var governing = lines.Where(l => l.Key is "SelS" or "SelI" or "SelDiff" &&
                l.Status != LayoutStatus.Unresolved && l.Value.HasValue)
            .GroupBy(l => (l.Key, l.Id, l.Other))
            .Select(g => g.MaxBy(l => l.Value)!).OrderByDescending(l => l.Value / l.Limit).ToArray();
        return new(input with { Settings = cfg, Members = group }, GroundCalculationService.Snapshot(site, cfg.Options),
            failed ? LayoutStatus.Failed : open ? LayoutStatus.Unresolved : LayoutStatus.Passed,
            [.. lines], governing, skipped, missing, Revision: 1);
    }
}
