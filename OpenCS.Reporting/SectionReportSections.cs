using System.Globalization;
using CScore;

namespace OpenCS.Reporting;

/// <summary>Общие разделы расчётного отчёта по железобетонному сечению.</summary>
public static class SectionReportSections
{
    /// <summary>Добавляет идентификацию результата и пояснение единиц измерения.</summary>
    public static ReportDocument Identification(ReportDocument document, ReportContext context,
        string unitsNote, Func<string, string>? localize = null)
    {
        string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
        // Плитное сечение — первым: у пластинной задачи SectionId указывает на PlateSection,
        // стержневое сечение с тем же Id к ней не относится.
        string sectionTag = context.PlateSection?.Tag ?? context.Section?.Tag
            ?? L("NoModel");
        string taskName = string.IsNullOrWhiteSpace(context.Task.Tag)
            ? $"№ {context.Task.Num}"
            : $"№ {context.Task.Num} — {context.Task.Tag}";
        return document
            .Add(new ReportHeading(1, L("Id")))
            .Add(new ReportKeyValueTable(
            [
                (L("Task"), taskName),
                (L("Section"), sectionTag),
                (L("Calc"), ReportNames.Calc(context.Task.CalcType, localize)),
                (L("Created"), ValueOrDash(context.Result.Created)),
                (L("Status"), ReportNames.Status(context.Result.Status, localize))
            ], L("Parameter"), L("Value")))
            .Add(new ReportParagraph(unitsNote));
    }

    /// <summary>Добавляет геометрию сечения, SVG и таблицы его частей.</summary>
    public static ReportDocument Geometry(ReportDocument document, CrossSection section, Kurvature k, Func<string, string>? localize = null)
    {
        string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
        var areas = section.EnumerateAreas(k).Select(pair => pair.area).ToList();
        var geometryRows = areas.Select((area, index) =>
        {
            var props = AreaProps(area);
            return (IReadOnlyList<string>)[
                (index + 1).ToString(CultureInfo.InvariantCulture),
                area.Tag,
                ReportNames.Category(area.Category, localize),
                area.Material?.Tag ?? L("Unset"),
                area.HostArea?.Tag ?? (area.HostAreaId?.ToString(CultureInfo.InvariantCulture) ?? "—"),
                F(props.A),
                F(props.Centroid?.X ?? 0),
                F(props.Centroid?.Y ?? 0),
                area.Contours.Count.ToString(CultureInfo.InvariantCulture),
                area.Fibers.Count.ToString(CultureInfo.InvariantCulture)
            ];
        }).ToList();

        return document
            .Add(new ReportHeading(1, L("Geometry")))
            .Add(new ReportParagraph(L("GeoNote")))
            .Add(new ReportImage(L("GeoImage"),
                new CrossSectionReportSvgRenderer { Localize = localize }.Render(section)))
            .Add(new ReportTable(
                ["№", L("Part"), L("Category"), L("Material"), L("Host")],
                geometryRows.Select(row => (IReadOnlyList<string>)[row[0], row[1], row[2], row[3], row[4]]).ToList()))
            .Add(new ReportTable(
                ["№", L("AreaM"), L("Xc"), L("Yc"), L("Contours"), L("Fibers")],
                geometryRows.Select(row => (IReadOnlyList<string>)[row[0], row[5], row[6], row[7], row[8], row[9]]).ToList()));
    }

