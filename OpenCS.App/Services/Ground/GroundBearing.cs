using System.Globalization;
using System.Text.Json;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Interpolation;

namespace OpenCS.Services.Ground;

public sealed record BearingRevision(int Format, int Method, DateTimeOffset Saved, string Input,
    string SiteData, BearingLine[]? Lines)
{
    public BearingStudy Restore() => Format == GroundBearing.Format
        ? JsonSerializer.Deserialize<BearingStudy>(Input) ?? throw new JsonException()
        : throw new NotSupportedException(nameof(Format));

    public bool Current(GroundSiteBundle site, BearingStudy study) =>
        Lines != null && Format == GroundBearing.Format && Method == GroundBearing.Method &&
        Input == JsonSerializer.Serialize(study) && SiteData == GroundBearing.Snapshot(site, study);
}

/// <summary>Снимок именно исходных данных. Задания и результаты второй группы в него не входят.</summary>
public static class GroundBearing
{
    public const int Format = 1, Method = 7;

    public static string Snapshot(GroundSiteBundle site, BearingStudy study)
    {
        var variants = study.Stages.Select(s=>s.Variant).ToHashSet();
        return JsonSerializer.Serialize(new
        {
            site.Site, site.Structures, site.FoundationsByStructure, site.Iges, site.Bores,
            site.PlanningByStructure, site.Pits, Natural=site.NaturalSurvey?.Triangles,
            Design=site.DesignSurvey?.Triangles, Variants=site.Variants.Where(v=>variants.Contains(v.Id))
        });
    }

    public static BearingRevision Capture(GroundSiteBundle site, BearingStudy study, bool run)
    {
        var feet = site.AllFoundations.Where(f=>f.StructureId==study.Structure).ToDictionary(f=>f.Id);
        var models=new Dictionary<Guid,DesignGeology>();
        Func<double,double,VirtualBorehole>? natural=null;
        var contacts=new Dictionary<(Guid?,int),BearingFoot>();
        var types=site.Iges.ToDictionary(i=>i.Id,i=>i.GroundTypeIdx);
        bool hasProfile=site.Bores.Any(b=>b.Layers.Count!=0);
        BearingFoot? Geometry(BearingStage stage,int id)
        {
            if (!feet.TryGetValue(id,out var f)) return null;
            try
            {
                GroundSelection.Original(f);
                if (stage.Variant is Guid key)
                {
                    var variant=site.Variants.FirstOrDefault(x=>x.Id==key && !x.Draft);
                    if (variant==null || GroundCalculationService.PreparationDepths(variant).ContainsKey(id)) return null;
                }
                var foot=new BearingFoot(f.B!.Value,f.L!.Value,f.AlfaDeg??0,f.Fl);
                if (!hasProfile && stage.Variant==null) return foot;
                var keyId=(stage.Variant,id);
                if (contacts.TryGetValue(keyId,out var cached)) return cached;
                CSgeometry.Vec2d? pointInReview=null;
                try
                {
                    DesignGeology? model=null;
                    if (stage.Variant is Guid v && !models.TryGetValue(v,out model))
                        models[v]=model=site.Design(site.Variants.Single(x=>x.Id==v));

                    int? Sample(double x,double y)
                    {
                        pointInReview=new(x,y);
                        var source=natural?.Invoke(x,y);
                        if (source==null || source.Layers.Count==0)
                        {
                            if (model?.RequiresProfile(new(x,y))==true)
                                throw new GroundInputException("GroundCalcDepth");
                            return null;
                        }
                        var column=model?.Evaluate(source);
                        if (column?.Preparation!=null)
                            throw new GroundInputException("GeoPreparation");
                        var profile=column?.Final ?? source;
                        if (f.Fl-profile.ZTop is double gap && gap>1e-6)
                            throw new GroundInputException("GeoContactGap")
                                { ContactError=new(new(x,y),"GeoContactGap",gap) };
                        return profile.Layers.FirstOrDefault(l=>l.AbsTop>=f.Fl && l.AbsBot<f.Fl)?.IgeId;
                    }

                    if (model?.CheckCoverage(f).FirstOrDefault() is { } uncovered)
                        return contacts[keyId]=foot with { SectionError=true,Issue=uncovered };

                    if (hasProfile) natural ??= site.Columns(null);
                    var center=Sample(f.X!.Value,f.Y!.Value);
                    foot=foot with { ContactIge=center,ContactType=center is int i ? types.GetValueOrDefault(i) : null };
                    foreach (var point in DesignGeology.ContactPoints(f,model))
                    {
                        var sample=Sample(point.X,point.Y);
                        if (sample is not int soil)
                        {
                            foot=foot with { Incomplete=true };
                            continue;
                        }
                        var first=center ?? foot.Fallback?.Ige;
                        if (soil==first || foot.Difference!=null) continue;
                        var observed=new ContactSample(point.X,point.Y,soil,types.GetValueOrDefault(soil));
                        if (first==null) foot=foot with { Fallback=observed };
                        else foot=foot with { Difference=observed };
                    }
                    return contacts[keyId]=foot;
                }
                catch (GroundInputException ex)
                {
                    var issue=ex.ContactError ?? (pointInReview is { } p ? new ContactIssue(p,ex.Message,null) : null);
                    return contacts[keyId]=foot with { SectionError=true,Issue=issue };
                }
            }
            catch (GroundInputException) { return null; }
        }
        var invalid = study.Stages.Where(s=>s.Variant is Guid id && !site.Variants.Any(v=>v.Id==id && !v.Draft))
            .Select(s=>s.Stage).ToHashSet();
        BearingLine Validate(BearingLine line)
        {
            List<string> gaps = [..line.Gaps];
            if (!feet.ContainsKey(line.Member)) gaps.Add("Members");
            if (invalid.Contains(line.Stage)) gaps.Add("Variant");
            return line with { Gaps=gaps.Distinct().ToArray() };
        }
        return new(Format, Method, DateTimeOffset.Now, JsonSerializer.Serialize(study), Snapshot(site,study),
            run ? BearingReview.Check(study,Geometry).Select(Validate).ToArray() : null);
    }

