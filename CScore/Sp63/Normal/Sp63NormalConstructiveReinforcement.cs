namespace CScore.Sp63.Normal;

/// <summary>
/// Справочная проверка минимального процента продольного армирования по п. 10.3.6
/// СП 63.13330.2018 для прямоугольного, таврового и круглого/кольцевого профилей. Не влияет на вердикт прочности:
/// элемент, не удовлетворяющий этому требованию, норма относит к бетонным, а не
/// к разрушившимся железобетонным.
/// </summary>
public static class Sp63NormalConstructiveReinforcement
{
    const double AreaTolerance = 1e-9;

    // Пороги гибкости l0/h для прямоугольного сечения, эквивалентные l0/i = 17 и l0/i = 87.
    const double SlendernessLow = 5.0;
    const double SlendernessHigh = 25.0;
    const double MuMinLowPercent = 0.1;
    const double MuMinHighPercent = 0.25;

    // п. 10.3.2: защитный слой не менее диаметра стержня и не менее 10 мм.
    const double MinCoverAbsolute = 0.010;

    // п. 10.3.9: не менее двух растянутых стержней при ширине элемента более 150 мм.
    const double MinWidthForTwoTensionBars = 0.150;

    // Для арматуры, равномерной по контуру, и для центрально-растянутых элементов
    // норма требует удвоенное значение, отнесённое к полной площади сечения бетона.
    const double MuMinCentralTensionPercent = 2.0 * MuMinLowPercent;

    /// <summary>
    /// Вычисляет справочные проверки минимального армирования для выбранной ветви расчёта.
    /// </summary>
    /// <param name="branch">Ветвь, выбранная <see cref="Sp63NormalChecker"/>.</param>
    /// <param name="profile">Профиль прямоугольного сечения.</param>
    /// <param name="memberContext">Контекст элемента (нужен l0 для внецентренного сжатия).</param>
    public static (List<CheckDetail> Details, List<Sp63NormalMessage> Notes) Check(
        string branch, Sp63NormalSectionProfile profile, Sp63MemberContext memberContext)
    {
        var details = new List<CheckDetail>();
        var notes = new List<Sp63NormalMessage>();
        switch (branch)
        {
            case "central_tension":
                AddCheck(details, "Sp63Normal_MinReinforcementCentralTension",
                    profile.TotalRebarArea, profile.B * profile.Height,
                    MuMinCentralTensionPercent);
                break;

            case "bending":
            case "eccentric_tension_between":
            case "eccentric_tension_outside":
                AddCheck(details, "Sp63Normal_MinReinforcementTension",
                    profile.TensionLayer.Area, profile.B * profile.H0, MuMinLowPercent);
                AddCompressionIfPresent(details, profile, MuMinLowPercent);
                break;

            case "compression":
                double? muMin = CompressionMuMinPercent(memberContext, profile.Height);
                if (muMin is { } value)
                {
                    AddCheck(details, "Sp63Normal_MinReinforcementTension",
                        profile.TensionLayer.Area, profile.B * profile.H0, value);
                    AddCompressionIfPresent(details, profile, value);
                }
                else
                {
                    notes.Add(SlendernessUnknownNote());
                }

                break;
        }

        return (details, notes);
    }

    /// <summary>
    /// Минимальный процент армирования по п. 10.3.6 для таврового/двутаврового сечения
    /// при изгибе: площадь бетона — ширина ребра bw на рабочую высоту h0.
    /// </summary>
    /// <param name="profile">Профиль таврового сечения.</param>
    public static List<CheckDetail> CheckTee(Sp63TeeSectionProfile profile)
    {
        var details = new List<CheckDetail>();
        double baseArea = profile.Bw * profile.H0;
        AddCheck(details, "Sp63Normal_MinReinforcementTension",
            profile.TensionLayer.Area, baseArea, MuMinLowPercent);
        if (profile.CompressionLayer.Area > AreaTolerance)
            AddCheck(details, "Sp63Normal_MinReinforcementCompression",
                profile.CompressionLayer.Area, baseArea, MuMinLowPercent);
        return details;
    }

