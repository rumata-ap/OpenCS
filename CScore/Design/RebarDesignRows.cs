using CScore.ParametricRc;
using static CScore.Design.RebarDesignZoneKind;

namespace CScore.Design;

/// <summary>Строит фактические ряды от поверхности к центру сечения. Размеры в метрах.</summary>
internal sealed class RebarDesignRows(RebarDesignModel model, RebarDesignOptions o)
{
    readonly ParametricRcSectionDefinition? d = model.Definition;
    readonly RebarDesignLayout layout = model.Layout;
    readonly List<(double X,double Y)> hull = model.Definition == null ? [] :
        ParametricRcSectionGenerator.OuterPoints(model.Definition);
    public bool Polar => d?.Shape is ParametricRcShape.Circle or ParametricRcShape.Annulus;
    public bool Contour => layout.Corners.Count > 0;
    public bool Explicit => o.SurfaceCoverMm.HasValue || o.MaxRows > 1 || d?.Shape == ParametricRcShape.IBeam
        || layout.IsBiaxial && !Contour || d?.ExtraBars.Count > 0;
    const double Tol = 1e-10;

    double Gap(RebarDesignZoneKind kind, int row) => o.VerticalCasting || kind == EdgeBottom && row > 2
        ? .05 : kind == EdgeBottom ? .025 : .030;

