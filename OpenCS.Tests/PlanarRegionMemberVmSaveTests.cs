using CScore;
using CScore.Planar;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Сохранение пластины в редакторе не теряет внутренние объекты области (линии стен мастера с линейными
/// связями, точки) — ни при неизменной геометрии, ни после правки контура.</summary>
public sealed class PlanarRegionMemberVmSaveTests
{
    static void AddInnerLine(PlanarRegion r) =>
        r.ConstraintObjects.Add(PlanarConstraintObject.Curve("w", [new(3, 0), new(3, 10)],
            new PlanarStructuralFacet(PlanarStructuralKind.None), new PlanarMeshFacet(PlanarMeshKind.EmbeddedCurve)));

    [Fact]
    public void Save_UnchangedGeometry_KeepsConstraints()
    {
        PlanarRegionMemberVmFixture.WithVm((vm, app) =>
        {
            Assert.True(vm.TrySave(out var member));
            var region = app.db.GetPlanarRegions(member!.SchemaId).Single(r => r.Id == member.PlanarRegionId);
            var line = Assert.Single(region.ConstraintObjects);
            Assert.Equal("w", line.Id);
            Assert.True(CScore.Fem.FemLineSupportGeometry.IsInnerLine(line));
        }, AddInnerLine);
    }

    [Fact]
    public void Save_EditedHull_KeepsManualConstraints()
    {
        PlanarRegionMemberVmFixture.WithVm((vm, app) =>
        {
            vm.Hull = new Contour { X = [0, 12, 12, 0], Y = [0, 0, 10, 10] };
            Assert.True(vm.TrySave(out var member));
            var region = app.db.GetPlanarRegions(member!.SchemaId).Single(r => r.Id == member.PlanarRegionId);
            Assert.Equal("w", Assert.Single(region.ConstraintObjects).Id);
            Assert.Equal(12, region.Hull.X.Max(), 9);
        }, AddInnerLine);
    }
}
