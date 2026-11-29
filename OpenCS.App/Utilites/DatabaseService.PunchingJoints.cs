using System.Text.Json;
using OpenCS.Tasks;

namespace OpenCS.Utilites
{
   /// <summary>Узлы продавливания проекта (БД v105). Правка узла меняет входные данные задач-ссылок.</summary>
   public partial class DatabaseService
   {
      /// <summary>Изменился список или содержимое узлов продавливания.</summary>
      public event Action? PunchingJointsChanged;

      static readonly JsonSerializerOptions JointJson = new()
      {
         PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
         DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
      };

      /// <summary>Миграция v105: узлы продавливания.</summary>
      void MigrateV105()
      {
         MigExec("""
         CREATE TABLE IF NOT EXISTS punching_joints (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             name TEXT NOT NULL DEFAULT '',
             grid_id INTEGER,
             axis1_id TEXT, axis2_id TEXT, level_id TEXT,
             dx REAL NOT NULL DEFAULT 0, dy REAL NOT NULL DEFAULT 0, rotation_deg REAL NOT NULL DEFAULT 0,
             label_cache TEXT NOT NULL DEFAULT '',
             geometry_json TEXT NOT NULL DEFAULT '{}',
             ref_lost INTEGER NOT NULL DEFAULT 0
         );
         """);
         // Признак потерянной привязки добавлен после первых баз v105; MigrateV105 идёт и при каждом открытии.
         if (!ColumnExists("punching_joints", "ref_lost"))
            MigExec("ALTER TABLE punching_joints ADD COLUMN ref_lost INTEGER NOT NULL DEFAULT 0");
      }

      const string JointColumns = "name, grid_id, axis1_id, axis2_id, level_id, dx, dy, rotation_deg, label_cache, geometry_json, ref_lost";

      static Guid? ReadGuid(Microsoft.Data.Sqlite.SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Guid.Parse(r.GetString(i));

      /// <summary>JSON геометрии узла (camelCase, как в базе и консоли).</summary>
      public static string PunchingJointGeometryToJson(PunchingJointGeometry g) => JsonSerializer.Serialize(g, JointJson);

      /// <summary>Разбор JSON геометрии узла; пустой — значения по умолчанию.</summary>
      public static PunchingJointGeometry PunchingJointGeometryFromJson(string? json) =>
         (string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<PunchingJointGeometry>(json, JointJson) ?? new())?.Normalized()
         ?? new();

      public List<PunchingJoint> GetPunchingJoints()
      {
         var list = new List<PunchingJoint>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = $"SELECT id, {JointColumns} FROM punching_joints ORDER BY id";
         using var r = cmd.ExecuteReader();
         while (r.Read())
            list.Add(new PunchingJoint
            {
               Id = r.GetInt32(0), Name = r.GetString(1), GridId = r.IsDBNull(2) ? null : r.GetInt32(2),
               Axis1Id = ReadGuid(r, 3), Axis2Id = ReadGuid(r, 4), LevelId = ReadGuid(r, 5),
               Dx = r.GetDouble(6), Dy = r.GetDouble(7), RotationDeg = r.GetDouble(8), LabelCache = r.GetString(9),
               Geometry = PunchingJointGeometryFromJson(r.GetString(10)), RefLost = r.GetInt32(11) != 0,
            });
         return list;
      }

      public PunchingJoint? GetPunchingJoint(int id) => GetPunchingJoints().FirstOrDefault(j => j.Id == id);

      void SavePunchingJointCore(PunchingJoint j)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = j.Id == 0
            ? $"INSERT INTO punching_joints ({JointColumns}) VALUES (@name, @grid, @a1, @a2, @lvl, @dx, @dy, @rot, @cache, @geom, @lost); SELECT last_insert_rowid();"
            : "UPDATE punching_joints SET name=@name, grid_id=@grid, axis1_id=@a1, axis2_id=@a2, level_id=@lvl, dx=@dx, dy=@dy, rotation_deg=@rot, label_cache=@cache, geometry_json=@geom, ref_lost=@lost WHERE id=@id; SELECT @id;";
         cmd.Parameters.AddWithValue("@id", j.Id);
         cmd.Parameters.AddWithValue("@name", j.Name);
         cmd.Parameters.AddWithValue("@grid", (object?)j.GridId ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@a1", (object?)j.Axis1Id?.ToString() ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@a2", (object?)j.Axis2Id?.ToString() ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@lvl", (object?)j.LevelId?.ToString() ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@dx", j.Dx);
         cmd.Parameters.AddWithValue("@dy", j.Dy);
         cmd.Parameters.AddWithValue("@rot", j.RotationDeg);
         cmd.Parameters.AddWithValue("@cache", j.LabelCache);
         cmd.Parameters.AddWithValue("@lost", j.RefLost ? 1 : 0);
         cmd.Parameters.AddWithValue("@geom", PunchingJointGeometryToJson(j.Geometry));
         j.Id = Convert.ToInt32(cmd.ExecuteScalar());
      }

      /// <summary>Id == 0 — вставка (присваивает Id), иначе обновление.</summary>
      public void SavePunchingJoint(PunchingJoint j)
      {
         SavePunchingJointCore(j);
         PunchingJointsChanged?.Invoke();
      }

      /// <summary>Несколько узлов в одной транзакции, одно событие.</summary>
      public void SavePunchingJoints(IEnumerable<PunchingJoint> joints)
      {
         using (var tx = _connection.BeginTransaction())
         {
            foreach (var j in joints) SavePunchingJointCore(j);
            tx.Commit();
         }
         PunchingJointsChanged?.Invoke();
      }

      public void DeletePunchingJoint(int id)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM punching_joints WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", id);
         cmd.ExecuteNonQuery();
         PunchingJointsChanged?.Invoke();
      }
   }
}