    /// <summary>
    /// Справочные геометрические проверки раздела 10.3 для таврового/двутаврового
    /// профиля — те же, что у прямоугольника (<see cref="CheckCoverAndSpacing"/>):
    /// защитный слой от граней по высоте сечения, расстояния между стержнями и число
    /// растянутых стержней при ширине бетона на уровне растянутой арматуры более 150 мм.
    /// </summary>
    public static (List<CheckDetail> Details, List<Sp63NormalMessage> Notes) CheckTeeCoverAndSpacing(
        Sp63TeeSectionProfile profile,
        Sp63NormalAxis axis = Sp63NormalAxis.Mx,
        Sp63ElementKind? elementKind = null,
        Sp63ExposureCondition? exposure = null,
        bool isPrecast = false)
    {
        var adapter = new Sp63NormalSectionProfile(
            B: profile.TensionLayerWidth > 0 ? profile.TensionLayerWidth : profile.Bw,
            Height: profile.H,
            H0: profile.H0,
            APrime: profile.APrime,
            TensionLayer: profile.TensionLayer,
            CompressionLayer: profile.CompressionLayer,
            TotalRebarArea: profile.TotalRebarArea,
            IsSymmetric: profile.IsSymmetric,
            SymmetryRelativeDifference: profile.SymmetryRelativeDifference,
            PrecomputedXWithoutCompressionRebar: 0.0)
        {
            LayerCoordinates = profile.LayerCoordinates,
            ConcreteContour = profile.ConcreteContour,
            AllBars = profile.AllBars
        };
        return CheckCoverAndSpacing(adapter, axis, elementKind, exposure, isPrecast);
    }

