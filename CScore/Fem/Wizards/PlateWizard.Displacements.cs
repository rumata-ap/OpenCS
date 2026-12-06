using System.Globalization;
using CScore.Fem.Fields;

namespace CScore.Fem.Wizards;

public static partial class PlateWizard
{
    /// <summary>Подпись поля смещений: имя или «Смещения N».</summary>
    public static string DisplacementName(PlateWizardParams p, int i) =>
        string.IsNullOrWhiteSpace(p.Displacements[i].Name)
            ? "Смещения " + (i + 1).ToString(CultureInfo.InvariantCulture)
            : p.Displacements[i].Name.Trim();

    /// <summary>Точка поля в плане мастера (со сдвигом совмещения).</summary>
    public static (double X, double Y) DisplacementAt(PlateDisplacementParams d, PlateDisplacementPoint q) => (q.X + d.ShiftX, q.Y + d.ShiftY);

    /// <summary>
    /// Опора мастера в пределах <paramref name="radius"/> от точки плана: колонна, опёртая сторона контура, стена (любого
    /// вида), опёртый свободный конец балки. Узлы A/B (закрепления в плоскости) опорой для смещений не считаются.
    /// </summary>
    public static bool NearSupport(PlateWizardParams p, double x, double y, double radius)
    {
        if (Columns(p).Any(c => Math.Sqrt((c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y)) <= radius)) return true;
        var (pieces, _) = PlateWallLayout.Pieces(p.Contour, p.Walls);
        if (pieces.Any(q => DistanceToSegment(q.X1, q.Y1, q.X2, q.Y2, x, y) <= radius)) return true;
        var hull = p.Contour.Hull;
        if (hull.Count >= 3)
            foreach (var side in PlateContourSides.Split(hull))
            {
                if (PlateContourSides.SupportOf(side, p.Sides) == PlateEdgeSupport.Free) continue;
                foreach (int i in PlateContourSides.Edges(side, hull.Count))
                {
                    var a = hull[i]; var b = hull[(i + 1) % hull.Count];
                    if (DistanceToSegment(a[0], a[1], b[0], b[1], x, y) <= radius) return true;
                }
            }
        return FreeBeamEnds(p, pieces).Any(e => p.Beams[e.Group].EndSupport != PlateBeamEndSupport.None
            && Math.Sqrt((e.X - x) * (e.X - x) + (e.Y - y) * (e.Y - y)) <= radius);
    }

    /// <summary>
    /// Опорные точки мастера для совмещения точек смещений (из результата другой схемы): колонны (стержень — низ, точка —
    /// отметка плиты), куски стен и опёртые стороны — точками с шагом в пятую часть шага сетки (не больше 0,1 м): узлы
    /// сетки по линии лежат между точками не дальше половины этого шага, и невязка совмещения отражает сдвиг, а не
    /// разбиение (отметка плиты; низ стены-пластины).
    /// </summary>
    public static List<FieldVec3> SupportPoints(PlateWizardParams p)
    {
        var result = new List<FieldVec3>();
        double z = p.Contour.Z, step = Math.Min(p.MeshStepM > 0 ? p.MeshStepM / 5 : 0.1, 0.1);
        foreach (var c in Columns(p))
        {
            var g = p.ColumnGroups[c.Group];
            result.Add(new FieldVec3(c.X, c.Y, g.Kind == PlateColumnKind.Bar ? z - g.HeightBelow : z));
        }
        void Segment(double x1, double y1, double x2, double y2, double zz)
        {
            double len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            int n = Math.Max(1, (int)Math.Ceiling(len / step));
            for (int k = 0; k <= n; k++) result.Add(new FieldVec3(x1 + (x2 - x1) * k / n, y1 + (y2 - y1) * k / n, zz));
        }
        if (p.Contour.Hull.Count >= 3)
        {
            foreach (var q in PlateWallLayout.Pieces(p.Contour, p.Walls).Pieces)
                Segment(q.X1, q.Y1, q.X2, q.Y2, p.Walls[q.Group].Kind == PlateWallKind.Plate ? z - p.Walls[q.Group].Height : z);
            var hull = p.Contour.Hull;
            foreach (var side in PlateContourSides.Split(hull))
            {
                if (PlateContourSides.SupportOf(side, p.Sides) == PlateEdgeSupport.Free) continue;
                foreach (int i in PlateContourSides.Edges(side, hull.Count))
                {
                    var a = hull[i]; var b = hull[(i + 1) % hull.Count];
                    Segment(a[0], a[1], b[0], b[1], z);
                }
            }
        }
        return result;
    }

