using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;

namespace CSground.Formats.Sld;

/// <summary>Контейнер площадки, полученной при импорте или подготовленной к экспорту в ЛИРА .sld.</summary>
public sealed class SldMappedSite
{
    public GroundSite Site { get; set; } = new();
    public SldSiteMeta Meta { get; set; } = new();
    public List<GroundIge> Iges { get; set; } = [];
    public List<GroundBore> Bores { get; set; } = [];
    public GroundStructure Structure { get; set; } = new();
    public List<GroundFoundation> Foundations { get; set; } = [];
    public List<GroundFoundationLoad> Loads { get; set; } = [];
}

/// <summary>Двунаправленный маппер между бинарной моделью ЛИРА-ГРУНТ (тс, м) и доменом CSground (СИ).</summary>
public static class SldSiteMapper
{
    /// <summary>Преобразует документ ЛИРА .sld в структуру площадки CSground (единицы СИ).</summary>
    public static SldMappedSite FromSoilDocument(SoilDocument doc, string siteName)
    {
        var meta = new SldSiteMeta
        {
            Header = doc.Header,
            Version = doc.Version,
            NormativeCode = doc.NormativeCode,
            LimitDepth = doc.LimitDepth,
            F2 = doc.F2,
            P3e6 = doc.P3e6,
            Lambda = doc.Lambda,
            U1 = doc.U1,
            U2 = doc.U2,
            U3 = doc.U3,
            U4 = doc.U4,
            UShortVal = doc.UShortVal,
            TrailingDataBase64 = doc.TrailingData is { Length: > 0 } ? Convert.ToBase64String(doc.TrailingData) : null
        };

        var iges = new List<GroundIge>(doc.SoilTypes.Count);
        var igeMap = new Dictionary<int, int>();
        for (var i = 0; i < doc.SoilTypes.Count; i++)
        {
            var st = doc.SoilTypes[i];
            var localId = st.Id > 0 ? st.Id : i + 1;
            igeMap[st.Id] = localId;

            iges.Add(new GroundIge
            {
                Id = localId,
                Num = localId,
                Code = string.IsNullOrWhiteSpace(st.Code) ? $"ИГЭ-{localId}" : st.Code,
                Description = st.Name,
                Color = IgePalette.FromColorRef(st.Color),
                E = Math.Round(GroundUnits.TfPerM2ToMpa(st.E), 4),
                Nu = Math.Round(st.Nu, 4),
                RoII = Math.Round(GroundUnits.TfPerM3ToKnPerM3(st.Gamma), 4),
                CII = Math.Round(GroundUnits.TfPerM2ToKpa(st.C), 4),
                FiII = Math.Round(st.Phi, 4),
                R0 = st.LimitPressure > 0 ? Math.Round(GroundUnits.TfPerM2ToKpa(st.LimitPressure), 4) : null
            });
        }

        var bores = new List<GroundBore>(doc.Drills.Count);
        for (var i = 0; i < doc.Drills.Count; i++)
        {
            var d = doc.Drills[i];
            var drillNum = d.Id > 0 ? d.Id : i + 1;
            var bore = new GroundBore
            {
                Id = drillNum,
                Num = drillNum,
                Name = $"Скв.{drillNum}",
                X = Math.Round(d.X, 4),
                Y = Math.Round(d.Y, 4),
                ZTop = Math.Round(d.ZMouth, 4),
                Layers = []
            };

            if (d.Strata.Count > 0)
            {
                var order = 0;
                foreach (var s in d.Strata)
                {
                    var depthTo = s.CumulativeDepth > 0 ? s.CumulativeDepth : d.ZMouth - s.AbsoluteZ;
                    var depthFrom = Math.Max(0.0, depthTo - s.Thickness);
                    bore.Layers.Add(new GroundBoreLayer
                    {
                        SortOrder = order++,
                        IgeId = igeMap.GetValueOrDefault(s.IgeId, s.IgeId),
                        DepthFrom = Math.Round(depthFrom, 4),
                        DepthTo = Math.Round(depthTo, 4)
                    });
                }
            }
            else if (d.Interfaces.Count >= 2)
            {
                var ordered = d.Interfaces.OrderByDescending(x => x.ElevationZ).ToList();
                var order = 0;
                for (var k = 0; k < ordered.Count - 1; k++)
                {
                    var top = ordered[k];
                    var bot = ordered[k + 1];
                    bore.Layers.Add(new GroundBoreLayer
                    {
                        SortOrder = order++,
                        IgeId = igeMap.GetValueOrDefault(top.IgeId, top.IgeId),
                        DepthFrom = Math.Round(Math.Max(0.0, d.ZMouth - top.ElevationZ), 4),
                        DepthTo = Math.Round(Math.Max(0.0, d.ZMouth - bot.ElevationZ), 4)
                    });
                }
            }

            bores.Add(bore);
        }

        var structure = new GroundStructure
        {
            Num = 1,
            Name = "Сооружение 1"
        };

        var foundations = new List<GroundFoundation>(doc.Loads.Count);
        var loads = new List<GroundFoundationLoad>(doc.Loads.Count);
        for (var i = 0; i < doc.Loads.Count; i++)
        {
            var sl = doc.Loads[i];
            var globalPts = sl.GlobalPoints.Select(p => new Point2d(Math.Round(p.X, 4), Math.Round(p.Y, 4))).ToList();
            var area = FoundationCentroid.PolygonArea(globalPts);
            var centroid = globalPts.Count >= 3
                ? FoundationCentroid.PolygonCentroid(globalPts)
                : new Point2d(sl.BaseX, sl.BaseY);

            double? b = sl.Width > 0 ? sl.Width : null;
            double? l = sl.Length > 0 ? sl.Length : null;
            if (globalPts.Count >= 3)
            {
                b = Math.Round(globalPts.Max(p => p.X) - globalPts.Min(p => p.X), 4);
                l = Math.Round(globalPts.Max(p => p.Y) - globalPts.Min(p => p.Y), 4);
            }

            var isRaft = globalPts.Count > 4 || area >= 25.0;
            var fId = sl.Id > 0 ? sl.Id : i + 1;

            var f = new GroundFoundation
            {
                Id = fId,
                Num = i + 1,
                Name = isRaft ? $"ПФ-{i + 1}" : $"Ф-{i + 1}",
                Kind = isRaft ? GroundFoundationKind.Raft : GroundFoundationKind.Column,
                X = centroid.X,
                Y = centroid.Y,
                Fl = Math.Round(sl.ZBase, 4),
                B = b,
                L = l,
                ContourJson = SerializeContour(globalPts)
            };
            foundations.Add(f);

            if (Math.Abs(sl.Pressure) > 1e-9)
            {
                var qKpa = Math.Round(GroundUnits.TfPerM2ToKpa(sl.Pressure), 4);
                var effArea = area > 1e-6 ? area : (b ?? 0) * (l ?? 0);
                loads.Add(new GroundFoundationLoad
                {
                    FoundationId = fId,
                    Num = 1,
                    Name = $"SLD-{sl.Id}",
                    Q = qKpa,
                    N = Math.Round(qKpa * effArea, 4),
                    InFoot = true
                });
            }
        }

        var mapped = new SldMappedSite
        {
            Site = new GroundSite
            {
                Num = 1,
                Name = string.IsNullOrWhiteSpace(siteName) ? "Площадка SLD" : siteName.Trim(),
                SldMetaJson = JsonSerializer.Serialize(meta)
            },
            Meta = meta,
            Iges = iges,
            Bores = bores,
            Structure = structure,
            Foundations = foundations,
            Loads = loads
        };

        meta.GeometryFingerprint = ComputeGeometryFingerprint(mapped);
        mapped.Site.SldMetaJson = JsonSerializer.Serialize(meta);
        return mapped;
    }