    /// <summary>Добавляет материалы, характеристики и фактические диаграммы.</summary>
    public static ReportDocument MaterialsAndDiagrams(ReportDocument document, CrossSection section,
        CalcType calc, Kurvature? k = null, Func<string, string>? localize = null)
    {
        string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
        var areas = k is null
            ? section.Areas.ToList()
            : section.EnumerateAreas(k.Value).Select(pair => pair.area).ToList();

        var materialRows = new List<IReadOnlyList<string>>();
        var diagrams = new List<(string Title, Diagramm Diagram)>();
        var seenDiagrams = new HashSet<Diagramm>();
        foreach (var area in areas)
        {
            area.Diagramms.TryGetValue(calc, out var diagram);
            materialRows.Add(
            [
                area.Tag,
                area.Material?.Tag ?? L("Unset"),
                area.Material is { } m ? ReportNames.Material(m.Type, localize) : "—",
                ReportNames.Diagram(area.DiagrammType, localize),
                diagram?.Tag ?? L("Unresolved"),
                diagram == null ? "—" : ReportNames.Calc(calc, localize)
            ]);
            if (diagram != null && seenDiagrams.Add(diagram))
                diagrams.Add(($"{area.Material?.Tag ?? area.Tag} — {diagram.Tag} ({ReportNames.Calc(calc, localize)})", diagram));
        }

        document
            .Add(new ReportHeading(1, L("Materials")))
            .Add(new ReportParagraph(L("MaterialNote")))
            .Add(new ReportTable(
                [L("Part"), L("Material"), L("Type"), L("Calc")],
                materialRows.Select(row => (IReadOnlyList<string>)[row[0], row[1], row[2], row[5]]).ToList()))
            .Add(new ReportTable(
                [L("Part"), L("Diagram"), L("Actual")],
                materialRows.Select(row => (IReadOnlyList<string>)[row[0], row[3], row[4]]).ToList()));

        var materials = areas.Select(area => area.Material)
            .Where(material => material != null)
            .Distinct()
            .Cast<Material>()
            .ToList();
        if (materials.Count > 0)
        {
            var characteristicRows = materials.Select(material =>
            {
                var chars = material.GetChars(calc);
                return (IReadOnlyList<string>)[
                    material.Tag,
                    ReportNames.Material(material.Type, localize),
                    F((chars?.E ?? material.E) / 1000.0),
                    F((chars?.Fc ?? 0) / 1000.0),
                    F((chars?.Ft ?? 0) / 1000.0),
                    F((chars?.Ry ?? 0) / 1000.0),
                    F((chars?.Ru ?? 0) / 1000.0)
                ];
            }).ToList();
            document
                .Add(new ReportTable(
                    [L("Material"), L("Type"), L("E"), L("Fc"), L("Ft")],
                    characteristicRows.Select(row => (IReadOnlyList<string>)[row[0], row[1], row[2], row[3], row[4]]).ToList()))
                .Add(new ReportTable(
                    [L("Material"), L("Type"), L("Ry"), L("Ru")],
                    characteristicRows.Select(row => (IReadOnlyList<string>)[row[0], row[1], row[5], row[6]]).ToList()));
        }

        foreach (var (diagramTitle, diagram) in diagrams)
            document.Add(new ReportImage(L("Plot") + " — " + diagramTitle,
                new MaterialDiagramSvgRenderer().Render(diagram, diagramTitle, localize)));
        return document;
    }

    /// <summary>Добавляет две таблицы фактических состояний точечных стержней.</summary>
    public static ReportDocument Rebar(ReportDocument document, CrossSection section, Kurvature k,
        CalcType calc, Func<string, string>? localize = null)
    {
        string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
        var rows = RebarRows(section, k);
        if (rows.Count == 0) return document;

        return document
            .Add(new ReportHeading(1, L("Bars")))
            .Add(new ReportParagraph(L("BarUnits")))
            .Add(new ReportTable(
                ["№", L("Group"), L("Material"), L("Xmm"), L("Ymm"), L("Dmm")],
                rows.Select(row => (IReadOnlyList<string>)[
                    row.Num.ToString(CultureInfo.InvariantCulture), row.Group, row.Material,
                    F(row.Xmm), F(row.Ymm), F(row.DiameterMm)]).ToList()))
            .Add(new ReportTable(
                ["№", L("Group"), L("Area"), "ε", L("StressUnit"), L("SecantUnit")],
                rows.Select(row => (IReadOnlyList<string>)[
                    row.Num.ToString(CultureInfo.InvariantCulture), row.Group, F(row.AreaMm2),
                    F(row.Eps), F(row.SigmaMpa), F(row.SecantModulusMpa)]).ToList()));
    }

