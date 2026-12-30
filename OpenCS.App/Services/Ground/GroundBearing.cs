using System.Globalization;
using System.Text.Json;
using CSground.Calculations.Sp22;
using CSground.Domain;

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
    public const int Format = 1, Method = 1;

    internal static string Snapshot(GroundSiteBundle site, BearingStudy study)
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
        var ids = site.AllFoundations.Where(f=>f.StructureId==study.Structure).Select(f=>f.Id).ToHashSet();
        var invalid = study.Stages.Where(s=>s.Variant is Guid id && !site.Variants.Any(v=>v.Id==id && !v.Draft))
            .Select(s=>s.Stage).ToHashSet();
        BearingLine Validate(BearingLine line)
        {
            List<string> gaps = [..line.Gaps];
            if (!ids.Contains(line.Member)) gaps.Add("Members");
            if (invalid.Contains(line.Stage)) gaps.Add("Variant");
            return line with { Gaps=gaps.Distinct().ToArray() };
        }
        return new(Format, Method, DateTimeOffset.Now, JsonSerializer.Serialize(study), Snapshot(site,study),
            run ? BearingReview.Check(study).Select(Validate).ToArray() : null);
    }

    /// <summary>TSV из таблицы. Заголовки задают порядок, единицы и состав фиксированы.</summary>
    public static List<BearingLoad> Parse(string text, string stage, string combination)
    {
        var lines=text.Replace("\r","").TrimEnd('\n').Split('\n');
        var columns=lines[0].Split('\t').Select(x=>x.Trim()).ToArray();
        string[] required=["ID","N","Qx","Qy","Mx","My","Mz"];
        if (lines.Length<2 || columns.Length!=required.Length || required.Except(columns,StringComparer.OrdinalIgnoreCase).Any())
            throw new FormatException("1");
        var map=required.Select(k=>Array.FindIndex(columns,x=>string.Equals(x,k,StringComparison.OrdinalIgnoreCase))).ToArray();
        var result=new List<BearingLoad>();
        for (int i=1;i<lines.Length;i++)
        {
            var fields=lines[i].Split('\t');
            FormatException Invalid() => new((i+1).ToString(CultureInfo.InvariantCulture));
            if (fields.Length!=columns.Length || !int.TryParse(fields[map[0]],out var id)) throw Invalid();
            double? Number(int index)
            {
                string raw=fields[map[index]].Trim();
                if (raw=="") return null;
                if (!double.TryParse(raw.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)
                    || !double.IsFinite(value)) throw Invalid();
                return value;
            }
            result.Add(new() { Stage=stage, Case=combination, Member=id, N=Number(1), Qx=Number(2),
                Qy=Number(3), Mx=Number(4), My=Number(5), Mz=Number(6) });
        }
        return result;
    }
}