    /// <summary>Замечания о точках полей смещений без опоры рядом (в пределах радиуса поля): смещение там не действует.
    /// Поля с неверными точками или радиусом не оцениваются.</summary>
    public static List<FemWizardIssue> DisplacementNotes(PlateWizardParams p)
    {
        var result = new List<FemWizardIssue>();
        if (p.Contour.Hull.Count < 3) return result;
        for (int i = 0; i < p.Displacements.Count; i++)
        {
            var d = p.Displacements[i];
            if (!(d.Radius > 0) || !double.IsFinite(d.Radius)) continue;
            var lonely = new List<int>();
            for (int k = 0; k < d.Points.Count; k++)
            {
                var (x, y) = DisplacementAt(d, d.Points[k]);
                if (double.IsFinite(x) && double.IsFinite(y) && !NearSupport(p, x, y, d.Radius)) lonely.Add(k + 1);
            }
            if (lonely.Count > 0)
                result.Add(new($"displacements[{i}]", "WizardNotePlateDispNoSupport", DisplacementName(p, i),
                    string.Join(", ", lonely.Take(10)) + (lonely.Count > 10 ? " …" : "")));
        }
        return result;
    }

    /// <summary>
    /// Поля заданных смещений модели: точки — в плане мастера (со сдвигом); Z точки без своей — низ колонны-стержня в
    /// этой точке плана (в пределах радиуса), иначе отметка плиты; значения — мм и мрад (столбцы с множителями к СИ).
    /// Цели — закреплённые узлы сетки; по точкам — один к одному с допуском «радиус», интерполяция — IDW в радиусе.
    /// </summary>
    static void DisplacementFields(PlateWizardParams p, FemWizardModel model)
    {
        if (p.Displacements.Count == 0) return;
        var bars = Columns(p).Where(c => p.ColumnGroups[c.Group].Kind == PlateColumnKind.Bar).ToList();
        for (int i = 0; i < p.Displacements.Count; i++)
        {
            var d = p.Displacements[i];
            int ci = p.LoadCases.FindIndex(c => PlateWizardValidator.SameName(c.Tag, d.LoadCase));
            var points = new List<FieldPoint>(d.Points.Count);
            foreach (var q in d.Points)
            {
                var (x, y) = DisplacementAt(d, q);
                double z;
                if (q.Z is double qz) z = qz + d.ShiftZ;
                else
                {
                    var bar = bars.Select(c => (c, D: Math.Sqrt((c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y))))
                        .Where(t => t.D <= d.Radius).OrderBy(t => t.D).Select(t => t.c).FirstOrDefault();
                    z = bar != null ? p.Contour.Z - p.ColumnGroups[bar.Group].HeightBelow : p.Contour.Z;
                }
                points.Add(new FieldPoint(new FieldVec3(x, y, z), [q.Ux, q.Uy, q.Uz, q.Rx, q.Ry, q.Rz]));
            }
            model.Fields.Add(new FemField
            {
                Name = DisplacementName(p, i), Quantity = FemFieldQuantities.Displacement, HasZ = true, SortOrder = i,
                Points = points,
                Definition = new FemFieldDefinition
                {
                    XHeader = "X", YHeader = "Y", ZHeader = "Z",
                    LoadCaseId = ci < 0 ? null : -(ci + 1),
                    Origin = d.Origin,
                    Columns =
                    [
                        new("Ux", "ux", "мм", 1e-3), new("Uy", "uy", "мм", 1e-3), new("Uz", "uz", "мм", 1e-3),
                        new("φx", "rx", "мрад", 1e-3), new("φy", "ry", "мрад", 1e-3), new("φz", "rz", "мрад", 1e-3),
                    ],
                    Settings = d.Method == PlateDisplacementMethod.Interpolate
                        ? new FieldSettings(FieldMethod.Idw, MaxDistance: d.Radius)
                        : new FieldSettings(FieldMethod.Match, MatchTolerance: d.Radius),
                },
            });
        }
    }
}
