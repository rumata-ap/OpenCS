using CScore.Import.Cad;
using CScore.Sp63Punching.Plan;
using Xunit;
using static CScore.Tests.Sp63Punching.Plan.PunchingPlanFixture;

namespace CScore.Tests.Sp63Punching.Plan;

/// <summary>Поперечная арматура плана: колонна 400×400 в начале, стержни точками и линиями на слое «КР_Арматура» (мм).</summary>
public class PunchingPlanRebarTests
{
    const string R = "КР_Арматура";

    static CadSnapshotBuilder Column()
    {
        var b = Builder();
        Box(b, "КР_Колонны", -200, -200, 200, 200);
        return b;
    }

    static PunchingPlanJoint One(CadSnapshotBuilder b, out PunchingPlanResult r)
    {
        r = PunchingPlanAnalyzer.Analyze(b.Build(), Layers, Options());
        return Assert.Single(r.Joints);
    }

    /// <summary>Ряд стержней по квадратному контуру с отступом s от граней и шагом sw от углов.</summary>
    static void Ring(CadSnapshotBuilder b, double s, double sw)
    {
        double a = 200 + s;
        foreach (var (ox, oy, dx, dy) in new[] { (-a, -a, 1.0, 0.0), (a, -a, 0, 1), (a, a, -1, 0), (-a, a, 0, -1) })
            for (double t = 0; t < 2 * a - 1e-6; t += sw)
                b.AddCircle(R, ox + dx * t, oy + dy * t, 5);
    }

    [Fact]
    public void Равномерно_точками()
    {
        var b = Column();
        foreach (double s in new[] { 50.0, 110, 170 }) Ring(b, s, 60);
        var r = One(b, out _).Rebar!;
        Assert.Equal("uniform", r.Layout);
        Assert.Equal(0.05, r.FirstRow, 4);
        Assert.Equal(0.06, r.RowStep, 4);
        Assert.Equal(3, r.RowCount);
        Assert.Equal(0.06, r.Step, 3);
        Assert.False(r.FromLines);
        Assert.Null(r.Diameter);
    }

    static void Cross(CadSnapshotBuilder b, bool x = true, bool y = true)
    {
        foreach (double s in new[] { 50.0, 120, 190, 260 })
        foreach (double t in new[] { -100.0, 0, 100 })
        {
            if (x) { b.AddCircle(R, 200 + s, t, 5); b.AddCircle(R, -200 - s, t, 5); }
            if (y) { b.AddCircle(R, t, 200 + s, 5); b.AddCircle(R, t, -200 - s, 5); }
        }
    }

    [Fact]
    public void Крест_точками()
    {
        var b = Column();
        Cross(b);
        var r = One(b, out _).Rebar!;
        Assert.Equal("cross", r.Layout);
        Assert.Equal(3, r.CrossX!.Lines);
        Assert.Equal(0.1, r.CrossX.Step, 4);
        Assert.True(r.CrossX.Positive && r.CrossX.Negative);
        Assert.True(r.CrossY!.Positive && r.CrossY.Negative);
        Assert.Equal(0.05, r.FirstRow, 4);
        Assert.Equal(0.07, r.RowStep, 4);
        Assert.Equal(4, r.RowCount);
    }

    [Fact]
    public void Крест_только_вдоль_x()
    {
        var b = Column();
        Cross(b, y: false);
        var r = One(b, out _).Rebar!;
        Assert.Equal("cross", r.Layout);
        Assert.True(r.CrossX!.Positive);
        Assert.False(r.CrossY!.Positive || r.CrossY.Negative);
    }

    [Fact]
    public void Неравномерные_ряды_в_запас()
    {
        var b = Column();
        foreach (double s in new[] { 50.0, 110, 170, 260 }) Ring(b, s, 60);
        var j = One(b, out _);
        Assert.Equal(0.09, j.Rebar!.RowStep, 4);
        Assert.Equal(4, j.Rebar.RowCount);
        Assert.Contains(j.Warnings, w => w.Code == "plan_rebar_irregular");
    }

    [Fact]
    public void Марка_диаметра()
    {
        var b = Column();
        Ring(b, 50, 60);
        b.AddText(R, 400, 400, 100, "Ø10");
        Assert.Equal(0.010, One(b, out _).Rebar!.Diameter!.Value, 6);
    }

    [Fact]
    public void Ряды_линиями_и_марка_шага()
    {
        var b = Column();
        foreach (double s in new[] { 50.0, 110, 170 }) Box(b, R, -200 - s, -200 - s, 200 + s, 200 + s);
        b.AddText(R, 500, 500, 100, "%%c12 шаг 80");
        var r = One(b, out _).Rebar!;
        Assert.Equal("uniform", r.Layout);
        Assert.True(r.FromLines);
        Assert.Equal(3, r.RowCount);
        Assert.Equal(0.06, r.RowStep, 4);
        Assert.Equal(0.08, r.Step, 6);
        Assert.Equal(0.012, r.Diameter!.Value, 6);
    }

    [Fact]
    public void Ряды_линиями_без_марки_шаг_по_умолчанию()
    {
        var b = Column();
        foreach (double s in new[] { 50.0, 110, 170 }) Box(b, R, -200 - s, -200 - s, 200 + s, 200 + s);
        Assert.Equal(0.06, One(b, out _).Rebar!.Step, 6);
    }

    [Fact]
    public void Радиальные_линии_креста()
    {
        var b = Column();
        foreach (double t in new[] { -100.0, 0, 100 })
        {
            b.AddLine(R, 250, t, 670, t);
            b.AddLine(R, -250, t, -670, t);
            b.AddLine(R, t, 250, t, 670);
            b.AddLine(R, t, -250, t, -670);
        }
        var r = One(b, out _).Rebar!;
        Assert.Equal("cross", r.Layout);
        Assert.True(r.FromLines);
        Assert.Equal(3, r.CrossX!.Lines);
        Assert.Equal(0.1, r.CrossX.Step, 4);
        Assert.Equal(0.05, r.FirstRow, 4);
        Assert.Equal(0.06, r.RowStep, 4);
        Assert.Equal(8, r.RowCount);                          // ⌊0,42 / 0,06⌋ + 1
    }

    [Fact]
    public void Стержень_внутри_и_далеко()
    {
        var b = Column();
        Ring(b, 50, 60);
        b.AddCircle(R, 0, 0, 5);
        b.AddCircle(R, 3000, 0, 5);
        var j = One(b, out var r);
        Assert.Contains(j.Warnings, w => w.Code == "plan_rebar_inside");
        Assert.Contains(r.Warnings, w => w.Code == "plan_rebar_orphan");
        Assert.Equal(1, j.Rebar!.RowCount);
    }

    [Fact]
    public void Одна_линия_в_луче_не_крест()
    {
        var b = Column();
        foreach (double s in new[] { 50.0, 120 }) { b.AddCircle(R, 200 + s, 0, 5); b.AddCircle(R, -200 - s, 0, 5); }
        var j = One(b, out _);
        Assert.Null(j.Rebar);
        Assert.Contains(j.Warnings, w => w.Code == "plan_rebar_single_line");
    }

    [Fact]
    public void Арматура_у_двух_колонн_делится_по_близости()
    {
        var b = Builder();
        Box(b, "КР_Колонны", -200, -200, 200, 200);
        Box(b, "КР_Колонны", 5800, -200, 6200, 200);
        Ring(b, 50, 60);
        var r = PunchingPlanAnalyzer.Analyze(b.Build(), Layers, Options());
        Assert.NotNull(At(r, 0, 0).Rebar);
        Assert.Null(At(r, 6, 0).Rebar);
    }
}
