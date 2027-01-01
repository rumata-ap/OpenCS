namespace CSfea.Materials;

/// <summary>Выбор одной из двух касательных (нагружение/разгрузка) в принятой точке на гладкой поверхности.</summary>
public interface IRestartMaterial<T> : IMaterial3D<T> where T : unmanaged
{
    /// <summary>Возвращает <see langword="true"/>, если принятая точка лежит на гладкой поверхности и направление ведёт в активное нагружение.</summary>
    bool Loading(in T state, in Strain6 direction);

    /// <summary>Вычислить отклик и полную касательную 6×6 (длина <paramref name="tangent"/> равна 36, МПа)
    /// в принятой точке без продвижения истории при заданной стороне перехода.</summary>
    MaterialTrial<T> Restart(in T state, bool loading, Span<double> tangent);
}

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

/// <summary>Материал с геометрической регуляризацией полосы локализации по геометрии плоского элемента.</summary>
public interface ILocalizedMaterial3D<TState> : IMaterial3D<TState> where TState : unmanaged
{
    /// <summary>Проба точки с переданной геометрией элемента <paramref name="band"/> для вычисления
    /// характеристической длины полосы локализации.</summary>
    MaterialTrial<TState> Evaluate(in Strain6 strain, in TState state, in ElementBand band,
        Span<double> tangent = default);
}