    public RebarDesignZoneResult? Make(RebarDesignZoneKind kind, int row, int n, int mm,
        List<RebarDesignZoneResult> placed)
    {
        double dia = mm * .001, r = dia / 2;
        double? cover = (o.SurfaceCoverMm + o.StirrupMm) * .001;
        if (cover is double c && c + Tol < Math.Max(.010, dia)) return null;
        var edge = layout.Edges.FirstOrDefault(e => e.Kind == kind) ?? layout.Edges[0];
        double inset = cover + r ?? edge.CoverM;
        var pts = new List<(double X,double Y)>();
        double? center = null, clear = null, rowGap = null;
        double gap = Math.Max(dia, Gap(kind, row));
        if (Polar)
        {
            double radius = cover.HasValue ? layout.WidthM / 2 - inset : d!.PolarRebar?.RadiusM ?? layout.WidthM / 2 - inset;
            if (n < 7 || n % 2 != 0 && o.Symmetry is (RebarDesignSymmetry.My or RebarDesignSymmetry.Both) || radius <= 0 || radius + r + Math.Max(cover ?? 0,Math.Max(.010,dia)) > layout.WidthM / 2 + Tol ||
                d!.Shape == ParametricRcShape.Annulus && radius - r <= d.InnerDiameterM / 2 + Math.Max(cover ?? 0,Math.Max(.010,dia)) - Tol) return null;
            clear = 2 * radius * Math.Sin(Math.PI / n) - dia;
            if (clear + Tol < Math.Max(gap, o.MinSpacingM)) return null;
            for (int i = 0; i < n; i++)
            {
                double angle = 2 * Math.PI * i / n;
                pts.Add((radius * Math.Cos(angle), radius * Math.Sin(angle)));
            }
            center = radius;
        }
        else if (kind == Corner)
        {
            double x = layout.WidthM / 2 - inset, y = layout.HeightM / 2 - inset;
            if (2*x - dia + Tol < Math.Max(gap,o.MinSpacingM) ||
                2*y - dia + Tol < Math.Max(gap,o.VerticalSpacingMm*.001)) return null;
            pts.AddRange([(-x,-y),(x,-y),(x,y),(-x,y)]);
        }
        else
        {
            bool horizontal = edge.IsHorizontal;
            int sign = kind is EdgeBottom or EdgeLeft ? -1 : 1;
            double lo = horizontal ? edge.StartX : edge.StartY;
            double hi = horizontal ? edge.EndX : edge.EndY;
            double axis = horizontal ? edge.StartY : edge.StartX;
            if (Contour)
            {
                var corner = placed[0].Positions[2];
                lo = -(horizontal ? corner.X : corner.Y);
                hi = -lo;
            }
            if (cover.HasValue || d?.Shape == ParametricRcShape.IBeam || !Contour && layout.IsBiaxial)
            {
                double bound = horizontal ? (sign > 0 ? hull.Max(p => p.Y) : -hull.Min(p => p.Y)) : layout.WidthM / 2;
                axis = sign * (bound - inset);
            }
            if (row > 1)
            {
                var prev = placed.Last(z => z.Kind == kind);
                if (o.NonIncreasing && n > prev.Count) return null;
                rowGap = Math.Max(Math.Max(gap,prev.DiameterMm*.001),horizontal ? o.VerticalSpacingMm*.001 : o.MinSpacingM);
                axis = prev.CenterCoordinateM!.Value - sign * (rowGap.Value + r + prev.DiameterMm*.0005);
            }
            if (!Contour && (Explicit || row > 1))
            {
                double width = layout.WidthM;
                if (d?.Shape is ParametricRcShape.Tee or ParametricRcShape.IBeam)
                {
                    bool flange = (!d.FlangeBelow || d.Shape == ParametricRcShape.IBeam) && axis >= hull.Max(p => p.Y) - d.FlangeThicknessM + inset - Tol ||
                        (d.Shape == ParametricRcShape.IBeam || d.FlangeBelow) && axis <= hull.Min(p => p.Y) + d.FlangeThicknessM - inset + Tol;
                    if (!flange) width = d.WebThicknessM;
                }
                hi = width/2 - inset;
                lo = -hi;
            }
            if (hi < lo - Tol) return null;
            // Противоположные группы не должны меняться местами в глубине сечения.
            if (placed.Any(z => z.Kind != Corner && z.Kind != kind &&
                (z.Kind is EdgeTop or EdgeBottom) == horizontal &&
                sign * (axis - z.CenterCoordinateM) <= Tol)) return null;
            center = axis;
            double step = (hi-lo) / (Contour ? n+1 : Math.Max(1,n-1));
            // Для рядов балки ограничиваем шаг осей по п. 10.3.8, для контура
            // используем более строгую из границ в двух направлениях.
            double maxPitch = Contour ? .4 : layout.HeightM <= .15 ? .2 : Math.Min(.4,1.5*layout.HeightM);
            if ((n > 1 || Contour) && step > maxPitch + Tol) return null;
            if (n > 1)
            {
                clear = step - dia;
                if (clear + Tol < Math.Max(gap,horizontal ? o.MinSpacingM : o.VerticalSpacingMm*.001)) return null;
            }
            for (int i = 0; i < n; i++)
            {
                double u = n == 1 ? (lo+hi)/2 : lo + (Contour ? i+1 : i)*step;
                pts.Add(horizontal ? (u,axis) : (axis,u));
            }
        }
        foreach (var p in pts)
        {
            if (!Polar && hull.Count > 0 && !ParametricRcSectionGenerator.InsideWithMargin(hull,p.X,p.Y,r+Math.Max(cover ?? 0,Math.Max(.010,dia)))) return null;
            foreach (var z in placed)
            foreach (var q in z.Positions)
            {
                double dx = p.X-q.X, dy = p.Y-q.Y;
                double dist = Math.Sqrt(dx*dx+dy*dy) - r - z.DiameterMm*.0005;
                double required = Math.Max(gap,Math.Max(Gap(z.Kind,z.Row),z.DiameterMm*.001));
                if (Math.Abs(dx) < Tol || kind == z.Kind && edge.IsHorizontal)
                    required = Math.Max(required,o.VerticalSpacingMm*.001);
                if (Math.Abs(dy) < Tol || kind == z.Kind && !edge.IsHorizontal)
                    required = Math.Max(required,o.MinSpacingM);
                if (dist + Tol < required) return null;
                if (z.Kind == Corner) clear = Math.Min(clear ?? double.MaxValue,dist);
            }
        }
        return new(kind,pts.Count,mm,pts.Count*Math.PI*r*r,pts,center,clear) { Row = row, RowGapM = rowGap };
    }
}
