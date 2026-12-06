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

/// <summary>Откуда группа берёт точки колонн.</summary>
public enum PlateColumnSource
{
    /// <summary>Пересечения осей координационной сетки проекта.</summary>
    Grid,
    /// <summary>Шаги по X и Y от первой колонны.</summary>
    Steps,
    /// <summary>Таблица точек (x, y, угол).</summary>
    Table,
}

/// <summary>Вид колонн группы.</summary>
public enum PlateColumnKind
{
    /// <summary>Стержень с сечением вниз (и по флажку вверх), АЖТ в плите — автоматически.</summary>
    Bar,
    /// <summary>Точечная опора — узел плиты с маской.</summary>
    Point,
}

/// <summary>Точка колонны: x, y, м; угол направления стороны b сечения к оси X, град.</summary>
public sealed class PlateColumnPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Angle { get; set; }
}

/// <summary>Колонны по сетке осей проекта: имя сетки и диапазоны осей двух семейств («1–7», «А–Г»; пусто — все).</summary>
public sealed class PlateColumnGridParams
{
    /// <summary>Имя сетки осей проекта.</summary>
    public string Name { get; set; } = "";
    /// <summary>Оси первого семейства: «1–7», «1,3,5–7»; пусто — все оси первого семейства.</summary>
    public string Axes1 { get; set; } = "";
    /// <summary>Оси второго семейства; пусто — все оси второго семейства.</summary>
    public string Axes2 { get; set; } = "";
}

/// <summary>Колонны шагами: первая в (x0; y0), пролёты списком «3×6; 2×7,2» по X и Y (пусто — один ряд).</summary>
public sealed class PlateColumnStepsParams
{
    public double X0 { get; set; }
    public double Y0 { get; set; }
    /// <summary>Пролёты по X: «3×6; 2×7,2» или «6 6 7,2»; пусто — колонны только в x0.</summary>
    public string StepsX { get; set; } = "6";
    /// <summary>Пролёты по Y; пусто — колонны только в y0.</summary>
    public string StepsY { get; set; } = "6";
}

/// <summary>
/// Группа колонн мастера плиты: источник точек (сетка осей, шаги, таблица), вид (стержень или точка), сечение стержня,
/// высоты вниз и вверх, условие дальнего конца стержня (или опирание точки).
/// </summary>
public sealed class PlateColumnGroupParams
{
    /// <summary>Подпись группы на эскизе; пусто — «Колонны N».</summary>
    public string Name { get; set; } = "";
    /// <summary>Источник точек: grid, steps, table.</summary>
    public PlateColumnSource Source { get; set; } = PlateColumnSource.Steps;
    /// <summary>Сетка осей (source = grid).</summary>
    public PlateColumnGridParams? Grid { get; set; }
    /// <summary>Шаги (source = steps).</summary>
    public PlateColumnStepsParams? Steps { get; set; }
    /// <summary>Точки (source = table).</summary>
    public List<PlateColumnPoint> Points { get; set; } = [];
    /// <summary>Угол стороны b сечения к оси X, град (сетка — к повороту сетки добавляется, шаги — как есть).</summary>
    public double Angle { get; set; }
    /// <summary>Вид: bar — стержень, point — точечная опора.</summary>
    public PlateColumnKind Kind { get; set; } = PlateColumnKind.Bar;
    /// <summary>Сечение стержня (bar).</summary>
    public FemWizardSectionChoice Section { get; set; } = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.4, H = 0.4 };
    /// <summary>Высота колонны вниз от срединной плоскости плиты, м (bar).</summary>
    public double HeightBelow { get; set; } = 3;
    /// <summary>Есть колонна сверху (bar).</summary>
    public bool Above { get; set; }
    /// <summary>Высота колонны вверх, м (bar, above).</summary>
    public double HeightAbove { get; set; } = 3;
    /// <summary>Дальний конец стержня (шарнир — X, Y, Z; защемление — все) или опирание точки (шарнир — Z; защемление — Z, UX, UY).</summary>
    public PlateColumnSupport Support { get; set; } = PlateColumnSupport.Fixed;
    /// <summary>Группа создана разбором DXF — заменяется повторным импортом.</summary>
    public bool FromDxf { get; set; }

    /// <summary>Сетка колонн подсреза 1 (countX × countY) — группа «точка» шагами.</summary>
    public static PlateColumnGroupParams FromLegacy(PlateColumnsParams c)
    {
        static string Spans(int count, double step) => count > 1
            ? $"{count - 1}×{step.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}" : "";
        return new()
        {
            Name = "Колонны", Source = PlateColumnSource.Steps, Kind = PlateColumnKind.Point, Support = c.Support,
            Steps = new() { X0 = c.X0, Y0 = c.Y0, StepsX = Spans(c.CountX, c.StepX), StepsY = Spans(c.CountY, c.StepY) },
        };
    }
}

