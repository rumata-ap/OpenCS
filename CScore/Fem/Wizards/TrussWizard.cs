using System.Globalization;

namespace CScore.Fem.Wizards;

/// <summary>Вид стержня фермы.</summary>
public enum TrussBarKind { BottomChord, TopChord, Web }

/// <summary>Узел топологии фермы, м; <see cref="OnBottom"/>/<see cref="OnTop"/> — принадлежность поясам (крайний узел
/// треугольной фермы — обоим).</summary>
public sealed record TrussLayoutNode(double X, double Z, bool OnBottom, bool OnTop);

/// <summary>Стержень фермы между узлами <see cref="A"/> → <see cref="B"/> (индексы в <see cref="TrussLayout.Nodes"/>).</summary>
public sealed record TrussLayoutBar(int A, int B, TrussBarKind Kind);

/// <summary>Топология фермы: узлы (сначала нижний пояс, затем узлы только верхнего), стержни (нижний пояс, верхний, решётка),
/// индексы узлов поясов слева направо.</summary>
public sealed record TrussLayout(IReadOnlyList<TrussLayoutNode> Nodes, IReadOnlyList<TrussLayoutBar> Bars,
    IReadOnlyList<int> Bottom, IReadOnlyList<int> Top);

/// <summary>Мастер плоской фермы (XZ): высоты, топология, цели нагрузок, опоры, генерация модели.</summary>
public static partial class TrussWizard
{
    /// <summary>Роль сечения поясов.</summary>
    public const string RoleChord = "chord";
    /// <summary>Роль сечения решётки.</summary>
    public const string RoleWeb = "web";
    /// <summary>Шарнир фермы: освобождён изгиб в плоскости XZ — местный Mz (местная z стержня в XZ перпендикулярна
    /// плоскости, <see cref="BeamLocalAxisConvention"/>).</summary>
    public const int InPlaneHinge = 0b100000;
    const double Eps = 1e-9;

    /// <summary>Высота фермы в точке j = 0…n нижнего пояса, м.</summary>
    public static double HeightAt(TrussWizardParams p, int j)
    {
        double t = (double)j / p.Panels, peak = 1 - Math.Abs(2 * t - 1);
        return p.Outline switch
        {
            TrussOutline.Parallel => p.Height,
            TrussOutline.Mono => p.Height + (p.RidgeHeight - p.Height) * t,
            TrussOutline.Gable => p.Height + (p.RidgeHeight - p.Height) * peak,
            _ => p.RidgeHeight * peak,
        };
    }

    /// <summary>
    /// Топология по проверенным параметрам (<see cref="TrussWizardValidator"/>). Узлы нижнего пояса — во всех точках
    /// (у решётки triangular — в чётных), верхнего — над ними (у triangular — в нечётных); точка с нулевой высотой — один
    /// узел обоих поясов. Пояса — по соседним узлам, затем стойки и раскосы по панелям; совпадающий стержень не дублируется.
    /// </summary>
    public static TrussLayout Layout(TrussWizardParams p)
    {
        int n = p.Panels;
        double a = p.Span / n;
        bool warren = p.Lattice == TrussLattice.Triangular;
        // Треугольная решётка: узлы пояса опирания — в чётных точках, другого пояса — в нечётных; точка нулевой высоты —
        // общий узел обоих поясов.
        int bottomParity = p.Supports == TrussChord.Bottom ? 0 : 1;
        bool OnBottom(int j) => !warren || j % 2 == bottomParity || HeightAt(p, j) <= Eps;
        bool OnTop(int j) => !warren || j % 2 != bottomParity || HeightAt(p, j) <= Eps;
        var nodes = new List<TrussLayoutNode>();
        var bot = new SortedDictionary<int, int>();
        var top = new SortedDictionary<int, int>();
        for (int j = 0; j <= n; j++)
        {
            if (!OnBottom(j)) continue;
            bool shared = HeightAt(p, j) <= Eps;
            bot[j] = nodes.Count;
            if (shared) top[j] = nodes.Count;
            nodes.Add(new(j * a, 0, true, shared));
        }
        for (int j = 0; j <= n; j++)
        {
            if (!OnTop(j) || HeightAt(p, j) <= Eps) continue;
            top[j] = nodes.Count;
            nodes.Add(new(j * a, HeightAt(p, j), false, true));
        }

        var bars = new List<TrussLayoutBar>();
        var seen = new HashSet<(int, int)>();
        void Add(int u, int v, TrussBarKind kind)
        {
            if (u != v && seen.Add((Math.Min(u, v), Math.Max(u, v)))) bars.Add(new(u, v, kind));
        }
        var bottom = bot.Values.ToList();
        var topChord = top.Values.ToList();
        for (int i = 0; i + 1 < bottom.Count; i++) Add(bottom[i], bottom[i + 1], TrussBarKind.BottomChord);
        for (int i = 0; i + 1 < topChord.Count; i++) Add(topChord[i], topChord[i + 1], TrussBarKind.TopChord);
        for (int j = 0; j <= n; j++)
        {
            if (!warren && bot.TryGetValue(j, out int b) && top.TryGetValue(j, out int t)) Add(b, t, TrussBarKind.Web);
            if (j == n) break;
            // Треугольная решётка: в каждой точке один узел — раскос соединяет соседние точки.
            var (u, v) = warren ? (bot.TryGetValue(j, out int wa) ? wa : top[j], bot.TryGetValue(j + 1, out int wb) ? wb : top[j + 1])
                : p.Lattice == TrussLattice.Diagonal
                ? (j + 0.5) * a < p.Span / 2 - Eps ? (top[j], bot[j + 1]) : (bot[j], top[j + 1])
                : j % 2 == 0 ? (bot[j], top[j + 1]) : (top[j], bot[j + 1]);
            Add(u, v, TrussBarKind.Web);
        }
        return new(nodes, bars, bottom, topChord);
    }

    /// <summary>Узлы пояса слева направо.</summary>
    public static IReadOnlyList<int> ChordNodes(TrussLayout t, TrussChord chord) => chord == TrussChord.Top ? t.Top : t.Bottom;

    /// <summary>Узлы нагрузки по ключу: all — все узлы пояса, 1…k — узел слева направо; пусто — такого нет.</summary>
    public static List<int> NodeTargets(TrussLayout t, TrussChord chord, string key)
    {
        var list = ChordNodes(t, chord);
        if (string.Equals(key, "all", StringComparison.OrdinalIgnoreCase)) return [.. list];
        return int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) && k >= 1 && k <= list.Count
            ? [list[k - 1]] : [];
    }

    /// <summary>Теги КонЭ по стержням топологии (индекс — стержень): «BC1…» нижний пояс, «TC1…» верхний, «W1…» решётка в
    /// порядке <see cref="TrussLayout.Bars"/>. Тег узла — его индекс + 1.</summary>
    public static string[] BarTags(TrussLayout t)
    {
        var tags = new string[t.Bars.Count];
        int bc = 0, tc = 0, w = 0;
        for (int b = 0; b < t.Bars.Count; b++)
            tags[b] = t.Bars[b].Kind switch
            {
                TrussBarKind.BottomChord => $"BC{++bc}",
                TrussBarKind.TopChord => $"TC{++tc}",
                _ => $"W{++w}",
            };
        return tags;
    }

    /// <summary>Опорные узлы: крайние узлы пояса опирания.</summary>
    public static (int Left, int Right) SupportNodes(TrussLayout t, TrussWizardParams p)
    {
        var list = ChordNodes(t, p.Supports);
        return (list[0], list[^1]);
    }
}
