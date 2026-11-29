using CScore.Grids;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>Сетка-источник и имя её владельца.</summary>
public sealed record GridImportSource(CoordinateGrid Grid, string OwnerName);

/// <summary>Копирование сеток между проектом и схемами.</summary>
public static class CoordinateGridImportService
{
    /// <summary>Все сетки проекта, кроме узла-получателя; проектные первыми.</summary>
    public static List<GridImportSource> Sources(DatabaseService db, int? targetOwner, string projectName)
    {
        // Одноимённые схемы различаются номером, иначе группы в списке не отличить.
        var all = db.FemSchemas.ToList();
        var repeated = all.GroupBy(s => s.Tag).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var schemas = all.ToDictionary(s => s.Id, s => repeated.Contains(s.Tag) ? $"{s.Tag} [{s.Id}]" : s.Tag);
        return [.. db.GetAllCoordinateGrids()
            .Where(g => g.OwnerSchemaId != targetOwner)
            .Where(g => g.OwnerSchemaId is not { } id || schemas.ContainsKey(id))
            .OrderBy(g => g.OwnerSchemaId ?? 0).ThenBy(g => g.Id)
            .Select(g => new GridImportSource(g, g.OwnerSchemaId is { } id ? schemas[id] : projectName))];
    }

    /// <param name="confirmReplace">
    /// Замена сетки проекта, у которой узлы продавливания теряют привязку: (старая, новая) → false — эту сетку не заменять;
    /// null — заменять без вопроса.
    /// </param>
    /// <returns>Число записанных сеток.</returns>
    public static int Import(DatabaseService db, int? targetOwner, IReadOnlyList<CoordinateGrid> picked,
        Func<CoordinateGrid, GridImportMode> onNameConflict, Func<CoordinateGrid, CoordinateGrid, bool>? confirmReplace = null)
    {
        int n = 0;
        foreach (var source in picked)
        {
            var existing = db.GetCoordinateGrids(targetOwner);
            var same = existing.FirstOrDefault(g => string.Equals(g.Name, source.Name, StringComparison.CurrentCultureIgnoreCase));
            var mode = same is null ? GridImportMode.Rename : onNameConflict(source);
            if (mode == GridImportMode.Skip) continue;
            CoordinateGrid result;
            if (same is not null && mode == GridImportMode.Replace)
            {
                result = GridMerge.Replace(same, source);
                var loss = PunchingJointService.GridRefLoss(db, same, result);
                if (loss.Count > 0 && confirmReplace is not null && !confirmReplace(same, result)) continue;
                db.SaveCoordinateGrid(result);
                PunchingJointService.ApplyGridRefLoss(db, loss);
                n++;
                continue;
            }
            else
            {
                result = GridMerge.CopyFor(source, targetOwner);
                result.Name = GridMerge.UniqueName(source.Name, existing.Select(g => g.Name));
            }
            db.SaveCoordinateGrid(result);
            n++;
        }
        return n;
    }
}
