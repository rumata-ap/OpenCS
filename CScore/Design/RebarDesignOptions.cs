namespace CScore.Design;

/// <summary>Вид зоны армирования в раскладке подбора.</summary>
public enum RebarDesignZoneKind
{
    /// <summary>Угловые стержни (только двухосная контурная раскладка).</summary>
    Corner,
    /// <summary>Промежуточные стержни верхней грани.</summary>
    EdgeTop,
    /// <summary>Промежуточные стержни нижней грани.</summary>
    EdgeBottom,
    /// <summary>Промежуточные стержни левой грани.</summary>
    EdgeLeft,
    /// <summary>Промежуточные стержни правой грани.</summary>
    EdgeRight,
}

/// <summary>Симметрия подобранного армирования.</summary>
public enum RebarDesignSymmetry
{
    /// <summary>Без симметрии.</summary>
    None,
    /// <summary>Верх = низ (симметрия относительно оси X).</summary>
    Mx,
    /// <summary>Лево = право (симметрия относительно оси Y).</summary>
    My,
    /// <summary>Верх = низ и лево = право (центральная симметрия).</summary>
    Both,
}

/// <summary>
/// Параметры подбора продольной арматуры: сортамент, конструктивные ограничения,
/// симметрия, тип расчёта и настройки решателя.
/// </summary>
public sealed record RebarDesignOptions
{
    /// <summary>Максимум рядов у каждой грани.</summary>
    public int MaxRows { get; init; } = 1;
    /// <summary>Минимальный просвет по вертикали, мм.</summary>
    public double VerticalSpacingMm { get; init; } = 30;
    /// <summary>Слой до наружной поверхности каркаса, мм. Пустое значение сохраняет оси.</summary>
    public double? SurfaceCoverMm { get; init; }
    /// <summary>Диаметр хомута, мм.</summary>
    public double StirrupMm { get; init; }
    /// <summary>Вертикальное положение стержней при бетонировании.</summary>
    public bool VerticalCasting { get; init; }
    /// <summary>Один диаметр во всех рядах.</summary>
    public bool SameDiameter { get; init; }
    /// <summary>Во внутренних рядах не увеличивать число стержней.</summary>
    public bool NonIncreasing { get; init; }
    /// <summary>Точный поиск без лимита оценок.</summary>
    public bool Exact { get; init; }
    /// <summary>Бюджет оценок быстрого поиска.</summary>
    public int Budget { get; init; } = 400;
    /// <summary>Количество выдаваемых раскладок.</summary>
    public int TopK { get; init; } = 5;
    /// <summary>Критерий area, count, diameters, practical или combined.</summary>
    public string Objective { get; init; } = "area";
    /// <summary>Допустимые диаметры стержней, мм.</summary>
    public required IReadOnlyList<int> DiametersMm { get; init; }

    /// <summary>Минимальное расстояние в свету между стержнями, м.</summary>
    public double MinSpacingM { get; init; } = 0.025;

    /// <summary>Минимальное число стержней в зоне (для промежуточных двухосных — на грань).</summary>
    public int MinCount { get; init; }

    /// <summary>Максимальное число стержней в зоне.</summary>
    public int MaxCount { get; init; } = 6;

    /// <summary>Симметрия армирования.</summary>
    public RebarDesignSymmetry Symmetry { get; init; } = RebarDesignSymmetry.None;

    /// <summary>Переопределение минимального процента армирования, %; null — по СП 63.</summary>
    public double? MinPercentOverride { get; init; }

    /// <summary>Максимальный процент армирования, % (технологическое ограничение).</summary>
    public double MaxPercent { get; init; } = 5.0;

    /// <summary>Защитный слой, м, если его нельзя определить из параметрического сечения.</summary>
    public double? CoverFallbackM { get; init; } = 0.04;

    /// <summary>Тип расчёта (C, CL, N, NL).</summary>
    public CalcType CalcType { get; init; } = CalcType.C;

    /// <summary>Учитывать ли растянутый бетон при поиске НДС.</summary>
    public bool Ten { get; init; }

    /// <summary>Проверять независимые сочетания на отдельных копиях сечения.</summary>
    public bool ParallelLoads { get; init; }

    /// <summary>Учитывать вытесненный арматурой бетон как в настройках проекта.</summary>
    public bool Differential { get; init; } = true;

    /// <summary>Допуск решателя по невязке усилий.</summary>
    public double SolverTol { get; init; } = 0.5;

    /// <summary>Максимальное число итераций решателя.</summary>
    public int SolverMaxIter { get; init; } = 60;

    /// <summary>Шаг конечных разностей для якобиана решателя.</summary>
    public double SolverH { get; init; } = 1e-7;

    /// <summary>Допуск по запасу η при проверке прохождения сочетания.</summary>
    public double UtilizationTolerance { get; init; } = 1e-3;

    /// <summary>Учитывать ли η по п. 8.1.15 СП 63.</summary>
    public bool EtaEnabled { get; init; }

    /// <summary>Расчётная длина в плоскости Mx, м.</summary>
    public double L0xM { get; init; }

    /// <summary>Расчётная длина в плоскости My, м.</summary>
    public double L0yM { get; init; }

    /// <summary>Коэффициент μx для η.</summary>
    public double PsiX { get; init; } = 1.0;

    /// <summary>Коэффициент μy для η.</summary>
    public double PsiY { get; init; } = 1.0;

    /// <summary>Итеративный режим η (жёсткость зависит от армирования).</summary>
    public bool EtaIterative { get; init; }

    /// <summary>Порог гибкости, выше которого учитывается η.</summary>
    public double SlendernessThreshold { get; init; } = 14;
}
