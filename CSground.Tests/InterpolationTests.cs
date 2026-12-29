using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;
using Xunit;

namespace CSground.Tests;

public class InterpolationTests
{
    [Fact]
    public void ContactSamples_RespectHolesAndCrossingEdges()
    {
        var plate = new CSgeometry.Polygon2d([new(0,0),new(4,0),new(4,4),new(0,4)],
            [[new(2,2),new(3,2),new(3,3),new(2,3)]], true);
        var lower = new CSgeometry.Polygon2d([new(0,0),new(4,0),new(4,4)]);
        var upper = new CSgeometry.Polygon2d([new(0,2),new(4,-2),new(4,4),new(0,4)]);
        var points = DesignGeology.InteriorSamples(plate, [lower,upper]).ToArray();
        Assert.All(points, p => Assert.True(plate.ContainsInterior(p)));
        Assert.Contains(points, p => !lower.Covers(p) && !upper.Covers(p));
        Assert.Contains(points, p => lower.ContainsInterior(p) && upper.ContainsInterior(p));
    }

    [Fact]
    public void Contact_PartialFillLeavesNarrowGapBelowPreparation()
    {
        var f = new GroundFoundation { Id=1, B=2, L=2, X=0, Y=0, Fl=9.1 };
        GroundWork[] works = [
            new(GroundWorkKind.Preparation, FoundationId:1, Thickness:.1, Grade:"B7.5"),
            new(GroundWorkKind.Excavation, FoundationId:1, Bottom:8.6),
            new(GroundWorkKind.Fill, MaterialId:1, Top:9,
                Outline:[new(-1,-1),new(.11,-1),new(.11,1),new(-1,1)]),
            new(GroundWorkKind.Fill, MaterialId:1, Top:9,
                Outline:[new(.13,-1),new(1,-1),new(1,1),new(.13,1)])];
        var model = new DesignGeology(new(Guid.NewGuid(),"A",works), [new() { Id=1 }], [], new Dictionary<int,List<GroundPlanningVertex>>(), [f], new(null,null));
        var (plate, level) = model.Contact(f);
        Assert.Equal(9, level, 8);
        var issue = Assert.Single(model.CheckContact(plate, level, (x,y) =>
        {
            var source = Original(x);
            source.Y = y;
            return source;
        }));
        Assert.Equal("GeoGap", issue.Key);
        Assert.Equal(.12, issue.Point.X, 8);
        Assert.Equal(.4, issue.Gap!.Value, 8);
    }

    [Fact]
    public void WorkGroup_OverridesSurviveJsonAndResetIndependently()
    {
        var group = new WorkGroup(Guid.NewGuid(), "A", new(GroundWorkKind.Preparation,
            Grade:"B7.5", Thickness:.1, Margin:.2));
        var member = group.For(1) with { Thickness=.15 };
        member = System.Text.Json.JsonSerializer.Deserialize<GroundWork>(
            System.Text.Json.JsonSerializer.Serialize(member))!;
        var changed = group with { Defaults = group.Defaults with { Thickness=.12, Margin=.4 } };
        var updated = changed.For(1, member);
        Assert.Equal(.15, updated.Thickness);
        Assert.Equal(.4, updated.Margin);
        Assert.Equal(.12, changed.For(1).Thickness);
        Assert.Equal(1, updated.FoundationId);
    }