    /// <summary>
    /// Справочные геометрические проверки раздела 10.3 для круглого/кольцевого сечения
    /// с арматурой по окружности: защитный слой по п. 10.3.2 (наименьший по стержням —
    /// до внешнего контура, у кольца также до отверстия), зазор в свету по п. 10.3.5 и
    /// наибольший шаг по п. 10.3.8 между соседними по углу стержнями (по хорде).
    /// Верх и низ сечения не выделяются: для балок принимается зазор 30 мм, для колонн —
    /// предельный шаг 400 мм, для фундамента без подготовки — слой «в грунте».
    /// </summary>
    /// <param name="geometry">Распознанная геометрия (центр, r₁, r₂).</param>
    /// <param name="rebar">Профиль полярной раскладки.</param>
    /// <param name="elementKind">Тип элемента для пп. 10.3.5 и 10.3.8; <see langword="null"/> — не проверяются.</param>
    /// <param name="exposure">Условия эксплуатации для таблицы 10.1; <see langword="null"/> — не проверяется.</param>
    /// <param name="isPrecast">Сборный элемент — поправка к таблице 10.1.</param>
    public static (List<CheckDetail> Details, List<Sp63NormalMessage> Notes) CheckCircularCoverAndSpacing(
        Sp63CircularGeometry geometry,
        Sp63CircularRebarProfile rebar,
        Sp63ElementKind? elementKind = null,
        Sp63ExposureCondition? exposure = null,
        bool isPrecast = false)
    {
        var details = new List<CheckDetail>();
        var notes = new List<Sp63NormalMessage>();
        if (rebar.Bars.Count == 0) return (details, notes);

        if (exposure == Sp63ExposureCondition.Unspecified)
            notes.Add(new Sp63NormalMessage("cover_exposure_unspecified",
                Sp63NormalMessageKind.Information, "10.3.2",
                "Sp63Normal_CoverExposureUnspecified"));
        else if (exposure == Sp63ExposureCondition.FoundationWithoutPreparation)
            notes.Add(new Sp63NormalMessage("cover_foundation_bottom_undetermined",
                Sp63NormalMessageKind.Information, "10.3.2",
                "Sp63Normal_CoverFoundationBottomUndeterminedCircular"));

        bool diametersKnown = rebar.Bars.All(bar => bar.Diameter > 0);
        var bars = rebar.Bars
            .Select(bar =>
            {
                double dx = bar.X - geometry.CenterX, dy = bar.Y - geometry.CenterY;
                return (Radius: Math.Sqrt(dx * dx + dy * dy), Angle: Math.Atan2(dy, dx),
                    bar.X, bar.Y, bar.Diameter);
            })
            .OrderBy(bar => bar.Angle)
            .ToList();

        if (!diametersKnown)
        {
            notes.Add(new Sp63NormalMessage("cover_bar_diameter_unknown",
                Sp63NormalMessageKind.Information, "10.3.2",
                "Sp63Normal_CoverBarDiameterUnknown"));
        }
        else
        {
            double maxDiameter = bars.Max(bar => bar.Diameter);
            double? table = TableCover(exposure, isPrecast, isBottom: false);
            double required = Math.Max(Math.Max(maxDiameter, MinCoverAbsolute), table ?? 0.0);
            AddContourCoverCheck(details, "Sp63Normal_MinCoverOuter", required, maxDiameter,
                table, bars.Min(bar => geometry.OuterRadius - bar.Radius - bar.Diameter / 2.0));
            if (geometry.InnerRadius > 0)
                AddContourCoverCheck(details, "Sp63Normal_MinCoverInner", required,
                    maxDiameter, table,
                    bars.Min(bar => bar.Radius - geometry.InnerRadius - bar.Diameter / 2.0));
        }

        if (elementKind is not { } kind) return (details, notes);
        if (kind == Sp63ElementKind.Unspecified)
        {
            notes.Add(new Sp63NormalMessage("spacing_element_kind_unspecified",
                Sp63NormalMessageKind.Information, "10.3.5/10.3.8",
                "Sp63Normal_SpacingElementKindUnspecified"));
            return (details, notes);
        }
        if (bars.Count < 2) return (details, notes);

        double maxCenterSpacing = 0.0;
        double minClear = double.PositiveInfinity;
        for (int i = 0; i < bars.Count; i++)
        {
            var a = bars[i];
            var b = bars[(i + 1) % bars.Count];
            double centers = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            maxCenterSpacing = Math.Max(maxCenterSpacing, centers);
            minClear = Math.Min(minClear, centers - (a.Diameter + b.Diameter) / 2.0);
        }

        if (diametersKnown)
        {
            double maxDiameter = bars.Max(bar => bar.Diameter);
            double absolute = MinClearSpacingAbsolute(kind, Sp63NormalAxis.My, isTop: true);
            double required = Math.Max(maxDiameter, absolute);
            details.Add(new CheckDetail
            {
                Formula = "10.3.5",
                Description = "Sp63Normal_MinClearSpacingContour",
                NormReference = "10.3.5",
                Applied = required,
                Allowable = minClear,
                Variables = new Dictionary<string, double>
                {
                    ["requiredClearSpacing"] = required,
                    ["actualMinClearSpacing"] = minClear,
                    ["maxDiameter"] = maxDiameter,
                    ["absoluteMinimum"] = absolute
                }
            });
        }

        double diameter = 2.0 * geometry.OuterRadius;
        double limit = kind == Sp63ElementKind.Column
            ? ColumnMaxSpacingAcrossPlane
            : BeamMaxSpacing(diameter);
        details.Add(new CheckDetail
        {
            Formula = "10.3.8",
            Description = "Sp63Normal_MaxBarSpacingContour",
            NormReference = "10.3.8",
            Applied = maxCenterSpacing,
            Allowable = limit,
            Variables = new Dictionary<string, double>
            {
                ["maxCenterSpacing"] = maxCenterSpacing,
                ["limit"] = limit,
                ["h"] = diameter
            }
        });
        return (details, notes);
    }

    static void AddContourCoverCheck(List<CheckDetail> details, string descriptionKey,
        double requiredCover, double maxDiameter, double? tableCover, double actualCover)
    {
        var variables = new Dictionary<string, double>
        {
            ["requiredCover"] = requiredCover,
            ["actualCover"] = actualCover,
            ["maxDiameter"] = maxDiameter
        };
        if (tableCover is { } table)
            variables["tableCover"] = table;
        details.Add(new CheckDetail
        {
            Formula = "10.3.2",
            Description = descriptionKey,
            NormReference = "10.3.2",
            Applied = requiredCover,
            Allowable = actualCover,
            Variables = variables
        });
    }

