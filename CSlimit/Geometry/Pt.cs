namespace CSlimit.Geometry;

/// <summary>Точка или вектор на плоскости плиты, м.</summary>
public readonly record struct Pt(double X, double Y)
{
    public static Pt operator +(Pt a, Pt b) => new(a.X + b.X, a.Y + b.Y);
    public static Pt operator -(Pt a, Pt b) => new(a.X - b.X, a.Y - b.Y);
    public static Pt operator *(double s, Pt a) => new(s * a.X, s * a.Y);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public override string ToString() => FormattableString.Invariant($"({X:G6}; {Y:G6})");
}
