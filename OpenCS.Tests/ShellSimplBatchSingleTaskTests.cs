using CScore;
using OpenCS.Utilites;
using System.Text.Json;
using OpenCS.Tasks;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Одиночная задача по строке пакета упрощённой проверки пластин: параметры пакета и усилия строки.</summary>
public sealed class ShellSimplBatchSingleTaskTests
{
    [Theory]
    [InlineData("shell_simpl_wa_uls_batch", true)]
    [InlineData("shell_simpl_wa_sls_batch", false)]
    [InlineData("shell_simpl_capri_uls_batch", true)]
    [InlineData("shell_simpl_capri_sls_batch", false)]
    public void StoredDetailMatchesGoverningRow(string kind, bool parallel)
    {
        using var db = new DatabaseService(":memory:");
        var ct = kind.Contains("sls") ? CalcType.N : CalcType.C;
        db.Materials.Add(new Material { Id = 1, Type = MatType.Concrete,
            MaterialChars = [new(ct) { TypeCalc = ct, E = 30e6, Fc = -14500, Ft = 1050 }] });
        db.Materials.Add(new Material { Id = 2, Type = MatType.ReSteelF,
            MaterialChars = [new(ct) { TypeCalc = ct, E = 200e6, Fc = -435000, Ft = 435000 }] });
        db.PlateSections.Add(new PlateSection { Id = 3, H = 0.2, ConcreteMaterialId = 1, RebarMaterialId = 2,
            RebarLayers = [new PlateRebarLayer { Zsx = 0.07, Zsy = 0.07, Asx = 0.0007, Asy = 0.0007,
                DiameterX = 0.012, DiameterY = 0.012, InputMode = "direct" }] });
        db.ForceSets.Add(new ForceSet { Id = 4, ShellItems =
            [new() { Num = 4, Mx = 5 }, new() { Num = 8, Mx = 35 }, new() { Num = 9, Mx = 35 }] });
        var task = new CalcTask { Kind = kind, SectionId = 3, ForceSetId = 4, CalcType = ct, ParamsJson = "{}" };
        ShellSimplBatchHandlerBase handler = kind switch
        {
            "shell_simpl_capri_uls_batch" => new ShellSimplCapriUlsBatchHandler(),
            "shell_simpl_capri_sls_batch" => new ShellSimplCapriSlsBatchHandler(),
            "shell_simpl_wa_uls_batch" => new ShellSimplWaUlsBatchHandler(),
            _ => new ShellSimplWaSlsBatchHandler()
        };
        var result = handler.Run(task, null!, new LoadItem(), new CalcSettings { BatchParallel = parallel },
            new TaskRunContext { Database = db });
        Assert.True(result.Status != "error", result.DataJson);
        using var json = JsonDocument.Parse(result.DataJson);
        var root = json.RootElement;
        Assert.Equal(8, root.GetProperty("governing_num").GetInt32());
        var saved = root.GetProperty("governing_detail").Deserialize<ShellSimplSolver.SolveResult>()!;
        Assert.Equal(kind[..^6], saved.Forces.Kind);
        Assert.Equal(35, saved.Forces.Mx);
        Assert.Equal(0.2, saved.Report!.H);
        if (kind.Contains("capri")) Assert.NotEmpty(saved.CapriDirs!);
        else Assert.Equal(4, saved.WaStrips!.Count);
    }

    [Fact]
    public void SingleParams_KeepsBatchSettings_AndRowForces()
    {
        var batch = new ShellSimplParams
        {
            StepDeg = 5.0, AcrcLimMm = 0.2, Phi1 = 1.4, Phi2 = 0.3, StripModel = "ndm",
            IgnoreShear = true, CapriCheckMode = "constraints", SigmaSCrcMethod = "moment", AutoStressToForce = true,
        };
        var row = new ShellLoadItem { Num = 3, Nx = 1, Ny = 2, Nxy = 3, Mx = 10, My = 20, Mxy = 5, SigmaX = 1000.0 };

        var p = BatchRowTaskFactory.ShellSimplSingleParams(System.Text.Json.JsonSerializer.Serialize(batch), row, 0.2);

        Assert.Equal(5.0, p.StepDeg);
        Assert.Equal(0.2, p.AcrcLimMm);
        Assert.Equal(1.4, p.Phi1);
        Assert.Equal(0.3, p.Phi2);
        Assert.Equal(StripModel.Ndm, p.Model);
        Assert.Equal(CapriCheckMode.Constraints, p.CapriMode);
        Assert.Equal(SigmaSCrcMethod.CrackingMoment8138, p.SigmaSCrc);
        // Напряжения → усилия как в пакете (σx·h), дальше усилия уже в кН/м.
        Assert.Equal(200.0, p.Nx, 9);
        Assert.Equal(0.0, p.Ny, 9);
        Assert.Equal((10.0, 20.0, 5.0), (p.Mx, p.My, p.Mxy));
        Assert.False(p.AutoStressToForce);
        Assert.True(p.IgnoreShear);
        Assert.False(ShellSimplParams.Parse("{}").IgnoreShear);
    }
}
