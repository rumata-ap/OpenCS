using System.Globalization;
using System.IO;
using CScore.Fem.Wizards;
using CScore.Import.Cad;
using CSground.Domain;
using CSground.Geometry;
using OpenCS.Services.Cad;
using OpenCS.Services.Pdf;

namespace OpenCS.Services.Ground;

/// <summary>Степень покрытия вершин контура подтверждёнными поверхностями рельефа площадки.</summary>
public enum StructureCoverageState
{
    NoTerrain,
    Full,
    Partial,
    Outside
}

/// <summary>Вид пресета координатной привязки контура сооружения к площадке.</summary>
public enum StructureTransformPresetKind
{
    DesignSurvey,
    NaturalSurvey,
    SiteDxf,
    Identity
}

/// <summary>Пресет аффинной привязки чертежа к координатам площадки (Scale уже в м/ед.).</summary>
public sealed record StructureTransformPreset(StructureTransformPresetKind Kind, DxfCoordTransform Transform);

/// <summary>Сводка по слою чертежа для выбора импортируемых контуров.</summary>
public sealed record StructureCadLayerInfo(string Name, int Polygons, int Circles, int Segments, int Texts)
{
    public int GeometryCount => Polygons + Circles + Segments;
}

/// <summary>Единое внутреннее представление векторного источника (DWG/DXF/PDF/САПР/рельеф площадки).</summary>
public sealed class StructureCadSource
{
    public required string Name { get; init; }
    public double? MetersPerUnit { get; init; }
    public int? PageNumber { get; init; }
    public int? PageCount { get; init; }
    public IReadOnlyList<CadPolygon> Polygons { get; init; } = [];
    public IReadOnlyList<CadCircle> Circles { get; init; } = [];
    public IReadOnlyList<CadPath> OpenPaths { get; init; } = [];
    public IReadOnlyList<PdfSegment> Segments { get; init; } = [];
    public IReadOnlyList<SurveyLabel> Texts { get; init; } = [];
    public IReadOnlyList<StructureCadLayerInfo> Layers { get; init; } = [];
}

/// <summary>Параметры распознавания и фильтрации замкнутых контуров сооружений.</summary>
public sealed record StructureContourOptions(
    double MinAreaM2 = 1.0,
    double StitchTolerance = 1e-3,
    bool NestHoles = true,
    int FirstStructureNumber = 1,
    string DefaultNameFormat = "Сооружение {0}",
    IReadOnlyCollection<string>? ExistingNames = null);

/// <summary>Распознанный кандидат сооружения в координатах площадки (внешняя граница и вложенные отверстия).</summary>
public sealed class StructureContourCandidate
{
    public required int Index { get; init; }
    public required string SuggestedName { get; init; }
    public required string Layer { get; init; }
    public required IReadOnlyList<Point2d> Outer { get; init; }
    public required IReadOnlyList<IReadOnlyList<Point2d>> Holes { get; init; }
    public required double AreaM2 { get; init; }
    public required StructureCoverageState Coverage { get; init; }
    public required int NaturalHits { get; init; }
    public required int DesignHits { get; init; }
    public required int TotalVertices { get; init; }
    public required int SkippedHoles { get; init; }
    public Point2d Centroid { get; init; }
}

/// <summary>Результат распознавания контуров по выбранным слоям.</summary>
public sealed record StructureContourExtractionResult(
    IReadOnlyList<StructureContourCandidate> Candidates,
    int SkippedSmall,
    int SkippedInvalid,
    int SkippedDuplicate,
    int SkippedInvalidHoles,
    IReadOnlyList<string> Warnings);

/// <summary>Результат преобразования кандидата в вершины планировки сооружения.</summary>
public sealed record StructureVerticesResult(
    List<StructureVertex> Vertices,
    int FilledCount,
    int MissingBlack,
    int MissingRed);

/// <summary>Импорт замкнутых контуров сооружений (внешняя граница и отверстия) из CAD/PDF и съёмок площадки.</summary>
public static class GroundStructureCadImport
{
    /// <summary>Загрузка DXF-файла.</summary>
    public static StructureCadSource FromDxf(string path)
    {
        var snap = DxfSnapshotReader.Read(path, CadArcDiscretization.Fixed(36), 1e-4);
        return FromCadSnapshot(snap);
    }

