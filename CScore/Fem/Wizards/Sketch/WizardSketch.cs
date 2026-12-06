namespace CScore.Fem.Wizards.Sketch;

/// <summary>Плоскость вида эскиза: U — вдоль оси балки (X), V — Z (вид XZ) или Y (вид XY).</summary>
public enum SketchView { XZ, XY }

/// <summary>Опора в плоскости вида: подвижная, неподвижная шарнирная, защемление.</summary>
public enum SketchSupportGlyph { Roller, Pinned, Fixed }

/// <summary>Вид сосредоточенного воздействия в плоскости вида: сила поперёк оси, сила вдоль оси, момент в плоскости,
/// крутящий момент.</summary>
public enum SketchPointKind { ForceV, ForceU, Moment, Torque }

/// <summary>Элемент сцены эскиза мастера.</summary>
public abstract record SketchItem;

/// <summary>Ось элемента от U1 до U2 (V = 0), м.</summary>
public sealed record SketchBeam(double U1, double U2) : SketchItem;

/// <summary>Опора в точке (U; V), м (у балки V = 0).</summary>
public sealed record SketchSupport(double U, SketchSupportGlyph Glyph, double V = 0) : SketchItem;

/// <summary>Размер от U1 до U2 в ряду Row (0 — участки, 1 — общий), значение — м.</summary>
public sealed record SketchDimension(double U1, double U2, int Row, double Value) : SketchItem;

/// <summary>Распределённая нагрузка на [U1, U2] элемента на уровне V: Q1, Q2 — кН/м, плюс — «к оси сверху» (вниз в XZ, против +Y в XY).</summary>
public sealed record SketchDistributed(double U1, double U2, double Q1, double Q2, double V = 0) : SketchItem;

/// <summary>Сосредоточенное воздействие в U: сила по V (плюс — к оси сверху), по U (плюс — вдоль +X), момент в плоскости
/// (плюс — против часовой стрелки на экране) или крутящий момент (плюс — по правилу правой руки вокруг +X), кН или кН·м.</summary>
public sealed record SketchPoint(double U, SketchPointKind Kind, double Value, double V = 0) : SketchItem;

/// <summary>Сцена эскиза: элементы и габарит по U, м.</summary>
public sealed class WizardSketch
{
    /// <summary>Элементы сцены в порядке рисования.</summary>
    public List<SketchItem> Items { get; } = [];
    /// <summary>Левая граница габарита по U, м.</summary>
    public double UMin { get; set; }
    /// <summary>Правая граница габарита по U, м.</summary>
    public double UMax { get; set; }
    /// <summary>Нижняя граница габарита по V, м; равна верхней — эскиз одной оси (балка).</summary>
    public double VMin { get; set; }
    /// <summary>Верхняя граница габарита по V, м.</summary>
    public double VMax { get; set; }
    /// <summary>План (плита): вид сверху, вписывание по обеим осям, ось V вверх.</summary>
    public bool IsPlan { get; set; }
    /// <summary>Двумерная сцена (рама, ферма): вписывание по обеим осям.</summary>
    public bool IsPlane => VMax > VMin;
}

/// <summary>Стержень от (U1; V1) до (U2; V2), м — рамы и фермы.</summary>
public sealed record SketchMember(double U1, double V1, double U2, double V2) : SketchItem;

/// <summary>Шарнир у конца стержня: узел (U; V), м, и направление от узла к стержню (DU; DV — единичный вектор).</summary>
public sealed record SketchHinge(double U, double V, double DU, double DV) : SketchItem;

/// <summary>Вертикальный размер от V1 до V2 в столбце Col справа от схемы (0 — этажи, 1 — общий), значение — м.</summary>
public sealed record SketchDimensionV(double V1, double V2, int Col, double Value) : SketchItem;

/// <summary>Вид подписи эскиза: номер узла или тег стержня.</summary>
public enum SketchLabelKind { Node, Member }