    /// <summary>
    /// Минимальный процент армирования по п. 10.3.6 для круглого/кольцевого сечения
    /// с арматурой, равномерной по контуру: вся продольная арматура относится к полной
    /// площади бетона, требуемое значение удваивается. При сжатии μs,min интерполируется
    /// по гибкости l0/i между 17 и 87.
    /// </summary>
    /// <param name="compression">Внецентренное сжатие (иначе — изгиб).</param>
    /// <param name="totalRebarArea">Площадь всей продольной арматуры, м².</param>
    /// <param name="concreteArea">Полная площадь сечения бетона, м².</param>
    /// <param name="radiusOfGyration">Радиус инерции сечения i, м.</param>
    /// <param name="memberContext">Контекст элемента (нужен l0 для сжатия).</param>
    public static (List<CheckDetail> Details, List<Sp63NormalMessage> Notes) CheckUniformContour(
        bool compression, double totalRebarArea, double concreteArea,
        double radiusOfGyration, Sp63MemberContext memberContext)
    {
        var details = new List<CheckDetail>();
        var notes = new List<Sp63NormalMessage>();
        double? muMin = compression
            ? SlendernessMuMinPercent(memberContext.EffectiveLengthL0, radiusOfGyration,
                RadiusSlendernessLow, RadiusSlendernessHigh)
            : MuMinLowPercent;
        if (muMin is { } value)
            AddCheck(details, "Sp63Normal_MinReinforcementUniformContour",
                totalRebarArea, concreteArea, 2.0 * value);
        else
            notes.Add(SlendernessUnknownNote());
        return (details, notes);
    }

    // Пороги гибкости l0/i по п. 10.3.6 для сечения произвольной формы.
    const double RadiusSlendernessLow = 17.0;
    const double RadiusSlendernessHigh = 87.0;

    static Sp63NormalMessage SlendernessUnknownNote() => new(
        "min_reinforcement_slenderness_unknown",
        Sp63NormalMessageKind.Information,
        "10.3.6",
        "Sp63Normal_MinReinforcementSlendernessUnknown");

    /// <summary>
    /// Вычисляет справочные геометрические проверки раздела 10.3 для прямоугольного
    /// профиля: защитный слой по п. 10.3.2 (не менее диаметра стержня, 10 мм и значения
    /// таблицы 10.1 для заданных условий эксплуатации) и минимальное число растянутых
    /// стержней при широком сечении (п. 10.3.9).
    /// Не входит в <see cref="Sp63NormalResult.StrengthPassed"/>.
    /// </summary>
    /// <param name="profile">Профиль прямоугольного сечения.</param>
    /// <param name="axis">Ось изгиба (Mx — слой с большей Y считается верхним).</param>
    /// <param name="elementKind">
    /// Тип элемента для пп. 10.3.5 и 10.3.8; <see langword="null"/> — проверки расстояний
    /// между стержнями не выполняются и не упоминаются.
    /// </param>
    /// <param name="exposure">
    /// Условия эксплуатации для таблицы 10.1; <see langword="null"/> — таблица не проверяется
    /// и не упоминается. Вся продольная арматура считается рабочей.
    /// </param>
    /// <param name="isPrecast">Сборный элемент — поправка к таблице 10.1.</param>
    public static (List<CheckDetail> Details, List<Sp63NormalMessage> Notes) CheckCoverAndSpacing(
        Sp63NormalSectionProfile profile,
        Sp63NormalAxis axis = Sp63NormalAxis.Mx,
        Sp63ElementKind? elementKind = null,
        Sp63ExposureCondition? exposure = null,
        bool isPrecast = false)
    {
        var details = new List<CheckDetail>();
        var notes = new List<Sp63NormalMessage>();

        bool hasIdealized = profile.TensionLayer.IsIdealized ||
            profile.CompressionLayer.IsIdealized;
        if (hasIdealized)
        {
            notes.Add(new Sp63NormalMessage(
                "idealized_rebar_layer",
                Sp63NormalMessageKind.Information,
                "10.3.2/10.3.9",
                "Sp63Normal_IdealizedRebarLayer"));
        }

        if (exposure == Sp63ExposureCondition.Unspecified)
        {
            notes.Add(new Sp63NormalMessage(
                "cover_exposure_unspecified",
                Sp63NormalMessageKind.Information,
                "10.3.2",
                "Sp63Normal_CoverExposureUnspecified"));
        }
        else if (exposure == Sp63ExposureCondition.FoundationWithoutPreparation &&
                 axis == Sp63NormalAxis.My)
        {
            notes.Add(new Sp63NormalMessage(
                "cover_foundation_bottom_undetermined",
                Sp63NormalMessageKind.Information,
                "10.3.2",
                "Sp63Normal_CoverFoundationBottomUndetermined"));
        }

        // Нижний слой определяется только при изгибе Mx (меньшая Y — ближе к подошве).
        bool tensionIsBottom = axis == Sp63NormalAxis.Mx &&
            profile.TensionLayer.Coordinate < profile.CompressionLayer.Coordinate;
        bool compressionIsBottom = axis == Sp63NormalAxis.Mx &&
            profile.CompressionLayer.Coordinate < profile.TensionLayer.Coordinate;

        if (!profile.TensionLayer.IsIdealized)
            AddCoverCheck(details, notes, "Sp63Normal_MinCoverTension",
                profile.TensionLayer, profile.Height - profile.H0,
                TableCover(exposure, isPrecast, tensionIsBottom));
        if (profile.CompressionLayer.Area > AreaTolerance &&
            !profile.CompressionLayer.IsIdealized)
            AddCoverCheck(details, notes, "Sp63Normal_MinCoverCompression",
                profile.CompressionLayer, profile.APrime,
                TableCover(exposure, isPrecast, compressionIsBottom));

        AddSideCoverCheck(details, profile, axis, TableCover(exposure, isPrecast, isBottom: false));

        if (!profile.TensionLayer.IsIdealized)
            AddTensionBarCountCheck(details, profile);

        if (elementKind is { } kind)
            AddBarSpacingChecks(details, notes, profile, axis, kind);

        return (details, notes);
    }

