using CScore.Grids;
using OpenCS.Tasks;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

public class PunchingJointPositionVMTests
{
    static CoordinateGrid Grid(int id)
    {
        var g = new CoordinateGrid { Id = id, Name = "С" + id };
        g.Axes.AddRange(GridBuilder.Orthogonal([6, 6], [6]));
        g.Levels.Add(new(Guid.NewGuid(), "+7,200", 7.2));
        return g;
    }

    [Fact]
    public void SelectAxesAndLevel_BuildsTextAndWrites()
    {
        var g = Grid(1);
        var vm = new PunchingJointPositionVM(new PunchingJoint(), [g]);
        Assert.Null(vm.Grid!.Id);                               // «— не задано —»
        vm.Grid = vm.Grids.Single(x => x.Id == 1);
        vm.Axis1 = vm.Axes.Single(a => a.Name == "Б");
        vm.Axis2 = vm.Axes.Single(a => a.Name == "3");
        vm.Level = vm.Levels.Single(l => l.Id is not null);
        vm.Dx = 0.2;
        Assert.Equal("Б/3 (+0,200; +0,000), +7,200", vm.PositionText);
        Assert.Empty(vm.Errors);
        var j = new PunchingJoint();
        vm.WriteTo(j);
        Assert.Equal((1, g.Axes.Single(a => a.Name == "Б").Id, 0.2), (j.GridId!.Value, j.Axis1Id!.Value, j.Dx));
    }

    [Fact]
    public void ChangingGrid_ResetsAxesAndLevel()
    {
        var vm = new PunchingJointPositionVM(new PunchingJoint(), [Grid(1), Grid(2)]);
        vm.Grid = vm.Grids.Single(x => x.Id == 1);
        vm.Axis1 = vm.Axes.First(a => a.Id is not null);
        vm.Grid = vm.Grids.Single(x => x.Id == 2);
        Assert.Null(vm.Axis1!.Id);
        Assert.Null(vm.Level!.Id);
    }

    [Fact]
    public void ParallelAxes_Error_GridWithoutRefs_Unbound()
    {
        var vm = new PunchingJointPositionVM(new PunchingJoint(), [Grid(1)]);
        vm.Grid = vm.Grids.Single(x => x.Id == 1);
        var j = new PunchingJoint();
        vm.WriteTo(j);
        Assert.Null(j.GridId);                                  // сетка без осей и отметки — без привязки
        vm.Axis1 = vm.Axes.Single(a => a.Name == "1");
        vm.Axis2 = vm.Axes.Single(a => a.Name == "2");
        Assert.Contains("axes_parallel", vm.Errors);
        Assert.True(vm.HasErrors);
    }

    [Fact]
    public void ExistingBinding_Restored()
    {
        var g = Grid(1);
        var j = new PunchingJoint { GridId = 1, Axis1Id = g.Axes.Single(a => a.Name == "Б").Id, Axis2Id = g.Axes.Single(a => a.Name == "3").Id };
        var vm = new PunchingJointPositionVM(j, [g]);
        Assert.Equal(("Б", "3"), (vm.Axis1!.Name, vm.Axis2!.Name));
        Assert.Equal("Б/3", vm.PositionText);
    }

    [Fact]
    public void LostBinding_ShowsCacheAndStartsUnbound()
    {
        var j = new PunchingJoint { GridId = 99, LevelId = Guid.NewGuid(), LabelCache = "Б/3, +7,200" };
        var vm = new PunchingJointPositionVM(j, [Grid(1)]);
        Assert.Null(vm.Grid!.Id);
        Assert.Contains("Б/3, +7,200", vm.PositionText);        // «привязка потеряна: Б/3, +7,200»
        var w = j.Clone();
        vm.WriteTo(w);
        Assert.Equal(((int?)null, (Guid?)null), (w.GridId, w.LevelId));
    }

    /// <summary>Потерянная привязка остаётся потерянной до выбора новой; новый выбор снимает пометку.</summary>
    [Fact]
    public void RefLost_KeptUntilNewBinding()
    {
        var g = Grid(1);
        var j = new PunchingJoint { GridId = 1, LevelId = g.Levels[0].Id, RefLost = true, LabelCache = "Б/3, +7,200" };
        var vm = new PunchingJointPositionVM(j, [g]);
        Assert.Contains("Б/3, +7,200", vm.PositionText);
        var kept = j.Clone();
        vm.WriteTo(kept);
        Assert.True(kept.RefLost);
        vm.Grid = vm.Grids.Single(x => x.Id == 1);
        vm.Level = vm.Levels.Single(l => l.Id is not null);
        var rebound = j.Clone();
        vm.WriteTo(rebound);
        Assert.False(rebound.RefLost);
        Assert.Equal("+7,200", vm.PositionText);
    }

    /// <summary>
    /// Смена сетки: списки — те же объекты (строки меняются на месте), выбор — один и тот же пункт «— не задано —», уже
    /// стоящий в списке до смены строк; null и ось прежнего списка от ComboBox игнорируются.
    /// </summary>
    [Fact]
    public void ChangingGrid_KeepsListsAndNoneItem_IgnoresComboNull()
    {
        var vm = new PunchingJointPositionVM(new PunchingJoint(), [Grid(1), Grid(2)]);
        var axes = vm.Axes;
        var none = vm.Axes[0];
        vm.Grid = vm.Grids.Single(x => x.Id == 1);
        var oldAxis = vm.Axes.Single(a => a.Name == "Б");
        vm.Axis1 = oldAxis;
        AxisChoice? axis1WhenListChanged = null;
        ((System.Collections.Specialized.INotifyCollectionChanged)vm.Axes).CollectionChanged += (_, _) => axis1WhenListChanged ??= vm.Axis1;

        vm.Grid = vm.Grids.Single(x => x.Id == 2);
        Assert.Same(axes, vm.Axes);
        Assert.Same(none, vm.Axes[0]);
        Assert.Same(none, axis1WhenListChanged);                // выбор сброшен до смены строк
        Assert.Same(none, vm.Axis1);
        Assert.DoesNotContain(oldAxis, vm.Axes.Skip(1));
        vm.Axis1 = null;                                        // ComboBox при смене строк
        vm.Axis2 = oldAxis;                                     // элемент прежнего списка
        Assert.Same(none, vm.Axis1);
        Assert.Same(none, vm.Axis2);
        Assert.Null(vm.Level!.Id);
    }
}