/// <summary>Подпись в точке (U; V), м: номер узла (<see cref="Below"/> — под узлом, иначе над) или тег стержня в его
/// середине. <see cref="AtU"/>/<see cref="AtV"/> — место подписи узла, разведённой с соседними (null — у узла).</summary>
public sealed record SketchLabel(double U, double V, string Text, SketchLabelKind Kind, bool Below = false,
    double? AtU = null, double? AtV = null) : SketchItem;

/// <summary>Опирание в плане: кромка или колонна плиты; <see cref="Free"/> — свободная сторона (только номер).</summary>
public enum SketchPlanSupport { Pinned, Fixed, Free }

/// <summary>Контур плиты в плане (U = X, V = Y), м: внешний и отверстия (точки без повтора первой).</summary>
public sealed record SketchPlate(IReadOnlyList<(double U, double V)> Hull, IReadOnlyList<IReadOnlyList<(double U, double V)>> Holes)
    : SketchItem;

/// <summary>
/// Сторона контура плиты в плане: полилиния вершин стороны, м (у замкнутой стороны последняя точка равна первой), вид
/// опирания, номер стороны, внешние нормали граней (единичные, по одной на грань) — сторона штриховки, место номера
/// (середина длины стороны) и внешняя нормаль в нём.
/// </summary>
public sealed record SketchEdgeSupport(IReadOnlyList<(double U, double V)> Points, SketchPlanSupport Kind, string Label,
    IReadOnlyList<(double NU, double NV)> Normals, double LabelU, double LabelV, double LabelNU, double LabelNV) : SketchItem;

/// <summary>Колонна плиты в плане, м: значок опоры; <see cref="Outline"/> — след сечения стержня с поворотом (null — без следа).</summary>
public sealed record SketchColumn(double U, double V, SketchPlanSupport Kind, IReadOnlyList<(double U, double V)>? Outline = null)
    : SketchItem;

/// <summary>Вид линии плана: стена — линейная опора, стена-пластина, балка.</summary>
public enum SketchPlanLineKind { WallLine, WallPlate, Beam }

/// <summary>
/// Стена или балка в плане: отрезок (кусок стены в плите или отрезок балки), м; вид; ширина в масштабе, м (стена-пластина —
/// толщина, балка — b; 0 — без ширины); условие (у балки — опора свободного конца, если есть, иначе <see cref="SketchPlanSupport.Free"/>).
/// </summary>
public sealed record SketchPlanLine(double U1, double V1, double U2, double V2, SketchPlanLineKind Kind, double Width,
    SketchPlanSupport Support) : SketchItem;

/// <summary>Ось координационной сетки в плане: отрезок, м, и имя (кружок у начала).</summary>
public sealed record SketchGridAxis(double U1, double V1, double U2, double V2, string Name) : SketchItem;

/// <summary>Равномерная нагрузка по всей плите, кПа (плюс вниз) — заливка контура с подписью.</summary>
public sealed record SketchAreaLoad(double Q) : SketchItem;

/// <summary>Сила из плоскости плана в точке, м; значение кН (плюс — вниз, «от зрителя»).</summary>
public sealed record SketchNormalForce(double U, double V, double Value) : SketchItem;

/// <summary>Ориентировочная сетка КЭ: линии с шагом Step, м, внутри контура плиты.</summary>
public sealed record SketchMeshGrid(double Step) : SketchItem;

/// <summary>Зона нагрузки в плане: полигон, м, имя; q — сумма нагрузок по зоне выбранного загружения, кПа (плюс вниз; 0 —
/// зона в загружении не нагружена — только контур).</summary>
public sealed record SketchZone(IReadOnlyList<(double U, double V)> Points, string Name, double Q) : SketchItem;

/// <summary>Точка заданного смещения опоры в плане, м, с подписью компонент (загружение — выбранное на эскизе).</summary>
public sealed record SketchDisplacement(double U, double V, string Text) : SketchItem;

/// <summary>Линия погонной нагрузки в плане: ломаная, м, имя; q — сумма нагрузок по линии выбранного загружения, кН/м
/// (плюс вниз; 0 — не нагружена).</summary>
public sealed record SketchLoadLine(IReadOnlyList<(double U, double V)> Points, string Name, double Q) : SketchItem;