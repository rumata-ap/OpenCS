namespace CSfea.Materials;

/// <summary>Кинематическое ограничение εzz = γyz = γxz = 0. История и напряжения остаются трёхмерными.</summary>
public static class PlaneStrain
{
    /// <summary>Касательная по строкам xx, yy, xy относительно εxx, εyy, γxy.</summary>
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