    [Fact]
    public void WorkGroup_ContactTracksPreparationAndMergesCompatibleReplacementOnly()
    {
        var a = new GroundFoundation { Id=1, B=2, L=2, X=0, Y=0, Fl=9.1 };
        var b = new GroundFoundation { Id=2, B=2, L=2, X=2.5, Y=0, Fl=9 };
        var pad = new GroundWork(GroundWorkKind.Preparation, FoundationId:1, Thickness:.1, Grade:"B7.5", Margin:.2);
        var group = new WorkGroup(Guid.NewGuid(), "A", new(GroundWorkKind.Replace,
            Bottom:8, MaterialId:1, Margin:.5) { ToContact=true });
        DesignGeology Build(GroundWork other) => new(new(Guid.NewGuid(),"A",[group.For(1),other,pad]),
            [new() { Id=1 }], [], new Dictionary<int,List<GroundPlanningVertex>>(), [a,b], new(null,null));
        var model = Build(group.For(2));
        Assert.Equal(9,model.Evaluate(Original(1.25)).Final.ZTop,8);
        Assert.Equal(1.2,model.WorkPlate(a).Bounds.MaxX,8);
        var narrow = new DesignGeology(new(Guid.NewGuid(),"A",[group.For(1) with { Margin=.1 },pad]),
            [new() { Id=1 }], [], new Dictionary<int,List<GroundPlanningVertex>>(), [a], new(null,null));
        Assert.Contains(narrow.CheckWorks(a,(x,y) => { var s=Original(x); s.Y=y; return s; }),
            issue => issue.Key=="GeoUncovered" && issue.Point.X > 1.1);
        Assert.Throws<CSground.Calculations.Sp22.GroundInputException>(() => Build(group.For(2) with { Bottom=7 }).Evaluate(Original(1.25)));
        a.Fl=9.4;
        Assert.Equal(9.3,Build(group.For(2)).Evaluate(Original()).Final.ZTop,8);
    }

    static VirtualBorehole Sample(double x, double y)
    {
        var b = Original(x);
        b.Y = y;
        return b;
    }

    [Fact]
    public void Residuals_ZeroReplacementRepeatedLayersClippedAndMissingDepth()
    {
        var f = new GroundFoundation { Id=1, B=2,L=2,Fl=9.5 };
        var model = Design(new GroundWork(GroundWorkKind.ReplaceToLayer, Outline:Boundary,
            Top:9.5, TargetId:1, MaterialId:3));
        var scan = model.Residuals(f, Sample, 1, .1, 2, .5);
        Assert.Equal(4, scan.ZeroArea, 8);
        Assert.Equal(4, scan.FoundArea, 8);
        Assert.Equal(.5, scan.Maximum, 8);
        Assert.Equal(new[] {(9.4,9d),(8d,7.5)}, scan.Points.First().Layers.Select(l => (l.Top,l.Bottom)));
        var partial = model.Residuals(f, Sample, 1, 0, 10, .5);
        Assert.Equal(4,partial.UnknownArea,8);
        Assert.Equal(2,partial.Maximum,8);
    }

    [Fact]
    public void Residuals_PadProjectionAndIndependentRefinement()
    {
        var f = new GroundFoundation { Id=1,B=2,L=2,Fl=9.1 };
        var model = new DesignGeology(new(Guid.NewGuid(),"A",[
            new(GroundWorkKind.Preparation, FoundationId:1, Thickness:.1, Grade:"B", Margin:.5)]),
            [],[],new Dictionary<int,List<GroundPlanningVertex>>(),[f],new(null,null));
        VirtualBorehole Lens(double x,double y)
        {
            var b=Sample(x,y);
            if (x < -1) b.Layers.Clear();
            else if (x is > 1 and < 1.4) b.Layers.Clear();
            return b;
        }
        var coarse=model.Residuals(f,Lens,2,0,.5,1);
        var fine=model.Residuals(f,Lens,2,0,.5,.5);
        Assert.Equal(9,coarse.FoundArea,8);
        Assert.Equal(3,fine.UnknownArea,8);
        Assert.Equal(6,fine.FoundArea,8);
        Assert.Equal(0,model.Residuals(f,Sample,1,0,.5,1).FoundArea);
    }


