namespace CSfea.Materials;

/// <summary>Проба точки. Напряжение и кандидат истории действительны только при успехе.</summary>
public readonly record struct MaterialTrial<TState>(Status Status, Branch Branch = Branch.None,
    Stress6 Stress = default, TState State = default, bool OnTransition = false) where TState : unmanaged;

/// <summary>Малые деформации. Параметры общие, история принадлежит вызывающему коду.</summary>
public interface IMaterial3D<TState> where TState : unmanaged
{
    /// <summary>Начальное состояние отдельной точки.</summary>
    TState Initial { get; }

    /// <summary>
    /// Полная деформация конца шага и неизменная принятая история.
    /// При успехе непустой буфер получает 36 производных по строкам в порядке xx, yy, zz, xy, yz, xz.
    /// Сдвиги инженерные. Пустой буфер отключает расчёт касательной.
    /// </summary>
    MaterialTrial<TState> Evaluate(in Strain6 strain, in TState state, Span<double> tangent = default);
}
