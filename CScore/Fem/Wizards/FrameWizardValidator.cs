namespace CScore.Fem.Wizards;

/// <summary>
/// Проверка параметров мастера рамы до генерации: пролёты и этажи, консоли, шаг сетки, изменяемость (шарнирные узлы на
/// шарнирных опорах), поля сечений колонн и ригелей, загружения и цели нагрузок (этаж, участок, ось). Существование
/// сечений проекта и классов материалов проверяет служба.
/// </summary>
public static class FrameWizardValidator
{
    public static List<FemWizardIssue> Validate(FrameWizardParams p)
    {
        var e = new List<FemWizardIssue>();

        if (p.Spans.Count == 0) e.Add(new("spans", "WizardErrFrameSpansEmpty"));
        for (int i = 0; i < p.Spans.Count; i++) FemWizardRules.Positive(e, $"spans[{i}]", p.Spans[i]);
        if (p.Storeys.Count == 0) e.Add(new("storeys", "WizardErrStoreysEmpty"));
        for (int i = 0; i < p.Storeys.Count; i++) FemWizardRules.Positive(e, $"storeys[{i}]", p.Storeys[i]);
        if (p.ConsoleLeft is double cl) FemWizardRules.Positive(e, "consoleLeft", cl);
        if (p.ConsoleRight is double cr) FemWizardRules.Positive(e, "consoleRight", cr);
        bool geometryOk = e.Count == 0;
        FemWizardRules.Positive(e, "meshStepM", p.MeshStepM);

        if (p.Joints == FrameJoints.Pinned && p.BaseSupport == FrameBaseSupport.Pinned)
            e.Add(new("joints", "WizardErrFrameMechanism"));

        FemWizardRules.Section(e, "columns", p.Columns);
        FemWizardRules.Section(e, "beams", p.Beams);

        if (p.LoadCases.Count == 0) e.Add(new("loadCases", "WizardErrLoadCasesEmpty"));
        var tags = FemWizardRules.NewTagSet();
        var segments = geometryOk ? FrameWizard.Segments(p) : null;
        for (int i = 0; i < p.LoadCases.Count; i++)
        {
            var lc = p.LoadCases[i];
            FemWizardRules.CaseHeader(e, i, lc, tags);
            for (int j = 0; j < lc.Loads.Count; j++) Load(p, lc.Loads[j], $"loadCases[{i}].loads[{j}]", segments, e);
        }
        return e;
    }

    static void Load(FrameWizardParams p, FrameLoadParams l, string path, List<BeamWizard.Segment>? segments, List<FemWizardIssue> e)
    {
        FemWizardRules.Finite(e, $"{path}.q", l.Q);
        FemWizardRules.Finite(e, $"{path}.fx", l.Fx);
        FemWizardRules.Finite(e, $"{path}.fz", l.Fz);
        FemWizardRules.Finite(e, $"{path}.my", l.My);
        if (segments == null) return;
        if (FrameWizard.StoreyTargets(p, l.Storey).Count == 0) e.Add(new($"{path}.storey", "WizardErrStoreyUnknown", l.Storey));
        if (l.Kind == FrameLoadKind.Distributed)
        {
            if (BeamWizard.Targets(segments, l.Span).Count == 0) e.Add(new($"{path}.span", "WizardErrSpanUnknown", l.Span));
        }
        else if (FrameWizard.AxisTargets(p, l.Axis).Count == 0) e.Add(new($"{path}.axis", "WizardErrAxisUnknown", l.Axis));
    }
}
