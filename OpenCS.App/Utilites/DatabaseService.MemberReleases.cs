namespace OpenCS.Utilites
{
   /// <summary>Шарниры концов родных КонЭ (БД v106).</summary>
   public partial class DatabaseService
   {
      /// <summary>Миграция v106: fem_members.release_i/release_j — маски местных DOF N…Mz концов стержня.</summary>
      void MigrateV106()
      {
         if (!ColumnExists("fem_members", "release_i"))
            MigExec("ALTER TABLE fem_members ADD COLUMN release_i INTEGER");
         if (!ColumnExists("fem_members", "release_j"))
            MigExec("ALTER TABLE fem_members ADD COLUMN release_j INTEGER");
      }
   }
}
