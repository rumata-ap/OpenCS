using System.Globalization;

namespace CScore.Fem.Wizards;

/// <summary>Мастер плоской рамы (XZ): оси колонн, уровни, участки ригелей, цели нагрузок, генерация модели.</summary>
public static partial class FrameWizard
{
    /// <summary>Роль сечения колонн.</summary>
    public const string RoleColumn = "column";
    /// <summary>Роль сечения ригелей (та же, что у балки).</summary>
    public const string RoleBeam = BeamWizard.RoleBeam;

    /// <summary>Маска опоры низа колонны: защемление — все DOF, шарнир — все, кроме поворота в плоскости (Ry).</summary>
    public static int BaseMask(FrameWizardParams p) =>
        p.BaseSupport == FrameBaseSupport.Fixed ? FemBoundaryDofs.All : FemBoundaryDofs.All & ~BeamSupportPresets.Ry;

    /// <summary>Абсциссы осей колонн (их на одну больше, чем пролётов), м.</summary>
    public static List<double> AxisXs(FrameWizardParams p)
    {
        double x = p.ConsoleLeft ?? 0;
        var xs = new List<double> { x };
        foreach (double s in p.Spans) xs.Add(x += s);
        return xs;
    }

    /// <summary>Отметки уровней 0…M (низ колонн и верх каждого этажа), м.</summary>
    public static List<double> Levels(FrameWizardParams p)
    {
        double z = 0;
        var zs = new List<double> { z };
        foreach (double h in p.Storeys) zs.Add(z += h);
        return zs;
    }

    /// <summary>Участки ригеля этажа (одинаковы на всех этажах) — как у балки: left, 1…N, right.</summary>
    public static List<BeamWizard.Segment> Segments(FrameWizardParams p) =>
        BeamWizard.Segments(new BeamWizardParams { Spans = p.Spans, ConsoleLeft = p.ConsoleLeft, ConsoleRight = p.ConsoleRight });

    /// <summary>Этажи 1…M по ключу (all или номер); пусто — такого нет.</summary>
    public static List<int> StoreyTargets(FrameWizardParams p, string key)
    {
        if (string.Equals(key, "all", StringComparison.OrdinalIgnoreCase)) return Enumerable.Range(1, p.Storeys.Count).ToList();
        return Number(key) is int k && k >= 1 && k <= p.Storeys.Count ? [k] : [];
    }

    /// <summary>Абсциссы узлов оси по ключу: all — все оси колонн, 1…N+1 — ось, left/right — концы консолей; пусто —
    /// такой нет.</summary>
    public static List<double> AxisTargets(FrameWizardParams p, string key)
    {
        var axes = AxisXs(p);
        if (string.Equals(key, "all", StringComparison.OrdinalIgnoreCase)) return axes;
        if (string.Equals(key, "left", StringComparison.OrdinalIgnoreCase)) return p.ConsoleLeft != null ? [0.0] : [];
        if (string.Equals(key, "right", StringComparison.OrdinalIgnoreCase))
            return p.ConsoleRight is double cr ? [axes[^1] + cr] : [];
        return Number(key) is int k && k >= 1 && k <= axes.Count ? [axes[k - 1]] : [];
    }

    static int? Number(string key) =>
        int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) ? k : null;
}
