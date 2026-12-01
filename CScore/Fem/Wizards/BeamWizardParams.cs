using System.Text.Json.Serialization;

namespace CScore.Fem.Wizards;

/// <summary>Вид нагрузки мастера балки.</summary>
public enum BeamLoadKind { Distributed, Point }

/// <summary>Направление распределённой нагрузки: Z — вертикальная (плюс вниз), Y — горизонтальная (плюс по +Y).</summary>
public enum BeamLoadDirection { Z, Y }

/// <summary>
/// Нагрузка мастера балки на участок: <c>"all"</c> — все участки, <c>"left"</c>/<c>"right"</c> — консоли, <c>"1"</c>…
/// — пролёты. Расстояния — от левого конца участка (у пролёта — от левой опоры).
/// </summary>
public sealed class BeamLoadParams
{
    /// <summary>Вид: distributed — распределённая, point — сосредоточенная.</summary>
    public BeamLoadKind Kind { get; set; } = BeamLoadKind.Distributed;
    /// <summary>Участок: all, left, right или номер пролёта 1…N (число или строка).</summary>
    [JsonConverter(typeof(FemWizardSpanConverter))]
    public string Span { get; set; } = "all";
    /// <summary>Направление распределённой нагрузки: z (плюс вниз) или y.</summary>
    public BeamLoadDirection Direction { get; set; } = BeamLoadDirection.Z;
    /// <summary>Интенсивность в начале участка нагрузки, кН/м (по Z — плюс вниз).</summary>
    public double Q1 { get; set; }
    /// <summary>Интенсивность в конце участка нагрузки, кН/м; null — как q1 (равномерная).</summary>
    public double? Q2 { get; set; }
    /// <summary>Начало участка нагрузки от левого конца участка, м; null — 0.</summary>
    public double? From { get; set; }
    /// <summary>Конец участка нагрузки от левого конца участка, м; null — до конца участка.</summary>
    public double? To { get; set; }
    /// <summary>Точка сосредоточенной нагрузки от левого конца участка, м.</summary>
    public double X { get; set; }
    /// <summary>Сила вдоль X, кН.</summary>
    public double Fx { get; set; }
    /// <summary>Сила вдоль Y, кН.</summary>
    public double Fy { get; set; }
    /// <summary>Вертикальная сила, кН (плюс вниз).</summary>
    public double Fz { get; set; }
    /// <summary>Момент вокруг X (крутящий), кН·м.</summary>
    public double Mx { get; set; }
    /// <summary>Момент вокруг Y, кН·м.</summary>
    public double My { get; set; }
    /// <summary>Момент вокруг Z, кН·м.</summary>
    public double Mz { get; set; }
}

/// <summary>Загружение мастера балки с нагрузками.</summary>
public sealed class BeamLoadCaseParams : FemWizardLoadCaseParams
{
    /// <summary>Нагрузки загружения.</summary>
    [JsonPropertyOrder(1)]
    public List<BeamLoadParams> Loads { get; set; } = [];
}

/// <summary>Пресеты масок опор балки (биты <see cref="FemNode.DofMask"/>: Tx Ty Tz Rx Ry Rz).</summary>
public static class BeamSupportPresets
{
    public const int Tx = 1, Ty = 2, Tz = 4, Rx = 8, Ry = 16, Rz = 32;
    /// <summary>Шарнирно-неподвижная: перемещения и кручение.</summary>
    public const int PinnedFixed = Tx | Ty | Tz | Rx;
    /// <summary>Шарнирно-подвижная вдоль X.</summary>
    public const int PinnedSliding = Ty | Tz | Rx;
    /// <summary>Защемление.</summary>
    public const int Fixed = FemBoundaryDofs.All;
    /// <summary>Закрепления из плоскости XZ, добавляемые в плоском режиме.</summary>
    public const int PlaneLock = Ty | Rx | Rz;

    /// <summary>Опора по умолчанию: первая — неподвижная, остальные — подвижные вдоль X.</summary>
    public static int Default(int index) => index == 0 ? PinnedFixed : PinnedSliding;
}

/// <summary>
/// Параметры мастера балки: ось вдоль X от левого конца (x = 0), пролёты слева направо, консоли по флажку, опоры в
/// точках опирания (их на одну больше, чем пролётов), сечение, загружения с нагрузками.
/// </summary>
public sealed class BeamWizardParams
{
    /// <summary>Длины пролётов, м. Пусто — только консоль (одна опора).</summary>
    public List<double> Spans { get; set; } = [6.0];
    /// <summary>Длина левой консоли, м; null — нет.</summary>
    public double? ConsoleLeft { get; set; }
    /// <summary>Длина правой консоли, м; null — нет.</summary>
    public double? ConsoleRight { get; set; }
    /// <summary>Пространственная схема (иначе плоская XZ: Y и кручение закреплены во всех опорах).</summary>
    public bool Spatial { get; set; }
    /// <summary>Маски опор слева направо (биты 0–5: X Y Z UX UY UZ); недостающие — по умолчанию (первая неподвижная,
    /// остальные подвижные), лишние не используются.</summary>
    public List<int> Supports { get; set; } = [];
    /// <summary>Поворот сечения вокруг оси балки β, градусы.</summary>
    public double RotationDeg { get; set; }
    /// <summary>Сечение балки.</summary>
    public FemWizardSectionChoice Section { get; set; } = new();
    /// <summary>Шаг сетки стержней, м.</summary>
    public double MeshStepM { get; set; } = 0.5;
    /// <summary>Загружения с нагрузками.</summary>
    public List<BeamLoadCaseParams> LoadCases { get; set; } = [];
}
