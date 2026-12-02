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

/// <summary>Опирание четырёх кромок прямоугольной плиты (в плане XY).</summary>
public sealed class PlateEdges
{
    /// <summary>Нижняя кромка (y = 0).</summary>
    public PlateEdgeSupport Bottom { get; set; } = PlateEdgeSupport.Pinned;
    /// <summary>Правая кромка (x = a).</summary>
    public PlateEdgeSupport Right { get; set; } = PlateEdgeSupport.Pinned;
    /// <summary>Верхняя кромка (y = b).</summary>
    public PlateEdgeSupport Top { get; set; } = PlateEdgeSupport.Pinned;
    /// <summary>Левая кромка (x = 0).</summary>
    public PlateEdgeSupport Left { get; set; } = PlateEdgeSupport.Pinned;

    /// <summary>Опоры сторон контура по порядку вершин (0,0) → (a,0) → (a,b) → (0,b): низ, право, верх, лево.</summary>
    public PlateEdgeSupport[] InContourOrder() => [Bottom, Right, Top, Left];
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
/// Параметры прямоугольной плиты a × b в плане XY на отметке 0 (угол в начале координат): сечение пластины, опирание
/// кромок, необязательная сетка колонн, шаг сетки, загружения.
/// </summary>
public sealed class PlateWizardParams
{
    /// <summary>Размер вдоль X, м.</summary>
    public double A { get; set; } = 6;
    /// <summary>Размер вдоль Y, м.</summary>
    public double B { get; set; } = 6;
    /// <summary>Сечение пластины.</summary>
    public FemWizardPlateChoice Plate { get; set; } = new();
    /// <summary>Опирание кромок.</summary>
    public PlateEdges Edges { get; set; } = new();
    /// <summary>Сетка колонн; null — нет.</summary>
    public PlateColumnsParams? Columns { get; set; }
    /// <summary>Целевой шаг сетки пластины, м.</summary>
    public double MeshStepM { get; set; } = 0.25;
    /// <summary>Загружения с нагрузками.</summary>
    public List<PlateLoadCaseParams> LoadCases { get; set; } = [];
}