    /// <summary>
    /// Расстояния между стержнями: минимальный зазор в свету по п. 10.3.5 и наибольший
    /// шаг осей по п. 10.3.8. Внутри слоя расстояния считаются между соседними стержнями
    /// вдоль слоя (поперёк плоскости изгиба); для колонн дополнительно — наибольший шаг
    /// уровней арматуры в плоскости изгиба (включая промежуточные уровни).
    /// </summary>
    static void AddBarSpacingChecks(List<CheckDetail> details, List<Sp63NormalMessage> notes,
        Sp63NormalSectionProfile profile, Sp63NormalAxis axis, Sp63ElementKind kind)
    {
        if (kind == Sp63ElementKind.Unspecified)
        {
            notes.Add(new Sp63NormalMessage(
                "spacing_element_kind_unspecified",
                Sp63NormalMessageKind.Information,
                "10.3.5/10.3.8",
                "Sp63Normal_SpacingElementKindUnspecified"));
            return;
        }

        var tension = profile.TensionLayer;
        var compression = profile.CompressionLayer;
        bool tensionIsTop = tension.Coordinate > compression.Coordinate;
        AddLayerSpacingChecks(details, profile, axis, kind, tension, isTop: tensionIsTop,
            "Sp63Normal_MinClearSpacingTension", "Sp63Normal_MaxBarSpacingTension");
        if (compression.Area > AreaTolerance)
            AddLayerSpacingChecks(details, profile, axis, kind, compression, isTop: !tensionIsTop,
                "Sp63Normal_MinClearSpacingCompression", "Sp63Normal_MaxBarSpacingCompression");

        if (kind == Sp63ElementKind.Column && profile.LayerCoordinates.Count >= 2 &&
            !tension.IsIdealized && !compression.IsIdealized)
        {
            var levels = profile.LayerCoordinates;
            double maxGap = 0.0;
            for (int i = 1; i < levels.Count; i++)
                maxGap = Math.Max(maxGap, levels[i] - levels[i - 1]);
            details.Add(new CheckDetail
            {
                Formula = "10.3.8",
                Description = "Sp63Normal_MaxLevelSpacingColumn",
                NormReference = "10.3.8",
                Applied = maxGap,
                Allowable = ColumnMaxSpacingInPlane,
                Variables = new Dictionary<string, double>
                {
                    ["maxLevelSpacing"] = maxGap,
                    ["limit"] = ColumnMaxSpacingInPlane,
                    ["levelCount"] = levels.Count
                }
            });
        }
    }

