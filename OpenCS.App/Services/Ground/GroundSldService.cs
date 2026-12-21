using System.IO;
using System.Text.Json;
using CSground.Domain;
using CSground.Formats.Sld;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>Импорт и экспорт моделей грунта ЛИРА-ГРУНТ (*.sld) в/из БД проекта OpenCS.</summary>
public sealed class GroundSldService(DatabaseService db)
{
    /// <summary>Читает и преобразует файл ЛИРА .sld в структуру площадки без обращения к БД (безопасно для фонового потока).</summary>
    public static SldMappedSite ReadAndMapSld(string sldPath, string? siteName = null)
    {
        var doc = SldReader.Read(sldPath);
        var name = string.IsNullOrWhiteSpace(siteName)
            ? Path.GetFileNameWithoutExtension(sldPath)
            : siteName.Trim();
        try { return SldSiteMapper.FromSoilDocument(doc, name); }
        catch (CSgeometry.UnclosedBoundaryException ex)
        {
            throw new InvalidDataException(Loc.S("GroundSldUnclosedBoundary"), ex);
        }
    }

    /// <summary>Сохраняет предварительно разобранную площадку ЛИРА .sld в БД одной транзакцией.</summary>
    public GroundSite SaveMappedSite(SldMappedSite mapped)
    {
        db.InsertGroundSldSiteBulk(mapped);
        return mapped.Site;
    }

    /// <summary>Импортирует файл ЛИРА .sld в новую площадку проекта (с конвертацией тс → СИ).</summary>
    public GroundSite ImportSld(string sldPath, string? siteName = null) =>
        SaveMappedSite(ReadAndMapSld(sldPath, siteName));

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

    /// <summary>Возвращает ключи локализации всех категорий данных площадки, которые теряются при экспорте в .sld.</summary>
    public IReadOnlyList<string> GetSldExportLossKeys(int siteId)
    {
        var bundle = GroundSiteBundle.Load(db, siteId);
        if (bundle is null)
            return [];

        var keys = new List<string>();

        if (bundle.Bores.Any(b => b.Wl.HasValue))
            keys.Add("GroundSldLossBoreWl");

        if (bundle.Bores.Any(b =>
                !string.IsNullOrWhiteSpace(b.Name)
                && !string.Equals(b.Name.Trim(), $"Скв.{b.Num}", StringComparison.OrdinalIgnoreCase)))
            keys.Add("GroundSldLossBoreNames");

        if (bundle.Iges.Any(i =>
                i.WSaturation
                || !string.IsNullOrWhiteSpace(i.GroundType)
                || i.Ys.HasValue
                || i.Ke.HasValue
                || i.IL.HasValue
                || (!string.IsNullOrWhiteSpace(i.Sp24PropsJson) && i.Sp24PropsJson.Trim() != "{}")))
            keys.Add("GroundSldLossIgeExtra");

        if (bundle.Structures.Count > 1
            || bundle.Structures.Any(s => s.FlexType != 0 || s.Length.HasValue || s.Height.HasValue || s.NullLevel.HasValue))
            keys.Add("GroundSldLossStructure");

        if (bundle.PlanningByStructure.Values.Any(v => v.Count > 0))
            keys.Add("GroundSldLossPlanning");

        if (bundle.Sections.Count > 0)
            keys.Add("GroundSldLossSections");

        if (bundle.AllFoundations.Any(f =>
                f.Kind is GroundFoundationKind.Strip or GroundFoundationKind.Pile
                || f.Basement
                || f.GetPileGridParams() is not null)
            || bundle.PilesByFoundation.Values.Any(p => p.Count > 0))
            keys.Add("GroundSldLossFoundations");

        if (bundle.AllFoundations.Any(SldMesh.IsImported))
            keys.Add("GroundSldLossMeshEdits");

        if (bundle.LoadsByFoundation.Values.Any(list =>
                list.Count > 1
                || list.Any(l => Math.Abs(l.Mx) > 1e-9 || Math.Abs(l.My) > 1e-9 || Math.Abs(l.Qx) > 1e-9 || Math.Abs(l.Qy) > 1e-9)))
            keys.Add("GroundSldLossLoads");

        return keys;
    }

    /// <summary>Форматирует локализованные диагностические сообщения импорта SLD.</summary>
    public static IReadOnlyList<string> FormatImportWarnings(SldMappedSite mapped)
    {
        if (mapped.ImportWarnings.Count == 0)
            return [];

        var result = new List<string>(mapped.ImportWarnings.Count);
        foreach (var issue in mapped.ImportWarnings)
        {
            var template = Loc.S(issue.MessageKey);
            result.Add(issue.Args.Length > 0 ? string.Format(template, issue.Args) : template);
        }
        return result;
    }

    /// <summary>Формирует локализованное предупреждение со списком всех потерь данных при экспорте площадки в .sld.</summary>
    public string? BuildSldExportWarning(int siteId)
    {
        var keys = GetSldExportLossKeys(siteId);
        if (keys.Count == 0)
            return null;
        return string.Format(Loc.S("GroundWarnSldLossyDetails"), string.Join(", ", keys.Select(Loc.S)));
    }
}
