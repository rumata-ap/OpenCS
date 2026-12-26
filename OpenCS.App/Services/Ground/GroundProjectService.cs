using CSground.Domain;
using CSground.Normatives;
using OpenCS.Utilites;

namespace OpenCS.Services.Ground;

/// <summary>Прикладные операции над сущностями подсистемы «Грунт» (с автосозданием «Сооружение 1» и защитой ИГЭ).</summary>
public sealed class GroundProjectService(DatabaseService db)
{
    public DatabaseService Db { get; } = db;

    /// <summary>Создаёт новую площадку и автоматически добавляет в неё «Сооружение 1».</summary>
    public GroundSite CreateSite(string? name = null)
    {
        var existing = Db.GetGroundSites();
        var nextNum = existing.Count == 0 ? 1 : existing.Max(s => s.Num) + 1;
        var site = new GroundSite
        {
            Num = nextNum,
            Name = string.IsNullOrWhiteSpace(name)
                ? string.Format(Loc.S("GroundDefaultSiteName"), nextNum)
                : name.Trim()
        };
        Db.InsertGroundSite(site);

        Db.InsertGroundStructure(new GroundStructure
        {
            SiteId = site.Id,
            Num = 1,
            Name = string.Format(Loc.S("GroundDefaultStructureName"), 1)
        });
        return site;
    }

    /// <summary>Ищет площадку по числовому Id или имени (регистронезависимо).</summary>
    public GroundSite? ResolveSite(string? idOrName)
    {
        var sites = Db.GetGroundSites();
        if (string.IsNullOrWhiteSpace(idOrName))
            return sites.FirstOrDefault();

        var spec = idOrName.Trim();
        if (int.TryParse(spec, out var id))
        {
            var byId = sites.FirstOrDefault(s => s.Id == id);
            if (byId is not null)
                return byId;
        }
        return sites.FirstOrDefault(s => string.Equals(s.Name, spec, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Удаляет ИГЭ, только если на него нет ссылок из слоёв скважин.</summary>
    public bool TryDeleteIge(int igeId, out string? errorKey)
    {
        if (Db.UsedByGeology(ige: igeId))
        {
            errorKey = "GeoInUse";
            return false;
        }
        if (Db.CountBoreLayersUsingIge(igeId) > 0)
        {
            errorKey = "GroundErrIgeInUse";
            return false;
        }
        Db.DeleteGroundIge(igeId);
        errorKey = null;
        return true;
    }

    /// <summary>Применяет типовой шаблон ИГЭ (СИ) и сохраняет изменения в БД.</summary>
    public void ApplyIgePreset(GroundIge ige, IgePreset preset)
    {
        preset.ApplyTo(ige);
        Db.UpdateGroundIge(ige);
    }

    /// <summary>Создаёт копию фундамента вместе с нагрузками и сваями.</summary>
    public GroundFoundation? DuplicateFoundation(int foundationId)
    {
        GroundFoundation? src = null;
        foreach (var site in Db.GetGroundSites())
        {
            src = Db.GetGroundFoundationsBySite(site.Id).FirstOrDefault(f => f.Id == foundationId);
            if (src is not null) break;
        }
        if (src is null)
            return null;

        var siblings = Db.GetGroundFoundations(src.StructureId);
        var nextNum = siblings.Count == 0 ? 1 : siblings.Max(f => f.Num) + 1;
        var copy = new GroundFoundation
        {
            StructureId = src.StructureId,
            Num = nextNum,
            Name = $"{src.Name} ({nextNum})",
            Kind = src.Kind,
            Basement = src.Basement,
            B = src.B,
            L = src.L,
            Db = src.Db,
            D1 = src.D1,
            H = src.H,
            AlfaDeg = src.AlfaDeg,
            Hs = src.Hs,
            Hcf = src.Hcf,
            Ycf = src.Ycf,
            X = src.X,
            Y = src.Y,
            Fl = src.Fl,
            Dl = src.Dl,
            Nl = src.Nl,
            ContourJson = src.ContourJson,
            ParamsJson = src.ParamsJson
        };
        Db.InsertGroundFoundation(copy);

        foreach (var l in Db.GetGroundFoundationLoads(src.Id))
        {
            Db.InsertGroundFoundationLoad(new GroundFoundationLoad
            {
                FoundationId = copy.Id,
                Num = l.Num,
                Name = l.Name,
                N = l.N,
                Mx = l.Mx,
                My = l.My,
                Qx = l.Qx,
                Qy = l.Qy,
                Q = l.Q,
                Nc = l.Nc,
                Mxc = l.Mxc,
                Myc = l.Myc,
                Qxc = l.Qxc,
                Qyc = l.Qyc,
                InFoot = l.InFoot,
                SourceMetaJson = l.SourceMetaJson
            });
        }

        var piles = Db.GetGroundPiles(src.Id);
        if (piles.Count > 0)
        {
            foreach (var p in piles) { p.Id = 0; p.FoundationId = copy.Id; }
            Db.ReplaceGroundPiles(copy.Id, piles);
        }

        return copy;
    }
}
