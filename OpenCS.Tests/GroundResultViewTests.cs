using CSground.Calculations.Sp22;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.ViewModels.Ground;
using Xunit;
using System.Windows.Controls;
using OpenCS.Views.Ground;

namespace OpenCS.Tests;

public class GroundResultViewTests
{
    [Fact]
    public void BearingBatch_EndsPendingViewEditBeforeRefresh()
    {
        Exception? error=null;
        var thread=new Thread(() =>
        {
            try
            {
                var rows=new List<BearingLoad> { new(), new() };
                var grid=new BearingWindow.BearingGrid { ItemsSource=rows };
                var view=(System.ComponentModel.IEditableCollectionView)grid.Items;
                view.EditItem(rows[0]);
                rows[0].Complete=rows[1].Complete=Answer.Yes;
                Assert.True(grid.FinishEdit());
                grid.Items.Refresh();
                Assert.False(view.IsEditingItem);
                Assert.All(rows,r=>Assert.Equal(Answer.Yes,r.Complete));

                grid.AutoGenerateColumns=false;
                grid.Columns.Add(new DataGridTextColumn { Binding=new System.Windows.Data.Binding("N") });
                var host=new System.Windows.Window
                {
                    Content=grid,Width=400,Height=200,ShowActivated=false,ShowInTaskbar=false,Opacity=0
                };
                try
                {
                    host.Show();
                    grid.UpdateLayout();
                    grid.CurrentCell=new DataGridCellInfo(rows[0],grid.Columns[0]);
                    Assert.True(grid.BeginEdit());
                    grid.CellEditEnding+=(_,e)=>e.Cancel=e.EditAction==DataGridEditAction.Commit;
                    Assert.False(grid.FinishEdit());
                    Assert.False(grid.FinishEdit());
                    grid.CancelEdit();
                    Assert.True(grid.FinishEdit());
                }
                finally { host.Close(); }
            }
            catch (Exception ex) { error=ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    [Fact]
    public async Task Profiles_DiscardLateAAndInvalidateCacheOnReportChange()
    {
        var requests = new GroundProfileRequests();
        GroundVertical Profile(double x, double z) => new(new(x, 0), [new(z, z, 1, 2, 0, 3, .3, 1, 1)], 0, new());
        var a = Profile(0, 2);
        var b = Profile(1, 4);
        var late = new TaskCompletionSource<GroundVertical>();
        CancellationToken token = default;
        var pending = requests.GetAsync(a.Point, t => { token = t; return late.Task; }, () => true);
        Assert.Same(b, await requests.GetAsync(b.Point, _ => Task.FromResult(b), () => true));
        Assert.True(token.IsCancellationRequested);
        late.SetResult(a);
        Assert.Null(await pending);
        Assert.Same(b, await requests.GetAsync(b.Point, _ => throw new InvalidOperationException(), () => true));
        requests.Reset();
        Assert.Null(await requests.GetAsync(b.Point, _ => Task.FromResult(b), () => false));
        var next = Profile(1, 3);
        Assert.Same(next, await requests.GetAsync(b.Point, _ => Task.FromResult(next), () => true));
    }

    [Fact]
    public void ReadById_WithoutLayers_AndLegacyJson()
    {
        GroundCalcResult Make(int id) => new()
        {
            Id = id,
            TargetId = 3,
            ResultJson = "{\"Options\":{},\"Smm\":" + id + ",\"Resistance\":{\"R\":120}}"
        };
        var report = GroundResultsVM.Read([Make(3), Make(5)], 5);
        Assert.Equal(5, report.Smm);
        Assert.Equal(120, report.Resistance!.R);
        Assert.Empty(report.Layers);
        Assert.Empty(GroundResultsVM.Fields(report));
        Assert.Throws<System.Text.Json.JsonException>(() => GroundResultsVM.Read([new() { Id = 2 }], 2));
    }

    [Fact]
    public void Comparison_UsesMetres_OnlyForSettlement()
    {
        GroundProbe a = new(0, 0, 18.42, ProbeKind.Node, 0);
        var b = a with { X = 4.2, Value = 14.21 };
        var diff = GroundResultsVM.Compare(a, b, GroundField.Wmm);
        Assert.Equal(-4.21, diff.Delta, 8);
        Assert.Equal(4.21 / 4200, diff.Ratio!.Value, 9);
        Assert.Null(GroundResultsVM.Compare(a, a, GroundField.Wmm).Ratio);
        Assert.Null(GroundResultsVM.Compare(a, b, GroundField.ContactKpa).Ratio);
    }

    [Fact]
    public void LayerOnlyReport_DoesNotInventField()
    {
        var r = GroundResultsVM.Read([new() { Id = 4, ResultJson = "{\"Options\":{},\"Layers\":[{\"Z\":1,\"H\":1,\"SiMm\":3}]}" }], 4);
        Assert.Single(r.Layers);
        Assert.Empty(GroundResultsVM.Fields(r));
    }

    [Fact]
    public void MissingContact_IsNotZeroInTable()
    {
        var row = GroundResultsVM.NodeRow(new(1, 2, 3, null, 45, 0, 0, 0), 3);
        Assert.Null(row.InContact);
        Assert.Null(row.GapMm);
        Assert.Equal(4, row.Number);
    }

    [Fact]
    public void DepthComparison_AlignsLayerEndsWithoutExtrapolating()
    {
        StressRow Row(double z, double h, double g, double s) => new(z, h, g, 100 - g, 0, 0, .3, s, 0);
        var rows = GroundResultsVM.CompareDepths(
            [Row(1, 1, 10, 4), Row(2, 1, 20, 2)],
            [Row(.5, .5, 6, 1), Row(1.5, 1, 18, 8), Row(2, .5, 22, 1), Row(3, 1, 30, 2)]);
        Assert.Equal(new[] { .5, 1, 1.5, 2, 3 }, rows.Select(r => r.Z));
        Assert.Null(rows[0].GravityA);
        Assert.Null(rows[0].DeltaPressure);
        Assert.Equal(-1, rows[0].DeltaSum);
        Assert.Equal(2, rows[1].DeltaGravity);
        Assert.Equal(-2, rows[1].DeltaPressure);
        Assert.Equal(5, rows[2].SumA);
        Assert.Equal(4, rows[3].DeltaSum);
        Assert.Null(rows[4].SumA);
        Assert.Null(rows[4].DeltaSum);
        Assert.Equal(12, rows[4].SumB);
        Assert.Empty(GroundResultsVM.CompareDepths([], []));
    }

    [Fact]
    public void Depth_UsesSavedContributions()
    {
        StressRow Row(double z, double s) => new(z, 1, 1, 2, 3, 4, .3, s, 2);
        Assert.Equal(new[] { 1.0, 3.0 }, GroundResultsVM.Cumulative([Row(1, 1), Row(2, 2)]));
    }
}