    [Fact]
    public void SurveySection_RotatedPointIsExplicitStation()
    {
        var f = new GroundFoundation { Id=1,B=2,L=4,Fl=9,AlfaDeg=90 };
        var line = Design(new GroundWork(GroundWorkKind.Excavation,Outline:Boundary,Bottom:9))
            .SurveyLine(f,new(.3,.4),false);
        Assert.Equal(new Point2d(.3,.4),line[1]);
        Assert.Equal(.3,line[0].X,8);
        Assert.True(line[0].Y < 0 && line[2].Y > 1);
    }

    [Theory]
    [InlineData(1.5,3,7,0,2.8)]
    [InlineData(1.5,2,7,1,2.4)]
    [InlineData(2,2,8,0,3.2)]
    public void WorkVolumes_UnionConflictsAndTouch(double x,int material,double area,double conflict,double volume)
    {
        var a = new GroundFoundation { Id=1,B=2,L=2,Fl=10 };
        var b = new GroundFoundation { Id=2,B=2,L=2,Fl=10,X=x };
        var group = new WorkGroup(Guid.NewGuid(),"A",new(GroundWorkKind.Replace,Top:10,Bottom:9.6,MaterialId:3));
        var model = new DesignGeology(new(Guid.NewGuid(),"A",[group.For(1),group.For(2) with { MaterialId=material }]),
            [new() { Id=3 },new() { Id=2 }],[],new Dictionary<int,List<GroundPlanningVertex>>(),[a,b],new(null,null));
        var result = model.WorkVolumes(Sample,.35);
        Assert.Equal(area,result.Area,8);
        Assert.Equal(conflict,result.Errors.Sum(e => e.Area),8);
        Assert.Equal(volume,result.Rows.Where(r => r.Kind==GroundWorkKind.Replace).Sum(r => r.Volume),8);
        Assert.Equal(volume,result.Rows.Where(r => r.Kind==GroundWorkKind.Excavation).Sum(r => r.Volume),8);
        if (conflict == 0 && x < 2)
            Assert.Contains(result.Rows,r => r.Owners=="1, 2" && Math.Abs(r.Volume-.4)<1e-8);
    }

    [Fact]
    public void WorkVolumes_OrderedFillMissingAndConcrete()
    {
        var f = new GroundFoundation { Id=1,B=2,L=2,Fl=10 };
        var model = new DesignGeology(new(Guid.NewGuid(),"A",[
            new(GroundWorkKind.Excavation,Outline:Boundary,Bottom:8),
            new(GroundWorkKind.Fill,Outline:Boundary,MaterialId:2,Top:9),
            new(GroundWorkKind.Fill,Outline:Boundary,MaterialId:3,Top:9.9),
            new(GroundWorkKind.Preparation, FoundationId:1, Thickness:.1, Grade:"B")]),
            [new() { Id=3 },new() { Id=2 }],[],new Dictionary<int,List<GroundPlanningVertex>>(),[f],new(null,null));
        var result = model.WorkVolumes((x,y) => x<0 ? new() : Sample(x,y),.5);
        Assert.Equal(2,result.Errors.Sum(e => e.Area),8);
        Assert.Equal(new double[] {.2,1.8,2,4},result.Rows.Select(r=>Math.Round(r.Volume,6)).Order());
    }


    [Fact]
    public void Residuals_ThinLensAppearsOnlyAfterS3Refinement()
    {
        var f = new GroundFoundation { Id=1,B=2,L=2,Fl=10 };
        var model = Design(new GroundWork(GroundWorkKind.Excavation,Outline:Boundary,Bottom:10));
        InterpolationLayer Layer(int id,double a,double b) => new()
            { IgeId=id,Name="A",Color="",DepthFrom=a,DepthTo=b };
        InterpolationBorehole[] bores = [new() { BoreId=1,Name="A",X=3,Y=0,ZTop=10,
            Layers=[Layer(1,0,.32),Layer(2,.32,.38),Layer(1,.38,3)] }];
        var settings = new InterpolationSettings(GroundInterpStrategy.S3,S3Dz:.1);
        var original = model.Residuals(f,settings.Prepare(bores),2,0,1,.5);
        var horizontal = model.Residuals(f,settings.Prepare(bores),2,0,1,.25);
        var vertical = model.Residuals(f,(settings with { S3Dz=.05 }).Prepare(bores),2,0,1,.5);
        Assert.Equal(0, original.Maximum);
        Assert.False(original.Changed(horizontal));
        Assert.True(original.Changed(vertical));
        Assert.Equal(4,vertical.FoundArea,8);
    }


