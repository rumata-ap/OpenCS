namespace CScore.Sp63Punching.Plan;

/// <summary>Роли слоёв плана перекрытия: множества имён слоёв (без учёта регистра задаёт вызывающий).</summary>
public sealed record PunchingPlanLayers(IReadOnlySet<string> Columns, IReadOnlySet<string> Walls, IReadOnlySet<string> Slab,
    IReadOnlySet<string> Holes, IReadOnlySet<string> Capitals, IReadOnlySet<string> Rebar);

/// <summary>Оси сетки в координатах чертежа, м: начало и поворот оси X сетки против часовой стрелки; без сетки — <see cref="Identity"/>.</summary>
public readonly record struct PunchingPlanFrame(double X0, double Y0, double RotationDeg)
{
    public static PunchingPlanFrame Identity => new(0, 0, 0);

    /// <summary>Точка чертежа → оси сетки.</summary>
    public PlanPoint ToFrame(PlanPoint world) => PunchingPlanGeometry.Rotate(world - new PlanPoint(X0, Y0), -RotationDeg);

    /// <summary>Оси сетки → точка чертежа.</summary>
    public PlanPoint ToWorld(PlanPoint local) => PunchingPlanGeometry.Rotate(local, RotationDeg) + new PlanPoint(X0, Y0);
}

/// <summary>
/// Параметры разбора плана: множитель «м на единицу чертежа», h и h0 плиты, hc капители (из шаблона — их нет в чертеже),
/// шаги поперечной арматуры по умолчанию (для линий без марок), оси сетки и пределы влияния (как у МКЭ-поиска).
/// </summary>
public sealed record PunchingPlanOptions(double MetersPerUnit, double H, double H0, double Hc,
    double DefaultStep, double DefaultRowStep, PunchingPlanFrame Frame,
    double EdgeInfluence = 6, double HoleInfluence = 6, double WallRatio = 4);

/// <summary>Вид кандидата в узел.</summary>
public enum PunchingPlanJointKind
{
    /// <summary>Колонна или пилон.</summary>
    Column,
    /// <summary>Торец стены.</summary>
    WallEnd,
    /// <summary>Угол двух стен под 90°.</summary>
    WallCorner,
}

/// <summary>Отверстие в осях узла: многоугольник (против часовой стрелки), у окружности чертежа — диаметр; центр — окружности или габарита.</summary>
public sealed record PunchingPlanHole(IReadOnlyList<PlanPoint> Polygon, double? D, PlanPoint Center);

/// <summary>Капитель в осях узла: форма и смещение центра (hc — из шаблона).</summary>
public sealed record PunchingPlanCapital(PunchingLoadArea Area, PlanPoint Offset);

/// <summary>Лучи крестовой раскладки вдоль одной оси: число линий, шаг линий sw, наличие лучей в сторону + и −.</summary>
public sealed record PunchingPlanCrossArm(int Lines, double Step, bool Positive, bool Negative);

/// <summary>
/// Поперечная арматура узла по чертежу, м: раскладка («uniform» | «cross»), Ø из марки (null — из шаблона), ряды
/// (s1, sd, число), шаг вдоль контура sw, лучи креста; <see cref="FromLines"/> — нарисована линиями.
/// </summary>
public sealed record PunchingPlanRebar(string Layout, double? Diameter, double FirstRow, double RowStep, int RowCount,
    double Step, PunchingPlanCrossArm? CrossX, PunchingPlanCrossArm? CrossY, bool FromLines);

/// <summary>Кандидат в узел продавливания: опора плана с геометрией в осях узла.</summary>
public sealed record PunchingPlanJoint
{
    public PunchingPlanJointKind Kind { get; init; }
    /// <summary>Начало осей узла в координатах чертежа, м.</summary>
    public PlanPoint Origin { get; init; }
    /// <summary>Поворот оси x узла относительно оси X сетки (рамки), градусы против часовой.</summary>
    public double RotationDeg { get; init; }
    /// <summary>Грузовая площадь в осях узла (у стены — кусок стены в зоне контура при h0 шаблона).</summary>
    public PunchingLoadArea Area { get; init; } = new PunchingLoadArea.Rectangle(0.4, 0.4);
    public PunchingWall? Wall { get; init; }
    public PunchingPlanCapital? Capital { get; init; }
    public IReadOnlyList<PunchingSlabEdge> Edges { get; init; } = [];
    public IReadOnlyList<PunchingPlanHole> Holes { get; init; } = [];
    public PunchingPlanRebar? Rebar { get; init; }
    public List<PunchingWarning> Warnings { get; init; } = [];
    /// <summary>Контуры для плана окна в координатах чертежа, м: опора (у стены — её прямоугольники у узла), капитель.</summary>
    public List<IReadOnlyList<PlanPoint>> Outlines { get; init; } = [];

    /// <summary>Точка чертежа → оси узла.</summary>
    public PlanPoint ToLocal(PlanPoint world, PunchingPlanFrame frame) =>
        PunchingPlanGeometry.Rotate(world - Origin, -(frame.RotationDeg + RotationDeg));

    /// <summary>Оси узла → точка чертежа.</summary>
    public PlanPoint ToWorld(PlanPoint local, PunchingPlanFrame frame) =>
        PunchingPlanGeometry.Rotate(local, frame.RotationDeg + RotationDeg) + Origin;
}

/// <summary>Итог разбора: кандидаты (по Y, затем по X начала) и предупреждения файла.</summary>
public sealed record PunchingPlanResult(List<PunchingPlanJoint> Joints, List<PunchingWarning> Warnings);
