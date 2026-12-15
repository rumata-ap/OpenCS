using CScore.ParametricRc;
using CScore.Design;
using Xunit;

namespace CScore.Tests.Design;

/// <summary>Сравнение с полным перебором и проверка границ поиска.</summary>
public class RebarDesignSearchTests
{
    [Fact]
    public void ExactMatchesCartesianProduct()
    {
        var model = TestModels.UniaxialRectangle();
        var o = TestModels.Options() with { Exact = true, DiametersMm = [12,16], MaxCount = 3 };
        LoadItem[] loads = [new() { N = -500, Mx = -100 }, new() { N = -200, Mx = 35 }];
        var solver = new RebarDesignSolver();
        var choices = from n in new[] {2,3} from dia in o.DiametersMm select new RebarDesignZoneChoice(n,dia);
        var expected = (from b in choices from t in choices
            let e = solver.Evaluate(model,o,new(new Dictionary<RebarDesignZoneKind,RebarDesignZoneChoice>
            {
                [RebarDesignZoneKind.EdgeBottom] = b, [RebarDesignZoneKind.EdgeTop] = t
            }),loads)
            where e.Passed orderby e.TotalAreaM2 select e.TotalAreaM2).Take(5).ToArray();
        var result = solver.Solve(model,o,loads);
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Length,result.Alternatives.Count);
        for (int i=0; i<expected.Length; i++)
            Assert.Equal(expected[i], result.Alternatives[i].TotalAreaM2, 10);
    }

    [Fact]
    public void BudgetIsNotInfeasibility()
    {
        var o = TestModels.Options() with { Budget = 1 };
        var r = new RebarDesignSolver().Solve(TestModels.UniaxialRectangle(),o,[new() { N = -100 }]);
        Assert.True(r.BudgetExhausted);
        Assert.False(r.Optimal);
        Assert.Equal(1,r.VariantsChecked);
    }

    [Fact]
    public void ThreeRowsRespectClearCoverAndGaps()
    {
        var o = TestModels.Options() with { Exact = true, MaxRows = 3, DiametersMm = [16],
            MaxCount = 2, SurfaceCoverMm = 25, StirrupMm = 8, VerticalSpacingMm = 40,
            Symmetry = RebarDesignSymmetry.Mx, MinPercentOverride = 1.5 };
        var r = new RebarDesignSolver().Solve(TestModels.UniaxialRectangle(),o,[new() { N = -100 }]);
        Assert.True(r.Optimal);
        Assert.Equal(6,r.Zones.Count);
        var bottom = r.Zones.Where(z => z.Kind == RebarDesignZoneKind.EdgeBottom).ToArray();
        Assert.Equal(-.209,bottom[0].Positions[0].Y,10);
        Assert.Equal(-.153,bottom[1].Positions[0].Y,10);
        Assert.True(bottom[2].Positions[0].Y >= -.08700001);
    }

    [Theory]
    [InlineData(ParametricRcShape.Tee,false)]
    [InlineData(ParametricRcShape.Tee,true)]
    [InlineData(ParametricRcShape.IBeam,false)]
    [InlineData(ParametricRcShape.Circle,false)]
    [InlineData(ParametricRcShape.Annulus,false)]
    public void ShapesUseActualOutline(ParametricRcShape shape,bool inverted)
    {
        bool polar = shape is ParametricRcShape.Circle or ParametricRcShape.Annulus;
        var definition = new ParametricRcSectionDefinition(shape,.5,polar ? .5 : .8,.2,.15,
            shape == ParametricRcShape.Annulus ? .25 : 0,"test",null,null,
            polar ? new(8,.016,.2) : null)
        {
            ConcreteMaterialId = 1, LongitudinalMaterialId = 2, FlangeBelow = inverted,
            ExtraBars = polar ? [] : [new(0,0,.0002,.016)]
        };
        var generated = ParametricRcSectionGenerator.Generate(definition);
        Assert.Empty(generated.Diagnostics);
        var section = generated.Section;
        foreach (var a in section.Areas)
            a.Material = a.MaterialId == 1 ? TestMaterials.Concrete("B25") : TestMaterials.Rebar("A500");
        section.ResolveAndBuildDiagramms(.85,null);
        var o = TestModels.Options() with { SurfaceCoverMm = 30, DiametersMm = [16],
            MinCount = polar ? 8 : 3, MaxCount = polar ? 8 : 3, Exact = true };
        Assert.True(RebarDesignLayoutFactory.TryCreate(section,definition,o,true,out var model,out var reason),reason);
        var result = new RebarDesignSolver().Solve(model!,o,[new() { N = -100, Mx = 2, My = -1 }]);
        Assert.True(result.Optimal,result.Reason);
        if (polar)
        {
            var ring = Assert.Single(result.Zones);
            Assert.Equal(8,ring.Count);
            Assert.All(ring.Positions,p => Assert.Equal(.212,Math.Sqrt(p.X*p.X+p.Y*p.Y),10));
        }
        else
        {
            foreach (var z in result.Zones)
            {
                bool flange = shape == ParametricRcShape.IBeam || (z.Kind == RebarDesignZoneKind.EdgeBottom) == inverted;
                Assert.Equal(flange ? .212 : .062,z.Positions.Max(p => p.X),10);
            }
        }
    }

    [Fact]
    public void ParallelMatchesSerialWithRepeatedAndReversingLoads()
    {
        var model = TestModels.UniaxialRectangle();
        var loads = Enumerable.Range(0,100).Select(i => new LoadItem
            { Label = i.ToString(), N = i%2 == 0 ? 20 : -100, Mx = i%17-8 }).ToArray();
        var o = TestModels.Options() with { MaxCount = 2, DiametersMm = [20], Exact = true };
        var solver = new RebarDesignSolver();
        var serial = solver.Solve(model,o,loads);
        var parallel = solver.Solve(model,o with { ParallelLoads = true },loads);
        Assert.Equal(RebarDesignStatus.Ok,serial.Status);
        Assert.Equal(100,parallel.Combinations.Count);
        Assert.Equal(serial.Combinations,parallel.Combinations);
        Assert.Equal(serial.WorstCombinationIndex,parallel.WorstCombinationIndex);
    }

    [Fact]
    public void NonconvergenceDoesNotProveFailure()
    {
        var o = TestModels.Options() with { SolverMaxIter = 1, Exact = true, DiametersMm = [12], MaxCount = 2 };
        var r = new RebarDesignSolver().Solve(TestModels.UniaxialRectangle(),o,[new() { N = -500, Mx = -400 }]);
        Assert.Equal(1,r.Unresolved);
        Assert.False(r.Optimal);
        Assert.False(r.BudgetExhausted);
    }

    [Fact]
    public void CancellationPropagatesDuringSearch()
    {
        using var cts = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => new RebarDesignSolver().Solve(
            TestModels.UniaxialRectangle(),TestModels.Options(),[new() { N = -100 }],cts.Token,(_,_) => cts.Cancel()));
    }

    [Theory]
    [InlineData("area")]
    [InlineData("count")]
    [InlineData("practical")]
    [InlineData("diameters")]
    [InlineData("combined")]
    public void AsymmetricContourMatchesAllThirtyTwoAssignments(string objective)
    {
        var o = TestModels.Options() with { Exact = true, MinCount = 1, MaxCount = 1,
            Objective = objective, DiametersMm = [12,16], TopK = 5 };
        var model = TestModels.BiaxialRectangle();
        var solver = new RebarDesignSolver();
        LoadItem[] loads = [new() { N = -250, Mx = 25, My = 15 }, new() { N = -150, Mx = -20, My = -10 }];
        var exhaustive = new List<CandidateEvaluation>();
        for (int mask = 0; mask < 32; mask++)
        {
            var assignment = Enum.GetValues<RebarDesignZoneKind>().ToDictionary(k => k,
                k => new RebarDesignZoneChoice(1,(mask & (1 << (int)k)) == 0 ? 12 : 16));
            var e = solver.Evaluate(model,o,new(assignment),loads);
            if (e.Passed) exhaustive.Add(e);
        }
        int Score(CandidateEvaluation e)
        {
            int area = e.Zones.Sum(z => z.Positions.Count*z.DiameterMm*z.DiameterMm);
            int types = e.Zones.Select(z => z.DiameterMm).Distinct().Count();
            return objective switch
            {
                "count" => 8,
                "practical" or "diameters" => types,
                "combined" => area + 400 + 200*types,
                _ => area
            };
        }
        var sorted = exhaustive.OrderBy(Score).ThenBy(e => e.TotalAreaM2).Take(5).ToArray();
        var result = solver.Solve(model,o,loads);
        Assert.True(result.Optimal);
        Assert.Equal(5,result.Alternatives.Count);
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(Score(sorted[i]),Score(result.Alternatives[i]));
            Assert.Equal(sorted[i].TotalAreaM2,result.Alternatives[i].TotalAreaM2,10);
        }
    }
}
