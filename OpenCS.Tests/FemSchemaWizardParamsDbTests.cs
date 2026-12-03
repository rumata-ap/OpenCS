using CScore.Fem;
using Microsoft.Data.Sqlite;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Параметры мастера со схемой (БД v107): миграция, запись, копия схемы.</summary>
public sealed class FemSchemaWizardParamsDbTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs-wizard-params-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (File.Exists(_path)) File.Delete(_path); } catch { }
    }

    [Fact]
    public void V106Database_MigratesToV107_AndValuesRoundTrip()
    {
        using (var db = new DatabaseService(_path)) db.SaveFemSchema(new FemSchema { Tag = "С", SourceType = "internal" });
        Exec("ALTER TABLE fem_schemas DROP COLUMN wizard_kind;ALTER TABLE fem_schemas DROP COLUMN wizard_params_json"
             + ";UPDATE settings SET value_json='106' WHERE key='schema_version'");
        using (var db = new DatabaseService(_path))
        {
            Assert.True(DatabaseService.SchemaVersion >= 107);
            Assert.Equal(DatabaseService.SchemaVersion.ToString(), Scalar("SELECT value_json FROM settings WHERE key='schema_version'"));
            db.LoadAll();
            var s = Assert.Single(db.FemSchemas);
            Assert.Null(s.WizardKind);
            s.WizardKind = "plate";
            s.WizardParamsJson = "{\"a\":1}";
            db.UpdateFemSchemaWizard(s);
            var copy = db.DuplicateFemSchema(s.Id, "С (копия)");
            Assert.Equal(("plate", "{\"a\":1}"), (copy.WizardKind, copy.WizardParamsJson));
        }
        using (var db = new DatabaseService(_path))
        {
            db.LoadAll();
            Assert.All(db.FemSchemas, s => Assert.Equal(("plate", "{\"a\":1}"), (s.WizardKind, s.WizardParamsJson)));
        }
    }

    void Exec(string sql)
    {
        using var c = new SqliteConnection($"Data Source={_path};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    object? Scalar(string sql)
    {
        using var c = new SqliteConnection($"Data Source={_path};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
