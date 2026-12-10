using System.Windows.Media.Media3D;
using CScore.Fem;
using OpenCS.Services.Limit;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.FemResult;

/// <summary>Сводка и точки пластических шарниров в 3D-виде стержневой схемы.</summary>
public sealed class FrameLimitResultLayer(FemAnalysis analysis, FemFrameLimitSummary? summary)
{
    public int AnalysisId { get; } = analysis.Id;
    public int? ResultId { get; } = analysis.ResultId;
    public string Title { get; } = analysis.Tag;
    public string Report { get; } = summary == null ? Loc.S("FemFrameLimitStale") : string.Join(Environment.NewLine, summary.Describe());
    public IReadOnlyList<(Point3D Point, string Tip)> Hinges { get; } = summary?.Hinges
        .Select(h => (new Point3D(h.Position.X, h.Position.Y, h.Position.Z), h.Describe())).ToArray() ?? [];
}
