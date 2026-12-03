namespace CScore.Fem.Wizards;

/// <summary>Откуда берётся сечение пластины мастера.</summary>
public enum FemWizardPlateKind
{
    /// <summary>Сечение пластины проекта по имени.</summary>
    Existing,
    /// <summary>Новое (или равное существующее) сечение пластины: толщина, бетон, класс арматуры, без слоёв армирования.</summary>
    New,
}

/// <summary>Выбор сечения пластины мастера: из проекта или новое h + бетон + арматура.</summary>
public sealed class FemWizardPlateChoice
{
    /// <summary>Вид выбора: existing — сечение пластины проекта, new — новое по толщине и классам.</summary>
    public FemWizardPlateKind Kind { get; set; } = FemWizardPlateKind.New;
    /// <summary>Имя сечения пластины проекта (existing).</summary>
    public string? Tag { get; set; }
    /// <summary>Толщина, м (new).</summary>
    public double H { get; set; } = 0.2;
    /// <summary>Класс бетона, например «B25» (new).</summary>
    public string Concrete { get; set; } = "B25";
    /// <summary>Класс арматуры, например «A500» (new; слои армирования задаются потом в свойствах плиты).</summary>
    public string Rebar { get; set; } = "A500";
}

/// <summary>Опирание кромки плиты.</summary>
public enum PlateEdgeSupport
{
    /// <summary>Свободная кромка.</summary>
    Free,
    /// <summary>Шарнирное опирание: прогиб и поворот вдоль кромки закреплены, поворот поперёк свободен.</summary>
    Pinned,
    /// <summary>Защемление: прогиб и оба поворота закреплены.</summary>
    Fixed,
}

/// <summary>Пресет контура плиты: подсказка окна, в параметрах хранятся вершины.</summary>
public enum PlateContourPresetKind { Rect, LShape, UShape, Circle, Polygon }

/// <summary>Параметры пресета: A×B — габарит (у круга и многоугольника A — диаметр описанной окружности); C×D — вырез
/// (Г — в правом верхнем углу, П — проём по центру верхней стороны); N — число сторон (0 — по шагу сетки).</summary>
public sealed class PlateContourPreset
{
    /// <summary>Вид: rect — прямоугольник, lShape — Г, uShape — П, circle — круг, polygon — правильный многоугольник.</summary>
    public PlateContourPresetKind Kind { get; set; } = PlateContourPresetKind.Rect;
    /// <summary>Габарит по X, м (круг и многоугольник — диаметр описанной окружности).</summary>
    public double A { get; set; } = 6;
    /// <summary>Габарит по Y, м.</summary>
    public double B { get; set; } = 6;
    /// <summary>Ширина выреза Г / проёма П по X, м.</summary>
    public double C { get; set; }
    /// <summary>Глубина выреза Г / проёма П по Y, м.</summary>
    public double D { get; set; }
    /// <summary>Число сторон круга/многоугольника; 0 у круга — по шагу сетки.</summary>
    public int N { get; set; }
}

/// <summary>Контур плиты в плане XY на отметке Z: вершины [x, y] открытым циклом (без повтора первой); отверстия — так же.</summary>
public sealed class PlateContourParams
{
    /// <summary>Внешний контур: вершины [x, y], м.</summary>
    public List<double[]> Hull { get; set; } = [];
    /// <summary>Отверстия: у каждого вершины [x, y], м.</summary>
    public List<List<double[]>> Holes { get; set; } = [];
    /// <summary>Отметка срединной плоскости плиты, м.</summary>
    public double Z { get; set; }
    /// <summary>Пресет, из которого построен контур (подсказка окна); null — вершины заданы вручную.</summary>
    public PlateContourPreset? Preset { get; set; }
}

/// <summary>Условие стороны контура; сторона опознаётся концами (переживает правку промежуточных вершин).</summary>
public sealed class PlateSideParams
{
    /// <summary>Абсцисса начала стороны (вершина контура), м.</summary>
    public double X1 { get; set; }
    /// <summary>Ордината начала стороны, м.</summary>
    public double Y1 { get; set; }
    /// <summary>Абсцисса конца стороны (порядок концов не важен), м.</summary>
    public double X2 { get; set; }
    /// <summary>Ордината конца стороны, м.</summary>
    public double Y2 { get; set; }
    /// <summary>Опирание стороны.</summary>
    public PlateEdgeSupport Support { get; set; } = PlateEdgeSupport.Pinned;
}

