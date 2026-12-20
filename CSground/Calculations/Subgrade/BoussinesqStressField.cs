using CSground.Geometry;
using CSground.Loads;

namespace CSground.Calculations.Subgrade;

/// <summary>Интеграл ядра 3z³/(2πr⁵) по полигонам с линейным давлением. Отметки абсолютные.</summary>
public sealed class BoussinesqStressField
{
    readonly Node[] roots;

    public BoussinesqStressField(IEnumerable<ContactPressurePatch> patches)
    {
        roots = patches.GroupBy(p => p.BaseElevationZ).Select(g => new Node(g.ToArray())).ToArray();
    }

    public double At(double x, double y, double elevation)
    {
        double sum = 0;
        foreach (var root in roots)
            if (root.Level >= elevation)
                sum += root.Stress(x, y, Math.Max(1e-8, root.Level - elevation));
        return sum;
    }

    // Дальние группы равномерно загруженных КЭ заменяются равнодействующей.
    sealed class Node
    {
        readonly double x0, y0, force, radius;
        readonly Node? left, right;
        readonly ContactPressurePatch[] leaves = [];
        public readonly double Level;

        public Node(ContactPressurePatch[] items)
        {
            Level = items[0].BaseElevationZ;
            force = items.Sum(p => p.ForceN);
            bool group = force > 0 && items.All(p => p.ForceN >= 0 && p.PressureMin >= -1e-9);
            if (group)
            {
                double sx = 0, sy = 0;
                foreach (var p in items)
                {
                    if (p.ForceN <= 0) continue;
                    double px = p.CentroidX, py = p.CentroidY;
                    if (p.GradientX != 0 || p.GradientY != 0)
                    {
                        var m = PolygonMoments.Compute(p.OuterRing, p.Holes);
                        px = m.CentroidX + (m.Iyy * p.GradientX + m.Ixy * p.GradientY) / p.ForceN;
                        py = m.CentroidY + (m.Ixy * p.GradientX + m.Ixx * p.GradientY) / p.ForceN;
                    }
                    sx += p.ForceN * px;
                    sy += p.ForceN * py;
                }
                x0 = sx / force;
                y0 = sy / force;
            }
            else { x0 = 0; y0 = 0; }
            radius = group && items.Length > 1
                ? items.SelectMany(p => p.OuterRing).Max(a => Math.Sqrt(Math.Pow(a.X - x0, 2) + Math.Pow(a.Y - y0, 2)))
                : double.PositiveInfinity;
            if (items.Length <= 4) { leaves = items; return; }
            bool byX = items.Max(p => p.CentroidX) - items.Min(p => p.CentroidX) >
                       items.Max(p => p.CentroidY) - items.Min(p => p.CentroidY);
            var sorted = items.OrderBy(p => byX ? p.CentroidX : p.CentroidY).ToArray();
            left = new(sorted[..(items.Length / 2)]);
            right = new(sorted[(items.Length / 2)..]);
        }

        public double Stress(double x, double y, double z)
        {
            double r2 = (x - x0) * (x - x0) + (y - y0) * (y - y0) + z * z;
            if (r2 > 225 * radius * radius)
                return force * 3 * z * z * z / (2 * Math.PI * r2 * r2 * Math.Sqrt(r2));
            if (left != null) return left.Stress(x, y, z) + right!.Stress(x, y, z);
            double result = 0;
            foreach (var p in leaves)
            {
                double q = p.PressureAvg + p.GradientX * (x - p.CentroidX) + p.GradientY * (y - p.CentroidY);
                result += Integral(p.OuterRing, x, y, z, q, p.GradientX, p.GradientY);
                foreach (var hole in p.Holes) result -= Integral(hole, x, y, z, q, p.GradientX, p.GradientY);
            }
            return result;
        }
    }

    // Телесный угол плюс контурный интеграл по теореме Грина.
    public static double Integral(Point2d[] ring, double x, double y, double z,
        double q = 1, double gx = 0, double gy = 0)
    {
        z = Math.Max(z, 1e-8);
        double sum = 0, area = 0;
        var a = ring[^1];
        foreach (var b in ring)
        {
            double ax = a.X - x, ay = a.Y - y, bx = b.X - x, by = b.Y - y;
            double dx = b.X - a.X, dy = b.Y - a.Y, cross = ax * dy - ay * dx;
            double ra = Math.Sqrt(ax * ax + ay * ay + z * z), rb = Math.Sqrt(bx * bx + by * by + z * z);
            double dot = ax * bx + ay * by + z * z;
            double omega = 2 * Math.Atan2(cross, ra * rb + dot + z * (ra + rb));
            double denom = cross * cross + z * z * (dx * dx + dy * dy);
            if (denom > 0)
            {
                double line = ((bx * dx + by * dy) / rb - (ax * dx + ay * dy) / ra) / denom;
                sum += q * omega + z * line * (q * cross - z * z * (gx * dy - gy * dx));
            }
            area += cross;
            a = b;
        }
        return Math.Sign(area) * sum / (2 * Math.PI);
    }
}
