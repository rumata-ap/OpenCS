using CScore;
using Microsoft.Data.Sqlite;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

[Collection("Loc language")]
public class PunchingJointResolveTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_pjr_{Guid.NewGuid():N}.db");
    public void Dispose() { SqliteConnection.ClearAllPools(); try { File.Delete(_path); } catch (IOException) { } }

    /// <summary>Задача со встроенными параметрами; Rbt и Rsw вручную — как в тестах пакета продавливания.</summary>
    static PunchingTaskParams Embedded() => new()
    {
        Area = new() { Bx = 0.4, By = 0.4 },
        Slab = new() { H = 0.22, Ax = 0.03, Ay = 0.04, RbtOverride = 1050 },
        Reinforcement = new() { Enabled = true, Diameter = 0.008, Count = 2, Step = 0.06, RswOverride = 170_000 },
        Forces = new() { F = 350, Mx = 20, My = 10 },
        Options = new() { Mu = 0.006 },
    };

    [Fact]
    public void Resolve_WithoutJoint_ReturnsSame()
    {
        var p = Embedded();
        Assert.Same(p, p.Resolve(null));
        Assert.Null(PunchingTaskParams.Parse(p.ToJson()).JointId);
        Assert.DoesNotContain("jointId", p.ToJson());          // старый JSON не меняется
    }

    [Fact]
    public void Runner_JointAndEmbedded_GiveSameResult()
    {
        using var db = new DatabaseService(_path);
        var embedded = Embedded();
        var joint = new PunchingJoint { Geometry = PunchingJointGeometry.From(embedded) };
        db.SavePunchingJoint(joint);
        var linked = new PunchingTaskParams
        {
            Forces = embedded.Forces, Options = embedded.Options with { Mu = null }, JointId = joint.Id,
            Slab = new() { H = 0.5 },   // встроенные разделы игнорируются
        };

        var ctx = new TaskRunContext { Database = db };
        var r1 = PunchingRunner.Run(new CalcTask { Kind = "punching", ParamsJson = embedded.ToJson() }, CalcSettings.Default, ctx);
        var r2 = PunchingRunner.Run(new CalcTask { Kind = "punching", ParamsJson = linked.ToJson() }, CalcSettings.Default, ctx);
        Assert.NotEqual("error", r1.Status);
        Assert.Equal(r1.Status, r2.Status);
        Assert.Equal(StripCreated(r1.DataJson), StripCreated(r2.DataJson));
    }

    [Fact]
    public void Runner_MissingJoint_IsError()
    {
        using var db = new DatabaseService(_path);
        var p = new PunchingTaskParams { JointId = 999, Forces = new() { F = 100 } };
        var r = PunchingRunner.Run(new CalcTask { Kind = "punching", ParamsJson = p.ToJson() }, CalcSettings.Default, new TaskRunContext { Database = db });
        Assert.Equal("error", r.Status);
        Assert.Contains("joint_missing", r.DataJson);
    }

    [Fact]
    public void Authoring_MissingJoint_And_JointGeometryChecked()
    {
        using var db = new DatabaseService(_path);
        var bad = new PunchingJoint { Geometry = new() { Slab = new() { H = 0 } } };
        db.SavePunchingJoint(bad);
        var withBad = new CalcTask { Num = 1, Tag = "П1", Kind = "punching", ParamsJson = new PunchingTaskParams { JointId = bad.Id }.ToJson() };
        var missing = new CalcTask { Num = 2, Tag = "П2", Kind = "punching", ParamsJson = new PunchingTaskParams { JointId = 999 }.ToJson() };
        Assert.Empty(CalcTaskAuthoring.ValidateParams("punching", withBad.ParamsJson));   // без базы — только форма
        Assert.Contains(CalcTaskAuthoring.Validate(db, withBad), e => e.Message == Loc.S("PunchingErr_h_nonpositive"));
        Assert.Contains(CalcTaskAuthoring.Validate(db, missing), e => e.Path == "params.jointId");
    }

    static string StripCreated(string json) => System.Text.RegularExpressions.Regex.Replace(json, "\"(created|jointId)\":[^,}]*,?", "");
}
