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

/// <summary>Опора в точке U, м.</summary>
public sealed record SketchSupport(double U, SketchSupportGlyph Glyph) : SketchItem;

/// <summary>Размер от U1 до U2 в ряду Row (0 — участки, 1 — общий), значение — м.</summary>
public sealed record SketchDimension(double U1, double U2, int Row, double Value) : SketchItem;

/// <summary>Распределённая нагрузка на [U1, U2]: Q1, Q2 — кН/м, плюс — «к оси сверху» (вниз в XZ, против +Y в XY).</summary>
public sealed record SketchDistributed(double U1, double U2, double Q1, double Q2) : SketchItem;

/// <summary>Сосредоточенное воздействие в U: сила по V (плюс — к оси сверху), по U (плюс — вдоль +X), момент в плоскости
/// (плюс — против часовой стрелки на экране) или крутящий момент (плюс — по правилу правой руки вокруг +X), кН или кН·м.</summary>
public sealed record SketchPoint(double U, SketchPointKind Kind, double Value) : SketchItem;

/// <summary>Сцена эскиза: элементы и габарит по U, м.</summary>
public sealed class WizardSketch
{
    /// <summary>Элементы сцены в порядке рисования.</summary>
    public List<SketchItem> Items { get; } = [];
    /// <summary>Левая граница габарита по U, м.</summary>
    public double UMin { get; set; }
    /// <summary>Правая граница габарита по U, м.</summary>
    public double UMax { get; set; }
}
