using System.IO;
using System.Text.Json;
using CSground.Domain;
using CSground.Formats.Sld;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>Импорт и экспорт моделей грунта ЛИРА-ГРУНТ (*.sld) в/из БД проекта OpenCS.</summary>
public sealed class GroundSldService(DatabaseService db)
{
    /// <summary>Импортирует файл ЛИРА .sld в новую площадку проекта (с конвертацией тс → СИ).</summary>
    public GroundSite ImportSld(string sldPath, string? siteName = null)
    {
        var doc = SldReader.Read(sldPath);
        var name = string.IsNullOrWhiteSpace(siteName)
            ? Path.GetFileNameWithoutExtension(sldPath)
            : siteName.Trim();
        var mapped = SldSiteMapper.FromSoilDocument(doc, name);

        var existingSites = db.GetGroundSites();
        mapped.Site.Num = existingSites.Count == 0 ? 1 : existingSites.Max(s => s.Num) + 1;
        var siteId = db.InsertGroundSite(mapped.Site);

        var igeIdMap = new Dictionary<int, int>();
        foreach (var ige in mapped.Iges)
        {
            var oldId = ige.Id;
            ige.SiteId = siteId;
            var newId = db.InsertGroundIge(ige);
            igeIdMap[oldId] = newId;
        }

        foreach (var bore in mapped.Bores)
        {
            bore.SiteId = siteId;
            var layers = bore.Layers.ToList();
            bore.Layers = [];
            var boreId = db.InsertGroundBore(bore);

            foreach (var l in layers)
                l.IgeId = igeIdMap.GetValueOrDefault(l.IgeId, l.IgeId);
            db.ReplaceGroundBoreLayers(boreId, layers);
            bore.Layers = layers;
        }

        mapped.Structure.SiteId = siteId;
        var stId = db.InsertGroundStructure(mapped.Structure);

        var fIdMap = new Dictionary<int, int>();
        foreach (var f in mapped.Foundations)
        {
            var oldId = f.Id;
            f.StructureId = stId;
            var newId = db.InsertGroundFoundation(f);
            fIdMap[oldId] = newId;
        }

        foreach (var load in mapped.Loads)
        {
            load.FoundationId = fIdMap.GetValueOrDefault(load.FoundationId, load.FoundationId);
            db.InsertGroundFoundationLoad(load);
        }

        // Пересчитываем отпечаток геометрии уже под реальные ID SQLite, чтобы экспорт без правок сохранял TrailingData.
        mapped.Meta.GeometryFingerprint = SldSiteMapper.ComputeGeometryFingerprint(mapped);
        mapped.Site.SldMetaJson = JsonSerializer.Serialize(mapped.Meta);
        db.UpdateGroundSite(mapped.Site);

        return mapped.Site;
    }

    /// <summary>Экспортирует площадку проекта в бинарный файл ЛИРА .sld (с конвертацией СИ → тс).</summary>
    public void ExportSld(int siteId, string sldPath)
    {
        var bundle = GroundSiteBundle.Load(db, siteId)
            ?? throw new InvalidOperationException(Loc.S("GroundErrSiteNotFound"));

        SldSiteMeta meta;
        try
        {
            meta = JsonSerializer.Deserialize<SldSiteMeta>(bundle.Site.SldMetaJson) ?? new SldSiteMeta();
        }
        catch (JsonException)
        {
            meta = new SldSiteMeta();
        }

        var mapped = new SldMappedSite
        {
            Site = bundle.Site,
            Meta = meta,
            Iges = bundle.Iges,
            Bores = bundle.Bores,
            Structure = bundle.Structures.FirstOrDefault() ?? new GroundStructure { Num = 1, Name = "Сооружение 1" },
            Foundations = bundle.AllFoundations.ToList(),
            Loads = bundle.LoadsByFoundation.Values.SelectMany(x => x).ToList()
        };

        var dir = Path.GetDirectoryName(Path.GetFullPath(sldPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var doc = SldSiteMapper.ToSoilDocument(mapped);
        SldWriter.Write(doc, sldPath);
    }

    /// <summary>
    /// Проверяет, содержит ли площадка данные скважин, не поддерживаемые бинарным форматом ЛИРА .sld
    /// (отметки УГВ или произвольные текстовые имена, отличные от «Скв.{Num}»).
    /// </summary>
    public bool HasSldLossyBoreData(int siteId)
    {
        var bores = db.GetGroundBores(siteId, includeLayers: false);
        foreach (var b in bores)
        {
            if (b.Wl.HasValue)
                return true;
            if (!string.IsNullOrWhiteSpace(b.Name)
                && !string.Equals(b.Name.Trim(), $"Скв.{b.Num}", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