    [Fact]
    public void Survey_MissingNaturalSurfaceDoesNotUseBoreElevationAsSurvey()
    {
        var f = new GroundFoundation { Id=1,B=2,L=2,Fl=9 };
        var terrain = new SiteTerrain(FanTriangulator.Triangulate(
            [new(0,-1),new(1,-1),new(1,1),new(0,1)], [10,10,10,10]),null);
        var settings = new InterpolationSettings(Terrain:terrain);
        var source = settings.Prepare([new() { BoreId=1,Name="A",X=3,Y=0,ZTop=10,
            Layers=[new() { IgeId=1,Name="A",Color="",DepthFrom=0,DepthTo=10 }] }]);
        var model = Design(new GroundWork(GroundWorkKind.Excavation,Outline:Boundary,Bottom:9));
        Assert.Equal(2,model.Residuals(f,source,1,0,1,.25).UnknownArea,8);
        var result = model.WorkVolumes(source,.25);
        Assert.Equal(2,result.Errors.Sum(e=>e.Area),8);
        Assert.Equal(2,Assert.Single(result.Rows).Volume,8);
    }

    [Fact]
    public void WorkVolumes_SlopedExcavationIncludesFacesOutsideFloor()
    {
        var mesh = FanTriangulator.Triangulate([new(-4,-4),new(4,-4),new(4,4),new(-4,4)],[10,10,10,10]);
        var model = new DesignGeology(new(Guid.NewGuid(),"A",[new(GroundWorkKind.Excavation,PitId:1)]),
            [],[new(1,1,"A",false,7,0,1,1)],new Dictionary<int,List<GroundPlanningVertex>>
            { [1]=Boundary.Select(p=>new GroundPlanningVertex { StructureId=1,X=p.X,Y=p.Y,Z=10 }).ToList() },
            [],new(mesh,null));
        var result = model.WorkVolumes(Sample,.5);
        Assert.Empty(result.Errors);
        Assert.Equal(64,result.Area,7);
        Assert.Equal(84,Assert.Single(result.Rows).Volume,7);
    }

    [Fact]
    public void Residuals_TargetMissingIsNotZeroReplacement()
    {
        var model = Design(new GroundWork(GroundWorkKind.ReplaceToLayer, Outline:Boundary,
            Top:9.5, TargetId:3, MaterialId:2));
        var result = model.Residuals(new() { Id=1,B=2,L=2,Fl=9.5 },Sample,1,0,2,.25);
        Assert.Equal(0,result.ZeroArea);
        Assert.Equal(4,result.UnknownArea,8);
        Assert.All(result.Points,p => Assert.Equal("GeoTarget",p.Error));
    }


    static readonly Point2d[] Boundary = [new(-1,-1),new(1,-1),new(1,1),new(-1,1)];

    static DesignGeology Design(params GroundWork[] operations) =>
        new(new(Guid.NewGuid(),"A",operations), [new() { Id=1 },new() { Id=2 },new() { Id=3, E=30 }],
            [],new Dictionary<int,List<GroundPlanningVertex>>(),[],new(null,null));

    static VirtualBorehole Original(double x = 0)
    {
        var bore = new VirtualBorehole { ZTop=10, Wl=8.5, X=x };
        foreach (var (id,z,h) in new[] { (1,10,1),(2,9,1),(1,8,2),(2,6,6) })
            bore.Layers.Add(new() { IgeId=id, Name=id.ToString(), Color="", AbsTop=z, AbsBot=z-h,
                DepthFrom=10-z, DepthTo=10-z+h });
        return bore;
    }