    /// <summary>Добавляет расчётные секущие и упругие жёсткости.</summary>
    public static ReportDocument Stiffness(ReportDocument document, CrossSection? section,
        Kurvature k, CalcType calc, Func<string, string>? localize = null)
    {
        string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
        if (section == null) return document;

        SectionStiffnessResult? result;
        try
        {
            result = SectionStiffnessCalculator.Compute(section, k, calc);
        }
        catch (Exception ex)
        {
            return document.Add(new ReportWarning(L("StiffError") + " — " + ex.Message));
        }

        if (result is not SectionStiffnessResult value) return document;
        return document
            .Add(new ReportHeading(1, L("Stiffness")))
            .Add(new ReportTable(
                [L("Property"), L("Secant"), L("Elastic"), L("Unit")],
                [
                    (IReadOnlyList<string>)["Xc", F(value.Xc_mm), "—", L("Mm")],
                    (IReadOnlyList<string>)["Yc", F(value.Yc_mm), "—", L("Mm")],
                    (IReadOnlyList<string>)["EA", F(value.EA_kN), F(value.EAel_kN), L("Force")],
                    (IReadOnlyList<string>)["EIy₀", F(value.EIy0_kNm2), "—", L("EI")],
                    (IReadOnlyList<string>)["EIx₀", F(value.EIx0_kNm2), "—", L("EI")],
                    (IReadOnlyList<string>)[L("Eiy"), F(value.EIyc_kNm2), F(value.EIyel_kNm2), L("EI")],
                    (IReadOnlyList<string>)[L("Eix"), F(value.EIxc_kNm2), F(value.EIxel_kNm2), L("EI")],
                    (IReadOnlyList<string>)["φEA", F(value.PhiEA), "—", L("Ratio")],
                    (IReadOnlyList<string>)["φEIy", F(value.PhiEIy), "—", L("Ratio")],
                    (IReadOnlyList<string>)["φEIx", F(value.PhiEIx), "—", L("Ratio")]
                ]));
    }

    /// <summary>Добавляет раздел действий преднапряжения, если они сохранены.</summary>
    public static ReportDocument Prestress(ReportDocument document, PrestressActionsJsonModel? prestress, Func<string, string>? localize = null)
    {
        string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
        ArgumentNullException.ThrowIfNull(document);
        if (prestress == null || prestress.Groups.Count == 0) return document;

        var groupRows = prestress.Groups.Select(group => (IReadOnlyList<string>)[
            group.Tag, F(group.AreaM2), F(group.X), F(group.Y), F(group.SigSp),
            F(group.GammaSp), F(group.SigActual), F(group.SigLimit)]).ToList();
        document
            .Add(new ReportHeading(1, L("Prestress")))
            .Add(new ReportParagraph(string.Format(L("Origin"), F(prestress.Reference.X), F(prestress.Reference.Y))))
            .Add(new ReportTable(
                [L("State"), L("N"), L("Mx"), L("My")],
                [
                    (IReadOnlyList<string>)[L("Nominal"), F(prestress.Nominal.N), F(prestress.Nominal.Mx), F(prestress.Nominal.My)],
                    (IReadOnlyList<string>)[L("Effective"), F(prestress.Effective.N), F(prestress.Effective.Mx), F(prestress.Effective.My)],
                    (IReadOnlyList<string>)[L("ActualForce"), F(prestress.Actual.N), F(prestress.Actual.Mx), F(prestress.Actual.My)]
                ]))
            .Add(new ReportTable(
                [L("Group"), L("AreaM"), L("Xm"), L("Ym")],
                groupRows.Select(row => (IReadOnlyList<string>)[row[0], row[1], row[2], row[3]]).ToList()))
            .Add(new ReportTable(
                [L("Group"), L("Sp"), "γsp", L("ActualStress"), L("StressLimit")],
                groupRows.Select(row => (IReadOnlyList<string>)[row[0], row[4], row[5], row[6], row[7]]).ToList()));
        if (prestress.HasGroupsAboveStrength)
            document.Add(new ReportWarning(L("Exceeded")));
        return document;
    }

