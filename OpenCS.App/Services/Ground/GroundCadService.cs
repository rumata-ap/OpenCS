using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using CScore.Import.Cad;
using CSground.Domain;
using netDxf;
using netDxf.Entities;
using OpenCS.Services.Cad;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>Параметры импорта скважин из CAD-чертежа (DXF/DWG).</summary>
public sealed record CadBoreImportOptions(
    string? LayerFilter = null,
    double DefaultZTop = 0.0,
    double TextSearchRadiusM = 5.0);

/// <summary>Импорт скважин через общий <see cref="ICadSnapshotReader"/> (DXF сейчас, DWG позже) и экспорт разрезов в DXF.</summary>
public sealed class GroundCadService
{
    private readonly DatabaseService _db;
    private readonly IReadOnlyList<ICadSnapshotReader> _readers;

    public GroundCadService(DatabaseService db, IReadOnlyList<ICadSnapshotReader>? readers = null)
    {
        _db = db;
        _readers = readers ?? [new DxfCadSnapshotReader()];
    }

    /// <summary>Импортирует скважины (окружности и точки с ближайшими подписями) из DXF/DWG в площадку.</summary>
    public int ImportBores(int siteId, string filePath, CadBoreImportOptions? options = null)
    {
        options ??= new CadBoreImportOptions();
        var site = _db.GetGroundSite(siteId) ?? throw new InvalidOperationException(Loc.S("GroundErrSiteNotFound"));
        var reader = _readers.FirstOrDefault(r => r.CanRead(filePath))
            ?? throw new NotSupportedException(string.Format(Loc.S("GroundErrCadFormatUnsupported"), Path.GetExtension(filePath)));

        var snap = reader.Read(filePath, CadArcDiscretization.Fixed(16), 1e-3);
        var metersPerUnit = snap.MetersPerUnit ?? 1.0;
        var transform = new DxfCoordTransform(site.DxfOffsetX, site.DxfOffsetY, site.DxfScale, site.DxfRotation);

        bool LayerMatch(string layer) =>
            string.IsNullOrWhiteSpace(options.LayerFilter)
            || string.Equals(layer, options.LayerFilter, StringComparison.OrdinalIgnoreCase);

        var markers = new List<(double X, double Y)>();
        foreach (var c in snap.Circles.Where(c => LayerMatch(c.Layer)))
            markers.Add((c.X, c.Y));
        foreach (var p in snap.Points.Where(p => LayerMatch(p.Layer)))
            markers.Add((p.X, p.Y));

        var texts = snap.Texts
            .Select(t => (Pt: transform.ToSite(t.X, t.Y, metersPerUnit), Text: t.Text.Trim()))
            .Where(t => !string.IsNullOrWhiteSpace(t.Text))
            .ToList();

        var existing = _db.GetGroundBores(siteId, includeLayers: false);
        var usedNums = existing.Select(b => b.Num).ToHashSet();
        var nextNum = existing.Count == 0 ? 1 : existing.Max(b => b.Num) + 1;
        var added = 0;

        foreach (var (cx, cy) in markers)
        {
            var pt = transform.ToSite(cx, cy, metersPerUnit);
            var nearby = texts
                .Select(t => (Dist: Math.Sqrt(Math.Pow(t.Pt.X - pt.X, 2) + Math.Pow(t.Pt.Y - pt.Y, 2)), t.Text))
                .Where(t => t.Dist <= options.TextSearchRadiusM)
                .OrderBy(t => t.Dist)
                .ToList();

            var zTop = options.DefaultZTop;
            var nameText = nearby.FirstOrDefault(t => !TryParseElevation(t.Text, out _));
            string name;
            int boreNum;

            if (!string.IsNullOrWhiteSpace(nameText.Text))
            {
                name = nameText.Text;
                var m = Regex.Match(name, @"\d+");
                if (m.Success && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedNum) && parsedNum > 0 && !usedNums.Contains(parsedNum))
                {
                    boreNum = parsedNum;
                }
                else
                {
                    while (usedNums.Contains(nextNum)) nextNum++;
                    boreNum = nextNum++;
                }
            }
            else
            {
                while (usedNums.Contains(nextNum)) nextNum++;
                boreNum = nextNum++;
                name = $"Скв.{boreNum}";
            }
            usedNums.Add(boreNum);

            var zText = nearby.FirstOrDefault(t => TryParseElevation(t.Text, out _));
            if (!string.IsNullOrWhiteSpace(zText.Text) && TryParseElevation(zText.Text, out var parsedZ))
                zTop = parsedZ;

            _db.InsertGroundBore(new GroundBore
            {
                SiteId = siteId,
                Num = boreNum,
                Name = name,
                X = Math.Round(pt.X, 3),
                Y = Math.Round(pt.Y, 3),
                ZTop = Math.Round(zTop, 3)
            });
            added++;
        }

        return added;
    }

    /// <summary>Экспортирует профиль геологического разреза в DXF (слои грунтов, стволы скважин, линия УГВ).</summary>
    public void ExportSectionDxf(int siteId, int sectionId, string dxfPath)
    {
        var interp = new GroundInterpolationService(_db);
        var profile = interp.BuildSection(siteId, sectionId);
        var doc = new DxfDocument();

        if (profile.Stations.Count >= 2)
        {
            // Линия поверхности земли
            var surf = new Polyline2D(profile.Stations.Select(s => new Vector2(s.Distance, s.Borehole.ZTop)));
            doc.Entities.Add(surf);

            // Линия УГВ (если задана хотя бы на двух станциях)
            var wlPts = profile.Stations
                .Where(s => s.Borehole.Wl.HasValue)
                .Select(s => new Vector2(s.Distance, s.Borehole.Wl!.Value))
                .ToList();
            if (wlPts.Count >= 2)
                doc.Entities.Add(new Polyline2D(wlPts));

            // Границы слоёв по каждому ИГЭ
            var allIges = profile.Stations.SelectMany(s => s.Borehole.Layers).Select(l => l.IgeId).Distinct();
            foreach (var igeId in allIges)
            {
                var topPts = new List<Vector2>();
                var botPts = new List<Vector2>();
                foreach (var st in profile.Stations)
                {
                    var layer = st.Borehole.Layers.FirstOrDefault(l => l.IgeId == igeId);
                    if (layer is null) continue;
                    topPts.Add(new Vector2(st.Distance, layer.AbsTop));
                    botPts.Add(new Vector2(st.Distance, layer.AbsBot));
                }
                if (topPts.Count >= 2) doc.Entities.Add(new Polyline2D(topPts));
                if (botPts.Count >= 2) doc.Entities.Add(new Polyline2D(botPts));
            }
        }

        // Вертикальные стволы спроецированных скважин
        foreach (var pb in profile.ProjectedBores)
        {
            var bore = _db.GetGroundBores(siteId, includeLayers: true).FirstOrDefault(b => b.Id == pb.BoreId);
            var depth = bore is null || bore.Layers.Count == 0 ? 5.0 : bore.Layers.Max(l => l.DepthTo);
            doc.Entities.Add(new Line(new Vector2(pb.Distance, pb.ZTop), new Vector2(pb.Distance, pb.ZTop - depth)));
            doc.Entities.Add(new Text(pb.Name, new Vector2(pb.Distance + 0.1, pb.ZTop + 0.3), 0.35));
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(dxfPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        doc.Save(dxfPath);
    }

    static bool TryParseElevation(string text, out double value)
    {
        var norm = text.Trim().Replace(',', '.');
        return double.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
