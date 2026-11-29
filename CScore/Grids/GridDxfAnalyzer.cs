using System.Globalization;
using System.Text.RegularExpressions;

namespace CScore.Grids;

/// <summary>Отрезок чертежа в мировых координатах, единицы чертежа.</summary>
public sealed record GridDxfSegment(string Layer, double X1, double Y1, double Z1, double X2, double Y2, double Z2);

/// <summary>Текст чертежа или атрибут блока.</summary>
public sealed record GridDxfText(string Layer, double X, double Y, double Z, string Text, bool IsAttribute = false);

public sealed record GridDxfOptions(IReadOnlySet<string> AxisLayers, IReadOnlySet<string> LabelLayers,
    IReadOnlySet<string> LevelLayers, double MetersPerUnit);

/// <summary>Замечание разбора; ключ строки — «GridDxf_» + Code.</summary>
public sealed record GridDxfIssue(string Code, string Arg = "");

/// <summary>Grid == null — импорт невозможен, причина в Issues.</summary>
public sealed record GridDxfResult(CoordinateGrid? Grid, List<GridDxfIssue> Issues);

/// <summary>Разбор осей и отметок из геометрии чертежа.</summary>
public static partial class GridDxfAnalyzer
{
    const double Tolerance = 0.001;                 // м
    static readonly double AngleTolerance = 0.1 * Math.PI / 180;

    [GeneratedRegex(@"^(\d{1,3}|[A-ZА-Я]{1,2})(/\d{1,2})?(с|')?$")]
    private static partial Regex LabelPattern();

