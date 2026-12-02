namespace CScore.Fem.Wizards.Sketch;

/// <summary>Эскиз мастера рамы (вид XZ): стержни, опоры, шарниры, размеры по X и Z, нагрузки выбранного загружения.</summary>
public static class FrameWizardSketch
{
    /// <summary>
    /// Сцена по проверенным параметрам: U = X, V = Z. Колонны и ригели (консоли — отдельно), опоры низа колонн, шарниры
    /// у концов пролётных ригелей, горизонтальные размеры (участки и общий) и вертикальные (этажи и общая высота),
    /// нагрузки загружения <paramref name="loadCaseIndex"/> (вне списка — без нагрузок): распределённые — на уровне
    /// ригеля, узловые — в узле.
    /// </summary>
    public static WizardSketch Build(FrameWizardParams p, int loadCaseIndex)
    {
        var axes = FrameWizard.AxisXs(p);
        var levels = FrameWizard.Levels(p);
        var segments = FrameWizard.Segments(p);
        var s = new WizardSketch { UMin = 0, UMax = segments[^1].End, VMin = 0, VMax = levels[^1] };

        for (int k = 1; k < levels.Count; k++)
            foreach (double x in axes) s.Items.Add(new SketchMember(x, levels[k - 1], x, levels[k]));
        for (int k = 1; k < levels.Count; k++)
            foreach (var seg in segments) s.Items.Add(new SketchMember(seg.Start, levels[k], seg.End, levels[k]));

        var glyph = p.BaseSupport == FrameBaseSupport.Fixed ? SketchSupportGlyph.Fixed : SketchSupportGlyph.Pinned;
        foreach (double x in axes) s.Items.Add(new SketchSupport(x, glyph));

        if (p.Joints == FrameJoints.Pinned)
            for (int k = 1; k < levels.Count; k++)
                foreach (var seg in segments.Where(g => g.Key is not ("left" or "right")))
                {
                    s.Items.Add(new SketchHinge(seg.Start, levels[k], 1, 0));
                    s.Items.Add(new SketchHinge(seg.End, levels[k], -1, 0));
                }

        foreach (var seg in segments) s.Items.Add(new SketchDimension(seg.Start, seg.End, 0, seg.Length));
        if (segments.Count > 1) s.Items.Add(new SketchDimension(s.UMin, s.UMax, 1, s.UMax - s.UMin));
        for (int k = 1; k < levels.Count; k++) s.Items.Add(new SketchDimensionV(levels[k - 1], levels[k], 0, p.Storeys[k - 1]));
        if (p.Storeys.Count > 1) s.Items.Add(new SketchDimensionV(0, levels[^1], 1, levels[^1]));

        if (loadCaseIndex < 0 || loadCaseIndex >= p.LoadCases.Count) return s;
        foreach (var l in p.LoadCases[loadCaseIndex].Loads)
            foreach (int k in FrameWizard.StoreyTargets(p, l.Storey))
            {
                double z = levels[k];
                if (l.Kind == FrameLoadKind.Distributed)
                {
                    if (l.Q == 0) continue;
                    foreach (var seg in BeamWizard.Targets(segments, l.Span))
                        s.Items.Add(new SketchDistributed(seg.Start, seg.End, l.Q, l.Q, z));
                    continue;
                }
                foreach (double x in FrameWizard.AxisTargets(p, l.Axis))
                {
                    void Add(SketchPointKind kind, double v)
                    {
                        if (v != 0) s.Items.Add(new SketchPoint(x, kind, v, z));
                    }
                    Add(SketchPointKind.ForceV, l.Fz);
                    Add(SketchPointKind.ForceU, l.Fx);
                    Add(SketchPointKind.Moment, -l.My); // +My по правилу правой руки — по часовой на виде XZ
                }
            }
        return s;
    }
}
