namespace CScore.Fem.Wizards.Sketch;

/// <summary>Эскиз мастера балки: ось, опоры, размерные цепочки, нагрузки выбранного загружения в плоскости вида.</summary>
public static class BeamWizardSketch
{
    /// <summary>
    /// Сцена по проверенным параметрам. Глиф опоры в виде: перпендикулярное закрепление и поворот в плоскости —
    /// защемление; перпендикулярное и вдоль X — шарнирно-неподвижная; только перпендикулярное — подвижная; без
    /// перпендикулярного — опоры в этом виде нет. <paramref name="loadCaseIndex"/> вне списка — без нагрузок.
    /// </summary>
    public static WizardSketch Build(BeamWizardParams p, int loadCaseIndex, SketchView view)
    {
        var segments = BeamWizard.Segments(p);
        var s = new WizardSketch
        {
            UMin = segments.Count > 0 ? segments[0].Start : 0,
            UMax = segments.Count > 0 ? segments[^1].End : 0,
        };
        if (segments.Count == 0) return s;
        s.Items.Add(new SketchBeam(s.UMin, s.UMax));

        bool xz = view == SketchView.XZ;
        int across = xz ? BeamSupportPresets.Tz : BeamSupportPresets.Ty;
        int rot = xz ? BeamSupportPresets.Ry : BeamSupportPresets.Rz;
        var xs = BeamWizard.SupportXs(p);
        for (int i = 0; i < xs.Count; i++)
        {
            int m = BeamWizard.SupportMask(p, i);
            if ((m & across) == 0) continue;
            var glyph = (m & rot) != 0 ? SketchSupportGlyph.Fixed
                : (m & BeamSupportPresets.Tx) != 0 ? SketchSupportGlyph.Pinned : SketchSupportGlyph.Roller;
            s.Items.Add(new SketchSupport(xs[i], glyph));
        }

        foreach (var seg in segments) s.Items.Add(new SketchDimension(seg.Start, seg.End, 0, seg.Length));
        if (segments.Count > 1) s.Items.Add(new SketchDimension(s.UMin, s.UMax, 1, s.UMax - s.UMin));

        if (loadCaseIndex < 0 || loadCaseIndex >= p.LoadCases.Count) return s;
        double sign = xz ? 1 : -1; // «к оси сверху»: в XZ — вниз (как задано), в XY — против +Y
        foreach (var l in p.LoadCases[loadCaseIndex].Loads)
        {
            var targets = BeamWizard.Targets(segments, l.Span);
            if (l.Kind == BeamLoadKind.Distributed)
            {
                if ((l.Direction == BeamLoadDirection.Z) != xz || (!xz && !p.Spatial)) continue;
                double q1 = l.Q1, q2 = l.Q2 ?? l.Q1;
                if (q1 == 0 && q2 == 0) continue;
                foreach (var seg in targets)
                    s.Items.Add(new SketchDistributed(seg.Start + (l.From ?? 0), seg.Start + (l.To ?? seg.Length), sign * q1, sign * q2));
                continue;
            }
            if (targets.Count == 0) continue;
            double u = targets[0].Start + l.X;
            void Add(SketchPointKind k, double v)
            {
                if (v != 0) s.Items.Add(new SketchPoint(u, k, v));
            }
            if (xz)
            {
                Add(SketchPointKind.ForceV, l.Fz);
                Add(SketchPointKind.ForceU, l.Fx);
                Add(SketchPointKind.Moment, -l.My); // +My по правилу правой руки — по часовой на виде XZ (взгляд с −Y)
            }
            else
            {
                Add(SketchPointKind.ForceV, -l.Fy);
                Add(SketchPointKind.ForceU, l.Fx);
                Add(SketchPointKind.Moment, l.Mz); // вид XY — взгляд с +Z: +Mz против часовой
            }
            if (p.Spatial) Add(SketchPointKind.Torque, l.Mx);
        }
        return s;
    }
}
