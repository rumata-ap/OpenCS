using System.Globalization;
using System.IO;
using System.Text;
using CSground.Domain;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>CSV импорт и экспорт таблиц подсистемы «Грунт» (разделитель ';', UTF-8 BOM, InvariantCulture).</summary>
public sealed class GroundCsvCodec(DatabaseService db)
{
    static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    static readonly Encoding Utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    static string F(double? v) => v?.ToString("G", Ci) ?? "";
    static double? Pd(string s) => double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, Ci, out var v) ? v : null;
    static double D(string s, double def = 0) => Pd(s) ?? def;
    static int Pi(string s, int def = 0) => int.TryParse(s.Trim(), NumberStyles.Integer, Ci, out var v) ? v : def;
    static string Esc(string? s)
    {
        var v = s ?? "";
        return v.Contains(';') || v.Contains('"') || v.Contains('\n')
            ? $"\"{v.Replace("\"", "\"\"")}\""
            : v;
    }

    static string[] SplitCsvLine(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else sb.Append(ch);
            }
            else
            {
                if (ch == '"') inQuotes = true;
                else if (ch == ';') { result.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
        }
        result.Add(sb.ToString());
        return result.ToArray();
    }

    /// <summary>Импортирует CSV-таблицу указанного вида в площадку. Возвращает количество добавленных строк.</summary>
    public int Import(int siteId, string kind, string filePath)
    {
        var lines = File.ReadAllLines(filePath, Encoding.UTF8)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();
        if (lines.Count <= 1)
            return 0;

        var data = lines.Skip(1).Select(SplitCsvLine).ToList();
        return kind.Trim().ToLowerInvariant() switch
        {
            "iges" => ImportIges(siteId, data),
            "bores" => ImportBores(siteId, data),
            "layers" => ImportLayers(siteId, data),
            "foundations" => ImportFoundations(siteId, data),
            "loads" => ImportLoads(siteId, data),
            "piles" => ImportPiles(siteId, data),
            _ => throw new ArgumentException(string.Format(Loc.S("CliErrGroundInvalidKind"), kind), nameof(kind))
        };
    }

    /// <summary>Экспортирует таблицу, виртуальную скважину или профиль разреза в CSV.</summary>
    public void Export(int siteId, string kind, string filePath, int? targetId = null, double? x = null, double? y = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        switch (kind.Trim().ToLowerInvariant())
        {
            case "iges":
                sb.AppendLine("num;code;description;ground_type;ro_ii;fi_ii;c_ii;e;nu;ys;ke;il;r0;w_saturation;color");
                foreach (var i in db.GetGroundIges(siteId))
                    sb.AppendLine($"{i.Num};{Esc(i.Code)};{Esc(i.Description)};{Esc(i.GroundType)};{F(i.RoII)};{F(i.FiII)};{F(i.CII)};{F(i.E)};{F(i.Nu)};{F(i.Ys)};{F(i.Ke)};{F(i.IL)};{F(i.R0)};{(i.WSaturation ? 1 : 0)};{Esc(i.Color)}");
                break;

            case "bores":
                sb.AppendLine("num;name;x;y;z_top;wl;dz;description");
                foreach (var b in db.GetGroundBores(siteId, includeLayers: false))
                    sb.AppendLine($"{b.Num};{Esc(b.Name)};{F(b.X)};{F(b.Y)};{F(b.ZTop)};{F(b.Wl)};{F(b.Dz)};{Esc(b.Description)}");
                break;

            case "layers":
                sb.AppendLine("bore_name;sort_order;ige_code;depth_from;depth_to;description");
                var igeCodes = db.GetGroundIges(siteId).ToDictionary(i => i.Id, i => i.Code);
                foreach (var b in db.GetGroundBores(siteId, includeLayers: true))
                    foreach (var l in b.Layers)
                        sb.AppendLine($"{Esc(b.Name)};{l.SortOrder};{Esc(igeCodes.GetValueOrDefault(l.IgeId, l.IgeId.ToString(Ci)))};{F(l.DepthFrom)};{F(l.DepthTo)};{Esc(l.Description)}");
                break;

            case "foundations":
                sb.AppendLine("num;name;kind;x;y;b;l;d1;fl;h;alfa_deg;basement");
                foreach (var f in db.GetGroundFoundationsBySite(siteId))
                    sb.AppendLine($"{f.Num};{Esc(f.Name)};{f.Kind.ToDbCode()};{F(f.X)};{F(f.Y)};{F(f.B)};{F(f.L)};{F(f.D1)};{F(f.Fl)};{F(f.H)};{F(f.AlfaDeg)};{(f.Basement ? 1 : 0)}");
                break;

            case "loads":
                sb.AppendLine("foundation_name;num;name;n;mx;my;qx;qy;q;in_foot");
                foreach (var f in db.GetGroundFoundationsBySite(siteId))
                    foreach (var l in db.GetGroundFoundationLoads(f.Id))
                        sb.AppendLine($"{Esc(f.Name)};{l.Num};{Esc(l.Name)};{F(l.N)};{F(l.Mx)};{F(l.My)};{F(l.Qx)};{F(l.Qy)};{F(l.Q)};{(l.InFoot ? 1 : 0)}");
                break;

            case "piles":
                sb.AppendLine("foundation_name;num;name;x;y;pile_type;section_shape;size_a;size_b;length_m;z_head;z_tip;working_mode");
                foreach (var f in db.GetGroundFoundationsBySite(siteId))
                    foreach (var p in db.GetGroundPiles(f.Id))
                        sb.AppendLine($"{Esc(f.Name)};{p.Num};{Esc(p.Name)};{F(p.X)};{F(p.Y)};{p.PileType.ToDbCode()};{p.SectionShape.ToDbCode()};{F(p.SizeA)};{F(p.SizeB)};{F(p.LengthM)};{F(p.ZHead)};{F(p.ZTip)};{p.WorkingMode.ToDbCode()}");
                break;

            case "virtual":
                var interp = new GroundInterpolationService(db);
                var vb = interp.InterpolatePoint(siteId, x ?? 0.0, y ?? 0.0);
                sb.AppendLine("x;y;z_top;wl;ige_id;ige_name;depth_from;depth_to;abs_top;abs_bot;thickness");
                foreach (var l in vb.Layers)
                    sb.AppendLine($"{F(vb.X)};{F(vb.Y)};{F(vb.ZTop)};{F(vb.Wl)};{l.IgeId};{Esc(l.Name)};{F(l.DepthFrom)};{F(l.DepthTo)};{F(l.AbsTop)};{F(l.AbsBot)};{F(l.Thickness)}");
                break;

            case "section":
                var secSvc = new GroundInterpolationService(db);
                var secId = targetId ?? db.GetGroundSections(siteId).FirstOrDefault()?.Id
                    ?? throw new InvalidOperationException(Loc.S("GroundErrSectionNotFound"));
                var prof = secSvc.BuildSection(siteId, secId);
                sb.AppendLine("distance;x;y;z_top;wl;ige_id;ige_name;abs_top;abs_bot");
                foreach (var st in prof.Stations)
                    foreach (var l in st.Borehole.Layers)
                        sb.AppendLine($"{F(st.Distance)};{F(st.X)};{F(st.Y)};{F(st.Borehole.ZTop)};{F(st.Borehole.Wl)};{l.IgeId};{Esc(l.Name)};{F(l.AbsTop)};{F(l.AbsBot)}");
                break;

            default:
                throw new ArgumentException(string.Format(Loc.S("CliErrGroundInvalidKind"), kind), nameof(kind));
        }

        File.WriteAllText(filePath, sb.ToString(), Utf8Bom);
    }

    int ImportIges(int siteId, List<string[]> rows)
    {
        var count = 0;
        var nextNum = db.GetGroundIges(siteId).Select(i => i.Num).DefaultIfEmpty(0).Max() + 1;
        foreach (var r in rows)
        {
            if (r.Length < 3) continue;
            string Get(int idx) => idx < r.Length ? r[idx] : "";
            var ige = new GroundIge
            {
                SiteId = siteId,
                Num = Pi(Get(0), nextNum++),
                Code = Get(1),
                Description = Get(2),
                GroundType = Get(3),
                RoII = Pd(Get(4)),
                FiII = Pd(Get(5)),
                CII = Pd(Get(6)),
                E = Pd(Get(7)),
                Nu = Pd(Get(8)),
                Ys = Pd(Get(9)),
                Ke = Pd(Get(10)),
                IL = Pd(Get(11)),
                R0 = Pd(Get(12)),
                WSaturation = Pi(Get(13)) != 0,
                Color = IgePalette.Resolve(Get(14), count + 1)
            };
            db.InsertGroundIge(ige);
            count++;
        }
        return count;
    }

    int ImportBores(int siteId, List<string[]> rows)
    {
        var count = 0;
        var nextNum = db.GetGroundBores(siteId, false).Select(b => b.Num).DefaultIfEmpty(0).Max() + 1;
        foreach (var r in rows)
        {
            if (r.Length < 5) continue;
            string Get(int idx) => idx < r.Length ? r[idx] : "";
            db.InsertGroundBore(new GroundBore
            {
                SiteId = siteId,
                Num = Pi(Get(0), nextNum++),
                Name = Get(1),
                X = D(Get(2)),
                Y = D(Get(3)),
                ZTop = D(Get(4)),
                Wl = Pd(Get(5)),
                Dz = D(Get(6)),
                Description = Get(7)
            });
            count++;
        }
        return count;
    }

    int ImportLayers(int siteId, List<string[]> rows)
    {
        var bores = db.GetGroundBores(siteId, false).ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
        var iges = db.GetGroundIges(siteId).ToDictionary(i => i.Code, StringComparer.OrdinalIgnoreCase);
        var grouped = new Dictionary<int, List<GroundBoreLayer>>();
        var count = 0;

        foreach (var r in rows)
        {
            if (r.Length < 5) continue;
            if (!bores.TryGetValue(r[0].Trim(), out var bore)) continue;
            var igeCode = r[2].Trim();
            var igeId = iges.TryGetValue(igeCode, out var ige) ? ige.Id : Pi(igeCode);
            if (igeId <= 0) continue;

            if (!grouped.TryGetValue(bore.Id, out var list))
                grouped[bore.Id] = list = [];

            list.Add(new GroundBoreLayer
            {
                BoreId = bore.Id,
                SortOrder = Pi(r[1], list.Count),
                IgeId = igeId,
                DepthFrom = D(r[3]),
                DepthTo = D(r[4]),
                Description = r.Length > 5 ? r[5] : ""
            });
            count++;
        }

        foreach (var (boreId, list) in grouped)
            db.ReplaceGroundBoreLayers(boreId, list.OrderBy(l => l.SortOrder).ToList());
        return count;
    }

    int ImportFoundations(int siteId, List<string[]> rows)
    {
        var st = db.GetGroundStructures(siteId).FirstOrDefault()
            ?? throw new InvalidOperationException(Loc.S("GroundErrStructureNotFound"));
        var nextNum = db.GetGroundFoundations(st.Id).Select(f => f.Num).DefaultIfEmpty(0).Max() + 1;
        var count = 0;
        foreach (var r in rows)
        {
            if (r.Length < 3) continue;
            string Get(int idx) => idx < r.Length ? r[idx] : "";
            db.InsertGroundFoundation(new GroundFoundation
            {
                StructureId = st.Id,
                Num = Pi(Get(0), nextNum++),
                Name = Get(1),
                Kind = GroundEnumCodes.ParseFoundationKind(Get(2)),
                X = Pd(Get(3)),
                Y = Pd(Get(4)),
                B = Pd(Get(5)),
                L = Pd(Get(6)),
                D1 = Pd(Get(7)),
                Fl = Pd(Get(8)),
                H = Pd(Get(9)),
                AlfaDeg = Pd(Get(10)),
                Basement = Pi(Get(11)) != 0
            });
            count++;
        }
        return count;
    }

    int ImportLoads(int siteId, List<string[]> rows)
    {
        var founds = db.GetGroundFoundationsBySite(siteId).ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var r in rows)
        {
            if (r.Length < 4) continue;
            if (!founds.TryGetValue(r[0].Trim(), out var f)) continue;
            string Get(int idx) => idx < r.Length ? r[idx] : "";
            db.InsertGroundFoundationLoad(new GroundFoundationLoad
            {
                FoundationId = f.Id,
                Num = Pi(Get(1), count + 1),
                Name = Get(2),
                N = D(Get(3)),
                Mx = D(Get(4)),
                My = D(Get(5)),
                Qx = D(Get(6)),
                Qy = D(Get(7)),
                Q = D(Get(8)),
                InFoot = Pi(Get(9)) != 0
            });
            count++;
        }
        return count;
    }

    int ImportPiles(int siteId, List<string[]> rows)
    {
        var founds = db.GetGroundFoundationsBySite(siteId).ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var r in rows)
        {
            if (r.Length < 5) continue;
            if (!founds.TryGetValue(r[0].Trim(), out var f)) continue;
            string Get(int idx) => idx < r.Length ? r[idx] : "";
            db.InsertGroundPile(new GroundPile
            {
                FoundationId = f.Id,
                Num = Pi(Get(1), count + 1),
                Name = Get(2),
                X = D(Get(3)),
                Y = D(Get(4)),
                PileType = GroundEnumCodes.ParsePileType(Get(5)),
                SectionShape = GroundEnumCodes.ParsePileSectionShape(Get(6)),
                SizeA = D(Get(7), 0.3),
                SizeB = D(Get(8), 0.3),
                LengthM = D(Get(9), 10.0),
                ZHead = Pd(Get(10)),
                ZTip = Pd(Get(11)),
                WorkingMode = GroundEnumCodes.ParsePileWorkingMode(Get(12))
            });
            count++;
        }
        return count;
    }
}
