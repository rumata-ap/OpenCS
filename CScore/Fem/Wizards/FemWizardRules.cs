namespace CScore.Fem.Wizards;

/// <summary>Общие проверки параметров мастеров схем: ошибки добавляются в список с путём поля и ключом локализации.</summary>
public static class FemWizardRules
{
    /// <summary>Наименьший диаметр круглого ЖБ-сечения мастера, м.</summary>
    public const double CircleMinD = 0.2;

    /// <summary>Конечное положительное число.</summary>
    public static void Positive(List<FemWizardIssue> e, string path, double v)
    {
        if (!double.IsFinite(v)) e.Add(new(path, "WizardErrNumber"));
        else if (v <= 0) e.Add(new(path, "WizardErrPositive"));
    }

    /// <summary>Конечное число.</summary>
    public static void Finite(List<FemWizardIssue> e, string path, double v)
    {
        if (!double.IsFinite(v)) e.Add(new(path, "WizardErrNumber"));
    }

    /// <summary>Поля сечения по виду выбора; пути <c>{prefix}.tag|b|h|concrete|rebar|profile|steel</c>. Существование
    /// сечения проекта и классов материалов проверяет служба.</summary>
    public static void Section(List<FemWizardIssue> e, string prefix, FemWizardSectionChoice s)
    {
        void Required(string field, string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) e.Add(new($"{prefix}.{field}", "WizardErrRequired"));
        }
        switch (s.Kind)
        {
            case FemWizardSectionKind.Existing:
                Required("tag", s.Tag);
                break;
            case FemWizardSectionKind.RcRectangle:
                Positive(e, $"{prefix}.b", s.B);
                Positive(e, $"{prefix}.h", s.H);
                Required("concrete", s.Concrete);
                Required("rebar", s.Rebar);
                break;
            case FemWizardSectionKind.RcCircle:
                Positive(e, $"{prefix}.d", s.D);
                // круглое сечение строится с конструктивной арматурой 8Ø16 (ось в 50 мм от грани) — меньше 200 мм не помещается
                if (double.IsFinite(s.D) && s.D > 0 && s.D < CircleMinD) e.Add(new($"{prefix}.d", "WizardErrCircleSmall", CircleMinD * 1000));
                Required("concrete", s.Concrete);
                Required("rebar", s.Rebar);
                break;
            case FemWizardSectionKind.SteelCatalog:
                Required("profile", s.Profile);
                Required("steel", s.Steel);
                break;
        }
    }

    /// <summary>Имя загружения <c>loadCases[index]</c> (обязательно, уникально без учёта регистра) и его γf.</summary>
    public static void CaseHeader(List<FemWizardIssue> e, int index, FemWizardLoadCaseParams lc, HashSet<string> tags)
    {
        string path = $"loadCases[{index}]";
        string tag = (lc.Tag ?? "").Trim();
        if (tag.Length == 0) e.Add(new($"{path}.tag", "WizardErrRequired"));
        else if (!tags.Add(tag)) e.Add(new($"{path}.tag", "WizardErrTagDuplicate", tag));
        if (lc.GammaF is double g) Positive(e, $"{path}.gammaF", g);
    }

    /// <summary>Набор имён загружений для <see cref="CaseHeader"/>.</summary>
    public static HashSet<string> NewTagSet() => new(StringComparer.CurrentCultureIgnoreCase);
}