/// <summary>Сетка точечных опор-колонн подсреза 1: countX × countY с шагами, первая колонна в (x0; y0). Только для чтения старых параметров.</summary>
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

/// <summary>Ломаная в плане плиты: вершины [x, y], м, не меньше двух.</summary>
public sealed class PlateLineParams
{
    /// <summary>Вершины [x, y], м.</summary>
    public List<double[]> Points { get; set; } = [];
}

/// <summary>Вид стен группы.</summary>
public enum PlateWallKind
{
    /// <summary>Линейная опора плиты по оси стены (вшитая в сетку линия с закреплением).</summary>
    Line,
    /// <summary>Стена-пластина вниз от плиты на высоту, низ закреплён.</summary>
    Plate,
}

/// <summary>Условие стены: линейная опора — шарнир (прогиб) или защемление (прогиб и повороты); низ стены-пластины — шарнир или защемление.</summary>
public enum PlateWallSupport { Pinned, Fixed }

/// <summary>
/// Группа стен мастера плиты: оси ломаными; вид — линейная опора плиты (по кромке плиты — опора кромки) или
/// стена-пластина вниз на высоту с сечением пластины.
/// </summary>
public sealed class PlateWallGroupParams
{
    /// <summary>Подпись группы на эскизе; пусто — «Стены N».</summary>
    public string Name { get; set; } = "";
    /// <summary>Вид: line — линейная опора, plate — стена-пластина.</summary>
    public PlateWallKind Kind { get; set; } = PlateWallKind.Line;
    /// <summary>Оси стен ломаными.</summary>
    public List<PlateLineParams> Lines { get; set; } = [];
    /// <summary>Линейная опора: pinned — шарнир (Z), fixed — защемление (Z, UX, UY); стена-пластина — то же для низа (X Y Z / все).</summary>
    public PlateWallSupport Support { get; set; } = PlateWallSupport.Pinned;
    /// <summary>Высота стены-пластины вниз от срединной плоскости плиты, м.</summary>
    public double Height { get; set; } = 3;
    /// <summary>Сечение стены-пластины: толщина, бетон, арматура или сечение пластины проекта.</summary>
    public FemWizardPlateChoice Plate { get; set; } = new() { H = 0.2 };
    /// <summary>Группа создана разбором DXF — заменяется повторным импортом.</summary>
    public bool FromDxf { get; set; }
}

/// <summary>Опора конца балки, не лежащего на колонне, стене или опёртой стороне: none — нет, pinned — шарнир (Z), fixed — защемление (Z, UX, UY).</summary>
public enum PlateBeamEndSupport { None, Pinned, Fixed }

