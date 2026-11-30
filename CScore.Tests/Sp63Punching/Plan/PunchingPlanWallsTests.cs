using CScore.Sp63Punching;
using CScore.Sp63Punching.Plan;
using Xunit;
using static CScore.Tests.Sp63Punching.Plan.PunchingPlanFixture;

namespace CScore.Tests.Sp63Punching.Plan;

/// <summary>Стены плана: торцы и углы 90° (оси узла по п. 6.3.8 СП 430), Т-примыкания и непрямые углы — предупреждения.</summary>
public class PunchingPlanWallsTests
{
    [Fact]
    public void Торец_и_угол_стен_тестового_плана()
    {
        var r = PunchingPlanAnalyzer.Analyze(TestPlan(), Layers, Options());
        var end = At(r, 6, 0);
        Assert.Equal(PunchingPlanJointKind.WallEnd, end.Kind);
        Assert.Equal(0, end.RotationDeg, 3);
        Assert.Equal(0.2, end.Wall!.A1, 6);
        Assert.Equal(0.400, PunchingPlanEdgeView.On(end, "-y").C, 3);

        var corner = At(r, 18.1, -0.1);
        Assert.Equal(PunchingPlanJointKind.WallCorner, corner.Kind);
        Assert.Equal(90, corner.RotationDeg, 3);
        Assert.Equal(0.2, corner.Wall!.A1, 6);
        Assert.Equal(0.2, corner.Wall.A2!.Value, 6);
        var edges = PunchingPlanEdgeView.Of(corner);
        Assert.Equal(2, edges.Count);
        Assert.Equal(0.400, edges.Single(x => x.Side == "-x").C, 3);   // −y сетки = −x узла
        var skew = edges.Single(x => x.Side == "-y");                   // +x сетки = −y узла
        Assert.Equal(0.49, skew.C, 2);
        Assert.Equal(15, Math.Abs(skew.AngleDeg), 1);

        // 10 колонн + 4 свободных торца (2/А при x = 6 и x = 3, концы Г-стены x = 15 и y = 3) + угол 4/А.
        Assert.Equal(15, r.Joints.Count);
        var far = At(r, 3, 0);
        Assert.Equal(PunchingPlanJointKind.WallEnd, far.Kind);
        Assert.Equal(180, Math.Abs(far.RotationDeg), 3);
        Assert.Equal(PunchingPlanJointKind.WallEnd, At(r, 15, 0).Kind);
        Assert.Equal(90, At(r, 18, 3).RotationDeg, 3);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Два_прямоугольника_внахлёст_дают_тот_же_угол()
    {
        var b = Builder();
        Box(b, "КР_Стены", 15000, -100, 18100, 100);
        Box(b, "КР_Стены", 17900, -100, 18100, 3000);
        var r = PunchingPlanAnalyzer.Analyze(b.Snapshot, Layers, Options());
        var c = At(r, 18.1, -0.1);
        Assert.Equal(PunchingPlanJointKind.WallCorner, c.Kind);
        Assert.Equal(90, c.RotationDeg, 3);
        Assert.Equal(3, r.Joints.Count);
    }

    [Fact]
    public void Стык_встык_тоже_угол()
    {
        var b = Builder();
        Box(b, "КР_Стены", 0, 0, 3000, 200);
        Box(b, "КР_Стены", 0, 200, 200, 3000);
        var r = PunchingPlanAnalyzer.Analyze(b.Snapshot, Layers, Options());
        var c = At(r, 0, 0);
        Assert.Equal(PunchingPlanJointKind.WallCorner, c.Kind);
        Assert.Equal(0, c.RotationDeg, 3);
    }

    [Fact]
    public void Г_контур_с_углом_в_начале()
    {
        var b = Builder();
        b.AddPolyline("КР_Стены", [new(0, 0), new(3000, 0), new(3000, 200), new(200, 200), new(200, 3000), new(0, 3000)], closed: true);
        var r = PunchingPlanAnalyzer.Analyze(b.Snapshot, Layers, Options());
        var c = At(r, 0, 0);
        Assert.Equal(PunchingPlanJointKind.WallCorner, c.Kind);
        Assert.Equal(0, c.RotationDeg, 3);
        Assert.Equal(0.2, c.Wall!.A1, 6);
        Assert.Equal(0.2, c.Wall.A2!.Value, 6);
    }

    [Fact]
    public void Т_примыкание_и_непрямой_угол_предупреждают()
    {
        var b = Builder();
        Box(b, "КР_Стены", 0, -100, 3000, 100);
        Box(b, "КР_Стены", 1400, 100, 1600, 2000);
        var r = PunchingPlanAnalyzer.Analyze(b.Snapshot, Layers, Options());
        Assert.Contains(r.Warnings, w => w.Code == "plan_wall_tee");
        Assert.Equal(3, r.Joints.Count);                         // торцы x = 0, x = 3 и верхний конец примыкающей стены
        Assert.DoesNotContain(r.Joints, j => Math.Abs(j.Origin.X - 1.5) < 0.01 && Math.Abs(j.Origin.Y - 0.1) < 0.01);

        var s = Builder();
        Box(s, "КР_Стены", 0, -100, 3000, 100);
        Rect(s, "КР_Стены", 3000 + 1000 * 0.5, 1000 * Math.Sqrt(3) / 2, 2000, 200, 60);
        var r2 = PunchingPlanAnalyzer.Analyze(s.Snapshot, Layers, Options());
        Assert.Contains(r2.Warnings, w => w.Code == "plan_wall_angle");
    }

    [Fact]
    public void Вытянутая_колонна_разбирается_как_стена()
    {
        var b = Builder();
        Box(b, "КР_Колонны", 0, -100, 1000, 100);                 // 1000×200: вытянутость 5 > 4
        var r = PunchingPlanAnalyzer.Analyze(b.Snapshot, Layers, Options());
        Assert.Equal(2, r.Joints.Count);
        Assert.All(r.Joints, j => Assert.Equal(PunchingPlanJointKind.WallEnd, j.Kind));
    }
}
