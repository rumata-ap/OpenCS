using System.Text.Json;
using CScore.Grids;

namespace OpenCS.Utilites
{
   /// <summary>Сетки осей проекта и схем (БД v104). Не входят в расчётные данные: результаты не сбрасывают.</summary>
   public partial class DatabaseService
   {
      /// <summary>Изменились сетки владельца (null — проект).</summary>
      public event Action<int?>? CoordinateGridsChanged;

      /// <summary>Миграция v104: пространственные сетки осей.</summary>
      void MigrateV104() => MigExec("""
         CREATE TABLE IF NOT EXISTS coordinate_grids (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             owner_schema_id INTEGER,
             name TEXT NOT NULL DEFAULT '',
             x0 REAL NOT NULL DEFAULT 0, y0 REAL NOT NULL DEFAULT 0, z0 REAL NOT NULL DEFAULT 0,
             rotation_deg REAL NOT NULL DEFAULT 0,
             visible INTEGER NOT NULL DEFAULT 1,
             display_level_id TEXT,
             axes_json TEXT NOT NULL DEFAULT '[]',
             levels_json TEXT NOT NULL DEFAULT '[]'
         );
         CREATE INDEX IF NOT EXISTS idx_coordinate_grids_owner ON coordinate_grids(owner_schema_id);
         """);

      const string GridColumns = "name, x0, y0, z0, rotation_deg, visible, display_level_id, axes_json, levels_json";

      public List<CoordinateGrid> GetCoordinateGrids(int? ownerSchemaId)
         => [.. GetAllCoordinateGrids().Where(g => g.OwnerSchemaId == ownerSchemaId)];

      public List<CoordinateGrid> GetAllCoordinateGrids()
      {
         var list = new List<CoordinateGrid>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = $"SELECT id, owner_schema_id, {GridColumns} FROM coordinate_grids ORDER BY id";
         using var r = cmd.ExecuteReader();
         while (r.Read())
            list.Add(new CoordinateGrid
            {
               Id = r.GetInt32(0), OwnerSchemaId = r.IsDBNull(1) ? null : r.GetInt32(1), Name = r.GetString(2),
               X0 = r.GetDouble(3), Y0 = r.GetDouble(4), Z0 = r.GetDouble(5), RotationDeg = r.GetDouble(6),
               Visible = r.GetInt32(7) != 0,
               DisplayLevelId = r.IsDBNull(8) ? null : Guid.Parse(r.GetString(8)),
               Axes = JsonSerializer.Deserialize<List<GridAxis>>(r.GetString(9)) ?? [],
               Levels = JsonSerializer.Deserialize<List<GridLevel>>(r.GetString(10)) ?? [],
            });
         return list;
      }

      /// <summary>Id == 0 — вставка (присваивает Id), иначе обновление.</summary>
      public void SaveCoordinateGrid(CoordinateGrid g)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = g.Id == 0
            ? $"INSERT INTO coordinate_grids (owner_schema_id, {GridColumns}) VALUES (@owner, @name, @x0, @y0, @z0, @rot, @vis, @lvl, @axes, @levels); SELECT last_insert_rowid();"
            : "UPDATE coordinate_grids SET owner_schema_id=@owner, name=@name, x0=@x0, y0=@y0, z0=@z0, rotation_deg=@rot, visible=@vis, display_level_id=@lvl, axes_json=@axes, levels_json=@levels WHERE id=@id; SELECT @id;";
         cmd.Parameters.AddWithValue("@id", g.Id);
         cmd.Parameters.AddWithValue("@owner", (object?)g.OwnerSchemaId ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@name", g.Name);
         cmd.Parameters.AddWithValue("@x0", g.X0);
         cmd.Parameters.AddWithValue("@y0", g.Y0);
         cmd.Parameters.AddWithValue("@z0", g.Z0);
         cmd.Parameters.AddWithValue("@rot", g.RotationDeg);
         cmd.Parameters.AddWithValue("@vis", g.Visible ? 1 : 0);
         cmd.Parameters.AddWithValue("@lvl", (object?)g.DisplayLevelId?.ToString() ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@axes", JsonSerializer.Serialize(g.Axes));
         cmd.Parameters.AddWithValue("@levels", JsonSerializer.Serialize(g.Levels));
         g.Id = Convert.ToInt32(cmd.ExecuteScalar());
         CoordinateGridsChanged?.Invoke(g.OwnerSchemaId);
      }

      public void DeleteCoordinateGrid(CoordinateGrid g)
      {
         if (g.Id == 0) return;
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM coordinate_grids WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", g.Id);
         cmd.ExecuteNonQuery();
         CoordinateGridsChanged?.Invoke(g.OwnerSchemaId);
      }

      /// <summary>Копии сеток схемы в другую схему; внутри транзакции вызывающего.</summary>
      void CopyCoordinateGridsCore(int fromSchemaId, int toSchemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = $"INSERT INTO coordinate_grids (owner_schema_id, {GridColumns}) SELECT @to, {GridColumns} FROM coordinate_grids WHERE owner_schema_id=@from ORDER BY id";
         cmd.Parameters.AddWithValue("@to", toSchemaId);
         cmd.Parameters.AddWithValue("@from", fromSchemaId);
         cmd.ExecuteNonQuery();
      }
   }
}