    static void AddLayerSpacingChecks(List<CheckDetail> details,
        Sp63NormalSectionProfile profile, Sp63NormalAxis axis, Sp63ElementKind kind,
        Sp63NormalRebarLayer layer, bool isTop, string minKey, string maxKey)
    {
        if (layer.IsIdealized || layer.Bars.Count < 2) return;

        // Координата вдоль слоя — перпендикулярна оси высоты сечения.
        var bars = layer.Bars
            .Select(bar => (Along: axis == Sp63NormalAxis.Mx ? bar.X : bar.Y, bar.Diameter))
            .OrderBy(bar => bar.Along)
            .ToList();
        double maxCenterSpacing = 0.0;
        double minClear = double.PositiveInfinity;
        bool diametersKnown = bars.All(bar => bar.Diameter > 0);
        for (int i = 1; i < bars.Count; i++)
        {
            double centers = bars[i].Along - bars[i - 1].Along;
            maxCenterSpacing = Math.Max(maxCenterSpacing, centers);
            if (diametersKnown)
                minClear = Math.Min(minClear,
                    centers - (bars[i].Diameter + bars[i - 1].Diameter) / 2.0);
        }

        if (diametersKnown)
        {
            double maxDiameter = bars.Max(bar => bar.Diameter);
            double absolute = MinClearSpacingAbsolute(kind, axis, isTop);
            double required = Math.Max(maxDiameter, absolute);
            details.Add(new CheckDetail
            {
                Formula = "10.3.5",
                Description = minKey,
                NormReference = "10.3.5",
                Applied = required,
                Allowable = minClear,
                Variables = new Dictionary<string, double>
                {
                    ["requiredClearSpacing"] = required,
                    ["actualMinClearSpacing"] = minClear,
                    ["maxDiameter"] = maxDiameter,
                    ["absoluteMinimum"] = absolute
                }
            });
        }

        double limit = kind == Sp63ElementKind.Column
            ? ColumnMaxSpacingAcrossPlane
            : BeamMaxSpacing(profile.Height);
        details.Add(new CheckDetail
        {
            Formula = "10.3.8",
            Description = maxKey,
            NormReference = "10.3.8",
            Applied = maxCenterSpacing,
            Allowable = limit,
            Variables = new Dictionary<string, double>
            {
                ["maxCenterSpacing"] = maxCenterSpacing,
                ["limit"] = limit,
                ["h"] = profile.Height
            }
        });
    }

    /// <summary>
    /// Абсолютный минимум зазора в свету по п. 10.3.5: колонна (вертикальные стержни
    /// при бетонировании) — 50 мм; балка/плита — 25 мм для нижней и 30 мм для верхней
    /// арматуры. При изгибе My верх/низ по чертежу не определяется — принимается 30 мм.
    /// Случай «более двух нижних рядов» (50 мм) не распознаётся: профиль содержит два
    /// крайних уровня.
    /// </summary>
    static double MinClearSpacingAbsolute(Sp63ElementKind kind, Sp63NormalAxis axis, bool isTop) =>
        kind == Sp63ElementKind.Column
            ? 0.050
            : axis == Sp63NormalAxis.Mx && !isTop ? 0.025 : 0.030;

    /// <summary>Наибольший шаг стержней балок и плит по п. 10.3.8, м.</summary>
    static double BeamMaxSpacing(double h) =>
        h <= 0.150 ? 0.200 : Math.Min(1.5 * h, 0.400);

    // п. 10.3.8, колонны: 400 мм поперёк плоскости изгиба, 500 мм в плоскости изгиба.
    const double ColumnMaxSpacingAcrossPlane = 0.400;
    const double ColumnMaxSpacingInPlane = 0.500;

    /// <summary>
    /// Минимальный защитный слой рабочей арматуры по таблице 10.1, м, с поправкой для
    /// сборных элементов (−5 мм; сборный фундамент без подготовки — 35 мм). Значение 70 мм
    /// «фундамент без подготовки» относится только к нижней арматуре, остальная арматура
    /// такого фундамента — «в грунте» (40 мм). <see langword="null"/> — условия не заданы.
    /// </summary>
    static double? TableCover(Sp63ExposureCondition? exposure, bool isPrecast, bool isBottom)
    {
        if (exposure is null or Sp63ExposureCondition.Unspecified) return null;
        if (exposure == Sp63ExposureCondition.FoundationWithoutPreparation && isBottom)
            return isPrecast ? 0.035 : 0.070;

        double cover = exposure switch
        {
            Sp63ExposureCondition.IndoorNormal => 0.020,
            Sp63ExposureCondition.IndoorHumid => 0.025,
            Sp63ExposureCondition.Outdoor => 0.030,
            _ => 0.040
        };
        return isPrecast ? cover - PrecastCoverReduction : cover;
    }

