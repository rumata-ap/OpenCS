namespace CScore.Fem.Wizards;

/// <summary>Пресеты мастера фермы: геометрия типовых серий.</summary>
public static class TrussWizardPresets
{
    /// <summary>Пролёты серии 1.460.3-23.98 «Молодечно», м.</summary>
    public static IReadOnlyList<double> MolodechnoSpans { get; } = [18, 24, 30];

    /// <summary>
    /// Ферма серии 1.460.3-23.98 вып. 1 по осям: двускатная, треугольная решётка, опоры по верхнему поясу, высота на опоре
    /// 1,04 м, уклон 0,1 (конёк 1,94 / 2,24 / 2,54 м), панели нижнего пояса 1,5 м (12 / 16 / 20). Узлы, сечения и загружения
    /// не меняются; точечные шарниры очищаются (теги и номера относятся к прежней топологии).
    /// </summary>
    public static void ApplyMolodechno(TrussWizardParams p, double span)
    {
        if (!MolodechnoSpans.Contains(span)) throw new ArgumentOutOfRangeException(nameof(span), span, "18, 24 или 30 м");
        p.Outline = TrussOutline.Gable;
        p.Lattice = TrussLattice.Triangular;
        p.Supports = TrussChord.Top;
        p.Span = span;
        p.Panels = (int)Math.Round(span / 1.5);
        p.Height = 1.04;
        p.RidgeHeight = Math.Round(1.04 + 0.1 * span / 2, 6);
        p.HingedMembers = [];
        p.HingedNodes = [];
    }
}