/// <summary>Опирание плиты на колонну: шарнир (только прогиб) или защемление (прогиб и повороты).</summary>
public enum PlateColumnSupport { Pinned, Fixed }

/// <summary>Сетка точечных опор-колонн: countX × countY с шагами, первая колонна в (x0; y0).</summary>
public sealed class PlateColumnsParams
{
    /// <summary>Число колонн вдоль X.</summary>
    public int CountX { get; set; } = 2;
    /// <summary>Число колонн вдоль Y.</summary>
    public int CountY { get; set; } = 2;
    /// <summary>Шаг вдоль X, м.</summary>
    public double StepX { get; set; } = 6;
    /// <summary>Шаг вдоль Y, м.</summary>
    public double StepY { get; set; } = 6;
    /// <summary>Абсцисса первой колонны, м.</summary>
    public double X0 { get; set; }
    /// <summary>Ордината первой колонны, м.</summary>
    public double Y0 { get; set; }
    /// <summary>Опирание: pinned — шарнир, fixed — защемление.</summary>
    public PlateColumnSupport Support { get; set; } = PlateColumnSupport.Pinned;
}

/// <summary>Вид нагрузки мастера плиты.</summary>
public enum PlateLoadKind
{
    /// <summary>Равномерная по всей плите.</summary>
    Uniform,
    /// <summary>Сосредоточенная сила в точке.</summary>
    Point,
}

/// <summary>Нагрузка мастера плиты: равномерная q (кПа, плюс вниз) или сила F (кН, плюс вниз) в точке (x; y).</summary>
public sealed class PlateLoadParams
{
    /// <summary>Вид: uniform — по площади, point — сила в точке.</summary>
    public PlateLoadKind Kind { get; set; } = PlateLoadKind.Uniform;
    /// <summary>Равномерная нагрузка, кПа (плюс вниз).</summary>
    public double Q { get; set; }
    /// <summary>Абсцисса силы, м.</summary>
    public double X { get; set; }
    /// <summary>Ордината силы, м.</summary>
    public double Y { get; set; }
    /// <summary>Сосредоточенная сила, кН (плюс вниз).</summary>
    public double F { get; set; }
}

/// <summary>Загружение мастера плиты с нагрузками.</summary>
public sealed class PlateLoadCaseParams : FemWizardLoadCaseParams
{
    /// <summary>Нагрузки загружения.</summary>
    public List<PlateLoadParams> Loads { get; set; } = [];
}

/// <summary>
/// Плита в плане XY: контур с отверстиями, условия сторон, необязательная сетка колонн, шаг сетки, загружения.
/// </summary>
public sealed class PlateWizardParams
{
    /// <summary>Сечение пластины.</summary>
    public FemWizardPlateChoice Plate { get; set; } = new();
    /// <summary>Контур плиты с отверстиями.</summary>
    public PlateContourParams Contour { get; set; } = new();
    /// <summary>Условия сторон внешнего контура; сторона без условия (и пустой список) — свободна.</summary>
    public List<PlateSideParams> Sides { get; set; } = [];
    /// <summary>Сетка колонн; null — нет.</summary>
    public PlateColumnsParams? Columns { get; set; }
    /// <summary>Целевой шаг сетки пластины, м.</summary>
    public double MeshStepM { get; set; } = 0.25;
    /// <summary>Загружения с нагрузками.</summary>
    public List<PlateLoadCaseParams> LoadCases { get; set; } = [];
    /// <summary>Откуда взят контур (для повтора импорта); null — задан в мастере.</summary>
    public PlatePlanSourceParams? Source { get; set; }
}

/// <summary>Источник плана плиты.</summary>
public sealed class PlatePlanSourceParams
{
    /// <summary>Чертёж DXF; null — не из DXF.</summary>
    public PlateDxfSourceParams? Dxf { get; set; }
}

/// <summary>Контур из DXF: файл, метров в единице, применённый сдвиг, м, роли слоёв (<c>hull</c>, <c>holes</c>).</summary>
public sealed class PlateDxfSourceParams
{
    public string Path { get; set; } = "";
    public double MetersPerUnit { get; set; } = 0.001;
    public double ShiftX { get; set; }
    public double ShiftY { get; set; }
    public Dictionary<string, string> Layers { get; set; } = [];
}
