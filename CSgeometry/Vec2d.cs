namespace CSgeometry;

/// <summary>Неизменяемая точка или вектор на плоскости XY.</summary>
public readonly record struct Vec2d(double X, double Y)
{
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

    public static Vec2d operator +(Vec2d a, Vec2d b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2d operator -(Vec2d a, Vec2d b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2d operator *(Vec2d v, double s) => new(v.X * s, v.Y * s);
    public static Vec2d operator *(double s, Vec2d v) => new(v.X * s, v.Y * s);
    public static Vec2d operator -(Vec2d v) => new(-v.X, -v.Y);

    public double Dot(Vec2d other) => X * other.X + Y * other.Y;
    public double Cross(Vec2d other) => X * other.Y - Y * other.X;
    public double LengthSquared => X * X + Y * Y;
    public double Length => Math.Sqrt(X * X + Y * Y);

    public double DistanceTo(Vec2d other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public double DistanceSquaredTo(Vec2d other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        return dx * dx + dy * dy;
    }

    public Vec2d Normalized()
    {
        double len = Length;
        return len > 0 ? new(X / len, Y / len) : default;
    }
}

/// <summary>Выровненный по осям ограничивающий прямоугольник (AABB) на плоскости XY.</summary>
public readonly record struct Bounds2d(double MinX, double MinY, double MaxX, double MaxY)
{
    public static Bounds2d Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

    public bool IsEmpty => MinX > MaxX || MinY > MaxY;
    public double Width => IsEmpty ? 0.0 : MaxX - MinX;
    public double Height => IsEmpty ? 0.0 : MaxY - MinY;
    public double CenterX => 0.5 * (MinX + MaxX);
    public double CenterY => 0.5 * (MinY + MaxY);
    public double Diameter => IsEmpty ? 0.0 : Math.Sqrt(Width * Width + Height * Height);

    public Bounds2d ExpandToInclude(double x, double y) => IsEmpty
        ? new(x, y, x, y)
        : new(Math.Min(MinX, x), Math.Min(MinY, y), Math.Max(MaxX, x), Math.Max(MaxY, y));

    public Bounds2d ExpandToInclude(Vec2d p) => ExpandToInclude(p.X, p.Y);

    public Bounds2d ExpandToInclude(Bounds2d other)
    {
        if (other.IsEmpty) return this;
        if (IsEmpty) return other;
        return new(Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY), Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));
    }

    public Bounds2d ExpandBy(double margin) => IsEmpty
        ? this
        : new(MinX - margin, MinY - margin, MaxX + margin, MaxY + margin);

    public bool Intersects(Bounds2d other) =>
        !IsEmpty && !other.IsEmpty &&
        MinX <= other.MaxX && other.MinX <= MaxX &&
        MinY <= other.MaxY && other.MinY <= MaxY;

    public bool Intersects(Bounds2d other, double tolerance) =>
        !IsEmpty && !other.IsEmpty &&
        MinX <= other.MaxX + tolerance && other.MinX <= MaxX + tolerance &&
        MinY <= other.MaxY + tolerance && other.MinY <= MaxY + tolerance;

    public bool Contains(Vec2d p, double tolerance = 0.0) =>
        !IsEmpty &&
        p.X >= MinX - tolerance && p.X <= MaxX + tolerance &&
        p.Y >= MinY - tolerance && p.Y <= MaxY + tolerance;

    public bool Contains(Bounds2d other, double tolerance = 0.0) =>
        !IsEmpty && !other.IsEmpty &&
        other.MinX >= MinX - tolerance && other.MaxX <= MaxX + tolerance &&
        other.MinY >= MinY - tolerance && other.MaxY <= MaxY + tolerance;

    public double DistanceTo(Bounds2d other)
    {
        if (IsEmpty || other.IsEmpty) return double.PositiveInfinity;
        double dx = 0.0;
        if (MaxX < other.MinX) dx = other.MinX - MaxX;
        else if (other.MaxX < MinX) dx = MinX - other.MaxX;
        double dy = 0.0;
        if (MaxY < other.MinY) dy = other.MinY - MaxY;
        else if (other.MaxY < MinY) dy = MinY - other.MaxY;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public static Bounds2d FromPoint(Vec2d p) => new(p.X, p.Y, p.X, p.Y);

    public static Bounds2d FromPoints(IReadOnlyList<Vec2d> points)
    {
        if (points.Count == 0) return Empty;
        double minX = points[0].X, maxX = points[0].X;
        double minY = points[0].Y, maxY = points[0].Y;
        for (int i = 1; i < points.Count; i++)
        {
            double x = points[i].X, y = points[i].Y;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        return new(minX, minY, maxX, maxY);
    }
}
