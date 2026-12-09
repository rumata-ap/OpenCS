namespace OpenCS.Utilites
{
   /// <summary>Схема линий излома пользователя у области пластины (МПР плит).</summary>
   public partial class DatabaseService
   {
      /// <summary>Миграция v109: схема линий излома пользователя (МПР плит) у области — yield_lines_json.</summary>
      void MigrateV109()
      {
         if (!ColumnExists("planar_regions", "yield_lines_json"))
            MigExec("ALTER TABLE planar_regions ADD COLUMN yield_lines_json TEXT NOT NULL DEFAULT '[]'");
      }
   }
}
