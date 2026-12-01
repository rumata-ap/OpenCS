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
}
