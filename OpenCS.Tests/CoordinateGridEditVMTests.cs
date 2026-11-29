using CScore.Grids;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

public class CoordinateGridEditVMTests
{
    static CoordinateGridEditVM Vm(params string[] others)
        => new(new CoordinateGrid { Name = "К1" }, others) { StepsX = "2*6", StepsY = "5" };

    [Fact]
    public void BuildFromSteps_KeepsIdsOfSameNames()
    {
        var vm = Vm();
        vm.BuildFromSteps();
        Assert.Equal(5, vm.Axes.Count);
        var ids = vm.Axes.ToDictionary(a => a.Name, a => a.Id);
        vm.StepsX = "2*7";
        vm.BuildFromSteps();
        Assert.All(vm.Axes, a => Assert.Equal(ids[a.Name], a.Id));
        Assert.False(vm.AxesEdited);
    }

    [Fact]
    public void ToGrid_RejectsTakenName()
    {
        var vm = Vm("К1");
        Assert.Null(vm.ToGrid());
        Assert.NotEmpty(vm.ErrorText);
    }

    [Fact]
    public void ManualEditSetsAxesEdited()
    {
        var vm = Vm();
        vm.BuildFromSteps();
        vm.Axes[0].X1 += 1;
        Assert.True(vm.AxesEdited);
    }

    [Fact]
    public void EmptyLevelNameBecomesElevation()
    {
        var vm = Vm();
        vm.Levels.Add(new GridLevelRow { Z = 3.3 });
        var grid = vm.ToGrid()!;
        Assert.Equal("+3,300", Assert.Single(grid.Levels).Name);
    }
}