/// <summary>Группа балок-рёбер мастера плиты: оси ломаными в срединной плоскости плиты, сечение, опора свободных концов.</summary>
public sealed class PlateBeamGroupParams
{
    /// <summary>Подпись группы на эскизе; пусто — «Балки N».</summary>
    public string Name { get; set; } = "";
    /// <summary>Оси балок ломаными (в срединной плоскости плиты).</summary>
    public List<PlateLineParams> Lines { get; set; } = [];
    /// <summary>Сечение балок.</summary>
    public FemWizardSectionChoice Section { get; set; } = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.3, H = 0.6 };
    /// <summary>Опора концов ломаной, не опёртых колонной, стеной или стороной.</summary>
    public PlateBeamEndSupport EndSupport { get; set; } = PlateBeamEndSupport.None;
    /// <summary>Группа создана разбором DXF — заменяется повторным импортом.</summary>
    public bool FromDxf { get; set; }
}

/// <summary>Вид нагрузки мастера плиты.</summary>
public enum PlateLoadKind
{
    /// <summary>Равномерная по всей плите.</summary>
    Uniform,
    /// <summary>Сосредоточенная сила в точке.</summary>
    Point,
    /// <summary>Равномерная по зоне (полигон из <see cref="PlateWizardParams.Zones"/>).</summary>
    Zone,
    /// <summary>Погонная по линии (ломаная из <see cref="PlateWizardParams.Zones"/>).</summary>
    Line,
}

/// <summary>Вид геометрии нагрузки: зона (полигон) или линия (ломаная).</summary>
public enum PlateZoneKind
{
    /// <summary>Замкнутый полигон — нагрузка по площади.</summary>
    Area,
    /// <summary>Ломаная — погонная нагрузка.</summary>
    Line,
}

/// <summary>
/// Именованная зона или линия нагрузок мастера плиты: вершины [x, y], м (зона — открытым циклом, без повтора первой).
/// На неё ссылаются нагрузки загружений по имени — одна зона служит нескольким загружениям (шахматные схемы).
/// </summary>
public sealed class PlateZoneParams
{
    /// <summary>Имя (уникально среди зон и линий); на него ссылается <see cref="PlateLoadParams.Zone"/>.</summary>
    public string Name { get; set; } = "";
    /// <summary>Вид: area — зона, line — линия.</summary>
    public PlateZoneKind Kind { get; set; } = PlateZoneKind.Area;
    /// <summary>Вершины [x, y], м.</summary>
    public List<double[]> Points { get; set; } = [];
    /// <summary>Создана разбором DXF — заменяется повторным импортом.</summary>
    public bool FromDxf { get; set; }
}

/// <summary>
/// Нагрузка мастера плиты (плюс вниз): равномерная q, кПа; по зоне q, кПа; по линии q, кН/м; сила F, кН, в точке (x; y).
/// </summary>
public sealed class PlateLoadParams
{
    /// <summary>Вид: uniform — по площади, point — сила в точке, zone — по зоне, line — по линии.</summary>
    public PlateLoadKind Kind { get; set; } = PlateLoadKind.Uniform;
    /// <summary>Интенсивность: равномерная и по зоне — кПа, по линии — кН/м (плюс вниз).</summary>
    public double Q { get; set; }
    /// <summary>Имя зоны или линии (<see cref="PlateZoneParams.Name"/>) для видов zone и line.</summary>
    public string Zone { get; set; } = "";
    /// <summary>Абсцисса силы, м.</summary>
    public double X { get; set; }
    /// <summary>Ордината силы, м.</summary>
    public double Y { get; set; }
    /// <summary>Сосредоточенная сила, кН (плюс вниз).</summary>
    public double F { get; set; }
}

/// <summary>Как точки поля смещений переходят на опоры: по точкам (одна точка — одна опора в пределах радиуса) или
/// интерполяцией обратными расстояниями на все опорные узлы в радиусе (стены, сплошные поля осадок).</summary>
public enum PlateDisplacementMethod { Points, Interpolate }

