namespace CSfea.Materials;

/// <summary>Кинематическое ограничение плоской деформации <c>εzz = γyz = γxz = 0</c>.
/// История и напряжения остаются трёхмерными (включая <c>σzz</c> и пластическую <c>εzz</c>). Потокобезопасен, 0 аллокаций.</summary>
public static class PlaneStrain
{
    /// <summary>Выполнить пробу плоской деформации.
    /// При непустом буфере <paramref name="tangent"/> (длина 9) записывает подматрицу по строкам <c>xx, yy, xy</c>
    /// относительно <c>εxx, εyy, γxy</c> (МПа) без конденсации.</summary>
    public static MaterialTrial<T> Evaluate<T>(IMaterial3D<T> material, in T state,
        double xx, double yy, double gamma, Span<double> tangent = default) where T : unmanaged
    {
        if (tangent.IsEmpty) return material.Evaluate(new(xx, yy, 0, gamma), state);
        if (tangent.Length != 9) throw new ArgumentException(nameof(tangent));
        Span<double> d = stackalloc double[36];
        var trial = material.Evaluate(new(xx, yy, 0, gamma), state, d);
        if (trial.Status == Status.Success) Extract(d,tangent);
        return trial;
    }

    /// <summary>Выполнить пробу плоской деформации для материала с геометрической регуляризацией полосы локализации.</summary>
    public static MaterialTrial<T> Evaluate<T>(ILocalizedMaterial3D<T> material, in T state,
        in ElementBand band, double xx, double yy, double gamma, Span<double> tangent = default) where T : unmanaged
    {
        if (tangent.IsEmpty) return material.Evaluate(new(xx, yy, 0, gamma), state, band);
        if (tangent.Length != 9) throw new ArgumentException(nameof(tangent));
        Span<double> d = stackalloc double[36];
        var trial = material.Evaluate(new(xx, yy, 0, gamma), state, band, d);
        if (trial.Status == Status.Success) Extract(d, tangent);
        return trial;
    }

    /// <summary>Касательная принятой точки с заданной стороной перехода.</summary>
    public static MaterialTrial<T> Restart<T>(IRestartMaterial<T> material, in T state,
        bool loading, Span<double> tangent) where T : unmanaged
    {
        if (tangent.Length != 9) throw new ArgumentException(nameof(tangent));
        Span<double> d = stackalloc double[36];
        var trial = material.Restart(state,loading,d);
        if (trial.Status == Status.Success)
            Extract(d,tangent);
        return trial;
    }

    private static void Extract(ReadOnlySpan<double> d, Span<double> tangent)
    {
        for (int i = 0; i < 3; i++)
        {
            int row = i == 2 ? 18 : 6 * i;
            tangent[3 * i] = d[row];
            tangent[3 * i + 1] = d[row + 1];
            tangent[3 * i + 2] = d[row + 3];
        }
    }
}