    /// <summary>Вставка в подготовленные строки. Сначала проверяем всю пачку, чтобы не потерять ручной ввод.</summary>
    public static void Merge(BearingStudy study, List<BearingLoad> incoming)
    {
        var ids=study.Members.ToHashSet();
        var existing=study.Loads.ToLookup(x=>(x.Stage,x.Member,x.Case));
        var seen=new HashSet<(string,int,string)>();
        foreach (var row in incoming)
        {
            var key=(row.Stage,row.Member,row.Case);
            var prior=existing[key].ToArray();
            if (!ids.Contains(row.Member) || !seen.Add(key) || prior.Length>1 ||
                prior.Any(l=>new[]{l.N,l.Qx,l.Qy,l.Mx,l.My,l.Mz}.Any(v=>v.HasValue) ||
                    l.Phi!=null && row.Phi!=null || l.WaterPressure!=null && row.WaterPressure!=null ||
                    l.ActiveForce!=null && row.ActiveForce!=null || l.ActiveHeight!=null && row.ActiveHeight!=null ||
                    l.PassiveForce!=null && row.PassiveForce!=null || l.PassiveHeight!=null && row.PassiveHeight!=null ||
                    l.Direction!=Motion.Unknown && row.Direction!=Motion.Unknown ||
                    l.PhiSource.Length>0 && row.PhiSource.Length>0 || l.PhiReason.Length>0 && row.PhiReason.Length>0 ||
                    l.Source.Length>0 && row.Source.Length>0 || l.SideSource.Length>0 && row.SideSource.Length>0))
                throw new InvalidOperationException(row.Member.ToString(CultureInfo.InvariantCulture));
        }
        foreach (var row in incoming)
        {
            var old=existing[(row.Stage,row.Member,row.Case)].SingleOrDefault();
            if (old==null) study.Loads.Add(row);
            else
            {
                (old.N,old.Qx,old.Qy,old.Mx,old.My,old.Mz)=(row.N,row.Qx,row.Qy,row.Mx,row.My,row.Mz);
                old.Phi??=row.Phi;
                if (old.PhiSource.Length==0) old.PhiSource=row.PhiSource;
                if (old.PhiReason.Length==0) old.PhiReason=row.PhiReason;
                old.WaterPressure??=row.WaterPressure;
                old.ActiveForce??=row.ActiveForce;
                old.ActiveHeight??=row.ActiveHeight;
                old.PassiveForce??=row.PassiveForce;
                old.PassiveHeight??=row.PassiveHeight;
                if (old.Direction==Motion.Unknown) old.Direction=row.Direction;
                if (old.Source.Length==0) old.Source=row.Source;
                if (old.SideSource.Length==0) old.SideSource=row.SideSource;
                old.Complete=Answer.Unknown;
            }
        }
    }

    /// <summary>TSV из таблицы. Заголовки задают порядок, единицы и состав фиксированы.</summary>
    public static List<BearingLoad> Parse(string text, string stage, string combination)
    {
        var lines=text.Replace("\r","").TrimEnd('\n').Split('\n');
        var columns=lines[0].Split('\t').Select(x=>x.Trim()).ToArray();
        string[] required=["ID","N","Qx","Qy","Mx","My","Mz"];
        string[] optional=["Phi","u","A","hA","P","hP","Direction","Source","SideSource","PhiSource","PhiReason"];
        var comparer=StringComparer.OrdinalIgnoreCase;
        if (lines.Length<2 || columns.Distinct(comparer).Count()!=columns.Length ||
            required.Except(columns,comparer).Any() || columns.Except(required.Concat(optional),comparer).Any())
            throw new FormatException("1");
        var map=required.Concat(optional).Select(k=>Array.FindIndex(columns,x=>string.Equals(x,k,StringComparison.OrdinalIgnoreCase))).ToArray();
        var result=new List<BearingLoad>();
        for (int i=1;i<lines.Length;i++)
        {
            var fields=lines[i].Split('\t');
            FormatException Invalid() => new((i+1).ToString(CultureInfo.InvariantCulture));
            if (fields.Length!=columns.Length || !int.TryParse(fields[map[0]],out var id)) throw Invalid();
            string Field(int n) => map[n]<0 ? "" : fields[map[n]].Trim();
            double? Number(int index)
            {
                string raw=Field(index);
                if (raw=="") return null;
                if (!double.TryParse(raw.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)
                    || !double.IsFinite(value)) throw Invalid();
                return value;
            }
            result.Add(new() { Stage=stage, Case=combination, Member=id, N=Number(1), Qx=Number(2),
                Qy=Number(3), Mx=Number(4), My=Number(5), Mz=Number(6), Phi=Number(7), WaterPressure=Number(8),
                ActiveForce=Number(9), ActiveHeight=Number(10), PassiveForce=Number(11), PassiveHeight=Number(12),
                Direction=Field(13).ToUpperInvariant() switch
                {
                    ""=>Motion.Unknown, "+X"=>Motion.PlusX, "-X"=>Motion.MinusX, "+Y"=>Motion.PlusY,
                    "-Y"=>Motion.MinusY, _=>throw Invalid()
                }, Source=Field(14), SideSource=Field(15), PhiSource=Field(16), PhiReason=Field(17) });
        }
        return result;
    }
}