    const double PrecastCoverReduction = 0.005;

    static void AddCoverCheck(List<CheckDetail> details, List<Sp63NormalMessage> notes,
        string descriptionKey, Sp63NormalRebarLayer layer, double edgeToCenterDistance,
        double? tableCover)
    {
        if (layer.Area <= AreaTolerance) return;

        double maxDiameter = layer.Bars.Count > 0
            ? layer.Bars.Max(bar => bar.Diameter)
            : 0.0;
        if (!(maxDiameter > 0))
        {
            notes.Add(new Sp63NormalMessage(
                "cover_bar_diameter_unknown",
                Sp63NormalMessageKind.Information,
                "10.3.2",
                "Sp63Normal_CoverBarDiameterUnknown"));
            return;
        }

        double requiredCover = Math.Max(Math.Max(maxDiameter, MinCoverAbsolute),
            tableCover ?? 0.0);
        double actualCover = edgeToCenterDistance - maxDiameter / 2.0;
        var variables = new Dictionary<string, double>
        {
            ["requiredCover"] = requiredCover,
            ["actualCover"] = actualCover,
            ["maxDiameter"] = maxDiameter
        };
        if (tableCover is { } table)
            variables["tableCover"] = table;
        details.Add(new CheckDetail
        {
            Formula = "10.3.2",
            Description = descriptionKey,
            NormReference = "10.3.2",
            Applied = requiredCover,
            Allowable = actualCover,
            Variables = variables
        });
    }

    /// <summary>
    /// Боковой защитный слой по п. 10.3.2: наименьшее по всем физическим стержням
    /// расстояние от центра до граней контура минус d/2. Учитываются все грани, кроме
    /// двух крайних по высоте (их проверяют слои растянутой и сжатой арматуры): боковые
    /// грани ребра и полок и поверхности свесов полок тавра. Для условий «фундамент без
    /// подготовки» боковые грани считаются «в грунте».
    /// </summary>
    static void AddSideCoverCheck(List<CheckDetail> details,
        Sp63NormalSectionProfile profile, Sp63NormalAxis axis, double? tableCover)
    {
        var contour = profile.ConcreteContour;
        var bars = profile.AllBars.Where(bar => bar.Diameter > 0).ToList();
        if (contour.Count < 3 || bars.Count == 0) return;

        double Height((double X, double Y) point) =>
            axis == Sp63NormalAxis.Mx ? point.Y : point.X;
        double heightMin = contour.Min(Height);
        double heightMax = contour.Max(Height);
        bool OnFace(double h, double face) =>
            Math.Abs(h - face) <= Sp63RectangularGeometryPolicy.GeometryTolerance;

        var edges = new List<((double X, double Y) A, (double X, double Y) B)>();
        for (int i = 0; i < contour.Count; i++)
        {
            var a = contour[i];
            var b = contour[(i + 1) % contour.Count];
            double ha = Height(a), hb = Height(b);
            bool extremeFace = OnFace(ha, heightMin) && OnFace(hb, heightMin) ||
                               OnFace(ha, heightMax) && OnFace(hb, heightMax);
            if (!extremeFace) edges.Add((a, b));
        }
        if (edges.Count == 0) return;

        double actualCover = double.PositiveInfinity;
        foreach (var bar in bars)
        {
            double distance = edges.Min(edge => SegmentDistance(bar.X, bar.Y, edge.A, edge.B));
            actualCover = Math.Min(actualCover, distance - bar.Diameter / 2.0);
        }

        double maxDiameter = bars.Max(bar => bar.Diameter);
        double requiredCover = Math.Max(Math.Max(maxDiameter, MinCoverAbsolute),
            tableCover ?? 0.0);
        var variables = new Dictionary<string, double>
        {
            ["requiredCover"] = requiredCover,
            ["actualCover"] = actualCover,
            ["maxDiameter"] = maxDiameter,
            ["barCount"] = bars.Count
        };
        if (tableCover is { } table)
            variables["tableCover"] = table;
        details.Add(new CheckDetail
        {
            Formula = "10.3.2",
            Description = "Sp63Normal_MinCoverSide",
            NormReference = "10.3.2",
            Applied = requiredCover,
            Allowable = actualCover,
            Variables = variables
        });
    }