    sealed class Line
    {
        public required string Layer;
        public double X1, Y1, X2, Y2;
        public string Name = "";
        public double Length => Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));
        public (double X, double Y) Direction => ((X2 - X1) / Length, (Y2 - Y1) / Length);
        public double Offset(double x, double y)
        {
            var u = Direction;
            return (x - X1) * -u.Y + (y - Y1) * u.X;
        }
        public double Along(double x, double y)
        {
            var u = Direction;
            return (x - X1) * u.X + (y - Y1) * u.Y;
        }
        /// <summary>Расстояние до отрезка, а не до прямой.</summary>
        public double Distance(double x, double y)
        {
            double t = Math.Clamp(Along(x, y), 0, Length);
            var u = Direction;
            double dx = x - X1 - u.X * t, dy = y - Y1 - u.Y * t;
            return Math.Sqrt(dx * dx + dy * dy);
        }
        public GridAxis ToAxis() => new(Guid.NewGuid(), Name, X1, Y1, X2, Y2);
    }

    public static GridDxfResult Analyze(IReadOnlyList<GridDxfSegment> segments,
        IReadOnlyList<GridDxfText> texts, GridDxfOptions options)
    {
        var issues = new List<GridDxfIssue>();
        var grid = new CoordinateGrid();
        double mpu = options.MetersPerUnit;

        var used = segments.Where(s => options.AxisLayers.Contains(s.Layer)).ToList();
        var raised = used.Where(s => Math.Abs(s.Z1 * mpu) > Tolerance || Math.Abs(s.Z2 * mpu) > Tolerance).ToList();
        if (raised.Count > 0)
        {
            var zs = raised.SelectMany(s => new[] { s.Z1 * mpu, s.Z2 * mpu })
                .Where(z => Math.Abs(z) > Tolerance)
                .Select(z => z.ToString("0.###", CultureInfo.CurrentCulture)).Distinct().Take(6);
            return new(null, [new("axes_not_at_zero", $"{raised.Count}; Z = {string.Join("; ", zs)}")]);
        }

        if (options.AxisLayers.Count > 0)
        {
            var lines = Merge(used, mpu);
            if (lines.Count == 0) return new(null, [new("no_axes")]);
            Name(lines, texts, options, issues);
            Place(grid, lines, issues);
        }
        Levels(grid, texts, options, issues);
        return new(grid, issues);
    }

    /// <summary>Перевод в метры и объединение соосных отрезков одного слоя по крайним проекциям.</summary>
    static List<Line> Merge(List<GridDxfSegment> segments, double mpu)
    {
        var lines = new List<Line>();
        foreach (var s in segments
                     .Select(s => new Line { Layer = s.Layer, X1 = s.X1 * mpu, Y1 = s.Y1 * mpu, X2 = s.X2 * mpu, Y2 = s.Y2 * mpu })
                     .Where(l => l.Length >= Tolerance)
                     .OrderByDescending(l => l.Length))
        {
            var u = s.Direction;
            var host = lines.FirstOrDefault(l => l.Layer == s.Layer
                && Math.Abs(l.Direction.X * u.Y - l.Direction.Y * u.X) <= Math.Sin(AngleTolerance)
                && Math.Abs(l.Offset(s.X1, s.Y1)) <= Tolerance && Math.Abs(l.Offset(s.X2, s.Y2)) <= Tolerance);
            if (host is null)
            {
                lines.Add(s);
                continue;
            }
            var d = host.Direction;
            double t1 = host.Along(s.X1, s.Y1), t2 = host.Along(s.X2, s.Y2);
            double from = Math.Min(0, Math.Min(t1, t2)), to = Math.Max(host.Length, Math.Max(t1, t2));
            (host.X1, host.Y1, host.X2, host.Y2) =
                (host.X1 + d.X * from, host.Y1 + d.Y * from, host.X1 + d.X * to, host.Y1 + d.Y * to);
        }
        return lines;
    }

    /// <summary>Каждый текст — только ближайшей оси; атрибуты блоков важнее обычных текстов.</summary>
    static void Name(List<Line> lines, IReadOnlyList<GridDxfText> texts, GridDxfOptions options, List<GridDxfIssue> issues)
    {
        double mpu = options.MetersPerUnit;
        var labels = lines.ToDictionary(l => l, _ => new List<(double Distance, string Text, bool Attribute)>());
        foreach (var t in texts.Where(t => options.LabelLayers.Contains(t.Layer)))
        {
            var text = t.Text.Trim();
            if (!LabelPattern().IsMatch(text)) continue;
            var nearest = lines.MinBy(l => l.Distance(t.X * mpu, t.Y * mpu))!;
            labels[nearest].Add((nearest.Distance(t.X * mpu, t.Y * mpu), text, t.IsAttribute));
        }

        int unnamed = 0;
        var taken = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var line in lines)
        {
            var own = labels[line];
            if (own.Any(x => x.Attribute)) own = [.. own.Where(x => x.Attribute)];
            if (own.Count == 0)
            {
                line.Name = "?" + ++unnamed;
                issues.Add(new("label_missing", line.Name));
            }
            else
            {
                line.Name = own.MinBy(x => x.Distance).Text;
                var different = own.Select(x => x.Text).Distinct().ToList();
                if (different.Count > 1) issues.Add(new("label_conflict", $"{line.Name}: {string.Join(", ", different)}"));
            }
            if (taken.Contains(line.Name)) issues.Add(new("label_duplicate", line.Name));
            line.Name = GridMerge.UniqueName(line.Name, taken);
            taken.Add(line.Name);
        }
    }

    /// <summary>Начало и поворот местной системы; оси переводятся в неё.</summary>
    static void Place(CoordinateGrid grid, List<Line> lines, List<GridDxfIssue> issues)
    {
        var digits = lines.Where(l => char.IsDigit(l.Name[0]))
            .OrderBy(l => Number(l.Name)).ThenBy(l => l.Name, StringComparer.Ordinal).ToList();
        var letters = lines.Where(l => char.IsLetter(l.Name[0]))
            .OrderBy(l => l.Name.Length).ThenBy(l => l.Name, StringComparer.Ordinal).ToList();

        double theta, ox, oy;
        if (digits.Count > 0 && letters.Count > 0 && Intersect(digits[0], letters[0]) is { } origin)
        {
            (ox, oy) = origin;
            var u = digits[0].Direction;
            (double X, double Y) n = (u.Y, -u.X);
            if (digits.Count > 1)
            {
                var last = digits[^1];
                if (((last.X1 + last.X2) / 2 - ox) * n.X + ((last.Y1 + last.Y2) / 2 - oy) * n.Y < 0) n = (-n.X, -n.Y);
            }
            else
            {
                var v = letters[0].Direction;
                n = v.X < 0 || v.X == 0 && v.Y < 0 ? (-v.X, -v.Y) : v;
            }
            theta = Math.Atan2(n.Y, n.X);
            if (letters.Count > 1)
            {
                var last = letters[^1];
                double y = -((last.X1 + last.X2) / 2 - ox) * Math.Sin(theta) + ((last.Y1 + last.Y2) / 2 - oy) * Math.Cos(theta);
                if (y < 0) issues.Add(new("letters_reversed"));
            }
        }
        else
        {
            theta = Prevailing(lines);
            double c = Math.Cos(theta), s = Math.Sin(theta);
            (double X, double Y) Local(double x, double y) => (x * c + y * s, -x * s + y * c);
            var all = lines.SelectMany(l => new[] { Local(l.X1, l.Y1), Local(l.X2, l.Y2) }).ToList();
            var vertical = new List<double>();
            var horizontal = new List<double>();
            foreach (var l in lines)
            {
                var a = Local(l.X1, l.Y1);
                var b = Local(l.X2, l.Y2);
                if (Math.Abs(b.X - a.X) < Math.Abs(b.Y - a.Y)) vertical.Add((a.X + b.X) / 2);
                else horizontal.Add((a.Y + b.Y) / 2);
            }
            double x0 = vertical.Count > 0 ? vertical.Min() : all.Min(p => p.X);
            double y0 = horizontal.Count > 0 ? horizontal.Min() : all.Min(p => p.Y);
            (ox, oy) = (x0 * c - y0 * s, x0 * s + y0 * c);
        }

        double cos = Math.Cos(theta), sin = Math.Sin(theta);
        foreach (var l in lines)
        {
            (double X, double Y) Local(double x, double y)
                => ((x - ox) * cos + (y - oy) * sin, -(x - ox) * sin + (y - oy) * cos);
            var a = Local(l.X1, l.Y1);
            var b = Local(l.X2, l.Y2);
            (l.X1, l.Y1, l.X2, l.Y2) = (Clean(a.X), Clean(a.Y), Clean(b.X), Clean(b.Y));
        }
        grid.X0 = Clean(ox);
        grid.Y0 = Clean(oy);
        grid.RotationDeg = Clean(theta * 180 / Math.PI);
        grid.Axes = [.. digits.Concat(letters).Concat(lines.Except(digits).Except(letters)).Select(l => l.ToAxis())];

        static double Clean(double v) => GridBuilder.Snap(v);
    }

    static int Number(string name)
        => int.Parse(new string([.. name.TakeWhile(char.IsDigit)]), CultureInfo.InvariantCulture);

    static (double X, double Y)? Intersect(Line a, Line b) => CoordinateGrid.Intersect(a.ToAxis(), b.ToAxis());

    /// <summary>Преобладающее по длине направление по модулю 90° в (−45°, 45°].</summary>
    static double Prevailing(List<Line> lines)
    {
        static double Mod90(Line l)
        {
            double a = Math.Atan2(l.Direction.Y, l.Direction.X) % (Math.PI / 2);
            if (a > Math.PI / 4 + 1e-12) a -= Math.PI / 2;
            if (a <= -Math.PI / 4 + 1e-12) a += Math.PI / 2;
            return a;
        }
        static double Gap(double a, double b)
        {
            double d = Math.Abs(a - b) % (Math.PI / 2);
            return Math.Min(d, Math.PI / 2 - d);
        }
        return Mod90(lines.MaxBy(l => lines.Where(o => Gap(Mod90(o), Mod90(l)) <= AngleTolerance).Sum(o => o.Length))!);
    }

    static void Levels(CoordinateGrid grid, IReadOnlyList<GridDxfText> texts, GridDxfOptions options, List<GridDxfIssue> issues)
    {
        var found = new List<(double Z, string Text)>();
        foreach (var t in texts.Where(t => !t.IsAttribute && options.LevelLayers.Contains(t.Layer)))
        {
            var text = t.Text.Trim();
            if (text.Length == 0) continue;
            double z = GridBuilder.Snap(t.Z * options.MetersPerUnit);
            int i = found.FindIndex(f => Math.Abs(f.Z - z) <= Tolerance);
            if (i < 0) found.Add((z, text));
            else if (found[i].Text != text) issues.Add(new("level_name_conflict", $"{found[i].Text}, {text}"));
        }

        var taken = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var (z, text) in found.OrderBy(f => f.Z))
        {
            var number = text.Replace("%%p", "").Replace("%%P", "").Replace("±", "").Replace(',', '.').Trim();
            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && Math.Abs(value - z) > Tolerance)
                issues.Add(new("level_value_mismatch", $"{text}; Z = {z.ToString("0.###", CultureInfo.CurrentCulture)}"));
            var name = GridMerge.UniqueName(text, taken);
            taken.Add(name);
            grid.Levels.Add(new(Guid.NewGuid(), name, z));
        }
    }
}