    /// <summary>Собирает документ ЛИРА .sld из площадки CSground (обратный пересчёт единиц в тс, м).</summary>
    public static SoilDocument ToSoilDocument(SldMappedSite mapped)
    {
        var meta = mapped.Meta ?? new SldSiteMeta();
        var doc = new SoilDocument
        {
            Header = string.IsNullOrWhiteSpace(meta.Header) ? "Soil-" : meta.Header,
            Version = meta.Version == 0 ? 0x02000002 : meta.Version,
            NormativeCode = meta.NormativeCode,
            LimitDepth = meta.LimitDepth,
            F2 = meta.F2,
            P3e6 = meta.P3e6,
            Lambda = meta.Lambda,
            U1 = meta.U1,
            U2 = meta.U2,
            U3 = meta.U3,
            U4 = meta.U4,
            UShortVal = meta.UShortVal
        };

        // Сохраняем TrailingData только если состав/координаты ИГЭ и скважин не изменились с момента импорта.
        var currentFp = ComputeGeometryFingerprint(mapped);
        if (!string.IsNullOrEmpty(meta.TrailingDataBase64)
            && string.Equals(meta.GeometryFingerprint, currentFp, StringComparison.Ordinal))
        {
            doc.TrailingData = Convert.FromBase64String(meta.TrailingDataBase64);
        }

        var igeIdMap = new Dictionary<int, int>();
        var usedIgeIds = new HashSet<int>();
        var nextIgeId = 1;
        foreach (var ige in mapped.Iges.OrderBy(i => i.Num))
        {
            int sldIgeId;
            if (ige.Num > 0 && !usedIgeIds.Contains(ige.Num))
            {
                sldIgeId = ige.Num;
            }
            else if (ige.Id > 0 && !usedIgeIds.Contains(ige.Id))
            {
                sldIgeId = ige.Id;
            }
            else
            {
                while (usedIgeIds.Contains(nextIgeId)) nextIgeId++;
                sldIgeId = nextIgeId++;
            }
            usedIgeIds.Add(sldIgeId);
            igeIdMap[ige.Id] = sldIgeId;

            doc.SoilTypes.Add(new SoilType
            {
                Id = sldIgeId,
                Code = ige.Code,
                Name = string.IsNullOrWhiteSpace(ige.Description) ? ige.Code : ige.Description,
                Color = IgePalette.ToColorRef(ige.Color),
                E = (float)GroundUnits.MpaToTfPerM2(ige.E ?? 0.0),
                Nu = (float)(ige.Nu ?? 0.35),
                Gamma = (float)GroundUnits.KnPerM3ToTfPerM3(ige.RoII ?? 0.0),
                C = (float)GroundUnits.KpaToTfPerM2(ige.CII ?? 0.0),
                Phi = (float)(ige.FiII ?? 0.0),
                LimitPressure = (float)GroundUnits.KpaToTfPerM2(ige.R0 ?? 0.0)
            });
        }

        var usedDrillIds = new HashSet<int>();
        var nextDrillId = 1;
        foreach (var bore in mapped.Bores.OrderBy(b => b.Num))
        {
            var orderedLayers = bore.Layers.OrderBy(l => l.SortOrder).ThenBy(l => l.DepthFrom).ToList();
            var depth = orderedLayers.Count == 0 ? 0.0 : orderedLayers.Max(l => l.DepthTo);

            int drillId;
            if (bore.Num > 0 && !usedDrillIds.Contains(bore.Num))
            {
                drillId = bore.Num;
            }
            else
            {
                while (usedDrillIds.Contains(nextDrillId)) nextDrillId++;
                drillId = nextDrillId++;
            }
            usedDrillIds.Add(drillId);

            var drill = new Drill
            {
                Id = drillId,
                Dw0 = drillId,
                X = (float)bore.X,
                Y = (float)bore.Y,
                ZMouth = (float)bore.ZTop,
                Depth = (float)depth
            };

            if (orderedLayers.Count > 0)
            {
                foreach (var layer in orderedLayers)
                {
                    var absTop = bore.ZTop - layer.DepthFrom;
                    var absBot = bore.ZTop - layer.DepthTo;
                    var thick = Math.Max(0.0, layer.DepthTo - layer.DepthFrom);

                    var mappedIgeId = igeIdMap.GetValueOrDefault(layer.IgeId, layer.IgeId);
                    drill.Interfaces.Add(new DrillInterface
                    {
                        ElevationZ = (float)absTop,
                        IgeId = mappedIgeId
                    });

                    drill.Strata.Add(new DrillStratum
                    {
                        IgeId = mappedIgeId,
                        AbsoluteZ = (float)absBot,
                        CumulativeDepth = (float)layer.DepthTo,
                        Thickness = (float)thick
                    });
                }

                var last = orderedLayers[^1];
                drill.Interfaces.Add(new DrillInterface
                {
                    ElevationZ = (float)(bore.ZTop - last.DepthTo),
                    IgeId = igeIdMap.GetValueOrDefault(last.IgeId, last.IgeId)
                });
            }

            doc.Drills.Add(drill);
        }

        var loadsByFoundation = mapped.Loads.GroupBy(l => l.FoundationId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var f in mapped.Foundations.OrderBy(f => f.Num))
        {
            var contourPts = FoundationCentroid.ParseContour(f.ContourJson)
                .Select(p => new ContourPoint((float)p.X, (float)p.Y))
                .ToList();

            if (contourPts.Count < 3)
            {
                contourPts = BuildRectangleContour(
                    f.X ?? 0.0,
                    f.Y ?? 0.0,
                    f.B ?? 1.0,
                    f.L ?? 1.0,
                    f.AlfaDeg ?? 0.0).ToList();
            }

            var baseX = contourPts.Average(p => p.X);
            var baseY = contourPts.Average(p => p.Y);
            var localPts = contourPts.Select(p => new ContourPoint(p.X - baseX, p.Y - baseY)).ToList();
            var area = FoundationCentroid.PolygonArea(contourPts.Select(p => new Point2d(p.X, p.Y)).ToList());

            double qKpa = 0.0;
            if (loadsByFoundation.TryGetValue(f.Id, out var floads) && floads.Count > 0)
            {
                var first = floads[0];
                qKpa = Math.Abs(first.Q) > 1e-9 ? first.Q : (area > 1e-6 ? first.N / area : 0.0);
            }

            doc.Loads.Add(new SoilLoad
            {
                Id = f.Id > 0 ? f.Id : f.Num,
                Pressure = (float)GroundUnits.KpaToTfPerM2(qKpa),
                ZBase = (float)(f.Fl ?? 0.0),
                BaseX = baseX,
                BaseY = baseY,
                Width = (float)(f.B ?? 0.0),
                Length = (float)(f.L ?? 0.0),
                Points = localPts
            });
        }

        return doc;
    }

