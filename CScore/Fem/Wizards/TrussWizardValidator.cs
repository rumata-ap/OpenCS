namespace CScore.Fem.Wizards;

/// <summary>
/// Проверка параметров мастера фермы до генерации: пролёт, число панелей (чётность для конька и треугольной решётки),
/// используемые высоты, шаг сетки, опоры по верхнему поясу, поля сечений поясов и решётки, загружения и узлы нагрузок.
/// Существование сечений проекта и классов материалов проверяет служба.
/// </summary>
public static class TrussWizardValidator
{
    public static List<FemWizardIssue> Validate(TrussWizardParams p)
    {
        var e = new List<FemWizardIssue>();
        FemWizardRules.Positive(e, "span", p.Span);
        bool ridge = p.Outline is TrussOutline.Gable or TrussOutline.Triangular;
        bool warren = p.Lattice == TrussLattice.Triangular;
        if (p.Panels < 2) e.Add(new("panels", "WizardErrTrussPanelsMin"));
        else if ((ridge || warren) && p.Panels % 2 != 0) e.Add(new("panels", "WizardErrTrussPanelsEven"));
        // Узел конька (n/2) у треугольной решётки — на верхнем поясе: при опорах снизу n/2 нечётно, сверху — чётно.
        else if (ridge && warren && p.Panels / 2 % 2 == (p.Supports == TrussChord.Bottom ? 0 : 1))
            e.Add(new("panels", p.Supports == TrussChord.Bottom ? "WizardErrTrussPanelsWarrenRidge" : "WizardErrTrussPanelsWarrenRidgeTop"));
        if (p.Outline != TrussOutline.Triangular) FemWizardRules.Positive(e, "height", p.Height);
        if (p.Outline != TrussOutline.Parallel) FemWizardRules.Positive(e, "ridgeHeight", p.RidgeHeight);
        bool geometryOk = e.Count == 0;
        FemWizardRules.Positive(e, "meshStepM", p.MeshStepM);

        FemWizardRules.Section(e, "chords", p.Chords);
        FemWizardRules.Section(e, "web", p.Web);

        if (p.LoadCases.Count == 0) e.Add(new("loadCases", "WizardErrLoadCasesEmpty"));
        var tags = FemWizardRules.NewTagSet();
        var layout = geometryOk ? TrussWizard.Layout(p) : null;
        if (layout != null)
        {
            var members = TrussWizard.BarTags(layout).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < p.HingedMembers.Count; i++)
                if (!members.Contains(p.HingedMembers[i].Trim()))
                    e.Add(new($"hingedMembers[{i}]", "WizardErrTrussMemberUnknown", p.HingedMembers[i]));
            for (int i = 0; i < p.HingedNodes.Count; i++)
                if (!int.TryParse(p.HingedNodes[i].Trim(), out int k) || k < 1 || k > layout.Nodes.Count)
                    e.Add(new($"hingedNodes[{i}]", "WizardErrTrussNodeUnknown", p.HingedNodes[i]));
        }
        for (int i = 0; i < p.LoadCases.Count; i++)
        {
            var lc = p.LoadCases[i];
            FemWizardRules.CaseHeader(e, i, lc, tags);
            for (int j = 0; j < lc.Loads.Count; j++)
            {
                var l = lc.Loads[j];
                string path = $"loadCases[{i}].loads[{j}]";
                FemWizardRules.Finite(e, $"{path}.q", l.Q);
                FemWizardRules.Finite(e, $"{path}.fx", l.Fx);
                FemWizardRules.Finite(e, $"{path}.fz", l.Fz);
                if (layout != null && l.Kind == TrussLoadKind.Node && TrussWizard.NodeTargets(layout, l.Chord, l.Node).Count == 0)
                    e.Add(new($"{path}.node", "WizardErrChordNodeUnknown", l.Node));
            }
        }
        return e;
    }
}
