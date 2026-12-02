using CScore.Fem;
using CScore.Fem.Editing;
using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class ApplyWizardModelCommandTests
{
    static FemWizardModel Model() => BeamWizard.Generate(new BeamWizardParams
    {
        Spans = [3, 3],
        LoadCases =
        [
            new() { Tag = "A", Loads = [new() { Q1 = 1 }, new() { Kind = BeamLoadKind.Point, Span = "1", X = 1, Fz = 2 }] },
        ],
    });

    [Fact]
    public void Do_CopiesWithSessionIdsAndSections_UndoRemoves_RedoRestores()
    {
        var session = new FemSchemaEditSession(new FemSchema { Id = 7 });
        session.Members.Add(new FemMember { Id = -5, ElemTag = "X" }); // уже есть временный КонЭ
        var model = Model();
        var cmd = new ApplyWizardModelCommand(model, new Dictionary<string, int> { [BeamWizard.RoleBeam] = 42 });

        session.Execute(cmd);

        Assert.Equal(4, session.Nodes.Count);
        Assert.All(session.Nodes, n => Assert.Equal(7, n.SchemaId));
        var added = session.Members.Where(m => m.ElemTag.StartsWith('B')).ToList();
        Assert.Equal(3, added.Count);
        Assert.All(added, m => Assert.Equal((42, 7), (m.CrossSectionId!.Value, m.SchemaId)));
        Assert.All(added, m => Assert.True(m.Id < -5));
        Assert.Equal(added.Count, added.Select(m => m.Id).Distinct().Count());
        Assert.DoesNotContain(session.Members, m => model.Members.Contains(m)); // копии, а не объекты модели
        var lc = Assert.Single(session.LoadCases);
        Assert.All(session.MemberLoads, l => Assert.Contains(added, m => m.Id == l.MemberId));
        Assert.All(session.MemberLoads, l => Assert.Equal(lc.Id, l.LoadCaseId));
        var nl = Assert.Single(session.NodeLoads);
        Assert.Contains(session.Nodes, n => n.Id == nl.NodeId && n.X == 1);
        Assert.Equal(-1, model.Members[0].Id); // модель не тронута

        session.Undo();
        Assert.Empty(session.Nodes);
        Assert.Single(session.Members);
        Assert.Empty(session.LoadCases);
        Assert.Empty(session.MemberLoads);
        Assert.Empty(session.NodeLoads);

        session.Redo();
        Assert.Equal(4, session.Nodes.Count);
        Assert.Equal(lc, Assert.Single(session.LoadCases));
    }

    [Fact]
    public void Do_PlateParts_RegionAndPlateSectionIds_LineSupportsAndElementLoads()
    {
        var model = new FemWizardModel();
        model.Members.Add(new FemMember { Id = -1, ElemTag = "P1", ElemType = "shell", NodeIdsJson = "[]", Kind = "plate" });
        model.PlateRoles["P1"] = "plate";
        model.LoadCases.Add(new FemLoadCase { Id = -1, Tag = "q" });
        var support = new FemLineSupport { MemberTag = "P1", StartVertex = 2, Mask = 4, FixEdgeRotation = true, X2 = 6 };
        model.LineSupports.Add(support);
        var load = new FemElementLoad { LoadCaseId = -1, TargetKind = FemLoadTargetKinds.Members, Axis = "z" };
        load.SetTargetTags(["P1"]);
        load.SetValues([-5000]);
        model.ElementLoads.Add(load);

        var session = new FemSchemaEditSession(new FemSchema { Id = 9 });
        session.Execute(new ApplyWizardModelCommand(model, new Dictionary<string, int>(),
            new Dictionary<string, int> { ["plate"] = 3 }, new Dictionary<string, int> { ["P1"] = 7 }));

        var m = Assert.Single(session.Members);
        Assert.Equal((7, 3), (m.PlanarRegionId!.Value, m.PlateSectionId!.Value));
        Assert.Null(m.CrossSectionId);
        var s = Assert.Single(session.LineSupports);
        Assert.NotSame(support, s);
        Assert.Equal((9, "P1", 2, 4, true, 6.0), (s.SchemaId, s.MemberTag, s.StartVertex, s.Mask, s.FixEdgeRotation, s.X2));
        var lc = Assert.Single(session.LoadCases);
        var l = Assert.Single(session.ElementLoads);
        Assert.NotSame(load, l);
        Assert.Equal((9, lc.Id, "z", FemLoadTargetKinds.Members), (l.SchemaId, l.LoadCaseId, l.Axis, l.TargetKind));
        Assert.Equal(["P1"], l.TargetTags);
        Assert.Equal([-5000.0], l.Values);
        Assert.Equal(-1, load.LoadCaseId); // модель не тронута
        Assert.Equal(0, support.SchemaId);

        session.Undo();
        Assert.Empty(session.LineSupports);
        Assert.Empty(session.ElementLoads);
        Assert.Empty(session.Members);
    }
}
