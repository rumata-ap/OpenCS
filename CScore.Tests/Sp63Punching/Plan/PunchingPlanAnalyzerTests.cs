using CScore.Sp63Punching;
using CScore.Sp63Punching.Plan;
using Xunit;
using static CScore.Tests.Sp63Punching.Plan.PunchingPlanFixture;

namespace CScore.Tests.Sp63Punching.Plan;

/// <summary>Разбор тестового плана перекрытия: колонны, капитель, края, отверстия (ожидаемые узлы — `…-plan-expected.md`).</summary>
public class PunchingPlanAnalyzerTests
{
    static PunchingPlanResult Run(double h = 0.2) => PunchingPlanAnalyzer.Analyze(TestPlan(), Layers, Options(h));

    [Fact]
    public void Угловые_и_крайние_колонны()
    {
        var r = Run();
        var a1 = At(r, 0, 0);
        Assert.Equal(PunchingPlanJointKind.Column, a1.Kind);
        Assert.Equal(0.4, Assert.IsType<PunchingLoadArea.Rectangle>(a1.Area).Bx, 6);
        Assert.Equal(0.300, PunchingPlanEdgeView.On(a1, "-x").C, 3);
        Assert.Equal(0.300, PunchingPlanEdgeView.On(a1, "-y").C, 3);
        Assert.Equal(0, PunchingPlanEdgeView.On(a1, "-y").AngleDeg, 6);

        var b1 = At(r, 0, 6);
        Assert.Single(PunchingPlanEdgeView.Of(b1));
        var hole = Assert.Single(b1.Holes);
        Assert.Equal(0.9, hole.Center.X, 3);
        Assert.Equal(0, hole.Center.Y, 3);
        Assert.Null(hole.D);

        Assert.Single(PunchingPlanEdgeView.Of(At(r, 0, 12)));        // край +y на 2,000 > 6·0,16
        Assert.Equal(0.300, PunchingPlanEdgeView.On(At(r, 12, 0), "-y").C, 3);
        Assert.Empty(At(r, 18, 6).Edges);                             // косой край ≈ 1,92 > 0,96
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Капитель_круг_пилон_отверстие_поворот()
    {
        var r = Run();
        var b2 = At(r, 6, 6);
        Assert.NotNull(b2.Capital);
        Assert.Equal(1.2, Assert.IsType<PunchingLoadArea.Rectangle>(b2.Capital!.Area).Bx, 6);
        Assert.Equal(0, b2.Capital.Offset.X, 6);
        Assert.Empty(b2.Edges);

        Assert.Equal(0.5, Assert.IsType<PunchingLoadArea.Circle>(At(r, 6, 12).Area).D, 4);
        Assert.Equal(1.4, Assert.IsType<PunchingLoadArea.Rectangle>(At(r, 12, 6).Area).By, 6);

        var round = Assert.Single(At(r, 12, 12).Holes);
        Assert.Equal(0.4, round.D!.Value, 4);
        Assert.Equal(0.8, round.Center.Y, 3);

        var v4 = At(r, 18, 12);
        Assert.Equal(30, v4.RotationDeg, 3);
        var rect = Assert.IsType<PunchingLoadArea.Rectangle>(v4.Area);
        Assert.Equal(0.4, rect.Bx, 6);
        Assert.Equal(0.6, rect.By, 6);
    }

    [Fact]
    public void Пороговые_края_при_толстой_плите()
    {
        var r = Run(0.4);
        Assert.Equal(2.000, PunchingPlanEdgeView.On(At(r, 0, 12), "+y").C, 3);
        var e = PunchingPlanEdgeView.On(At(r, 18, 6), "+x");
        Assert.Equal(1.92, e.C, 2);
        Assert.Equal(15, Math.Abs(e.AngleDeg), 1);
    }

    [Fact]
    public void Фрагмент_без_плиты_даёт_узел_без_краёв()
    {
        var b = Builder();
        Box(b, "КР_Колонны", -200, -200, 200, 200);
        var r = PunchingPlanAnalyzer.Analyze(b.Snapshot, Layers, Options());
        var j = Assert.Single(r.Joints);
        Assert.Empty(j.Edges);
        Assert.Empty(j.Warnings);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Колонна_вне_плиты_и_капитель_без_колонны()
    {
        var b = Builder();
        Box(b, "КР_Плита", 0, 0, 3000, 3000);
        Box(b, "КР_Колонны", 4800, -200, 5200, 200);
        Box(b, "КР_Капители", 900, 900, 1100, 1100);
        var r = PunchingPlanAnalyzer.Analyze(b.Snapshot, Layers, Options());
        var j = Assert.Single(r.Joints);
        Assert.Contains(j.Warnings, w => w.Code == "plan_outside_slab");
        Assert.Contains(r.Warnings, w => w.Code == "plan_capital_orphan");
    }

    [Fact]
    public void Перекрывающиеся_колонны_пропускаются()
    {
        var b = Builder();
        Box(b, "КР_Колонны", -200, -200, 200, 200);
        Box(b, "КР_Колонны", 100, -200, 500, 200);
        var r = PunchingPlanAnalyzer.Analyze(b.Snapshot, Layers, Options());
        Assert.Empty(r.Joints);
        Assert.Contains(r.Warnings, w => w.Code == "plan_columns_overlap");
    }
}