    [Theory]
    [InlineData(9.5,9)]
    [InlineData(8.5,8.5)]
    [InlineData(8,6)]
    [InlineData(7,6)]
    public void Design_FirstTargetBelowTopPreservesRepeatedIntervals(double top, double bottom)
    {
        var source = Original();
        var model = Design(new GroundWork(GroundWorkKind.ReplaceToLayer, Outline:Boundary, Top:top, MaterialId:3, TargetId:2));
        var state = model.Evaluate(source);
        Assert.Equal(10,source.ZTop);
        Assert.Equal(4,source.Layers.Count);
        Assert.Equal(bottom,state.Excavated.ZTop);
        Assert.Equal(2,state.Excavated.Layers[0].IgeId);
        Assert.Equal(top,state.Final.ZTop);
        Assert.Equal(8.5,state.Final.Wl);
        Assert.Equal(top > bottom ? 3 : 2,state.Final.Layers[0].IgeId);
        Assert.All(state.Final.Layers,l => Assert.Equal(top-l.AbsBot,l.DepthTo,9));
        Assert.Equal(10,model.Evaluate(Original(1.1)).Final.ZTop);
    }

    [Fact]
    public void Design_SkipsThinLensAboveReplacementTop()
    {
        var source = new VirtualBorehole { ZTop=162.496 };
        double top = source.ZTop;
        foreach (var (id,bottom) in new[] { (1,162.096),(3,162.056),(2,161.696),(3,160.396) })
        {
            source.Layers.Add(new() { IgeId=id, Name="", Color="", AbsTop=top, AbsBot=bottom,
                DepthFrom=source.ZTop-top, DepthTo=source.ZTop-bottom });
            top = bottom;
        }
        var result = Design(new GroundWork(GroundWorkKind.ReplaceToLayer, Outline:Boundary,
            Top:162, MaterialId:1, TargetId:3)).Evaluate(source);
        Assert.Equal(.304,result.Final.Layers[0].Thickness,8);
        Assert.Equal(161.696,result.Excavated.ZTop,8);
        Assert.Equal(3,result.Excavated.Layers[0].IgeId);
    }

    [Fact]
    public void Design_DoesNotGuessMissingTargetOrSurfaceOrFillGap()
    {
        var replace = new GroundWork(GroundWorkKind.ReplaceToLayer, Outline:Boundary, Top:8, MaterialId:3, TargetId:3);
        void Error(string key, params GroundWork[] operations) => Assert.Equal(key,
            Assert.Throws<CSground.Calculations.Sp22.GroundInputException>(() => Design(operations).Evaluate(Original())).Message);
        Error("GeoTarget", replace);
        Error("GeoCoverage",new GroundWork(GroundWorkKind.Fill,Outline:Boundary,MaterialId:3));
        Error("GeoGap", replace with { TargetId=2 },new(GroundWorkKind.Excavation, Outline:Boundary, Bottom:5));
        Error("GeoConflict",replace with { TargetId=2 },replace with { TargetId=2 });
    }

    [Fact]
    public void Design_DeepestCutThenOrderedFillsAndNarrowSection()
    {
        var model = Design(new(GroundWorkKind.Fill, Outline:Boundary, Top:9, MaterialId:3),
            new(GroundWorkKind.Excavation, Outline:Boundary, Bottom:7),
            new(GroundWorkKind.Excavation, Outline:Boundary, Bottom:8),
            new(GroundWorkKind.Backfill, Outline:Boundary, Top:11, MaterialId:1));
        var state = model.Evaluate(Original());
        Assert.Equal(7,state.Excavated.ZTop);
        Assert.Equal(new[]{1,3,1,2},state.Final.Layers.Select(l => l.IgeId));
        Assert.Equal(30,state.Final.Layers[1].Props["E"]);
        var mapped = BoreholeMapper.Map([new() { ZTop=10, Layers=[new() { IgeId=1,DepthTo=10 }] }],[new() { Id=1 }]);
        var profile = SectionBuilder.BuildPolyline(mapped,[new(-3,0),new(3,0)],10,design:model);
        Assert.Equal(6,profile.Stations.Count);
        Assert.Equal(2,profile.Stations.Count(s => s.Borehole.ZTop == 11));
    }

