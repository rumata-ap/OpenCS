namespace CScore.Grids;

public enum GridImportMode { Replace, Rename, Skip }

/// <summary>Обмен сетками между узлами.</summary>
public static class GridMerge
{
    public static CoordinateGrid CopyFor(CoordinateGrid source, int? ownerSchemaId)
    {
        var c = source.Clone();
        c.Id = 0;
        c.OwnerSchemaId = ownerSchemaId;
        return c;
    }

    /// <summary>Содержимое и положение источника под Id и владельцем получателя.</summary>
    public static CoordinateGrid Replace(CoordinateGrid target, CoordinateGrid source)
    {
        var r = source.Clone();
        r.Id = target.Id;
        r.OwnerSchemaId = target.OwnerSchemaId;
        r.Visible = target.Visible;
        r.Axes = [.. source.Axes.Select(a => a with { Id = target.Axes.FirstOrDefault(t => t.Name == a.Name)?.Id ?? a.Id })];
        r.Levels = [.. source.Levels.Select(l => l with { Id = target.Levels.FirstOrDefault(t => t.Name == l.Name)?.Id ?? l.Id })];
        r.DisplayLevelId = r.Levels.Any(l => l.Id == target.DisplayLevelId) ? target.DisplayLevelId : null;
        return r;
    }

    public static string UniqueName(string name, IEnumerable<string> existing)
    {
        var used = existing.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!used.Contains(name)) return name;
        int i = 2;
        while (used.Contains($"{name} ({i})")) i++;
        return $"{name} ({i})";
    }

    /// <summary>Дополнение из DXF: совпавшие по имени обновляются (Id прежний), новые добавляются, прочие остаются.
    /// Локальные системы могут различаться поворотом и отражением, поэтому оси сначала переводятся в систему
    /// получателя по общим пересекающимся осям. null — оси запрошены, а привязать их не к чему.</summary>
    public static CoordinateGrid? Supplement(CoordinateGrid target, CoordinateGrid imported, bool axes, bool levels)
    {
        var r = target.Clone();
        if (axes)
        {
            Func<double, double, (double X, double Y)>? map =
                target.Axes.Count == 0 ? (x, y) => (x, y) : Align(target, imported);
            if (map is null) return null;
            foreach (var a in imported.Axes)
            {
                var p = map(a.X1, a.Y1);
                var q = map(a.X2, a.Y2);
                var moved = a with
                {
                    X1 = GridBuilder.Snap(p.X), Y1 = GridBuilder.Snap(p.Y),
                    X2 = GridBuilder.Snap(q.X), Y2 = GridBuilder.Snap(q.Y),
                };
                int i = r.Axes.FindIndex(x => x.Name == a.Name);
                if (i < 0) r.Axes.Add(moved); else r.Axes[i] = moved with { Id = r.Axes[i].Id };
            }
        }
        if (levels)
        {
            foreach (var l in imported.Levels)
            {
                int i = r.Levels.FindIndex(x => x.Name == l.Name);
                if (i < 0) r.Levels.Add(l); else r.Levels[i] = l with { Id = r.Levels[i].Id };
            }
            r.Levels = [.. r.Levels.OrderBy(l => l.Z)];
        }
        return r;
    }

    /// <summary>
    /// Изометрия «локальные imported → локальные target»: опора — пересечение пары одноимённых осей, из четырёх
    /// ориентаций (с отражениями) берётся дающая наименьшее удаление всех одноимённых осей; при равенстве —
    /// ближайшая к тождественной. null — нет двух пересекающихся одноимённых осей.
    /// </summary>
    static Func<double, double, (double X, double Y)>? Align(CoordinateGrid target, CoordinateGrid imported)
    {
        var pairs = imported.Axes
            .Join(target.Axes, a => a.Name, t => t.Name, (a, t) => (Src: a, Dst: t)).ToList();
        static (double X, double Y) Dir(GridAxis a)
        {
            double x = a.X2 - a.X1, y = a.Y2 - a.Y1, len = Math.Sqrt(x * x + y * y);
            return (x / len, y / len);
        }
        static double Distance((double X, double Y) p, GridAxis a)
        {
            var u = Dir(a);
            return Math.Abs((p.X - a.X1) * u.Y - (p.Y - a.Y1) * u.X);
        }

        Func<double, double, (double X, double Y)>? best = null;
        double bestError = double.MaxValue, bestIdentity = double.MinValue;
        for (int i = 0; i < pairs.Count; i++)
            for (int j = i + 1; j < pairs.Count; j++)
            {
                if (CoordinateGrid.Intersect(pairs[i].Src, pairs[j].Src) is not { } ps
                    || CoordinateGrid.Intersect(pairs[i].Dst, pairs[j].Dst) is not { } pt) continue;
                var us = Dir(pairs[i].Src);
                var ut = Dir(pairs[i].Dst);
                foreach (var (su, sn) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                {
                    (double X, double Y) Map(double x, double y)
                    {
                        double a = su * ((x - ps.X) * us.X + (y - ps.Y) * us.Y);
                        double b = sn * ((y - ps.Y) * us.X - (x - ps.X) * us.Y);
                        return (pt.X + a * ut.X - b * ut.Y, pt.Y + a * ut.Y + b * ut.X);
                    }
                    double error = pairs.Sum(p => Distance(Map(p.Src.X1, p.Src.Y1), p.Dst) + Distance(Map(p.Src.X2, p.Src.Y2), p.Dst));
                    var o = Map(0, 0);
                    double identity = Map(1, 0).X - o.X + Map(0, 1).Y - o.Y;
                    if (error < bestError - 1e-3 || error < bestError + 1e-3 && identity > bestIdentity + 1e-9)
                    {
                        (best, bestError, bestIdentity) = (Map, error, identity);
                    }
                }
            }
        return best;
    }
}
