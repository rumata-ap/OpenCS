using System.Text.Json.Serialization;

namespace CScore.Fem.Wizards;

/// <summary>Очертание фермы.</summary>
public enum TrussOutline
{
    /// <summary>Параллельные пояса высотой <see cref="TrussWizardParams.Height"/>.</summary>
    Parallel,
    /// <summary>Односкатная: <see cref="TrussWizardParams.Height"/> слева, <see cref="TrussWizardParams.RidgeHeight"/> справа.</summary>
    Mono,
    /// <summary>Двускатная: <see cref="TrussWizardParams.Height"/> на опорах, <see cref="TrussWizardParams.RidgeHeight"/> в середине.</summary>
    Gable,
    /// <summary>Треугольная: на опорах пояса сходятся, <see cref="TrussWizardParams.RidgeHeight"/> в середине.</summary>
    Triangular,
}

/// <summary>Решётка фермы.</summary>
public enum TrussLattice
{
    /// <summary>Раскосная: стойки в каждом узле и раскос в панели, раскосы нисходят к середине.</summary>
    Diagonal,
    /// <summary>Треугольная со стойками: раскосы зигзагом и стойки.</summary>
    TriangularPosts,
    /// <summary>Треугольная: раскосы зигзагом без стоек (узлы поясов через точку).</summary>
    Triangular,
}

/// <summary>Узлы фермы.</summary>
public enum TrussJoints
{
    /// <summary>Шарнирные: у всех стержней освобождён изгиб в плоскости фермы на обоих концах.</summary>
    Pinned,
    /// <summary>Жёсткие: без освобождений.</summary>
    Rigid,
    /// <summary>Неразрезные пояса, шарнирная решётка: шарниры на обоих концах стоек и раскосов.</summary>
    ContinuousChords,
}

/// <summary>Пояс фермы.</summary>
public enum TrussChord { Bottom, Top }

/// <summary>Вид нагрузки мастера фермы.</summary>
public enum TrussLoadKind
{
    /// <summary>Узловые силы в узлах пояса.</summary>
    Node,
    /// <summary>Равномерная вертикальная по поясу.</summary>
    Distributed,
}

/// <summary>
/// Нагрузка мастера фермы. Узловая — в узлах пояса <see cref="Chord"/>: <c>all</c> или 1…k слева направо (у треугольного
/// очертания крайние узлы общие для обоих поясов). Распределённая — q на метр длины стержней пояса, вниз.
/// </summary>
public sealed class TrussLoadParams
{
    /// <summary>Вид: node — узловая, distributed — по поясу.</summary>
    public TrussLoadKind Kind { get; set; } = TrussLoadKind.Node;
    /// <summary>Пояс: top — верхний, bottom — нижний.</summary>
    public TrussChord Chord { get; set; } = TrussChord.Top;
    /// <summary>Узел узловой нагрузки: all или 1…k слева направо (число или строка).</summary>
    [JsonConverter(typeof(FemWizardSpanConverter))]
    public string Node { get; set; } = "all";
    /// <summary>Равномерная нагрузка на пояс, кН/м длины пояса (плюс вниз).</summary>
    public double Q { get; set; }
    /// <summary>Погонную нагрузку передать в узлы (по q·l/2 в концы стержня пояса); false — погонная на стержнях.</summary>
    public bool ToNodes { get; set; } = true;
    /// <summary>Узловая сила вдоль X, кН (плюс по +X).</summary>
    public double Fx { get; set; }
    /// <summary>Узловая вертикальная сила, кН (плюс вниз).</summary>
    public double Fz { get; set; }
}

/// <summary>Загружение мастера фермы с нагрузками.</summary>
public sealed class TrussLoadCaseParams : FemWizardLoadCaseParams
{
    /// <summary>Нагрузки загружения.</summary>
    public List<TrussLoadParams> Loads { get; set; } = [];
}

/// <summary>
/// Параметры плоской фермы в плоскости XZ: нижний пояс на отметке 0 от x = 0 до x = <see cref="Span"/>, равные панели,
/// очертание верхнего пояса, решётка, узлы, опоры по крайним узлам пояса, сечения поясов и решётки, загружения.
/// </summary>
public sealed class TrussWizardParams
{
    /// <summary>Очертание: parallel, mono, gable, triangular.</summary>
    public TrussOutline Outline { get; set; } = TrussOutline.Parallel;
    /// <summary>Решётка: diagonal, triangularPosts, triangular.</summary>
    public TrussLattice Lattice { get; set; } = TrussLattice.Diagonal;
    /// <summary>Узлы: pinned — шарнирные, rigid — жёсткие, continuousChords — неразрезные пояса и шарнирная решётка.</summary>
    public TrussJoints Joints { get; set; } = TrussJoints.Pinned;
    /// <summary>Пролёт, м.</summary>
    public double Span { get; set; } = 12;
    /// <summary>Число панелей нижнего пояса, не меньше 2.</summary>
    public int Panels { get; set; } = 6;
    /// <summary>Высота на опоре, м (у mono — слева; у triangular не используется).</summary>
    public double Height { get; set; } = 1.5;
    /// <summary>Высота в коньке (gable, triangular) или справа (mono), м; у parallel не используется.</summary>
    public double RidgeHeight { get; set; } = 2.5;
    /// <summary>Опоры: bottom — по нижнему поясу, top — по верхнему.</summary>
    public TrussChord Supports { get; set; } = TrussChord.Bottom;
    /// <summary>Шарниры сверх режима узлов: теги КонЭ («BC2», «W5») — шарнир на обоих концах.</summary>
    public List<string> HingedMembers { get; set; } = [];
    /// <summary>Шарниры сверх режима узлов: теги узлов — шарнир у каждого стержня, сходящегося в узле.</summary>
    public List<string> HingedNodes { get; set; } = [];
    /// <summary>Сечение поясов.</summary>
    public FemWizardSectionChoice Chords { get; set; } = new()
    {
        Kind = FemWizardSectionKind.SteelCatalog, Profile = "140 x 5", Standard = "30245-2012",
    };
    /// <summary>Сечение решётки.</summary>
    public FemWizardSectionChoice Web { get; set; } = new()
    {
        Kind = FemWizardSectionKind.SteelCatalog, Profile = "100 x 4", Standard = "30245-2012",
    };
    /// <summary>Шаг сетки стержней, м.</summary>
    public double MeshStepM { get; set; } = 0.5;
    /// <summary>Загружения с нагрузками.</summary>
    public List<TrussLoadCaseParams> LoadCases { get; set; } = [];
}
