using CScore.Fem.Wizards;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>Параметры мастеров при первом запуске (окно без wizards.json) и образец <c>describe wizard</c>.</summary>
public static class FemWizardDefaults
{
    /// <summary>Однопролётная балка 6 м, ЖБ 300×600 B25: «Постоянная» (собственный вес) и «Полезная» 10 кН/м.</summary>
    public static BeamWizardParams Beam() => new()
    {
        Spans = [6.0],
        Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.3, H = 0.6, Concrete = "B25", Rebar = "A500" },
        LoadCases =
        [
            new() { Tag = Loc.S("WizardCasePermanent"), Kind = FemWizardLoadCaseKind.Permanent, SelfWeight = true },
            new()
            {
                Tag = Loc.S("WizardCaseLive"), Kind = FemWizardLoadCaseKind.ShortTerm,
                Loads = [new() { Kind = BeamLoadKind.Distributed, Span = "all", Direction = BeamLoadDirection.Z, Q1 = 10 }],
            },
        ],
    };

    /// <summary>Однопролётная одноэтажная рама 6 × 3,3 м, защемление, жёсткие узлы; колонны ЖБ 400×400, ригели 300×600
    /// (B25, A500); «Постоянная» (собственный вес), «Полезная» 10 кН/м на все ригели, «Ветер» 5 кН по оси 1 на всех этажах.</summary>
    public static FrameWizardParams Frame() => new()
    {
        Spans = [6.0], Storeys = [3.3],
        Columns = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.4, H = 0.4, Concrete = "B25", Rebar = "A500" },
        Beams = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.3, H = 0.6, Concrete = "B25", Rebar = "A500" },
        LoadCases =
        [
            new() { Tag = Loc.S("WizardCasePermanent"), Kind = FemWizardLoadCaseKind.Permanent, SelfWeight = true },
            new() { Tag = Loc.S("WizardCaseLive"), Kind = FemWizardLoadCaseKind.ShortTerm, Loads = [new() { Q = 10 }] },
            new()
            {
                Tag = Loc.S("WizardCaseWind"), Kind = FemWizardLoadCaseKind.Wind,
                Loads = [new() { Kind = FrameLoadKind.Node, Storey = "all", Axis = "1", Fx = 5 }],
            },
        ],
    };

    /// <summary>Плита 6 × 6 м, h = 0,2 м (B25, A500), шарнир по контуру, шаг сетки 0,25 м: «Постоянная» (собственный вес)
    /// и «Полезная» 5 кПа.</summary>
    public static PlateWizardParams Plate() => new()
    {
        Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = 6, B = 6 }, 0.25),
        Sides = PlateContourPresets.RectSides(6, 6, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned,
            PlateEdgeSupport.Pinned),
        LoadCases =
        [
            new() { Tag = Loc.S("WizardCasePermanent"), Kind = FemWizardLoadCaseKind.Permanent, SelfWeight = true },
            new() { Tag = Loc.S("WizardCaseLive"), Kind = FemWizardLoadCaseKind.ShortTerm, Loads = [new() { Q = 5 }] },
        ],
    };

    /// <summary>Ферма по умолчанию: параллельные пояса, раскосная решётка, шарнирные узлы, 12 м × 6 панелей × 1,5 м,
    /// трубы 140×5 и 100×4; собственный вес и снег 6 кН/м по верхнему поясу в узлы.</summary>
    public static TrussWizardParams Truss() => new()
    {
        LoadCases =
        [
            new() { Tag = Loc.S("WizardCasePermanent"), Kind = FemWizardLoadCaseKind.Permanent, SelfWeight = true },
            new()
            {
                Tag = Loc.S("WizardCaseSnow"), Kind = FemWizardLoadCaseKind.Snow,
                Loads = [new() { Kind = TrussLoadKind.Distributed, Chord = TrussChord.Top, Q = 6 }],
            },
        ],
    };
}