    /// <summary>Расстояние от точки до отрезка AB, м.</summary>
    static double SegmentDistance(double x, double y, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lengthSquared = dx * dx + dy * dy;
        double t = lengthSquared > 0
            ? Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / lengthSquared, 0.0, 1.0)
            : 0.0;
        double px = a.X + t * dx - x, py = a.Y + t * dy - y;
        return Math.Sqrt(px * px + py * py);
    }

    static void AddTensionBarCountCheck(List<CheckDetail> details,
        Sp63NormalSectionProfile profile)
    {
        if (profile.TensionLayer.Area <= AreaTolerance) return;
        if (profile.B <= MinWidthForTwoTensionBars) return;

        int count = profile.TensionLayer.Bars.Count;
        if (count == 0) return;

        details.Add(new CheckDetail
        {
            Formula = "10.3.9",
            Description = "Sp63Normal_MinTensionBarCount",
            NormReference = "10.3.9",
            Applied = 2.0,
            Allowable = count,
            Variables = new Dictionary<string, double>
            {
                ["tensionBarCount"] = count,
                ["b"] = profile.B
            }
        });
    }

    static double? CompressionMuMinPercent(Sp63MemberContext memberContext, double height) =>
        SlendernessMuMinPercent(memberContext.EffectiveLengthL0, height,
            SlendernessLow, SlendernessHigh);

    /// <summary>
    /// Минимальный процент продольного армирования при сжатии по п. 10.3.6:
    /// 0,1 % при l0/size ≤ 5, 0,25 % при l0/size ≥ 25, линейно между.
    /// null — l0 не задана.
    /// </summary>
    /// <param name="l0">Расчётная длина элемента, м; null — не задана.</param>
    /// <param name="size">Определяющий размер сечения (высота), м.</param>
    public static double? MinPercentForCompression(double? l0, double size) =>
        SlendernessMuMinPercent(l0, size, SlendernessLow, SlendernessHigh);

    /// <summary>
    /// μs,min при сжатии: 0,1 % при l0/size ≤ low, 0,25 % при l0/size ≥ high,
    /// между ними — линейная интерполяция. <see langword="null"/> — l0 не задана.
    /// </summary>
    static double? SlendernessMuMinPercent(double? l0, double size, double low, double high)
    {
        if (l0 is not > 0 || size <= 0)
            return null;

        double slenderness = l0.Value / size;
        if (slenderness <= low) return MuMinLowPercent;
        if (slenderness >= high) return MuMinHighPercent;

        double t = (slenderness - low) / (high - low);
        return MuMinLowPercent + t * (MuMinHighPercent - MuMinLowPercent);
    }

    static void AddCompressionIfPresent(List<CheckDetail> details,
        Sp63NormalSectionProfile profile, double muMinPercent)
    {
        if (profile.CompressionLayer.Area > AreaTolerance)
            AddCheck(details, "Sp63Normal_MinReinforcementCompression",
                profile.CompressionLayer.Area, profile.B * profile.H0, muMinPercent);
    }

    static void AddCheck(List<CheckDetail> details, string descriptionKey,
        double rebarArea, double baseArea, double muMinPercent)
    {
        if (baseArea <= 0) return;

        double muActualPercent = rebarArea / baseArea * 100.0;
        details.Add(new CheckDetail
        {
            Formula = "(10.3.6)",
            Description = descriptionKey,
            NormReference = "10.3.6",
            Applied = muMinPercent,
            Allowable = muActualPercent,
            Variables = new Dictionary<string, double>
            {
                ["muMinPercent"] = muMinPercent,
                ["muActualPercent"] = muActualPercent,
                ["rebarArea"] = rebarArea,
                ["baseArea"] = baseArea
            }
        });
    }
}
