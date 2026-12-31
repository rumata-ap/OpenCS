namespace CSfea.Materials;

/// <summary>Малые деформации (безразмерные). Сдвиги инженерные (<c>γ = 2ε</c>).</summary>
public readonly record struct Strain6(double Xx, double Yy, double Zz, double Xy = 0, double Yz = 0, double Xz = 0)
{
    /// <summary>Объёмная деформация <c>εxx + εyy + εzz</c>.</summary>
    public double Trace => Xx + Yy + Zz;
    /// <summary>Признак конечности всех шести компонент.</summary>
    public bool IsFinite => double.IsFinite(Xx) && double.IsFinite(Yy) && double.IsFinite(Zz)
        && double.IsFinite(Xy) && double.IsFinite(Yz) && double.IsFinite(Xz);

    public double this[int i] => i switch
    {
        0 => Xx,
        1 => Yy,
        2 => Zz,
        3 => Xy,
        4 => Yz,
        5 => Xz,
        _ => throw new ArgumentOutOfRangeException(nameof(i))
    };

    public static Strain6 Unit(int i) => i switch
    {
        0 => new(1, 0, 0),
        1 => new(0, 1, 0),
        2 => new(0, 0, 1),
        3 => new(0, 0, 0, 1),
        4 => new(0, 0, 0, 0, 1),
        5 => new(0, 0, 0, 0, 0, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(i))
    };

    public static Strain6 operator *(Strain6 a, double k) =>
        new(a.Xx * k, a.Yy * k, a.Zz * k, a.Xy * k, a.Yz * k, a.Xz * k);

    public static Strain6 operator -(Strain6 a, Strain6 b) =>
        new(a.Xx - b.Xx, a.Yy - b.Yy, a.Zz - b.Zz, a.Xy - b.Xy, a.Yz - b.Yz, a.Xz - b.Xz);
}

/// <summary>Напряжения в МПа. Растяжение положительно, сдвиги физические.</summary>
public readonly record struct Stress6(double Xx, double Yy, double Zz, double Xy = 0, double Yz = 0, double Xz = 0)
{
    /// <summary>Признак конечности всех шести компонент.</summary>
    public bool IsFinite => double.IsFinite(Xx) && double.IsFinite(Yy) && double.IsFinite(Zz)
        && double.IsFinite(Xy) && double.IsFinite(Yz) && double.IsFinite(Xz);

    /// <summary>Среднее напряжение <c>p = I₁/3</c> (растяжение положительно).</summary>
    public double P => (Xx + Yy + Zz) / 3;
    /// <summary>Девиатор напряжений <c>s = σ − pI</c>.</summary>
    public Stress6 Deviator => ScaleAndShift(1, -P);
    // Автоматическая печать record struct рекурсивно обходит свойство Deviator.
    public override string ToString() => $"({Xx}, {Yy}, {Zz}, {Xy}, {Yz}, {Xz})";
    /// <summary>Второй инвариант девиатора <c>J₂ = (s:s)/2</c>.</summary>
    public double J2 => Deviator.NormSquared / 2;
    /// <summary>Эквивалентное напряжение Мизеса <c>q = √(3J₂)</c>.</summary>
    public double Q => Math.Sqrt(3 * J2);
    internal double NormSquared => Xx * Xx + Yy * Yy + Zz * Zz + 2 * (Xy * Xy + Yz * Yz + Xz * Xz);
    internal Stress6 ScaleAndShift(double a, double p) =>
        new(a * Xx + p, a * Yy + p, a * Zz + p, a * Xy, a * Yz, a * Xz);

    /// <summary>Удельная работа <c>σ:ε</c> с учётом инженерных сдвигов (МПа).</summary>
    public double Work(in Strain6 e) =>
        Xx * e.Xx + Yy * e.Yy + Zz * e.Zz + Xy * e.Xy + Yz * e.Yz + Xz * e.Xz;

    public double this[int i] => i switch
    {
        0 => Xx,
        1 => Yy,
        2 => Zz,
        3 => Xy,
        4 => Yz,
        5 => Xz,
        _ => throw new ArgumentOutOfRangeException(nameof(i))
    };
}