    /// <summary>Вычисляет SHA-256 отпечаток состава ИГЭ и координат/слоёв скважин.</summary>
    public static string ComputeGeometryFingerprint(SldMappedSite mapped)
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        foreach (var ige in mapped.Iges.OrderBy(i => i.Id).ThenBy(i => i.Code, StringComparer.Ordinal))
            sb.Append("I|").Append(ige.Id).Append('|').Append(ige.Code).Append('\n');

        foreach (var b in mapped.Bores.OrderBy(b => b.Id).ThenBy(b => b.Num))
        {
            sb.Append("B|").Append(b.Id)
              .Append('|').Append(b.X.ToString("F4", ci))
              .Append('|').Append(b.Y.ToString("F4", ci))
              .Append('|').Append(b.ZTop.ToString("F4", ci)).Append('\n');

            foreach (var l in b.Layers.OrderBy(l => l.SortOrder).ThenBy(l => l.DepthFrom))
            {
                sb.Append("L|").Append(l.IgeId)
                  .Append('|').Append(l.DepthFrom.ToString("F4", ci))
                  .Append('|').Append(l.DepthTo.ToString("F4", ci)).Append('\n');
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    /// <summary>Строит 4-точечный контур прямоугольного фундамента с центром (x, y) и поворотом alfaDeg.</summary>
    public static IReadOnlyList<ContourPoint> BuildRectangleContour(double x, double y, double b, double l, double alfaDeg)
    {
        var hb = b * 0.5;
        var hl = l * 0.5;
        var rad = alfaDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        (double dx, double dy)[] corners = [(-hb, -hl), (hb, -hl), (hb, hl), (-hb, hl)];
        return corners
            .Select(c => new ContourPoint(
                (float)(x + c.dx * cos - c.dy * sin),
                (float)(y + c.dx * sin + c.dy * cos)))
            .ToList();
    }

    static string SerializeContour(IReadOnlyList<Point2d> pts)
    {
        if (pts.Count == 0)
            return "[]";
        return JsonSerializer.Serialize(pts.Select(p => new[] { p.X, p.Y }));
    }
}