    [Theory]
    [InlineData(GroundInterpStrategy.S2Boundary, GroundInterpStrategy.S2)]
    [InlineData(GroundInterpStrategy.S3Boundary, GroundInterpStrategy.S3)]
    public void BoundaryProfile_UsesNearestPointWithoutMovingQuery(GroundInterpStrategy strategy, GroundInterpStrategy original)
    {
        var (iges, bores) = CreateTwoBores();
        var line = BoreholeMapper.Map(bores, iges);
        var along = new InterpolationSettings(strategy).Prepare(line);
        Assert.Equal(along(4, 0).ZTop, along(4, -100).ZTop);
        bores.Add(new GroundBore { Id = 3, X = 0, Y = 10, ZTop = 101, Wl = 98, Layers = bores[0].Layers });
        var mapped = BoreholeMapper.Map(bores, iges);
        var extend = new InterpolationSettings(strategy).Prepare(mapped);
        var normal = new InterpolationSettings(original).Prepare(mapped);
        foreach (var (x, y, u, v) in new[] { (2, 2, 2, 2), (7, 9, 4, 6), (0, 0, 0, 0), (12, -3, 10, 0) })
        {
            var actual = extend(x, y);
            var expected = normal(u, v);
            Assert.Equal((x * 1d, y * 1d), (actual.X, actual.Y));
            Assert.Equal(expected.ZTop, actual.ZTop);
            Assert.Equal(expected.Wl, actual.Wl);
            Assert.Equal(expected.Layers.Select(l => (l.IgeId, l.AbsTop, l.AbsBot)),
                         actual.Layers.Select(l => (l.IgeId, l.AbsTop, l.AbsBot)));
        }
    }

    [Fact]
    public void Extrapolation_ChecksCenterAndRotatedFootprintAgainstLoggedBores()
    {
        GroundBore Log(double x, double y) => new()
        {
            X = x, Y = y, Layers = [new() { IgeId = 1, DepthTo = 10 }]
        };
        GroundBore[] bores = [Log(0, 0), Log(10, 0), Log(0, 10), Log(10, 10), new() { X = 15, Y = 5 }];
        var f = new GroundFoundation { X = 9, Y = 5, B = 2, L = 4 };
        Assert.Equal((0d, 0d), FoundationCentroid.Extrapolation(f, bores)!.Value);
        f.AlfaDeg = 90;
        Assert.Equal((0d, 1d), FoundationCentroid.Extrapolation(f, bores)!.Value);
        f.X = 13;
        Assert.Equal((3d, 5d), FoundationCentroid.Extrapolation(f, bores)!.Value);
        f.ContourJson = "[[8,8],[12,8],[12,12],[8,12]]";
        var atCorner = FoundationCentroid.Extrapolation(f, bores)!.Value;
        Assert.Equal(0, atCorner.Center);
        Assert.Equal(Math.Sqrt(8), atCorner.Extent, 8);
        Assert.Null(FoundationCentroid.Extrapolation(f, [Log(0, 0), Log(2, 0), Log(3, 0)]));
    }

