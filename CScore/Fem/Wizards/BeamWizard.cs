using System.Globalization;

namespace CScore.Fem.Wizards;

/// <summary>Мастер балки: участки, опоры, генерация модели схемы (детерминированно).</summary>
public static partial class BeamWizard
{
    /// <summary>Роль сечения балки.</summary>
    public const string RoleBeam = "beam";

    /// <summary>Участок балки: <c>left</c>, <c>1</c>…<c>N</c>, <c>right</c>; абсциссы концов, м.</summary>
    public sealed record Segment(string Key, double Start, double End)
    {
        /// <summary>Длина, м.</summary>
        public double Length => End - Start;
    }

    /// <summary>Участки слева направо (левая консоль, пролёты, правая консоль); x = 0 — левый конец балки.</summary>
    public static List<Segment> Segments(BeamWizardParams p)
    {
        var list = new List<Segment>();
        double x = 0;
        if (p.ConsoleLeft is double cl) { list.Add(new("left", 0, cl)); x = cl; }
        for (int i = 0; i < p.Spans.Count; i++)
        {
            list.Add(new((i + 1).ToString(CultureInfo.InvariantCulture), x, x + p.Spans[i]));
            x += p.Spans[i];
        }
        if (p.ConsoleRight is double cr) list.Add(new("right", x, x + cr));
        return list;
    }

    /// <summary>Абсциссы опор слева направо (их на одну больше, чем пролётов).</summary>
    public static List<double> SupportXs(BeamWizardParams p)
    {
        double x = p.ConsoleLeft ?? 0;
        var xs = new List<double> { x };
        foreach (double s in p.Spans) xs.Add(x += s);
        return xs;
    }

    /// <summary>Действующая маска опоры <paramref name="index"/>: заданная или по умолчанию; в плоском режиме — с
    /// <see cref="BeamSupportPresets.PlaneLock"/>.</summary>
    public static int SupportMask(BeamWizardParams p, int index)
    {
        int mask = index < p.Supports.Count ? p.Supports[index] : BeamSupportPresets.Default(index);
        return p.Spatial ? mask : mask | BeamSupportPresets.PlaneLock;
    }

    /// <summary>Участки, к которым относится нагрузка с ключом <paramref name="span"/>; пусто — такого нет.</summary>
    public static List<Segment> Targets(List<Segment> segments, string span) =>
        string.Equals(span, "all", StringComparison.OrdinalIgnoreCase)
            ? segments
            : segments.Where(s => string.Equals(s.Key, span, StringComparison.OrdinalIgnoreCase)).ToList();
}
