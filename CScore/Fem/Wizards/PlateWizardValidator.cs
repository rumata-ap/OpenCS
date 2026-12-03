namespace CScore.Fem.Wizards;

/// <summary>
/// Проверка параметров мастера плиты до генерации: размеры и шаг сетки, поля сечения пластины, колонны внутри плиты,
/// неизменяемость, загружения и точки сил. Существование сечения пластины проекта и классов материалов проверяет служба.
/// </summary>
public static class PlateWizardValidator
{
    public static List<FemWizardIssue> Validate(PlateWizardParams p)
    {
        var e = new List<FemWizardIssue>();
        var (pa, pb) = PlateWizard.Size(p);
        FemWizardRules.Positive(e, "a", pa);
        FemWizardRules.Positive(e, "b", pb);
        bool sizeOk = e.Count == 0;
        int before = e.Count;
        FemWizardRules.Positive(e, "meshStepM", p.MeshStepM);
        if (sizeOk && e.Count == before)
        {
            if (p.MeshStepM > Math.Min(pa, pb) / 2) e.Add(new("meshStepM", "WizardErrPlateMeshCoarse"));
            else if (pa * pb / (p.MeshStepM * p.MeshStepM) > PlateWizard.ElementEstimateLimit)
                e.Add(new("meshStepM", "WizardErrPlateMeshFine", PlateWizard.ElementEstimateLimit));
        }

        var plate = p.Plate;
        if (plate.Kind == FemWizardPlateKind.Existing)
        {
            if (string.IsNullOrWhiteSpace(plate.Tag)) e.Add(new("plate.tag", "WizardErrRequired"));
        }
        else
        {
            FemWizardRules.Positive(e, "plate.h", plate.H);
            if (string.IsNullOrWhiteSpace(plate.Concrete)) e.Add(new("plate.concrete", "WizardErrRequired"));
            if (string.IsNullOrWhiteSpace(plate.Rebar)) e.Add(new("plate.rebar", "WizardErrRequired"));
        }

        bool columnsOk = true;
        if (p.Columns is { } c)
        {
            int n = e.Count;
            if (c.CountX < 1) e.Add(new("columns.countX", "WizardErrPlateColumnCount"));
            if (c.CountY < 1) e.Add(new("columns.countY", "WizardErrPlateColumnCount"));
            if (c.CountX > 1) FemWizardRules.Positive(e, "columns.stepX", c.StepX);
            if (c.CountY > 1) FemWizardRules.Positive(e, "columns.stepY", c.StepY);
            FemWizardRules.Finite(e, "columns.x0", c.X0);
            FemWizardRules.Finite(e, "columns.y0", c.Y0);
            if (e.Count == n && sizeOk && PlateWizard.ColumnPoints(p).Any(q => !PlateWizard.Inside(p, q.X, q.Y)))
                e.Add(new("columns", "WizardErrPlateColumnOutside"));
            columnsOk = e.Count == n;
        }
        if (sizeOk && columnsOk && !PlateWizard.IsStable(p)) e.Add(new("edges", "WizardErrPlateMechanism"));

        if (p.LoadCases.Count == 0) e.Add(new("loadCases", "WizardErrLoadCasesEmpty"));
        var tags = FemWizardRules.NewTagSet();
        for (int i = 0; i < p.LoadCases.Count; i++)
        {
            var lc = p.LoadCases[i];
            FemWizardRules.CaseHeader(e, i, lc, tags);
            for (int j = 0; j < lc.Loads.Count; j++)
            {
                var l = lc.Loads[j];
                string path = $"loadCases[{i}].loads[{j}]";
                if (l.Kind == PlateLoadKind.Uniform)
                {
                    FemWizardRules.Finite(e, $"{path}.q", l.Q);
                    continue;
                }
                FemWizardRules.Finite(e, $"{path}.f", l.F);
                if (!double.IsFinite(l.X)) e.Add(new($"{path}.x", "WizardErrNumber"));
                else if (sizeOk && (l.X < -PlateWizard.Tolerance || l.X > pa + PlateWizard.Tolerance))
                    e.Add(new($"{path}.x", "WizardErrPlatePointOutside"));
                if (!double.IsFinite(l.Y)) e.Add(new($"{path}.y", "WizardErrNumber"));
                else if (sizeOk && (l.Y < -PlateWizard.Tolerance || l.Y > pb + PlateWizard.Tolerance))
                    e.Add(new($"{path}.y", "WizardErrPlatePointOutside"));
            }
        }
        return e;
    }
}
