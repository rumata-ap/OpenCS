using CSground.Domain;

namespace CSground.Calculations.Sp22;

public enum Need { Open, Required, Clear, Exception }
public sealed record BearingLine(string Stage, int Member, string Case, Need Deformation, Need Bearing,
    Need Sliding, double? H, double? Ratio, double? Limit, string[] Reasons, string[] Triggers, string[] Gaps);

/// <summary>Маршрутизация по СП 22. Не вычисляет сопротивление и не подтверждает устойчивость.</summary>
public static class BearingReview
{
    static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);
    static bool Angle(double? value) => value is >= 0 and < 90;

    public static IEnumerable<BearingLine> Check(BearingStudy study)
    {
        var stages = study.Stages.ToLookup(x => x.Stage);
        var cases = study.Cases.ToLookup(x => x.Stage);
        var bySupport = study.Loads.ToLookup(x => (x.Stage,x.Member));
        var loads = study.Loads.ToLookup(x => (x.Stage,x.Member,x.Case));
        var local = study.Overrides.ToLookup(x => (x.Stage,x.Member));
        var soils = study.Soils.ToLookup(x => x.Stage);
        var members = study.Members.ToHashSet();
        var global = new List<string>();
        if (members.Count == 0 || members.Count != study.Members.Count) global.Add("Members");
        if (study.Overrides.Any(x => !members.Contains(x.Member) || !stages.Contains(x.Stage)) ||
            study.Soils.Any(x => x.Member.HasValue && !members.Contains(x.Member.Value) || !stages.Contains(x.Stage)) ||
            study.Cases.Any(x => !stages.Contains(x.Stage)) ||
            study.Loads.Any(x => !members.Contains(x.Member) || !stages.Contains(x.Stage))) global.Add("Orphan");
        if (Blank(study.Edition)) global.Add("Edition");
        bool category = study.Category is >=1 and <=3 && !Blank(study.CategorySource);
        if (!category) global.Add("Category");
        bool exception = study.UseException == Answer.Yes && category && study.Category < 3 &&
            study.AllPressures == Answer.Yes && study.Basis != ExceptionBasis.Unknown && !Blank(study.Proof);
        if (study.UseException == Answer.Yes && !exception) global.Add("Proof");

        foreach (var s in study.Stages.DefaultIfEmpty(new BearingStage()))
        foreach (var id in members.DefaultIfEmpty())
        {
            var reasons = new List<string>();
            var gaps = new List<string>(global);
            bool open = !category || Blank(s.Source) || Blank(s.Stage) || stages[s.Stage].Count()!=1;
            if (Blank(s.Source) || Blank(s.Stage) || stages[s.Stage].Count()!=1 || s.Kind==StageKind.Unknown)
                gaps.Add("Stage");
            if (s.Natural != (s.Variant.HasValue ? Answer.No : Answer.Yes)) gaps.Add("Variant");
            if (Blank(s.Works) || Blank(s.Water) || Blank(s.Interaction) || Blank(s.Contact)) gaps.Add("Works");
            if (s.Mu is <0 || s.Mu is double mu && !double.IsFinite(mu)) gaps.Add("Mu");
            var overrides = local[(s.Stage,id)].ToArray();
            if (overrides.Length>1 || overrides.Any(o=>Blank(o.Source))) { gaps.Add("Override"); open=true; }
            Answer Get(Func<BearingAnswers,Answer> read)
            {
                var values = overrides.Select(read).Where(x=>x!=Answer.Unknown).Distinct().ToArray();
                return values.Contains(Answer.Yes) ? Answer.Yes : values.FirstOrDefault(read(s));
            }
            void Rule(Answer answer, string code, string field, bool evidence=false)
            {
                if (answer==Answer.Yes || evidence) reasons.Add(code);
                if (answer==Answer.Unknown) { gaps.Add(field); open=true; }
                if (answer==Answer.No && evidence) gaps.Add("Conflict");
            }
            Rule(Get(x=>x.Significant),"5.1.9а","Significant");
            Rule(Get(x=>x.Slope),"5.1.9б","Slope");
            Rule(Get(x=>x.NearbyPit),"5.1.9в","NearbyPit");
            if (reasons.Count>0 && Blank(s.Measures) && overrides.All(o=>Blank(o.Measures))) gaps.Add("Measures");
            var layers = soils[s.Stage].Where(x=>x.Member==null || x.Member==id).ToArray();
            if (layers.Length==0) gaps.Add("Layer");
            bool slow=false, rock=false;
            foreach (var t in layers)
            {
                bool organic=t.Kind is SoilFamily.Organic or SoilFamily.OrganoMineral;
                rock |= t.Kind==SoilFamily.Rock;
                if (Blank(t.Layer) || Blank(t.Source) || Blank(t.Bound) || Blank(t.State) ||
                    !(t.Top>t.Bottom) || t.Kind==SoilFamily.Unknown || !(t.Gamma>0) ||
                    (t.Kind==SoilFamily.Rock ? !(t.Rc>0) : !Angle(t.Phi) || !(t.C>=0)) ||
                    t.Cu<0 || t.Sr is <0 or >1 || t.Cv<0) gaps.Add("SoilData");
                if (organic && t.Saturated==Answer.Yes) reasons.Add("6.4.16");
                if (!organic && t.Kind!=SoilFamily.Clay) continue;
                if (t.Saturated==Answer.Unknown || t.Slow==Answer.Unknown || t.Sr==null || t.Cv==null)
                    gaps.Add("Consolidation");
                if (t.Saturated==Answer.Yes && t.Slow==Answer.Yes && t.Sr>=.85 && t.Cv<=1e7)
                {
                    slow=true;
                    reasons.Add("5.7.5");
                    if (t.U==null || t.Cu==null) gaps.Add("Pore");
                }
            }
            Rule(Get(x=>x.SlowLayer),"5.1.9г","SlowLayer",slow);
            Rule(Get(x=>x.Rock),"5.1.9д","Rock",rock);
            if (study.Category==3) reasons.Add("5.1.9е");
            Rule(Get(x=>x.Reconstruction),"5.1.9ж","Reconstruction");
            Rule(s.BeforeFill,"5.1.9","BeforeFill",s.Kind==StageKind.OpenPit);
            if (s.BeforeFill==Answer.Yes && !study.Stages.Any(x=>x.Kind==StageKind.OpenPit &&
                cases[x.Stage].Any(c=>c.Combination==Combination.Basic && !Blank(c.Case) &&
                    loads[(x.Stage,id,c.Case)].Any(l=>l.N.HasValue && l.Qx.HasValue && l.Qy.HasValue))))
                gaps.Add("Construction");
            if (!Blank(s.OtherRule) || overrides.Any(o=>!Blank(o.OtherRule))) reasons.Add("OtherRule");
            var registry=cases[s.Stage].ToLookup(x=>x.Case);
            bool quake=cases[s.Stage].Any(x=>x.Combination==Combination.Earthquake);
            Rule(s.Seismic,"6.13.2–3","Seismic",quake);
            if (s.Special==Answer.Unknown) gaps.Add("Special");
            if (!cases[s.Stage].Any(x=>x.Combination==Combination.Basic)) gaps.Add("Basic");
            bool special=cases[s.Stage].Any(x=>x.Combination is Combination.Special or Combination.Earthquake);
            if (s.Special==Answer.No && (special || s.Seismic==Answer.Yes)) gaps.Add("Conflict");
            if (s.Special==Answer.Yes && !special || s.Seismic==Answer.Yes && !quake) gaps.Add("SpecialCase");
            var names=registry.Select(g=>g.Key).Union(bySupport[(s.Stage,id)]
                .Select(x=>x.Case)).DefaultIfEmpty("");
            foreach (var name in names)
            {
                var entries=registry[name].ToArray();
                var rows=loads[(s.Stage,id,name)].ToArray();
                var errors=new List<string>(gaps);
                if (entries.Length==0 || Blank(name)) errors.Add("Undeclared");
                if (entries.Length>1 || rows.Length>1) errors.Add("Duplicate");
                if (rows.Length==0) errors.Add("Missing");
                foreach (var c in entries)
                {
                    if (c.Combination==Combination.Unknown || Blank(c.Source) || Blank(c.Axes) || Blank(c.Point) ||
                        Blank(c.Duration) || Blank(c.Factors) || Blank(c.Composition)) errors.Add("CaseData");
                    var modes=new[]{c.FootWeight,c.SoilWeight,c.Uplift,c.Active,c.Passive,c.Links};
                    if (modes.Contains(Inclusion.Unknown)) errors.Add("Composition");
                    if (modes.Contains(Inclusion.Separate) || c.Passive==Inclusion.Included) errors.Add("Separate");
                    if (s.Kind==StageKind.OpenPit && c.Passive!=Inclusion.Absent) errors.Add("Passive");
                }
                foreach (var row in rows.DefaultIfEmpty(new BearingLoad()))
                {
                    var issues=new List<string>(errors);
                    var triggers=new List<string>();
                    if (Blank(row.Source) || row.Complete!=Answer.Yes ||
                        new[]{row.N,row.Qx,row.Qy,row.Mx,row.My,row.Mz}.Any(v=>v==null || !double.IsFinite(v.Value)))
                        issues.Add("LoadData");
                    if (row.Mz is not null and not 0) issues.Add("Mz");
                    double? h=row.Qx is double x && row.Qy is double y ? double.Hypot(x,y) : null;
                    bool horizontal=h>0 || row.Horizontal==Answer.Yes;
                    if (row.Horizontal==Answer.Unknown) issues.Add("Horizontal");
                    if (h>0 && row.Horizontal==Answer.No) issues.Add("Conflict");
                    if (row.N<=0) issues.Add("Compression");
                    bool ready=row.Complete==Answer.Yes && !Blank(row.Source) && !errors.Contains("Separate");
                    double? ratio=ready && row.N>0 ? h/row.N : null;
                    double? limit=Angle(row.Phi) ? Math.Sin(row.Phi!.Value*Math.PI/180) : null;
                    bool resolved=ready && h==0 && row.Horizontal==Answer.No;
                    if (horizontal)
                    {
                        if (h==0) issues.Add("Balance");
                        if (limit==null) issues.Add("Phi");
                        // Равенство и ближайшее представимое число у границы не разрешают (5.32).
                        bool strict=ratio is double r && limit is double l && r<Math.BitDecrement(l);
                        if (ratio.HasValue && limit.HasValue && !strict && h>0) triggers.Add("(5.35)");
                        if (Get(a=>a.Weak)==Answer.Yes) triggers.Add("5.7.13");
                        if (Get(a=>a.Unstable)==Answer.Yes) triggers.Add("5.7.14");
                        if (entries.Any(c=>c.Combination==Combination.Earthquake)) triggers.Add("6.13");
                        if (Get(a=>a.Weak)==Answer.Unknown) issues.Add("Weak");
                        if (Get(a=>a.Unstable)==Answer.Unknown) issues.Add("Unstable");
                        resolved=h>0 && strict && Get(a=>a.Weak)==Answer.No && Get(a=>a.Unstable)==Answer.No
                            && !Blank(s.Source) && !issues.Contains("Override") &&
                            (s.Seismic==Answer.No || entries is [{ Combination: Combination.Basic }]);
                        if (s.Mu==null) issues.Add("Mu");
                    }
                    if (issues.Any(x=>x is "Undeclared" or "Duplicate" or "CaseData" or "Composition" or "Balance"))
                        resolved=false;
                    yield return new(s.Stage,id,name,exception ? Need.Exception : Need.Required,
                        reasons.Count>0 ? Need.Required : open ? Need.Open : Need.Clear,
                        triggers.Count>0 ? Need.Required : resolved ? Need.Clear : Need.Open,
                        h,ratio,limit,reasons.Distinct().ToArray(),triggers.ToArray(),issues.Distinct().ToArray());
                }
            }
        }
    }
}