    /// <summary>Загрузка DWG-файла через native/OpenCS.Dwg (без сшивки на всех слоях).</summary>
    public static StructureCadSource FromDwg(string path)
    {
        var drawing = DwgSurveyReader.Read(path);
        return FromSegments(drawing.FileName, drawing.MetersPerUnit, drawing.CadLines ?? [],
            drawing.SourceLabels ?? drawing.Labels);
    }

    /// <summary>Загрузка выбранной страницы векторного PDF-файла.</summary>
    public static StructureCadSource FromPdf(string path, int pageNumber = 1)
    {
        using var stream = File.OpenRead(path);
        return FromPdf(stream, Path.GetFileName(path), pageNumber);
    }

    /// <summary>Загрузка выбранной страницы векторного PDF из потока.</summary>
    public static StructureCadSource FromPdf(Stream stream, string name, int pageNumber = 1)
    {
        var page = VectorPdfReader.Read(stream, pageNumber);
        var texts = page.Texts.Select(t =>
            new SurveyLabel("PDF", t.Layer, t.X, t.Y, 0, t.Text) { SourceId = t.Id }).ToArray();
        return BuildSource(name, null, page.Number, page.PageCount, [], [], [], page.Lines, texts);
    }

    /// <summary>Создание источника из снимка САПР (DXF или живой AutoCAD/nanoCAD).</summary>
    public static StructureCadSource FromCadSnapshot(CadSnapshot snapshot)
    {
        var texts = snapshot.Texts.Select((t, i) =>
            new SurveyLabel("CAD", t.Layer, t.X, t.Y, t.Z, t.Text) { SourceId = i + 1 }).ToArray();
        var openPaths = snapshot.Paths.Where(p => !p.Closed).ToArray();
        return BuildSource(snapshot.Source, snapshot.MetersPerUnit, null, null,
            snapshot.Polygons.ToArray(), snapshot.Circles.ToArray(), openPaths, [], texts);
    }

    /// <summary>Создание источника из уже загруженной съёмки площадки; null, если векторных линий нет.</summary>
    public static StructureCadSource? FromSurvey(SurveyDrawing survey, string? displayName = null)
    {
        var page = PdfSurveyImport.RestorePage(survey);
        PdfSegment[] segments = page?.Lines ?? survey.CadLines ?? [];
        if (segments.Length == 0) return null;
        SurveyLabel[] texts = survey.SourceLabels ?? survey.Labels;
        if (texts.Length == 0 && page != null)
            texts = page.Texts.Select(t =>
                new SurveyLabel("PDF", t.Layer, t.X, t.Y, 0, t.Text) { SourceId = t.Id }).ToArray();
        return BuildSource(displayName ?? survey.FileName, survey.MetersPerUnit,
            page?.Number ?? survey.PageNumber, page?.PageCount, [], [], [], segments, texts);
    }

    static StructureCadSource FromSegments(string name, double? metersPerUnit,
        IReadOnlyList<PdfSegment> segments, IReadOnlyList<SurveyLabel> texts) =>
        BuildSource(name, metersPerUnit, null, null, [], [], [], segments, texts);

    static StructureCadSource BuildSource(
        string name,
        double? metersPerUnit,
        int? pageNumber,
        int? pageCount,
        IReadOnlyList<CadPolygon> polygons,
        IReadOnlyList<CadCircle> circles,
        IReadOnlyList<CadPath> openPaths,
        IReadOnlyList<PdfSegment> segments,
        IReadOnlyList<SurveyLabel> texts)
    {
        var counts = new Dictionary<string, (int Poly, int Circ, int Seg, int Txt)>(StringComparer.OrdinalIgnoreCase);
        void Add(string layer, int poly = 0, int circ = 0, int seg = 0, int txt = 0)
        {
            string key = layer ?? "";
            counts.TryGetValue(key, out var c);
            counts[key] = (c.Poly + poly, c.Circ + circ, c.Seg + seg, c.Txt + txt);
        }
        foreach (var p in polygons) Add(p.Layer, poly: 1);
        foreach (var c in circles) Add(c.Layer, circ: 1);
        foreach (var o in openPaths) Add(o.Layer, seg: Math.Max(1, o.Points.Count - 1));
        foreach (var s in segments) Add(s.Layer, seg: 1);
        foreach (var t in texts) Add(t.Layer, txt: 1);

        var layers = counts
            .Where(kv => kv.Value.Poly + kv.Value.Circ + kv.Value.Seg > 0)
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new StructureCadLayerInfo(kv.Key, kv.Value.Poly, kv.Value.Circ, kv.Value.Seg, kv.Value.Txt))
            .ToArray();

