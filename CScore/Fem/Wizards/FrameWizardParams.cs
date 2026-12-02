using System.Text.Json.Serialization;

namespace CScore.Fem.Wizards;

/// <summary>Опора низа колонн рамы: защемление или шарнир в плоскости рамы (из плоскости закреплена всегда).</summary>
public enum FrameBaseSupport
{
    /// <summary>Защемление: закреплены все шесть DOF.</summary>
    Fixed,
    /// <summary>Шарнир: свободен только поворот в плоскости рамы (Ry).</summary>
    Pinned,
}

/// <summary>Узлы ригель — колонна: жёсткие или шарнирные (освобождены изгибающие моменты на концах пролётных ригелей).</summary>
public enum FrameJoints
{
    /// <summary>Жёсткие узлы.</summary>
    Rigid,
    /// <summary>Шарнирные: концы пролётных ригелей с освобождёнными My и Mz; консоли — жёстко к колонне.</summary>
    Pinned,
}

/// <summary>Вид нагрузки мастера рамы.</summary>
public enum FrameLoadKind
{
    /// <summary>Равномерная распределённая на ригели.</summary>
    Distributed,
    /// <summary>Узловая: силы и момент в узлах оси.</summary>
    Node,
}

/// <summary>
/// Нагрузка мастера рамы. Этаж: <c>all</c> или 1…M (уровень верха этажа). Распределённая — равномерная по ригелям
/// участка: <c>all</c>, <c>left</c>/<c>right</c> (консоли), 1…N (пролёты). Узловая — в узлах оси: <c>all</c> (все оси
/// колонн), 1…N+1, <c>left</c>/<c>right</c> (концы консолей).
/// </summary>
public sealed class FrameLoadParams
{
    /// <summary>Вид: distributed — на ригели, node — узловая.</summary>
    public FrameLoadKind Kind { get; set; } = FrameLoadKind.Distributed;
    /// <summary>Этаж: all или 1…M (число или строка).</summary>
    [JsonConverter(typeof(FemWizardSpanConverter))]
    public string Storey { get; set; } = "all";
    /// <summary>Участок ригеля распределённой нагрузки: all, left, 1…N, right.</summary>
    [JsonConverter(typeof(FemWizardSpanConverter))]
    public string Span { get; set; } = "all";
    /// <summary>Ось узловой нагрузки: all, 1…N+1, left, right (концы консолей).</summary>
    [JsonConverter(typeof(FemWizardSpanConverter))]
    public string Axis { get; set; } = "1";
    /// <summary>Равномерная нагрузка на ригель, кН/м (плюс вниз).</summary>
    public double Q { get; set; }
    /// <summary>Узловая сила вдоль X, кН (плюс по +X).</summary>
    public double Fx { get; set; }
    /// <summary>Узловая вертикальная сила, кН (плюс вниз).</summary>
    public double Fz { get; set; }
    /// <summary>Узловой момент вокруг Y, кН·м (правило правой руки).</summary>
    public double My { get; set; }
}

/// <summary>Загружение мастера рамы с нагрузками.</summary>
public sealed class FrameLoadCaseParams : FemWizardLoadCaseParams
{
    /// <summary>Нагрузки загружения.</summary>
    public List<FrameLoadParams> Loads { get; set; } = [];
}

/// <summary>
/// Параметры плоской рамы в плоскости XZ: пролёты слева направо, этажи снизу вверх, консоли ригелей на всех этажах,
/// опоры низа колонн, узлы ригелей, сечения колонн и ригелей, загружения. x = 0 — левый конец (у левой консоли — её конец).
/// </summary>
public sealed class FrameWizardParams
{
    /// <summary>Пролёты (расстояния между осями колонн), м; хотя бы один.</summary>
    public List<double> Spans { get; set; } = [6.0];
    /// <summary>Высоты этажей снизу вверх, м; хотя бы один.</summary>
    public List<double> Storeys { get; set; } = [3.3];
    /// <summary>Консоль ригелей слева, м; null — нет.</summary>
    public double? ConsoleLeft { get; set; }
    /// <summary>Консоль ригелей справа, м; null — нет.</summary>
    public double? ConsoleRight { get; set; }
    /// <summary>Опора низа колонн: fixed — защемление, pinned — шарнир.</summary>
    public FrameBaseSupport BaseSupport { get; set; } = FrameBaseSupport.Fixed;
    /// <summary>Узлы ригелей: rigid — жёсткие, pinned — шарнирные.</summary>
    public FrameJoints Joints { get; set; } = FrameJoints.Rigid;
    /// <summary>Сечение колонн.</summary>
    public FemWizardSectionChoice Columns { get; set; } = new() { B = 0.4, H = 0.4 };
    /// <summary>Сечение ригелей.</summary>
    public FemWizardSectionChoice Beams { get; set; } = new() { B = 0.3, H = 0.6 };
    /// <summary>Шаг сетки стержней, м.</summary>
    public double MeshStepM { get; set; } = 0.5;
    /// <summary>Загружения с нагрузками.</summary>
    public List<FrameLoadCaseParams> LoadCases { get; set; } = [];
}
