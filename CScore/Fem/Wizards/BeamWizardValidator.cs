using System.Globalization;
using static CScore.Fem.Wizards.BeamSupportPresets;

namespace CScore.Fem.Wizards;

/// <summary>
/// Проверка параметров мастера балки до генерации: длины, шаг сетки, маски опор, геометрическая изменяемость
/// (вдоль X, кручение, плоскости XZ и XY), поля сечения по виду, загружения и нагрузки. Существование сечения проекта и
/// классов материалов проверяет служба.
/// </summary>
public static class BeamWizardValidator
{
    const double Tol = 1e-9;

    public static List<FemWizardIssue> Validate(BeamWizardParams p)
    {
        var e = new List<FemWizardIssue>();
        void Positive(string path, double v)
        {
            if (!double.IsFinite(v)) e.Add(new(path, "WizardErrNumber"));
            else if (v <= 0) e.Add(new(path, "WizardErrPositive"));
        }
        void Finite(string path, double v)
        {
            if (!double.IsFinite(v)) e.Add(new(path, "WizardErrNumber"));
        }

        bool geometryOk = true;
        if (p.Spans.Count == 0 && p.ConsoleLeft == null && p.ConsoleRight == null)
        {
            e.Add(new("spans", "WizardErrSpansEmpty"));
            geometryOk = false;
        }
        int before = e.Count;
        for (int i = 0; i < p.Spans.Count; i++) Positive($"spans[{i}]", p.Spans[i]);
        if (p.ConsoleLeft is double cl) Positive("consoleLeft", cl);
        if (p.ConsoleRight is double cr) Positive("consoleRight", cr);
        geometryOk &= e.Count == before;
        Positive("meshStepM", p.MeshStepM);
        Finite("rotationDeg", p.RotationDeg);

        int supportCount = p.Spans.Count + 1;
        bool masksOk = true;
        for (int i = 0; i < p.Supports.Count && i < supportCount; i++)
            if (p.Supports[i] is < 0 or > FemBoundaryDofs.All)
            {
                e.Add(new($"supports[{i}]", "WizardErrMask"));
                masksOk = false;
            }
        if (geometryOk && masksOk) Mechanism(p, supportCount, e);

        Section(p.Section, e, Positive);

        if (p.LoadCases.Count == 0) e.Add(new("loadCases", "WizardErrLoadCasesEmpty"));
        var tags = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var segments = geometryOk ? BeamWizard.Segments(p) : null;
        for (int i = 0; i < p.LoadCases.Count; i++)
        {
            var lc = p.LoadCases[i];
            string path = $"loadCases[{i}]";
            string tag = (lc.Tag ?? "").Trim();
            if (tag.Length == 0) e.Add(new($"{path}.tag", "WizardErrRequired"));
            else if (!tags.Add(tag)) e.Add(new($"{path}.tag", "WizardErrTagDuplicate", tag));
            if (lc.GammaF is double g) Positive($"{path}.gammaF", g);
            for (int j = 0; j < lc.Loads.Count; j++) Load(lc.Loads[j], $"{path}.loads[{j}]", segments, e, Finite);
        }
        return e;
    }

    static void Mechanism(BeamWizardParams p, int count, List<FemWizardIssue> e)
    {
        var masks = Enumerable.Range(0, count).Select(i => BeamWizard.SupportMask(p, i)).ToList();
        static bool Has(int m, int bit) => (m & bit) != 0;
        if (!masks.Any(m => Has(m, Tx))) e.Add(new("supports", "WizardErrMechanismAxial"));
        if (!masks.Any(m => Has(m, Rx))) e.Add(new("supports", "WizardErrMechanismTorsion"));
        if (!(masks.Count(m => Has(m, Tz)) >= 2 || masks.Any(m => Has(m, Tz) && Has(m, Ry))))
            e.Add(new("supports", "WizardErrMechanismVertical"));
        if (!(masks.Count(m => Has(m, Ty)) >= 2 || masks.Any(m => Has(m, Ty) && Has(m, Rz))))
            e.Add(new("supports", "WizardErrMechanismHorizontal"));
    }

    static void Section(FemWizardSectionChoice s, List<FemWizardIssue> e, Action<string, double> positive)
    {
        void Required(string path, string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) e.Add(new(path, "WizardErrRequired"));
        }
        switch (s.Kind)
        {
            case FemWizardSectionKind.Existing:
                Required("section.tag", s.Tag);
                break;
            case FemWizardSectionKind.RcRectangle:
                positive("section.b", s.B);
                positive("section.h", s.H);
                Required("section.concrete", s.Concrete);
                Required("section.rebar", s.Rebar);
                break;
            case FemWizardSectionKind.SteelCatalog:
                Required("section.profile", s.Profile);
                Required("section.steel", s.Steel);
                break;
        }
    }

    static void Load(BeamLoadParams l, string path, List<BeamWizard.Segment>? segments, List<FemWizardIssue> e,
        Action<string, double> finite)
    {
        finite($"{path}.q1", l.Q1);
        if (l.Q2 is double q2) finite($"{path}.q2", q2);
        if (l.From is double f) finite($"{path}.from", f);
        if (l.To is double t) finite($"{path}.to", t);
        finite($"{path}.x", l.X);
        finite($"{path}.fx", l.Fx); finite($"{path}.fy", l.Fy); finite($"{path}.fz", l.Fz);
        finite($"{path}.mx", l.Mx); finite($"{path}.my", l.My); finite($"{path}.mz", l.Mz);
        if (segments == null) return;

        bool all = string.Equals(l.Span, "all", StringComparison.OrdinalIgnoreCase);
        if (l.Kind == BeamLoadKind.Point && all)
        {
            e.Add(new($"{path}.span", "WizardErrPointNeedsSpan"));
            return;
        }
        var targets = BeamWizard.Targets(segments, l.Span);
        if (targets.Count == 0)
        {
            e.Add(new($"{path}.span", "WizardErrSpanUnknown", l.Span));
            return;
        }
        // У «all» с частичным участком тот же отрезок from…to ляжет в каждый участок — проверка по кратчайшему.
        double len = targets.Min(s => s.Length);
        string lenText = len.ToString("0.###", CultureInfo.CurrentCulture);
        if (l.Kind == BeamLoadKind.Point)
        {
            if (double.IsFinite(l.X) && (l.X < -Tol || l.X > len + Tol)) e.Add(new($"{path}.x", "WizardErrPointRange", lenText));
            return;
        }
        double from = l.From ?? 0, to = l.To ?? len;
        if (!double.IsFinite(from) || !double.IsFinite(to)) return;
        if (from < -Tol || from > len + Tol) e.Add(new($"{path}.from", "WizardErrLoadRange", lenText));
        else if (to > len + Tol || to - from <= Tol) e.Add(new($"{path}.to", "WizardErrLoadRange", lenText));
    }
}