    static (List<GroundIge>, List<GroundBore>) CreateTwoBores()
    {
        var iges = new List<GroundIge>
        {
            new() { Id = 1, Num = 1, Code = "ИГЭ-1", RoII = 18, E = 12, Color = "#C2B280" },
            new() { Id = 2, Num = 2, Code = "ИГЭ-2", RoII = 19, E = 22, Color = "#8B7355" }
        };
        var bores = new List<GroundBore>
        {
            new()
            {
                Id = 1, Name = "Скв.1", X = 0, Y = 0, ZTop = 100, Wl = 97,
                Layers =
                [
                    new() { SortOrder = 0, IgeId = 1, DepthFrom = 0, DepthTo = 4 },
                    new() { SortOrder = 1, IgeId = 2, DepthFrom = 4, DepthTo = 10 }
                ]
            },
            new()
            {
                Id = 2, Name = "Скв.2", X = 10, Y = 0, ZTop = 102, Wl = 99,
                Layers =
                [
                    new() { SortOrder = 0, IgeId = 1, DepthFrom = 0, DepthTo = 6 },
                    new() { SortOrder = 1, IgeId = 2, DepthFrom = 6, DepthTo = 12 }
                ]
            }
        };
        return (iges, bores);
    }

    [Fact]
    public void S2_AlternativeMiddleIges_ShareBoundariesAndPreserveThickness()
    {
        var (iges, bores) = CreateTwoBores();
        iges.Add(new GroundIge { Id = 3, Num = 3 });
        iges.Add(new GroundIge { Id = 4, Num = 4 });
        bores[0].Layers[1].IgeId = 4;
        foreach (var b in bores)
        {
            var start = b.Layers[1].DepthTo;
            b.Layers.Add(new GroundBoreLayer { SortOrder = 2, IgeId = 3, DepthFrom = start, DepthTo = start + 7 });
        }

        var mapped = BoreholeMapper.Map(bores, iges);
        var layers = InterpolateS2.Evaluate(mapped, 5, 0).Layers;
        Assert.Equal(new[] { 1, 2, 4, 3 }, layers.Select(l => l.IgeId));
        Assert.Equal(new[] { 5d, 8d, 11d, 18d }, layers.Select(l => l.DepthTo));
        for (int i = 1; i < layers.Count; i++)
        {
            Assert.Equal(layers[i - 1].AbsBot, layers[i].AbsTop);
            Assert.Equal(layers[i - 1].DepthTo, layers[i].DepthFrom);
        }
        Assert.Equal(new[] { 1, 4, 3 }, InterpolateS2.Evaluate(mapped, 0, 0).Layers.Select(l => l.IgeId));
    }

