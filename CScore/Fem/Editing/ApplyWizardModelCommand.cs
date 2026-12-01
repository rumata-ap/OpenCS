using CScore.Fem.Wizards;

namespace CScore.Fem.Editing;

/// <summary>
/// Вносит модель мастера в сессию одной отменой: копии узлов, КонЭ, загружений и нагрузок с Id сессии (временные
/// отрицательные), Id схемы и сечениями по ролям; ссылки нагрузок перешиваются. Модель не меняется. Слияние с
/// существующими узлами («Вставить мастером…») — отдельный срез.
/// </summary>
public sealed class ApplyWizardModelCommand(FemWizardModel model, IReadOnlyDictionary<string, int> sectionIdsByRole)
    : IFemEditCommand
{
    List<FemNode>? _nodes;
    List<FemMember> _members = [];
    List<FemLoadCase> _cases = [];
    List<FemMemberLoad> _memberLoads = [];
    List<FemNodeLoad> _nodeLoads = [];

    public void Do(FemSchemaEditSession session)
    {
        if (_nodes == null) Prepare(session);
        session.Nodes.AddRange(_nodes!);
        session.Members.AddRange(_members);
        session.LoadCases.AddRange(_cases);
        session.MemberLoads.AddRange(_memberLoads);
        session.NodeLoads.AddRange(_nodeLoads);
    }

    public void Undo(FemSchemaEditSession session)
    {
        foreach (var x in _nodeLoads) session.NodeLoads.Remove(x);
        foreach (var x in _memberLoads) session.MemberLoads.Remove(x);
        foreach (var x in _cases) session.LoadCases.Remove(x);
        foreach (var x in _members) session.Members.Remove(x);
        foreach (var x in _nodes!) session.Nodes.Remove(x);
    }

    void Prepare(FemSchemaEditSession session)
    {
        int schemaId = session.Schema.Id;
        var nodeIds = new Dictionary<int, int>();
        _nodes = model.Nodes.Select(n =>
        {
            var copy = new FemNode
            {
                Id = session.AllocateTemporaryNodeId(), SchemaId = schemaId, NodeTag = n.NodeTag,
                X = n.X, Y = n.Y, Z = n.Z, DofMask = n.DofMask,
            };
            nodeIds[n.Id] = copy.Id;
            return copy;
        }).ToList();

        int nextMember = Math.Min(-1, session.Members.Select(m => m.Id).DefaultIfEmpty(0).Min() - 1);
        var memberIds = new Dictionary<int, int>();
        _members = model.Members.Select(m =>
        {
            var copy = m.ShallowCopy();
            copy.Id = nextMember--;
            copy.SchemaId = schemaId;
            copy.CrossSectionId = model.MemberRoles.TryGetValue(m.ElemTag, out var role)
                && sectionIdsByRole.TryGetValue(role, out int sid) ? sid : null;
            memberIds[m.Id] = copy.Id;
            return copy;
        }).ToList();

        var caseIds = new Dictionary<int, int>();
        _cases = model.LoadCases.Select(c =>
        {
            var copy = new FemLoadCase
            {
                Id = session.AllocateTemporaryLoadCaseId(), SchemaId = schemaId, Tag = c.Tag, LoadType = c.LoadType,
                Sp20Type = c.Sp20Type, Sp20Group = c.Sp20Group, GammaFUnfav = c.GammaFUnfav, GammaFFav = c.GammaFFav,
                Psi1 = c.Psi1, Psi2 = c.Psi2, LongTermShare = c.LongTermShare, SelfWeightFactor = c.SelfWeightFactor,
            };
            caseIds[c.Id] = copy.Id;
            return copy;
        }).ToList();

        _memberLoads = model.MemberLoads.Select(l => new FemMemberLoad
        {
            SchemaId = schemaId, LoadCaseId = caseIds[l.LoadCaseId], MemberId = memberIds[l.MemberId],
            CoordinateSystem = l.CoordinateSystem, DistributionType = l.DistributionType,
            StartOffsetM = l.StartOffsetM, EndOffsetM = l.EndOffsetM,
            QxStart = l.QxStart, QyStart = l.QyStart, QzStart = l.QzStart, QxEnd = l.QxEnd, QyEnd = l.QyEnd, QzEnd = l.QzEnd,
            Mx = l.Mx, My = l.My, Mz = l.Mz,
        }).ToList();

        _nodeLoads = model.NodeLoads.Select(l => new FemNodeLoad
        {
            SchemaId = schemaId, LoadCaseId = caseIds[l.LoadCaseId], NodeId = nodeIds[l.NodeId],
            Fx = l.Fx, Fy = l.Fy, Fz = l.Fz, Mx = l.Mx, My = l.My, Mz = l.Mz,
        }).ToList();
    }
}