/// <summary>Точка поля смещений: x, y, м; z, м (null — низ колонны-стержня в этой точке плана, иначе отметка плиты);
/// перемещения Ux, Uy, Uz — мм, повороты φx, φy, φz — мрад (общие оси, знак — по осям).</summary>
public sealed class PlateDisplacementPoint
{
    /// <summary>Абсцисса точки, м.</summary>
    public double X { get; set; }
    /// <summary>Ордината точки, м.</summary>
    public double Y { get; set; }
    /// <summary>Отметка точки, м; null — низ колонны-стержня в этой точке плана, иначе отметка плиты.</summary>
    public double? Z { get; set; }
    /// <summary>Смещение по X, мм.</summary>
    public double Ux { get; set; }
    /// <summary>Смещение по Y, мм.</summary>
    public double Uy { get; set; }
    /// <summary>Смещение по Z, мм (минус — осадка).</summary>
    public double Uz { get; set; }
    /// <summary>Поворот вокруг X, мрад.</summary>
    public double Rx { get; set; }
    /// <summary>Поворот вокруг Y, мрад.</summary>
    public double Ry { get; set; }
    /// <summary>Поворот вокруг Z, мрад.</summary>
    public double Rz { get; set; }
}

/// <summary>
/// Поле заданных смещений опор мастера плиты (кинематическая нагрузка загружения): точки — таблица или перемещения узлов
/// из результата; со схемой создаётся поле величины «заданные смещения», цели — закреплённые узлы сетки.
/// </summary>
public sealed class PlateDisplacementParams
{
    /// <summary>Имя поля (уникально среди полей смещений).</summary>
    public string Name { get; set; } = "";
    /// <summary>Имя загружения мастера, в котором действуют смещения.</summary>
    public string LoadCase { get; set; } = "";
    /// <summary>Перенос точек на опоры.</summary>
    public PlateDisplacementMethod Method { get; set; } = PlateDisplacementMethod.Points;
    /// <summary>Радиус, м: допуск поиска опоры (по точкам) или радиус влияния (интерполяция).</summary>
    public double Radius { get; set; } = 0.5;
    /// <summary>Точки поля.</summary>
    public List<PlateDisplacementPoint> Points { get; set; } = [];
    /// <summary>Совмещение точек с планом мастера: сдвиг, м (точки из результата другой схемы).</summary>
    public double ShiftX { get; set; }
    public double ShiftY { get; set; }
    public double ShiftZ { get; set; }
    /// <summary>Происхождение точек («результат: …»); null — введены таблицей.</summary>
    public string? Origin { get; set; }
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
    /// <summary>Группы колонн.</summary>
    public List<PlateColumnGroupParams> ColumnGroups { get; set; } = [];
    /// <summary>Старый формат (сетка countX × countY): при чтении переводится в группу «точка» шагами, не пишется.</summary>
    public PlateColumnsParams? Columns
    {
        get => null;
        set { if (value != null) ColumnGroups.Add(PlateColumnGroupParams.FromLegacy(value)); }
    }
    /// <summary>Группы стен.</summary>
    public List<PlateWallGroupParams> Walls { get; set; } = [];
    /// <summary>Группы балок.</summary>
    public List<PlateBeamGroupParams> Beams { get; set; } = [];
    /// <summary>Сетки осей проекта для групп «сетка» (заполняют служба и окно; не сохраняется).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<CScore.Grids.CoordinateGrid> Grids { get; set; } = [];
    /// <summary>Целевой шаг сетки пластины, м.</summary>
    public double MeshStepM { get; set; } = 0.25;
    /// <summary>Зоны и линии нагрузок (по имени на них ссылаются нагрузки загружений).</summary>
    public List<PlateZoneParams> Zones { get; set; } = [];
    /// <summary>Загружения с нагрузками.</summary>
    public List<PlateLoadCaseParams> LoadCases { get; set; } = [];
    /// <summary>Поля заданных смещений опор по загружениям.</summary>
    public List<PlateDisplacementParams> Displacements { get; set; } = [];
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