    /// <summary>Добавляет раздел влияния прогиба η при наличии данных.</summary>
    public static ReportDocument Eta(ReportDocument document, EtaReportData? eta, Func<string, string>? localize = null)
    {
        string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
        ArgumentNullException.ThrowIfNull(document);
        if (eta == null) return document;
        document
            .Add(new ReportHeading(1, L("Eta")))
            .Add(new ReportParagraph(string.Format(L("Mode"), ValueOrDash(eta.Mode), F(eta.MxOriginal), F(eta.MyOriginal))))
            .Add(new ReportTable(
                [L("Direction"), L("Length"), L("Radius"), "l0/i"],
                [
                    (IReadOnlyList<string>)["X", DimensionValue(eta.L0x), DimensionValue(eta.Ix), ValueOrDash(eta.SlendernessX)],
                    (IReadOnlyList<string>)["Y", DimensionValue(eta.L0y), DimensionValue(eta.Iy), ValueOrDash(eta.SlendernessY)]
                ]))
            .Add(new ReportTable(
                [L("Direction"), L("D"), L("Ncr"), "η", L("StateTitle")],
                [
                    (IReadOnlyList<string>)["X", ValueOrDash(eta.DX), ValueOrDash(eta.NcrX), ValueOrDash(eta.EtaX), eta.StableX ? L("Stable") : L("Unstable")],
                    (IReadOnlyList<string>)["Y", ValueOrDash(eta.DY), ValueOrDash(eta.NcrY), ValueOrDash(eta.EtaY), eta.StableY ? L("Stable") : L("Unstable")]
                ]));
        if (eta.RadiusFallbackX || eta.RadiusFallbackY)
            document.Add(new ReportWarning(L("Approximate")));
        return document;
    }

    /// <summary>Добавляет предупреждение, когда живая модель сечения недоступна.</summary>
    public static ReportDocument SectionMissingWarning(ReportDocument document, Func<string, string>? localize = null)
    {
        string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
        ArgumentNullException.ThrowIfNull(document);
        return document.Add(new ReportWarning(L("MissingModel")));
    }

    internal static string F(double? value) => value.HasValue ? F(value.Value) : "—";
    internal static string F(double value)
        // 8 значащих цифр с точкой, без экспоненты: «1E-07» и «5.3291E-08» в отчётах нечитаемы;
        // |v| < 1e-12 — численный шум (невязки, якобиан), пишется 0.
        => !double.IsFinite(value) ? "—"
            : Math.Abs(value) < 1e-12 ? "0"
            : CScore.Batch.BatchVerdictText.N(value, 8, CultureInfo.InvariantCulture);
    internal static string Force(double? value) => $"{F(value)} кН";
    internal static string Moment(double? value) => $"{F(value)} кН·м";
    internal static string Curvature(double? value) => $"{F(value)} 1/м";
    internal static string Dimension(double? value) => $"{F(value)} м";
    internal static string DimensionValue(double? value) => F(value);
    internal static string ValueOrDash(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
    internal static string ValueOrDash(double? value) => F(value);
    internal static string Sub(string symbol, string sub) => $"{symbol}<sub>{sub}</sub>";
    internal static string Sup(string symbol, string sup) => $"{symbol}<sup>{sup}</sup>";

    static List<ReportRebarRow> RebarRows(CrossSection section, Kurvature k)
    {
        var rows = new List<ReportRebarRow>();
        int number = 1;
        foreach (var (area, _) in section.EnumerateAreas(k))
        {
            foreach (var fiber in area.Fibers.Where(f => f.TypeFiber == FiberType.point))
            {
                double eps = fiber.Eps;
                // σ по собственной диаграмме стали, а не разностная σs − σb равновесия.
                double sigmaMpa = fiber.SigOwn / 1000.0;
                double epsFull = fiber.Eps + fiber.Eps_p;
                double eOwn = Math.Abs(epsFull) > 1e-20 ? fiber.SigOwn / epsFull : 0;
                double eMpa = eOwn > 0 ? eOwn / 1000.0 : 0;
                rows.Add(new ReportRebarRow(number++, area.Tag, area.Material?.Tag ?? "не задан",
                    fiber.X * 1000.0, fiber.Y * 1000.0, fiber.Diameter * 1000.0,
                    fiber.Area * 1e6, eps, sigmaMpa, eMpa));
            }
        }
        return rows;
    }

    static GeoProps AreaProps(MaterialArea area)
    {
        if (area.Hull != null)
        {
            var props = new GeoProps(area.Hull);
            foreach (var hole in area.Holes)
                props -= new GeoProps(hole);
            return props;
        }
        return new GeoProps(area);
    }

    sealed record ReportRebarRow(int Num, string Group, string Material, double Xmm, double Ymm,
        double DiameterMm, double AreaMm2, double Eps, double SigmaMpa, double SecantModulusMpa);
}
