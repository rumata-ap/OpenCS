namespace OpenCS.Utilites
{
   /// <summary>Параметры мастера, которым создана схема (БД v107).</summary>
   public partial class DatabaseService
   {
      /// <summary>Миграция v107: параметры мастера, которым создана схема (спека 2026-12-03-fem-plate-wizard-revision) —
      /// «Открыть в мастере».</summary>
      void MigrateV107()
      {
         if (!ColumnExists("fem_schemas", "wizard_kind"))
            MigExec("ALTER TABLE fem_schemas ADD COLUMN wizard_kind TEXT");
         if (!ColumnExists("fem_schemas", "wizard_params_json"))
            MigExec("ALTER TABLE fem_schemas ADD COLUMN wizard_params_json TEXT");
      }

      /// <summary>Записать только вид и параметры мастера схемы.</summary>
      public void UpdateFemSchemaWizard(CScore.Fem.FemSchema schema)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "UPDATE fem_schemas SET wizard_kind=@k, wizard_params_json=@j WHERE id=@id";
         cmd.Parameters.AddWithValue("@k", (object?)schema.WizardKind ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@j", (object?)schema.WizardParamsJson ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@id", schema.Id);
         cmd.ExecuteNonQuery();
      }
   }
}
