namespace CScore;

/// <summary>Снимок НДС для печати без обращения к изменяемому сечению и повторного решения.</summary>
public sealed record ShellSectionTrace(
    string Tag, string Model, int Layers, double H, bool Tension, string Concrete, string Steel,
    double[] Target, double[] State, double[] Result, double[] ConcreteForces, double[] SteelForces,
    ShellSecantStiffness Secant, int Iterations, double Residual, bool Converged,
    ShellSectionTrace.Row[] Bars, double[] SigX, double[] SigY, double[] TauXY, ShellLayeredCheck.Limits? Limits)
{
    public sealed record Row(string Name, double Asx, double Asy, double Zsx, double Zsy);

    public static ShellSectionTrace Capture(PlateSection plate, Material? concrete, Material? steel,
        Diagramm cd, Diagramm rd, IReadOnlyList<Diagramm?>? diagrams, bool? tension,
        double[] target, ShellStrainSolverResult r, ShellSecantStiffness? secant = null,
        ShellLayeredCheck.Limits? limits = null)
    {
        var s = r.StrainState;
        var f = r.Forces;
        var points = r.Converged
            ? plate.SampleThroughThickness(s, cd, rd, diagrams, 41, tension)
            : new PlateThroughThickness();
        return new(plate.Tag, plate.PlateModel, limits?.Layers ?? plate.NLayers, plate.H,
            tension ?? plate.TensionConcrete, $"{concrete?.Tag} · {cd.Type}", $"{steel?.Tag} · {rd.Type}",
            target, s.ToArray(), f.ToArray(),
            [f.NxConcrete, f.NyConcrete, f.NxyConcrete, f.MxConcrete, f.MyConcrete, f.MxyConcrete],
            [f.NxRebar, f.NyRebar, 0, f.MxRebar, f.MyRebar, 0],
            secant ?? plate.ComputeSecant(s, cd, rd, diagrams, tensionOverride: tension),
            r.Iterations, r.Residual, r.Converged,
            plate.RebarLayers.Select(l => new Row(l.Name, l.Asx, l.Asy, l.Zsx, l.Zsy)).ToArray(),
            points.SigX, points.SigY, points.TauXY, limits);
    }
}