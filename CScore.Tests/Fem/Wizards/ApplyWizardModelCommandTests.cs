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
}
