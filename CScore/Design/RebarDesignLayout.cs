using System;
using System.Collections.Generic;

namespace CScore.Design;

/// <summary>
/// Грань (или ряд) раскладки армирования: линия, вдоль которой ставятся стержни,
/// и конструктивные параметры этой грани.
/// </summary>
/// <param name="Kind">Вид зоны.</param>
/// <param name="MaterialId">Id материала продольной арматуры.</param>
/// <param name="CoverM">Защитный слой (расстояние от грани бетона до центра стержня), м.</param>
/// <param name="StartX">Начало линии, м.</param>
/// <param name="StartY">Начало линии, м.</param>
/// <param name="EndX">Конец линии, м.</param>
/// <param name="EndY">Конец линии, м.</param>
/// <param name="CountIncludesEnds">true — стержни ставятся и в концах линии (полный ряд);
/// false — только промежуточные между угловыми.</param>
/// <param name="LengthM">Длина линии между крайними точками, м.</param>
public sealed record RebarDesignEdge(
    RebarDesignZoneKind Kind, int MaterialId, double CoverM,
    double StartX, double StartY, double EndX, double EndY,
    bool CountIncludesEnds, double LengthM)
{
    /// <summary>Грань горизонтальна (стержни стоят вдоль X).</summary>
    public bool IsHorizontal => Math.Abs(StartY - EndY) < 1e-12;
}

/// <summary>
/// Описание раскладки армирования: геометрия бетона, углы и грани,
/// вдоль которых подбор расставляет стержни.
/// </summary>
/// <param name="Tag">Метка сечения.</param>
/// <param name="IsBiaxial">Двухосная контурная раскладка (иначе — верхний и нижний ряды).</param>
/// <param name="ConcreteAreaM2">Площадь бетона, м².</param>
/// <param name="WidthM">Ширина сечения, м.</param>
/// <param name="HeightM">Высота сечения, м.</param>
/// <param name="Corners">Координаты угловых стержней (только двухосная раскладка).</param>
/// <param name="Edges">Грани раскладки.</param>
public sealed record RebarDesignLayout(
    string Tag, bool IsBiaxial, double ConcreteAreaM2,
    double WidthM, double HeightM,
    IReadOnlyList<(double X, double Y)> Corners,
    IReadOnlyList<RebarDesignEdge> Edges);

/// <summary>
/// Модель подбора: раскладка и шаблон сечения без арматурных областей
/// (бетон с построенными диаграммами), от которого строятся кандидаты.
/// </summary>
/// <param name="Layout">Раскладка армирования.</param>
/// <param name="Template">Сечение-шаблон с бетоном и без арматуры.</param>
public sealed record RebarDesignModel(RebarDesignLayout Layout, CrossSection Template)
{
    /// <summary>Исходный параметрический профиль для определения границ рядов.</summary>
    public ParametricRc.ParametricRcSectionDefinition? Definition { get; init; }

    /// <summary>Материалы арматуры по идентификатору.</summary>
    public IReadOnlyDictionary<int, Material> RebarMaterials { get; init; } =
        new Dictionary<int, Material>();
}