        return new StructureCadSource
        {
            Name = name,
            MetersPerUnit = metersPerUnit,
            PageNumber = pageNumber,
            PageCount = pageCount,
            Polygons = polygons,
            Circles = circles,
            OpenPaths = openPaths,
            Segments = segments,
            Texts = texts,
            Layers = layers
        };
    }

    /// <summary>Формирует доступные пресеты привязки в порядке приоритета (проектный рельеф → природный → DXF площадки → 1:1).</summary>
    public static IReadOnlyList<StructureTransformPreset> BuildTransformPresets(
        GroundSite? site, SurveyDrawing? naturalSurvey, SurveyDrawing? designSurvey, double? sourceMetersPerUnit)
    {
        var list = new List<StructureTransformPreset>(4);
        if (designSurvey?.Registration is { } des)
            list.Add(new(StructureTransformPresetKind.DesignSurvey, des));
        if (naturalSurvey?.Registration is { } nat)
            list.Add(new(StructureTransformPresetKind.NaturalSurvey, nat));
        double mpu = sourceMetersPerUnit is > 0 and < 1e9 && double.IsFinite(sourceMetersPerUnit.Value)
            ? sourceMetersPerUnit.Value : 1.0;
        if (site != null)
        {
            double s = (site.DxfScale == 0 ? 1.0 : site.DxfScale) * mpu;
            list.Add(new(StructureTransformPresetKind.SiteDxf,
                new DxfCoordTransform(site.DxfOffsetX, site.DxfOffsetY, s, site.DxfRotation)));
        }
        list.Add(new(StructureTransformPresetKind.Identity, new DxfCoordTransform(0, 0, mpu, 0)));
        return list;
    }

    sealed class SiteRing(string layer, Point2d[] points, CadPolygon cadPoly, double area)
    {
        public string Layer { get; } = layer;
        public Point2d[] Points { get; } = points;
        public CadPolygon CadPoly { get; } = cadPoly;
        public double Area { get; } = area;
        public CadPoint Centroid { get; } = CadGeometry.Centroid(cadPoly.Points);
    }

    /// <summary>Распознаёт замкнутые контуры только по выбранным слоям и оценивает их покрытие рельефом.</summary>
    public static StructureContourExtractionResult Extract(
        StructureCadSource source,
        IEnumerable<string> selectedLayers,
        DxfCoordTransform transform,
        StructureContourOptions? options = null,
        SurfaceMesh? naturalMesh = null,
        SurfaceMesh? designMesh = null)
    {
        options ??= new StructureContourOptions();
        var layerSet = new HashSet<string>(selectedLayers, StringComparer.OrdinalIgnoreCase);
        if (layerSet.Count == 0 || !IsValidTransform(transform))
            return new([], 0, 0, 0, 0, []);

        double stitchTol = double.IsFinite(options.StitchTolerance) && options.StitchTolerance > 0
            ? options.StitchTolerance : 1e-3;
        double minArea = double.IsFinite(options.MinAreaM2) && options.MinAreaM2 >= 0
            ? options.MinAreaM2 : 0;
        double effScale = Math.Abs(transform.Scale);

        var builder = new CadSnapshotBuilder(CadArcDiscretization.Fixed(36), stitchTol);
        foreach (var poly in source.Polygons)
            if (layerSet.Contains(poly.Layer))
                builder.Snapshot.Polygons.Add(poly);
        foreach (var circle in source.Circles)
            if (layerSet.Contains(circle.Layer) && circle.R > 0)
                builder.AddCircle(circle.Layer, circle.X, circle.Y, circle.R);
        foreach (var path in source.OpenPaths)
            if (layerSet.Contains(path.Layer) && path.Points.Count >= 2)
                builder.AddPolyline(path.Layer, path.Points.Select(p => new CadVertex(p.X, p.Y)).ToList(), false, path.Width);
        foreach (var seg in source.Segments)
            if (layerSet.Contains(seg.Layer))
                builder.AddLine(seg.Layer, seg.X1, seg.Y1, seg.X2, seg.Y2);

        var snapshot = builder.Build();
        var rawOutlines = PlatePlanFromCad.Outlines(snapshot, effScale);

        int skippedSmall = 0, skippedInvalid = 0, skippedDuplicate = 0, skippedInvalidHoles = 0;
        var rings = new List<SiteRing>();
        foreach (var raw in rawOutlines)
        {
            var pts = TransformAndClean(raw.Points, transform);
            if (pts == null)
            {
                skippedInvalid++;
                continue;
            }
            var boundary = StructureVertex.Boundary(pts.Select(p => new StructureVertex { RingIndex = 0, X = p.X, Y = p.Y }));
            if (boundary == null)
            {
                skippedInvalid++;
                continue;
            }
            if (boundary.Area < minArea)
            {
                skippedSmall++;
                continue;
            }
            var cadPoly = new CadPolygon(raw.Layer, pts.Select(p => new CadPoint(p.X, p.Y)).ToArray());
            var candidateRing = new SiteRing(raw.Layer, pts, cadPoly, boundary.Area);
            if (rings.Any(r => IsDuplicateRing(r, candidateRing)))
            {
                skippedDuplicate++;
                continue;
            }
            rings.Add(candidateRing);
        }

        // Сортируем от большего к меньшему для построения дерева вложенности.
        rings.Sort((a, b) => b.Area.CompareTo(a.Area));

        var parent = new int[rings.Count];
        var depth = new int[rings.Count];
        Array.Fill(parent, -1);
        for (int i = 0; i < rings.Count; i++)
        {
            int bestParent = -1;
            for (int p = i - 1; p >= 0; p--)
            {
                if (CadGeometry.Contains(rings[p].CadPoly, rings[i].CadPoly))
                {
                    // Первый найденный при обходе от меньших площадей к большим — наименьший объемлющий родитель.
                    bestParent = p;
                    break;
                }
            }
            parent[i] = bestParent;
            depth[i] = bestParent < 0 ? 0 : depth[bestParent] + 1;
        }

        // Тексты чертежа (нечисловые) в координатах площадки для автоподстановки имён.
        var siteTexts = source.Texts
            .Where(t => !t.Elevation.HasValue && !string.IsNullOrWhiteSpace(t.Text))
            .Select(t =>
            {
                var pt = transform.ToSite(t.X, t.Y, 1.0);
                return (Text: NormalizeTextName(t.Text), X: pt.X, Y: pt.Y);
            })
            .Where(t => t.Text.Length > 0 && double.IsFinite(t.X) && double.IsFinite(t.Y))
            .ToArray();

        var usedNames = new HashSet<string>(options.ExistingNames ?? [], StringComparer.OrdinalIgnoreCase);
        int nextNum = Math.Max(1, options.FirstStructureNumber);
        var warnings = new List<string>();
        var candidates = new List<StructureContourCandidate>();

        for (int i = 0; i < rings.Count; i++)
        {
            if (options.NestHoles && depth[i] % 2 != 0)
                continue;

            var outer = rings[i];
            var holes = new List<SiteRing>();
            double area = outer.Area;
            int localSkippedHoles = 0;

            if (options.NestHoles)
            {
                for (int j = i + 1; j < rings.Count; j++)
                {
                    if (parent[j] != i) continue;
                    var trial = BuildTrialVertices(outer.Points, holes.Select(h => h.Points).Append(rings[j].Points));
                    var boundary = StructureVertex.Boundary(trial);
                    if (boundary != null)
                    {
                        holes.Add(rings[j]);
                        area = boundary.Area;
                    }
                    else
                    {
                        localSkippedHoles++;
                        skippedInvalidHoles++;
                    }
                }
            }

            string baseName = PickNameFromTexts(outer, holes, siteTexts)
                ?? NextDefaultName(options.DefaultNameFormat, usedNames, ref nextNum);
            string uniqueName = MakeUniqueName(baseName, usedNames);
            if (localSkippedHoles > 0)
                warnings.Add($"{uniqueName}: пропущено невалидных отверстий: {localSkippedHoles}");

            var (coverage, natHits, desHits, totalVerts) = EvaluateCoverage(outer.Points, holes, naturalMesh, designMesh);
            candidates.Add(new StructureContourCandidate
            {
                Index = candidates.Count,
                SuggestedName = uniqueName,
                Layer = outer.Layer,
                Outer = outer.Points,
                Holes = holes.Select(h => (IReadOnlyList<Point2d>)h.Points).ToArray(),
                AreaM2 = area,
                Coverage = coverage,
                NaturalHits = natHits,
                DesignHits = desHits,
                TotalVertices = totalVerts,
                SkippedHoles = localSkippedHoles,
                Centroid = new Point2d(outer.Centroid.X, outer.Centroid.Y)
            });
        }

        return new(candidates, skippedSmall, skippedInvalid, skippedDuplicate, skippedInvalidHoles, warnings);
    }

    /// <summary>Конвертирует кандидата в вершины планировки и опционально заполняет отметки по рельефу.</summary>
    public static StructureVerticesResult ToVertices(
        StructureContourCandidate candidate,
        SurfaceMesh? naturalMesh,
        SurfaceMesh? designMesh,
        bool fillNatural,
        bool fillDesign)
    {
        var list = new List<StructureVertex>(candidate.TotalVertices);
        static double RoundCoord(double v) => Math.Round(v, 6) + 0.0;

        foreach (var p in candidate.Outer)
            list.Add(new StructureVertex { RingIndex = 0, X = RoundCoord(p.X), Y = RoundCoord(p.Y) });
        for (int h = 0; h < candidate.Holes.Count; h++)
            foreach (var p in candidate.Holes[h])
                list.Add(new StructureVertex { RingIndex = h + 1, X = RoundCoord(p.X), Y = RoundCoord(p.Y) });

        int filled = fillNatural || fillDesign
            ? SurveyTerrainBuilder.FillMissing(list, fillNatural ? naturalMesh : null, fillDesign ? designMesh : null)
            : 0;
        int missingBlack = list.Count(v => v.Black == null);
        int missingRed = list.Count(v => v.Red == null);
        return new(list, filled, missingBlack, missingRed);
    }

    static bool IsValidTransform(DxfCoordTransform tr) =>
        double.IsFinite(tr.OffsetX) && double.IsFinite(tr.OffsetY) &&
        double.IsFinite(tr.Scale) && tr.Scale > 0 && double.IsFinite(tr.RotationDeg);

    static Point2d[]? TransformAndClean(IReadOnlyList<CadPoint> source, DxfCoordTransform transform)
    {
        if (source.Count < 3) return null;
        var pts = new List<Point2d>(source.Count);
        const double dupTol = 1e-6;
        foreach (var p in source)
        {
            var s = transform.ToSite(p.X, p.Y, 1.0);
            if (!double.IsFinite(s.X) || !double.IsFinite(s.Y)) return null;
            if (pts.Count == 0 || double.Hypot(s.X - pts[^1].X, s.Y - pts[^1].Y) > dupTol)
                pts.Add(s);
        }
        while (pts.Count > 1 && double.Hypot(pts[0].X - pts[^1].X, pts[0].Y - pts[^1].Y) <= dupTol)
            pts.RemoveAt(pts.Count - 1);
        if (pts.Count < 3) return null;

        // Схлопываем коллинеарные подряд вершины (сохраняя острые углы и развороты).
        for (bool changed = true; changed && pts.Count > 3;)
        {
            changed = false;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[(i + pts.Count - 1) % pts.Count];
                var b = pts[i];
                var c = pts[(i + 1) % pts.Count];
                double ux = b.X - a.X, uy = b.Y - a.Y;
                double vx = c.X - b.X, vy = c.Y - b.Y;
                double lu = double.Hypot(ux, uy), lv = double.Hypot(vx, vy);
                if (lu <= dupTol || lv <= dupTol)
                {
                    pts.RemoveAt(i);
                    changed = true;
                    break;
                }
                double cross = Math.Abs(ux * vy - uy * vx);
                double dot = ux * vx + uy * vy;
                if (dot > 0 && cross <= 1e-6 * lu * lv)
                {
                    pts.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
        return pts.Count >= 3 ? pts.ToArray() : null;
    }

    static bool IsDuplicateRing(SiteRing a, SiteRing b)
    {
        if (Math.Abs(a.Area - b.Area) > Math.Max(1e-4, a.Area * 1e-4)) return false;
        const double tol = 1e-3;
        if (Math.Abs(a.CadPoly.Bounds.MinX - b.CadPoly.Bounds.MinX) > tol ||
            Math.Abs(a.CadPoly.Bounds.MaxX - b.CadPoly.Bounds.MaxX) > tol ||
            Math.Abs(a.CadPoly.Bounds.MinY - b.CadPoly.Bounds.MinY) > tol ||
            Math.Abs(a.CadPoly.Bounds.MaxY - b.CadPoly.Bounds.MaxY) > tol)
            return false;
        if (double.Hypot(a.Centroid.X - b.Centroid.X, a.Centroid.Y - b.Centroid.Y) > tol) return false;
        foreach (var p in b.Points)
            if (CadGeometry.DistanceToBoundary(a.CadPoly.Points, p.X, p.Y) > tol) return false;
        foreach (var p in a.Points)
            if (CadGeometry.DistanceToBoundary(b.CadPoly.Points, p.X, p.Y) > tol) return false;
        return true;
    }

    static List<StructureVertex> BuildTrialVertices(Point2d[] outer, IEnumerable<Point2d[]> holes)
    {
        var list = new List<StructureVertex>(outer.Length);
        foreach (var p in outer)
            list.Add(new StructureVertex { RingIndex = 0, X = p.X, Y = p.Y });
        int ring = 1;
        foreach (var hole in holes)
        {
            foreach (var p in hole)
                list.Add(new StructureVertex { RingIndex = ring, X = p.X, Y = p.Y });
            ring++;
        }
        return list;
    }

    static string NormalizeTextName(string raw)
    {
        string cleaned = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length > 60) cleaned = cleaned[..60].TrimEnd();
        return cleaned.Any(char.IsLetter) ? cleaned : "";
    }

    static string? PickNameFromTexts(SiteRing outer, List<SiteRing> holes,
        (string Text, double X, double Y)[] texts)
    {
        string? best = null;
        double bestDist = double.MaxValue;
        foreach (var t in texts)
        {
            if (!outer.CadPoly.Bounds.Contains(t.X, t.Y)) continue;
            if (!CadGeometry.Inside(outer.CadPoly.Points, t.X, t.Y)) continue;
            if (holes.Any(h => h.CadPoly.Bounds.Contains(t.X, t.Y) && CadGeometry.Inside(h.CadPoly.Points, t.X, t.Y)))
                continue;
            double d = double.Hypot(t.X - outer.Centroid.X, t.Y - outer.Centroid.Y);
            if (d < bestDist) (best, bestDist) = (t.Text, d);
        }
        return best;
    }

    static string NextDefaultName(string format, HashSet<string> used, ref int nextNum)
    {
        while (true)
        {
            string name = string.Format(CultureInfo.CurrentCulture, format, nextNum++);
            if (!used.Contains(name)) return name;
        }
    }

    static string MakeUniqueName(string baseName, HashSet<string> used)
    {
        if (used.Add(baseName)) return baseName;
        for (int n = 2; ; n++)
        {
            string candidate = $"{baseName} ({n})";
            if (used.Add(candidate)) return candidate;
        }
    }

    static (StructureCoverageState State, int NatHits, int DesHits, int Total) EvaluateCoverage(
        Point2d[] outer, List<SiteRing> holes, SurfaceMesh? naturalMesh, SurfaceMesh? designMesh)
    {
        int total = outer.Length + holes.Sum(h => h.Points.Length);
        if (naturalMesh == null && designMesh == null)
            return (StructureCoverageState.NoTerrain, 0, 0, total);

        int natHits = 0, desHits = 0;
        void Check(Point2d p)
        {
            if (naturalMesh?.TrySampleElevation(p.X, p.Y) != null) natHits++;
            if (designMesh?.TrySampleElevation(p.X, p.Y) != null) desHits++;
        }
        foreach (var p in outer) Check(p);
        foreach (var h in holes)
            foreach (var p in h.Points) Check(p);

        bool allNat = naturalMesh == null || natHits == total;
        bool allDes = designMesh == null || desHits == total;
        StructureCoverageState state = allNat && allDes
            ? StructureCoverageState.Full
            : natHits == 0 && desHits == 0
                ? StructureCoverageState.Outside
                : StructureCoverageState.Partial;
        return (state, natHits, desHits, total);
    }
}