    [Fact]
    public void S2_Midpoint_AveragesTopWlAndLayerThickness()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var vb = InterpolateS2.Evaluate(mapped, 5.0, 0.0, power: 2.0);
        Assert.Equal(101.0, vb.ZTop, 4);
        Assert.Equal(98.0, vb.Wl!.Value, 4);
        Assert.Equal(2, vb.Layers.Count);
        Assert.Equal(5.0, vb.Layers[0].Thickness, 4);
    }

    [Fact]
    public void S2_DuplicateIgeInSingleBore_DoesNotThrow()
    {
        var (iges, bores) = CreateTwoBores();
        bores[0].Layers.Add(new GroundBoreLayer { SortOrder = 2, IgeId = 1, DepthFrom = 10, DepthTo = 12 });
        var mapped = BoreholeMapper.Map(bores, iges);
        var vb = InterpolateS2.Evaluate(mapped, 5.0, 0.0, power: 2.0);
        Assert.NotEmpty(vb.Layers);
    }

    [Fact]
    public void S3_ExactBoreholePoint_MatchesSourceBoreholeAndWl()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var vb = InterpolateS3.Evaluate(mapped, 0.0, 0.0, power: 2.0, dz: 0.2);
        Assert.Equal(100.0, vb.ZTop, 4);
        Assert.Equal(97.0, vb.Wl!.Value, 4);
        Assert.NotEmpty(vb.Layers);
        Assert.Equal(1, vb.Layers[0].IgeId);
    }

    [Fact]
    public void S3_Midpoint_InterpolatesWl()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var vb = InterpolateS3.Evaluate(mapped, 5.0, 0.0, power: 2.0, dz: 0.2);
        Assert.Equal(98.0, vb.Wl!.Value, 4);
    }

    [Fact]
    public void BatchInterpolator_UsesPolygonCentroidWhenContourPresent()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var foundations = new List<GroundFoundation>
        {
            new() { Id = 1, Num = 1, Name = "Ф-1", ContourJson = "[[0,0],[10,0],[10,4],[0,4]]" }
        };
        var results = BatchInterpolator.EvaluateFoundations(mapped, foundations, new InterpolationSettings(GroundInterpStrategy.S2, 2.0, 0.1));
        Assert.Single(results);
        Assert.Equal(5.0, results[0].CentroidX, 4);
        Assert.Equal(2.0, results[0].CentroidY, 4);
        Assert.Equal(101.0, results[0].Borehole.ZTop, 4);
    }

    [Fact]
    public void SectionBuilder_TwoPointLine_SamplesStationsAndProjectsBores()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var profile = SectionBuilder.BuildPolyline(
            mapped,
            [new Point2d(0, 0), new Point2d(10, 0)],
            stepM: 2.5,
            new InterpolationSettings(GroundInterpStrategy.S2, 2.0, 0.1));
        Assert.Equal(5, profile.Stations.Count);
        Assert.Equal(0.0, profile.Stations[0].Distance, 4);
        Assert.Equal(10.0, profile.Stations[^1].Distance, 4);
        Assert.Equal(2, profile.ProjectedBores.Count);
        Assert.Equal(0.0, profile.ProjectedBores[0].OffsetM, 4);
    }

    [Fact]
    public void S2_And_S3_WithEmptyLayerBoreholes_HaveNoGapsAndStartAtZTop()
    {
        var (iges, bores) = CreateTwoBores();
        // Добавляем пустые скважины без слоёв (аналог импорта из DXF/CSV до заполнения геологии).
        bores.Add(new GroundBore { Id = 3, Name = "Скв.10", X = 5, Y = 1, ZTop = 101.5, Wl = 98.5, Layers = [] });
        bores.Add(new GroundBore { Id = 4, Name = "Скв.11", X = 6, Y = -1, ZTop = 100.5, Wl = 97.5, Layers = [] });
        var mapped = BoreholeMapper.Map(bores, iges);

        var vbS2 = InterpolateS2.Evaluate(mapped, 5.0, 0.0, power: 2.0);
        Assert.Equal(2, vbS2.Layers.Count);
        Assert.Equal(vbS2.ZTop, vbS2.Layers[0].AbsTop, 3);
        Assert.Equal(0.0, vbS2.Layers[0].DepthFrom, 3);
        Assert.True(Math.Abs(vbS2.Layers[0].AbsBot - vbS2.Layers[1].AbsTop) < 0.05);

        var vbS3 = InterpolateS3.Evaluate(mapped, 5.0, 0.0, power: 2.0, dz: 0.2);
        Assert.NotEmpty(vbS3.Layers);
        Assert.Equal(vbS3.ZTop, vbS3.Layers[0].AbsTop, 3);
        for (var i = 0; i < vbS3.Layers.Count - 1; i++)
            Assert.True(Math.Abs(vbS3.Layers[i].AbsBot - vbS3.Layers[i + 1].AbsTop) < 0.25);

        // В точке самой пустой скважины геология также должна интерполироваться по скважинам со слоями.
        var vbOnEmpty = InterpolateS3.Evaluate(mapped, 5.0, 1.0, power: 2.0, dz: 0.2);
        Assert.Equal(101.5, vbOnEmpty.ZTop, 3);
        Assert.Equal(98.5, vbOnEmpty.Wl!.Value, 3);
        Assert.NotEmpty(vbOnEmpty.Layers);
    }
}
