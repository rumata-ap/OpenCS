using CScore;
using CScore.Fire;
using CScore.Fire.Entities;
using CScore.PlateRebar;
using CScore.PlateStrip;
using CScore.Planar.Fragments;
using CScore.Submodel;
using CSmath;

using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Serialization;

using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace OpenCS.Utilites
{
   /// <summary>
   /// Сервис работы с базой данных SQLite. Заменяет EF Core ApplicationContext.
   /// Управляет подключением к БД, создаёт таблицы и выполняет CRUD-операции
   /// через параметризованный SQL. Вложенные коллекции сериализуются в JSON-колонки.
   /// </summary>
   public partial class DatabaseService : IDisposable
   {
      private SqliteConnection _connection;
      private string _dataSource;
      private SaveCategory _pendingSave = SaveCategory.None;
      private static readonly JsonSerializerOptions _jsonSettings = new()
      {
         DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
         WriteIndented = false
      };

      const int CurrentSchemaVersion = 119;

      /// <summary>
      /// Шаги миграции схемы: ключ — версия БД ДО шага, значение — переход к версии «ключ + 1».
      /// Таблица, а не цепочка if: пропущенный шаг ловится тестом полноты
      /// (<see cref="MigrationStepVersions"/>), а не оставляет базу без таблиц молча.
      /// </summary>
      Dictionary<int, Action> MigrationSteps() => new()
      {
         [22] = MigrateV23,
         [23] = MigrateV24,
         [24] = MigrateV25,
         [25] = MigrateV26,
         [26] = MigrateV27,
         [27] = MigrateV28,
         [28] = MigrateV29,
         [29] = MigrateV30,
         [30] = MigrateV31,
         [31] = MigrateV32,
         [32] = MigrateV33,
         [33] = MigrateV34,
         [34] = MigrateV35,
         [35] = MigrateV36,
         [36] = MigrateV37,
         [37] = MigrateV38,
         [38] = MigrateV39,
         [39] = MigrateV40,
         [40] = MigrateV41,
         [41] = MigrateV42,
         [42] = MigrateV43,
         [43] = MigrateV44,
         [44] = MigrateV45,
         [45] = MigrateV46,
         [46] = MigrateV47,
         [47] = MigrateV48,
         [48] = MigrateV49,
         [49] = MigrateV50,
         [50] = MigrateV51,
         [51] = MigrateV52,
         [52] = MigrateV53,
         [53] = MigrateV54,
         [54] = MigrateV55,
         [55] = MigrateV56,
         [56] = MigrateV57,
         [57] = MigrateV58,
         [58] = MigrateV59,
         [59] = MigrateV60,
         [60] = MigrateV61,
         [61] = MigrateV62,
         [62] = MigrateV63,
         [63] = MigrateV64,
         [64] = MigrateV65,
         [65] = MigrateV66,
         [66] = MigrateV67,
         [67] = MigrateV68,
         [68] = MigrateV69,
         [69] = MigrateV70,
         [70] = MigrateV71,
         [71] = MigrateV72,
         [72] = MigrateV73,
         [73] = MigrateV74,
         [74] = MigrateV75,
         [75] = MigrateV76,
         [76] = MigrateV77,
         [77] = MigrateV78,
         [78] = MigrateV79,
         [79] = MigrateV80,
         [80] = EnsureFemResultStepTable,
         [81] = MigrateV82,
         [82] = MigrateV83,
         [83] = MigrateV84,
         [84] = MigrateV85,
         [85] = MigrateV86,
         [86] = MigrateV87,
         [87] = MigrateV88,
         [88] = MigrateV89,
         [89] = MigrateV90,
         [90] = MigrateV91,
         [91] = MigrateV92,
         [92] = MigrateV93,
         [93] = MigrateV94,
         [94] = MigrateV95,
         [95] = MigrateV96,
         [96] = MigrateV97,
         [97] = MigrateV98,
         [98] = MigrateV99,
         [99] = MigrateV100,
         [100] = MigrateV101,
         [101] = MigrateV102,
         [102] = MigrateV103,
         [103] = MigrateV104,
            [104] = MigrateV105,
            [105] = MigrateV106,
            [106] = MigrateV107,
            [107] = MigrateV108,
            [108] = MigrateV109,
            [109] = MigrateV110,
            [110] = MigrateV111,
            [111] = MigrateV112,
            [112] = MigrateV113,
            [113] = MigrateV114,
            [114] = MigrateV115,
            [115] = MigrateV116,
            [116] = MigrateV117,
            [117] = MigrateV118,
            [118] = MigrateV119,
      };

      /// <summary>Текущая версия схемы БД.</summary>
      public static int SchemaVersion => CurrentSchemaVersion;

      /// <summary>Версии, для которых определён шаг миграции — для проверки полноты цепочки.</summary>
      public IReadOnlyCollection<int> MigrationStepVersions => MigrationSteps().Keys;


      // Миграции v1-v22 удалены — проект всегда стартует от EnsureCreated (v25).
      // Оставлены только v23-v25 как C#-методы ниже.
      static readonly string[] Migrations = [  // пустой — fallback не используется
      ];

      public string DataSource => _dataSource;

      public ObservableCollection<Material> Materials { get; } = [];
      public ObservableCollection<MaterialChars> MaterialChars { get; } = [];
      public ObservableCollection<Contour> Contours { get; } = [];
      public ObservableCollection<StressPoint> Points { get; } = [];
      public ObservableCollection<CircleP> Circles { get; } = [];
      public ObservableCollection<Fiber> Fibers { get; } = [];
      public ObservableCollection<Diagramm> Diagrams { get; } = [];
      public ObservableCollection<CrossSection> CrossSections { get; } = [];
      public ObservableCollection<MaterialArea> MaterialAreas { get; } = [];
      public ObservableCollection<ForceSet> ForceSets { get; } = [];
       public ObservableCollection<PlateSection> PlateSections { get; } = [];
       public ObservableCollection<EquivalentSection> EquivalentSections { get; } = [];

       /// <summary>Результаты нелинейных прогонов полосы (срез 8d), новые — в конце.</summary>
       public ObservableCollection<StripNonlinearRunResult> StripNonlinearResults { get; } = [];
      public ObservableCollection<FireSectionDef> FireSections { get; } = [];
      public ObservableCollection<CalcTask> CalcTasks { get; } = [];
      public ObservableCollection<CalcResult> CalcResults  { get; } = [];
      public ObservableCollection<CScore.Fem.FemSchema> FemSchemas { get; } = [];
      public ObservableCollection<CScore.Fem.FemCheck>  FemChecks  { get; } = [];
      /// <summary>Площадки подсистемы «Грунт» (таблица ground_sites, БД v110).</summary>
      public ObservableCollection<CSground.Domain.GroundSite> GroundSites { get; } = [];

       public DatabaseService(string dataSource)
       {
          _dataSource = dataSource;
          _connection = OpenOrRecreate(dataSource);
          SetDeleteJournalMode();
          EnsureCreated();
          EnsurePlanarMeshTables();
          EnsurePlanarConnectionTables();
          Migrate();
          DeleteUnfinishedFemCheckResults();
       }

      // Открывает файл БД; если он повреждён — удаляет и создаёт заново.
      static SqliteConnection OpenOrRecreate(string dataSource)
      {
         var conn = new SqliteConnection($"Data Source={dataSource}");
         try
         {
            conn.Open();
            // Быстрая проверка целостности
            using var chk = conn.CreateCommand();
            chk.CommandText = "PRAGMA schema_version";
            chk.ExecuteScalar();
            return conn;
         }
         catch (SqliteException)
         {
            conn.Dispose();
            try { File.Delete(dataSource); } catch { }
            var fresh = new SqliteConnection($"Data Source={dataSource}");
            fresh.Open();
            return fresh;
         }
      }

      void SetDeleteJournalMode()
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "PRAGMA journal_mode=DELETE";
         cmd.ExecuteNonQuery();
         cmd.CommandText = "PRAGMA foreign_keys=OFF";
         cmd.ExecuteNonQuery();
      }

      private void EnsureCreated()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS materials (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                type INTEGER NOT NULL DEFAULT 0,
                tag TEXT NOT NULL DEFAULT '',
                description TEXT NOT NULL DEFAULT '',
                e REAL NOT NULL DEFAULT 0,
                chars_json TEXT NOT NULL DEFAULT '[]',
                aggregate_type TEXT NOT NULL DEFAULT 'silicate',
                base_type INTEGER NOT NULL DEFAULT 0,
                custom_diagram_ids TEXT NOT NULL DEFAULT '{}',
                fire_rebar_class TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE IF NOT EXISTS contours (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                tag TEXT NOT NULL DEFAULT '',
                wkt TEXT NOT NULL DEFAULT '',
                type INTEGER NOT NULL DEFAULT 0,
                geometry_set TEXT NULL,
                points_json TEXT NOT NULL DEFAULT '[]',
                regions_json TEXT NOT NULL DEFAULT '[]'
            );
            CREATE TABLE IF NOT EXISTS circles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                tag TEXT NOT NULL DEFAULT '',
                x REAL NOT NULL DEFAULT 0,
                y REAL NOT NULL DEFAULT 0,
                diameter REAL NOT NULL DEFAULT 0,
                radius REAL NOT NULL DEFAULT 0,
                area REAL NOT NULL DEFAULT 0,
                type INTEGER NOT NULL DEFAULT 0,
                num INTEGER NOT NULL DEFAULT 0,
                geometry_set TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS rc_fiber_regions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                tag TEXT NOT NULL DEFAULT '',
                data_json TEXT NOT NULL DEFAULT '{}'
            );
            CREATE TABLE IF NOT EXISTS diagrams (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                tag TEXT NOT NULL DEFAULT '',
                type INTEGER NOT NULL DEFAULT 0,
                material_type INTEGER NOT NULL DEFAULT 0,
                calc_type INTEGER NOT NULL DEFAULT 0,
                material_id INTEGER NOT NULL DEFAULT 0,
                spline_data_json TEXT NOT NULL DEFAULT '{}'
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value_json TEXT NOT NULL DEFAULT '{}'
            );
            CREATE TABLE IF NOT EXISTS cross_sections (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                num         INTEGER NOT NULL DEFAULT 0,
                tag         TEXT NOT NULL DEFAULT '',
                description TEXT,
                type        TEXT NOT NULL DEFAULT 'simple'
            );
            CREATE TABLE IF NOT EXISTS cross_section_parts (
                section_id        INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
                part_index        INTEGER NOT NULL,
                tag               TEXT NOT NULL DEFAULT '',
                source_section_id INTEGER NULL REFERENCES cross_sections(id),
                PRIMARY KEY (section_id, part_index)
            );
            CREATE TABLE IF NOT EXISTS cross_section_part_areas (
                section_id INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
                part_index INTEGER NOT NULL,
                area_id    INTEGER NOT NULL,
                sort_order INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS cross_section_areas (
                section_id  INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
                area_id     INTEGER NOT NULL REFERENCES material_areas(id),
                sort_order  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (section_id, area_id)
            );
            CREATE TABLE IF NOT EXISTS force_sets (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                num                INTEGER NOT NULL DEFAULT 0,
                tag                TEXT NOT NULL DEFAULT '',
                description        TEXT,
                kind               TEXT NOT NULL DEFAULT 'bar',
                source_type        TEXT,
                source_schema_id   INTEGER,
                source_element_tag TEXT,
                source_member_id   INTEGER,
                source_element_id  INTEGER,
                second_order       INTEGER NOT NULL DEFAULT 0,
                imperfections      TEXT
            );
            CREATE TABLE IF NOT EXISTS force_items (
                id      INTEGER PRIMARY KEY AUTOINCREMENT,
                set_id  INTEGER NOT NULL REFERENCES force_sets(id) ON DELETE CASCADE,
                num     INTEGER NOT NULL DEFAULT 0,
                label   TEXT NOT NULL DEFAULT '',
                n       REAL NOT NULL DEFAULT 0,
                mx      REAL NOT NULL DEFAULT 0,
                my      REAL NOT NULL DEFAULT 0,
                vx      REAL NOT NULL DEFAULT 0,
                vy      REAL NOT NULL DEFAULT 0,
                t       REAL NOT NULL DEFAULT 0,
                source_elem_num    INTEGER,
                source_section_num INTEGER
            );
            CREATE TABLE IF NOT EXISTS force_shell_items (
                id      INTEGER PRIMARY KEY AUTOINCREMENT,
                set_id  INTEGER NOT NULL REFERENCES force_sets(id) ON DELETE CASCADE,
                num     INTEGER NOT NULL DEFAULT 0,
                label   TEXT NOT NULL DEFAULT '',
                nx      REAL NOT NULL DEFAULT 0,
                ny      REAL NOT NULL DEFAULT 0,
                nxy     REAL NOT NULL DEFAULT 0,
                mx      REAL NOT NULL DEFAULT 0,
                my      REAL NOT NULL DEFAULT 0,
                mxy     REAL NOT NULL DEFAULT 0,
                qx      REAL NOT NULL DEFAULT 0,
                qy      REAL NOT NULL DEFAULT 0,
                sigma_x REAL,
                sigma_y REAL,
                tau_xy  REAL,
                source_elem_num    INTEGER,
                source_section_num INTEGER
            );
             CREATE TABLE IF NOT EXISTS plate_sections (
                id                   INTEGER PRIMARY KEY AUTOINCREMENT,
                num                  INTEGER NOT NULL DEFAULT 0,
                tag                  TEXT NOT NULL DEFAULT '',
                description          TEXT,
                h                    REAL NOT NULL DEFAULT 0.2,
                n_layers             INTEGER NOT NULL DEFAULT 10,
                concrete_material_id INTEGER NOT NULL DEFAULT 0,
                rebar_material_id    INTEGER NOT NULL DEFAULT 0,
                tension_concrete     INTEGER NOT NULL DEFAULT 0,
                softening_model      TEXT NOT NULL DEFAULT '',
                softening_eps_c2     REAL NOT NULL DEFAULT 0.002,
                plate_model           TEXT NOT NULL DEFAULT 'layered',
                concrete_diagram_type TEXT NOT NULL DEFAULT 'L3',
                rebar_layers_json     TEXT NOT NULL DEFAULT '[]',
                rebar_zones_json      TEXT NOT NULL DEFAULT '[]',
                 generated_for_region_id INTEGER REFERENCES planar_regions(id)
             );
             CREATE TABLE IF NOT EXISTS equivalent_sections (
                 id                      INTEGER PRIMARY KEY AUTOINCREMENT,
                 num                     INTEGER NOT NULL DEFAULT 0,
                 tag                     TEXT NOT NULL DEFAULT '',
                 description             TEXT,
                 source_schema_id        INTEGER NOT NULL DEFAULT 0,
                 source_region_id        INTEGER NOT NULL DEFAULT 0,
                 source_plate_section_id INTEGER NOT NULL DEFAULT 0,
                 source_kind             TEXT NOT NULL DEFAULT 'PlateSectionTangentSnapshot',
                 reduction_policy        TEXT NOT NULL DEFAULT 'ConstitutiveIntegration',
                 width_integration_points INTEGER NOT NULL DEFAULT 2,
                 strip_json              TEXT NOT NULL DEFAULT '{}',
                 embedding_json          TEXT NOT NULL DEFAULT '{}',
                 linearization_json      TEXT NOT NULL DEFAULT '{}',
                 tangent_json            TEXT NOT NULL DEFAULT '[]',
                 diagnostics_json        TEXT NOT NULL DEFAULT '[]',
                 input_fingerprint       TEXT NOT NULL DEFAULT '',
                 result_fingerprint      TEXT NOT NULL DEFAULT '',
                 is_calculable           INTEGER NOT NULL DEFAULT 0,
                 is_stale                INTEGER NOT NULL DEFAULT 0,
                 span_station_fraction   REAL NOT NULL DEFAULT 0.5,
                 source_region_fingerprint TEXT NOT NULL DEFAULT '',
                 torsional_stiffness     REAL NOT NULL DEFAULT 0,
                 shear_gay               REAL NOT NULL DEFAULT 0,
                 shear_gaz               REAL NOT NULL DEFAULT 0,
                 beam_formulation        TEXT NOT NULL DEFAULT 'EulerBernoulli',
                 rebar_source_key        TEXT NOT NULL DEFAULT ''
             );
             CREATE TABLE IF NOT EXISTS strip_nonlinear_results (
                 id                          INTEGER PRIMARY KEY AUTOINCREMENT,
                 equivalent_section_id       INTEGER NOT NULL DEFAULT 0,
                 created_utc                 TEXT NOT NULL DEFAULT '',
                 equivalent_input_fingerprint TEXT NOT NULL DEFAULT '',
                 is_converged                INTEGER NOT NULL DEFAULT 0,
                 result_json                 TEXT NOT NULL DEFAULT '{}'
             );
             CREATE TABLE IF NOT EXISTS material_areas (
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                section_id       INTEGER,
                num              INTEGER NOT NULL DEFAULT 0,
                tag              TEXT NOT NULL DEFAULT '',
                description      TEXT,
                material_id      INTEGER REFERENCES materials(id),
                host_area_id     INTEGER REFERENCES material_areas(id),
                diagramm_type    TEXT NOT NULL DEFAULT 'L2',
                nx               INTEGER NOT NULL DEFAULT 21,
                ny               INTEGER NOT NULL DEFAULT 21,
                wkt              TEXT,
                category         TEXT NOT NULL DEFAULT 'region',
                pool_contour_id  INTEGER REFERENCES contours(id),
                mesh_method      TEXT NOT NULL DEFAULT 'grid',
                mesh_max_area    REAL NOT NULL DEFAULT 0.01,
                mesh_min_angle   REAL NOT NULL DEFAULT 30.0,
                mesh_max_edge_len REAL NOT NULL DEFAULT 0.0,
                mesh_smooth_iter  INTEGER NOT NULL DEFAULT 5,
                sig_sp            REAL    NOT NULL DEFAULT 0.0,
                gamma_sp          REAL    NOT NULL DEFAULT 1.0,
                rebar_representation INTEGER NOT NULL DEFAULT 0,
                idealized_axis    TEXT
            );
            CREATE TABLE IF NOT EXISTS parametric_rc_sections (
                section_id INTEGER PRIMARY KEY REFERENCES cross_sections(id) ON DELETE CASCADE,
                definition_version INTEGER NOT NULL,
                generator_version INTEGER NOT NULL,
                definition_json TEXT NOT NULL,
                generated_fingerprint TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS parametric_rc_generated_areas (
                section_id INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
                area_id INTEGER NOT NULL REFERENCES material_areas(id),
                PRIMARY KEY(section_id, area_id)
            );
            CREATE TABLE IF NOT EXISTS parametric_steel_sections (
                section_id INTEGER PRIMARY KEY REFERENCES cross_sections(id) ON DELETE CASCADE,
                definition_version INTEGER NOT NULL,
                generator_version INTEGER NOT NULL,
                definition_json TEXT NOT NULL,
                generated_fingerprint TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS parametric_steel_generated_areas (
                section_id INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
                area_id INTEGER NOT NULL REFERENCES material_areas(id),
                PRIMARY KEY(section_id, area_id)
            );
            CREATE TABLE IF NOT EXISTS point_fibers (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                area_id     INTEGER NOT NULL REFERENCES material_areas(id) ON DELETE CASCADE,
                x           REAL NOT NULL DEFAULT 0,
                y           REAL NOT NULL DEFAULT 0,
                area        REAL NOT NULL DEFAULT 0,
                diameter    REAL NOT NULL DEFAULT 0,
                eps_p       REAL NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS mesh_fibers (
                id      INTEGER PRIMARY KEY AUTOINCREMENT,
                area_id INTEGER NOT NULL REFERENCES material_areas(id) ON DELETE CASCADE,
                type    TEXT NOT NULL DEFAULT 'poly',
                x       REAL NOT NULL DEFAULT 0,
                y       REAL NOT NULL DEFAULT 0,
                area    REAL NOT NULL DEFAULT 0,
                wkt     TEXT,
                eps_p   REAL NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS material_area_closed_stirrup_groups (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                area_id     INTEGER NOT NULL REFERENCES material_areas(id) ON DELETE CASCADE,
                material_id INTEGER NOT NULL REFERENCES materials(id),
                spacing_m   REAL NOT NULL,
                offset_m    REAL
            );
            CREATE TABLE IF NOT EXISTS material_area_closed_stirrup_loops (
                id             INTEGER PRIMARY KEY AUTOINCREMENT,
                group_id       INTEGER NOT NULL REFERENCES material_area_closed_stirrup_groups(id) ON DELETE CASCADE,
                centerline_wkt TEXT NOT NULL,
                bar_area_m2    REAL NOT NULL,
                bar_diameter_m REAL NOT NULL,
                source_json    TEXT
            );
            CREATE TABLE IF NOT EXISTS calc_tasks (
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                num             INTEGER NOT NULL DEFAULT 0,
                tag             TEXT NOT NULL DEFAULT '',
                kind            TEXT NOT NULL DEFAULT 'strain_state',
                section_id      INTEGER NOT NULL DEFAULT 0,
                force_set_id    INTEGER NOT NULL DEFAULT 0,
                force_item_id   INTEGER NOT NULL DEFAULT 0,
                calc_type       TEXT NOT NULL DEFAULT 'C',
                params_json     TEXT NOT NULL DEFAULT '{}'
            );
            CREATE TABLE IF NOT EXISTS calc_results (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                task_id      INTEGER NOT NULL DEFAULT 0,
                task_kind    TEXT NOT NULL DEFAULT '',
                task_tag     TEXT NOT NULL DEFAULT '',
                created      TEXT NOT NULL DEFAULT '',
                status       TEXT NOT NULL DEFAULT 'ok',
                data_json    TEXT NOT NULL DEFAULT '{}',
                fem_check_id INTEGER
            );
            CREATE TABLE IF NOT EXISTS fire_sections (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                num INTEGER NOT NULL DEFAULT 0,
                tag TEXT NOT NULL DEFAULT '',
                section_id INTEGER NOT NULL DEFAULT 0,
                fire_duration_min REAL NOT NULL DEFAULT 60,
                fire_curve TEXT NOT NULL DEFAULT 'iso834',
                mesh_step_m REAL NOT NULL DEFAULT 0.01,
                time_step_s REAL NOT NULL DEFAULT 5,
                theta REAL NOT NULL DEFAULT 1,
                picard_tol_celsius REAL NOT NULL DEFAULT 0.5,
                picard_max_iter INTEGER NOT NULL DEFAULT 20,
                snapshot_step_min REAL NOT NULL DEFAULT 5,
                bc_preset TEXT NOT NULL DEFAULT 'manual',
                hole_bc_preset TEXT NOT NULL DEFAULT 'ambient',
                algorithm TEXT NOT NULL DEFAULT 'ruppert',
                smooth_iter_tri INTEGER NOT NULL DEFAULT 5,
                aggregate_type TEXT NOT NULL DEFAULT '',
                mesh_element_type TEXT NOT NULL DEFAULT 'linear'
            );
            CREATE TABLE IF NOT EXISTS fire_section_edges (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                fire_section_id INTEGER NOT NULL REFERENCES fire_sections(id) ON DELETE CASCADE,
                edge_index INTEGER NOT NULL,
                contour_type TEXT NOT NULL DEFAULT 'outer',
                hole_index INTEGER,
                bc_type TEXT NOT NULL DEFAULT 'adiabatic',
                alpha_conv REAL NOT NULL DEFAULT 0,
                emissivity REAL NOT NULL DEFAULT 0,
                t_ambient REAL NOT NULL DEFAULT 20
            );
            CREATE TABLE IF NOT EXISTS fire_thermal_results (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                fire_section_id INTEGER NOT NULL REFERENCES fire_sections(id) ON DELETE CASCADE,
                created TEXT NOT NULL DEFAULT '',
                blob BLOB NOT NULL,
                input_json TEXT,
                input_hash TEXT,
                snapshot_count INTEGER,
                duration_min REAL
            );
            CREATE TABLE IF NOT EXISTS fem_schemas (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                tag         TEXT NOT NULL DEFAULT '',
                source_type TEXT NOT NULL DEFAULT 'internal',
                created     TEXT NOT NULL DEFAULT '',
                source_path TEXT,
                mesh_bar_step_m   REAL,
                mesh_plate_step_m REAL,
                auto_rigid_junctions     INTEGER NOT NULL DEFAULT 1,
                rigid_junction_angle_deg REAL NOT NULL DEFAULT 10
            );
            CREATE TABLE IF NOT EXISTS fem_nodes (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                node_tag  TEXT NOT NULL DEFAULT '',
                x REAL NOT NULL DEFAULT 0,
                y REAL NOT NULL DEFAULT 0,
                z REAL NOT NULL DEFAULT 0,
                dof_mask  INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS planar_regions (
                id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id           INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag                 TEXT NOT NULL DEFAULT '',
                wkt                 TEXT NOT NULL DEFAULT '',
                frame_origin_x      REAL NOT NULL DEFAULT 0,
                frame_origin_y      REAL NOT NULL DEFAULT 0,
                frame_origin_z      REAL NOT NULL DEFAULT 0,
                frame_local_x_x     REAL NOT NULL DEFAULT 1,
                frame_local_x_y     REAL NOT NULL DEFAULT 0,
                frame_local_x_z     REAL NOT NULL DEFAULT 0,
                frame_local_y_x     REAL NOT NULL DEFAULT 0,
                frame_local_y_y     REAL NOT NULL DEFAULT 1,
                frame_local_y_z     REAL NOT NULL DEFAULT 0,
                frame_local_z_x     REAL NOT NULL DEFAULT 0,
                frame_local_z_y     REAL NOT NULL DEFAULT 0,
                frame_local_z_z     REAL NOT NULL DEFAULT 1,
                frame_is_recovered  INTEGER NOT NULL DEFAULT 1,
                source_contour_id   INTEGER REFERENCES contours(id),
                 geometry_fingerprint TEXT NOT NULL DEFAULT '',
                 boundary_segments_json TEXT NOT NULL DEFAULT '[]',
                 rebar_zones_json TEXT NOT NULL DEFAULT '[]',
                 rebar_section_grid_step REAL NOT NULL DEFAULT 0.3,
                 mesh_max_element_size_m REAL NOT NULL DEFAULT 0.2,
                 constraint_objects_json TEXT NOT NULL DEFAULT '[]',
                 yield_lines_json TEXT NOT NULL DEFAULT '[]'
            );
            CREATE TABLE IF NOT EXISTS fem_members (
                id            INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id     INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                elem_tag      TEXT NOT NULL DEFAULT '',
                elem_type     TEXT NOT NULL DEFAULT 'beam',
                node_ids_json TEXT NOT NULL DEFAULT '[]',
                section_tag   TEXT,
                material_tag  TEXT,
                thickness_m   REAL,
                cross_section_id   INTEGER REFERENCES cross_sections(id),
                gj_strategy        TEXT NOT NULL DEFAULT 'manual',
                gj_manual_value    REAL,
                gj_torsion_task_id INTEGER REFERENCES calc_tasks(id),
                target_mesh_length_m REAL,
                plate_section_id   INTEGER REFERENCES plate_sections(id),
                force_set_id       INTEGER REFERENCES force_sets(id),
                design_params_json TEXT,
                rotation_deg       REAL NOT NULL DEFAULT 0,
                planar_region_id   INTEGER REFERENCES planar_regions(id),
                kind                TEXT,
                kind_source         TEXT NOT NULL DEFAULT 'auto',
                mesh_source         TEXT NOT NULL DEFAULT 'generated',
                rigid_junction_mode       TEXT,
                rigid_junction_mask       INTEGER,
                rigid_junction_kind       TEXT,
                rigid_junction_trace_json TEXT,
                release_i                 INTEGER,
                release_j                 INTEGER
            );
            CREATE TABLE IF NOT EXISTS fem_mesh_nodes (
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id        INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                node_tag         TEXT NOT NULL DEFAULT '',
                x                REAL NOT NULL DEFAULT 0,
                y                REAL NOT NULL DEFAULT 0,
                z                REAL NOT NULL DEFAULT 0,
                source_node_tag  TEXT,
                source_member_tag TEXT,
                origin           TEXT NOT NULL DEFAULT 'generated'
            );
            CREATE TABLE IF NOT EXISTS fem_elements (
                id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id           INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                elem_tag            TEXT NOT NULL DEFAULT '',
                elem_type           TEXT NOT NULL DEFAULT 'beam',
                node_ids_json       TEXT NOT NULL DEFAULT '[]',
                source_member_tag   TEXT,
                cross_section_id    INTEGER REFERENCES cross_sections(id),
                gj_strategy         TEXT NOT NULL DEFAULT 'manual',
                gj_manual_value     REAL,
                gj_torsion_task_id  INTEGER REFERENCES calc_tasks(id),
                section_tag         TEXT,
                material_tag        TEXT,
                thickness_m         REAL,
                reinforcement_type_ids TEXT,
                local_axis_angle_deg REAL,
                stiffness_num       INTEGER,
                origin              TEXT NOT NULL DEFAULT 'generated',
                release_i           INTEGER,
                release_j           INTEGER,
                foundation_c1       REAL,
                beam_rotation_deg   REAL
            );
            CREATE TABLE IF NOT EXISTS fem_member_groups (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id          INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag                TEXT NOT NULL DEFAULT '',
                member_type        TEXT,
                member_tags_json   TEXT NOT NULL DEFAULT '[]',
                plate_section_id   INTEGER REFERENCES plate_sections(id),
                force_set_id       INTEGER REFERENCES force_sets(id),
                design_params_json TEXT,
                kind               TEXT NOT NULL DEFAULT 'members',
                origin             TEXT NOT NULL DEFAULT 'manual'
            );
            CREATE TABLE IF NOT EXISTS fem_load_cases (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag       TEXT NOT NULL DEFAULT '',
                load_type TEXT,
                sp20_type TEXT NOT NULL DEFAULT 'short_term',
                sp20_group TEXT,
                gamma_f_unfav REAL,
                gamma_f_fav REAL,
                psi1 REAL,
                psi2 REAL,
                self_weight_factor REAL,
                origin TEXT NOT NULL DEFAULT 'manual',
                source_load_num INTEGER,
                long_term_share REAL,
                parent_load_case_id INTEGER
            );
            CREATE TABLE IF NOT EXISTS fem_node_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                node_id INTEGER NOT NULL REFERENCES fem_nodes(id) ON DELETE CASCADE,
                fx REAL NOT NULL DEFAULT 0,
                fy REAL NOT NULL DEFAULT 0,
                fz REAL NOT NULL DEFAULT 0,
                mx REAL NOT NULL DEFAULT 0,
                my REAL NOT NULL DEFAULT 0,
                mz REAL NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS fem_element_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                origin TEXT NOT NULL DEFAULT 'manual',
                target_kind TEXT NOT NULL DEFAULT 'elements',
                target_tags_json TEXT NOT NULL DEFAULT '[]',
                group_id INTEGER,
                load_kind TEXT NOT NULL DEFAULT 'uniform',
                coordinate_system TEXT NOT NULL DEFAULT 'global',
                axis TEXT NOT NULL DEFAULT 'z',
                values_json TEXT NOT NULL DEFAULT '[]',
                geometry_json TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_fem_element_loads_schema_case ON fem_element_loads(schema_id, load_case_id);
            CREATE TABLE IF NOT EXISTS fem_mesh_node_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                mesh_node_tag TEXT NOT NULL,
                origin TEXT NOT NULL DEFAULT 'manual',
                fx REAL NOT NULL DEFAULT 0,
                fy REAL NOT NULL DEFAULT 0,
                fz REAL NOT NULL DEFAULT 0,
                mx REAL NOT NULL DEFAULT 0,
                my REAL NOT NULL DEFAULT 0,
                mz REAL NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_fem_mesh_node_loads_schema_case ON fem_mesh_node_loads(schema_id, load_case_id);
            CREATE TABLE IF NOT EXISTS fem_mesh_node_supports (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                node_tag TEXT NOT NULL,
                mask INTEGER NOT NULL DEFAULT 0,
                origin TEXT NOT NULL DEFAULT 'manual'
            );
            CREATE INDEX IF NOT EXISTS idx_fem_mesh_node_supports_schema ON fem_mesh_node_supports(schema_id);
            CREATE TABLE IF NOT EXISTS fem_springs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                target_kind TEXT NOT NULL DEFAULT 'mesh_node',
                node_tag TEXT NOT NULL,
                kx REAL NOT NULL DEFAULT 0,
                ky REAL NOT NULL DEFAULT 0,
                kz REAL NOT NULL DEFAULT 0,
                kux REAL NOT NULL DEFAULT 0,
                kuy REAL NOT NULL DEFAULT 0,
                kuz REAL NOT NULL DEFAULT 0,
                origin TEXT NOT NULL DEFAULT 'manual',
                source_elem_tag TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_fem_springs_schema ON fem_springs(schema_id);
            CREATE TABLE IF NOT EXISTS fem_rigid_bodies (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                master_node_tag TEXT NOT NULL,
                slave_node_tags_json TEXT NOT NULL DEFAULT '[]',
                mask INTEGER NOT NULL DEFAULT 63,
                origin TEXT NOT NULL DEFAULT 'manual',
                source_elem_tag TEXT,
                kind TEXT NOT NULL DEFAULT 'rigid'
            );
            CREATE INDEX IF NOT EXISTS idx_fem_rigid_bodies_schema ON fem_rigid_bodies(schema_id);
            CREATE TABLE IF NOT EXISTS fem_member_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                member_id INTEGER NOT NULL REFERENCES fem_members(id) ON DELETE CASCADE,
                coordinate_system TEXT NOT NULL DEFAULT 'local',
                distribution_type TEXT NOT NULL DEFAULT 'uniform',
                start_offset_m REAL NOT NULL DEFAULT 0,
                end_offset_m REAL NOT NULL DEFAULT 0,
                qx_start REAL NOT NULL DEFAULT 0,
                qy_start REAL NOT NULL DEFAULT 0,
                qz_start REAL NOT NULL DEFAULT 0,
                qx_end REAL NOT NULL DEFAULT 0,
                qy_end REAL NOT NULL DEFAULT 0,
                qz_end REAL NOT NULL DEFAULT 0,
                mx REAL NOT NULL DEFAULT 0,
                my REAL NOT NULL DEFAULT 0,
                mz REAL NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS fem_kinematic_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                node_id INTEGER NOT NULL REFERENCES fem_nodes(id) ON DELETE CASCADE,
                dof INTEGER NOT NULL,
                value REAL NOT NULL DEFAULT 0,
                UNIQUE(load_case_id, node_id, dof)
            );
            CREATE TABLE IF NOT EXISTS fem_load_definitions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag TEXT NOT NULL DEFAULT '',
                description TEXT,
                expression_json TEXT NOT NULL DEFAULT '{}',
                source_kind TEXT NOT NULL DEFAULT 'manual',
                combination_type TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_fem_load_definitions_schema_tag
                ON fem_load_definitions(schema_id, tag);
            CREATE INDEX IF NOT EXISTS idx_fem_elements_schema_tag
                ON fem_elements(schema_id, elem_tag);
            CREATE INDEX IF NOT EXISTS idx_force_items_set_num
                ON force_items(set_id, num);
            CREATE INDEX IF NOT EXISTS idx_force_shell_items_set_num
                ON force_shell_items(set_id, num);
            CREATE TABLE IF NOT EXISTS fem_analyses (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag TEXT NOT NULL DEFAULT '',
                kind TEXT NOT NULL DEFAULT 'linear',
                load_expression_json TEXT NOT NULL DEFAULT '{}',
                params_json TEXT NOT NULL DEFAULT '{}',
                status TEXT NOT NULL DEFAULT 'created',
                result_id INTEGER REFERENCES calc_results(id),
                created TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE IF NOT EXISTS fem_checks (
                id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id           INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                member_id           INTEGER NOT NULL REFERENCES fem_member_groups(id),
                norm_code           TEXT NOT NULL DEFAULT 'steel_check',
                params_json         TEXT,
                result_id           INTEGER REFERENCES calc_results(id),
                tag                 TEXT NOT NULL DEFAULT '',
                force_set_ids_json  TEXT NOT NULL DEFAULT '[]',
                calc_type_override  TEXT,
                element_id          INTEGER
            );";
         cmd.ExecuteNonQuery();

         EnsureSubmodelExtractionTables();
         EnsureSubmodelBoundaryScenarioTable();
         EnsureSubmodelMaterializationTable();
         EnsureFemSchemaReinforcementFileTable();
         EnsureFemSchemaSelectedReinforcementFileTable();
         EnsureFemSchemaSourceFileTable();
         EnsureFemCheckRowTables();
         EnsureFemResultStepTable();
         EnsureFemSchemaConstructiveBlockTable();
         EnsureFemSchemaStiffnessTable();
         MigrateV86();
         MigrateV88();
         MigrateV98();
         MigrateV99();
         MigrateV100();
         MigrateV101();
         MigrateV104();
         MigrateV105();
         MigrateV107();
         MigrateV108();
         MigrateV109();
         MigrateV110();
         MigrateV111();
         MigrateV112();
         MigrateV113();
         MigrateV114();
         MigrateV115();
         MigrateV116();
         MigrateV117();
         MigrateV118();
         MigrateV119();
         MigrateV50();

         // Для новых БД сразу выставляем текущую версию, чтобы Migrate() не гнал старые миграции
         // по таблицам, которые EnsureCreated уже создал в финальном виде.
         var initVer = _connection.CreateCommand();
         initVer.CommandText =
            "INSERT OR IGNORE INTO settings (key, value_json) VALUES ('schema_version', $ver)";
         initVer.Parameters.AddWithValue("$ver", CurrentSchemaVersion.ToString());
         initVer.ExecuteNonQuery();

         // Один тепловой расчёт на огневое сечение. В старой базе с историей расчётов
         // индекс создаст миграция v62 после разбора истории — здесь его пропускаем.
         var dupCmd = _connection.CreateCommand();
         dupCmd.CommandText = """
            SELECT COUNT(*) FROM (SELECT fire_section_id FROM fire_thermal_results
                                  GROUP BY fire_section_id HAVING COUNT(*) > 1)
            """;
         if (Convert.ToInt64(dupCmd.ExecuteScalar()) == 0)
            MigExec("CREATE UNIQUE INDEX IF NOT EXISTS ux_fire_thermal_results_section ON fire_thermal_results(fire_section_id)");
      }

      /// <summary>
      /// Применяет миграции схемы БД, отсутствующие в текущем файле.
      /// Версия схемы хранится в таблице settings (ключ 'schema_version').
      /// Новые базы данных создаются с версией CurrentSchemaVersion.
      /// Старые базы данных последовательно догоняются миграциями.
      /// </summary>
      void Migrate()
      {
         _migrationNotices.Clear();
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT value_json FROM settings WHERE key = 'schema_version'";
         var row = cmd.ExecuteScalar() as string;

         int version = 0;
         if (row != null)
         {
            if (int.TryParse(row, out var v)) version = v;
            else if (int.TryParse(row.Trim('"'), out v)) version = v;
         }

         if (version >= CurrentSchemaVersion) return;

         using var tx = _connection.BeginTransaction();
         try
         {
            var steps = MigrationSteps();
            for (int i = version; i < CurrentSchemaVersion; i++)
            {
               if (steps.TryGetValue(i, out var step)) step();
            }

            var updCmd = _connection.CreateCommand();
            updCmd.CommandText = "INSERT OR REPLACE INTO settings (key, value_json) VALUES ('schema_version', $ver)";
            updCmd.Parameters.AddWithValue("$ver", CurrentSchemaVersion.ToString());
            updCmd.ExecuteNonQuery();

            tx.Commit();
         }
         catch
         {
            tx.Rollback();
            throw;
         }
      }

      // ------------------------------------------------------------------
      // Вспомогательные методы миграции
      // ------------------------------------------------------------------

      bool ColumnExists(string table, string column)
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'";
         return (long)cmd.ExecuteScalar()! > 0;
      }

      void MigExec(string sql)
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = sql;
         cmd.ExecuteNonQuery();
      }

      /// <summary>Миграция v23: FEM-таблицы, source-колонки force_sets, fem_check_id в calc_results.</summary>
      void MigrateV23()
      {
         MigExec("""
            CREATE TABLE IF NOT EXISTS fem_schemas (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                tag         TEXT NOT NULL DEFAULT '',
                source_type TEXT NOT NULL DEFAULT 'internal',
                created     TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE IF NOT EXISTS fem_nodes (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                node_tag  TEXT NOT NULL DEFAULT '',
                x REAL NOT NULL DEFAULT 0,
                y REAL NOT NULL DEFAULT 0,
                z REAL NOT NULL DEFAULT 0,
                dof_mask  INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS fem_elements (
                id            INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id     INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                elem_tag      TEXT NOT NULL DEFAULT '',
                elem_type     TEXT NOT NULL DEFAULT 'beam',
                node_ids_json TEXT NOT NULL DEFAULT '[]',
                section_tag   TEXT,
                material_tag  TEXT,
                thickness_m   REAL
            );
            CREATE TABLE IF NOT EXISTS fem_members (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id          INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag                TEXT NOT NULL DEFAULT '',
                member_type        TEXT,
                elem_ids_json      TEXT NOT NULL DEFAULT '[]',
                cross_section_id   INTEGER REFERENCES cross_sections(id),
                plate_section_id   INTEGER REFERENCES plate_sections(id),
                force_set_id       INTEGER REFERENCES force_sets(id),
                design_params_json TEXT
            );
            CREATE TABLE IF NOT EXISTS fem_load_cases (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag       TEXT NOT NULL DEFAULT '',
                load_type TEXT
            );
            CREATE TABLE IF NOT EXISTS fem_checks (
                id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id           INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                member_id           INTEGER NOT NULL REFERENCES fem_members(id),
                norm_code           TEXT NOT NULL DEFAULT 'steel_check',
                params_json         TEXT,
                result_id           INTEGER REFERENCES calc_results(id),
                tag                 TEXT NOT NULL DEFAULT '',
                force_set_ids_json  TEXT NOT NULL DEFAULT '[]',
                calc_type_override  TEXT
            );
            """);
         if (!ColumnExists("force_sets", "source_type"))
            MigExec("ALTER TABLE force_sets ADD COLUMN source_type        TEXT");
         if (!ColumnExists("force_sets", "source_schema_id"))
            MigExec("ALTER TABLE force_sets ADD COLUMN source_schema_id   INTEGER");
         if (!ColumnExists("force_sets", "source_element_tag"))
            MigExec("ALTER TABLE force_sets ADD COLUMN source_element_tag TEXT");
         if (!ColumnExists("fem_elements", "thickness_m"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN thickness_m REAL");
            MigExec("ALTER TABLE calc_results ADD COLUMN fem_check_id INTEGER");
      }

      /// <summary>Миграция v25: source_member_id в force_sets.</summary>
      void MigrateV25()
      {
         if (!ColumnExists("force_sets", "source_member_id"))
            MigExec("ALTER TABLE force_sets ADD COLUMN source_member_id INTEGER");
      }

      /// <summary>Миграция v27: исправить kind='shell' у наборов усилий стержней (ошибка импорта).</summary>
      void MigrateV27()
      {
         MigExec("""
            UPDATE force_sets
            SET kind = 'bar'
            WHERE kind = 'shell'
              AND EXISTS     (SELECT 1 FROM force_items       WHERE set_id = force_sets.id)
              AND NOT EXISTS (SELECT 1 FROM force_shell_items WHERE set_id = force_sets.id)
         """);
      }

      /// <summary>Миграция v28: канонические узловые нагрузки, постановки и метаданные СП20.</summary>
      void MigrateV28()
      {
         if (!ColumnExists("fem_load_cases", "sp20_type"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN sp20_type TEXT NOT NULL DEFAULT 'short_term'");
         if (!ColumnExists("fem_load_cases", "sp20_group"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN sp20_group TEXT");
         if (!ColumnExists("fem_load_cases", "gamma_f_unfav"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN gamma_f_unfav REAL");
         if (!ColumnExists("fem_load_cases", "gamma_f_fav"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN gamma_f_fav REAL");
         if (!ColumnExists("fem_load_cases", "psi1"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN psi1 REAL");
         if (!ColumnExists("fem_load_cases", "psi2"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN psi2 REAL");

         MigExec("""
            CREATE TABLE IF NOT EXISTS fem_node_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                node_id INTEGER NOT NULL REFERENCES fem_nodes(id) ON DELETE CASCADE,
                fx REAL NOT NULL DEFAULT 0,
                fy REAL NOT NULL DEFAULT 0,
                fz REAL NOT NULL DEFAULT 0,
                mx REAL NOT NULL DEFAULT 0,
                my REAL NOT NULL DEFAULT 0,
                mz REAL NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS fem_analyses (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag TEXT NOT NULL DEFAULT '',
                kind TEXT NOT NULL DEFAULT 'linear',
                load_expression_json TEXT NOT NULL DEFAULT '{}',
                params_json TEXT NOT NULL DEFAULT '{}',
                status TEXT NOT NULL DEFAULT 'created',
                result_id INTEGER REFERENCES calc_results(id),
                created TEXT NOT NULL DEFAULT ''
            )
         """);
      }

      /// <summary>Миграция v29: GJ-стратегия и ссылка на задачу кручения на FemMember.</summary>
      void MigrateV29()
      {
         if (!ColumnExists("fem_members", "gj_strategy"))
            MigExec("ALTER TABLE fem_members ADD COLUMN gj_strategy TEXT NOT NULL DEFAULT 'manual'");
         if (!ColumnExists("fem_members", "gj_manual_value"))
            MigExec("ALTER TABLE fem_members ADD COLUMN gj_manual_value REAL");
         if (!ColumnExists("fem_members", "gj_torsion_task_id"))
            MigExec("ALTER TABLE fem_members ADD COLUMN gj_torsion_task_id INTEGER");
      }

      /// <summary>Проверяет существование таблицы (для идемпотентных переименований в миграциях).</summary>
      bool TableExists(string table)
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@n";
         cmd.Parameters.AddWithValue("@n", table);
         return (long)cmd.ExecuteScalar()! > 0;
      }

      /// <summary>Миграция v30: конструктивный элемент — теперь FemMember (было FemElement, таблица
      /// fem_elements→fem_members), группа — FemMemberGroup (было FemMember, таблица fem_members→
      /// fem_member_groups). Сечение/GJ переезжают с группы на каждый её элемент — раньше значение
      /// относилось сразу ко всем элементам группы, теперь это собственное поле элемента.
      ///
      /// EnsureCreated() уже выполнился к моменту вызова Migrate() и мог успеть создать пустые
      /// fem_members/fem_member_groups НОВОЙ формы через CREATE TABLE IF NOT EXISTS (для баз без
      /// старого fem_members вообще — например, версии до v23). Поэтому признаком «есть что
      /// переносить» служит не факт существования таблиц (они теперь существуют всегда), а наличие
      /// СТАРОЙ колонки elem_ids_json на fem_members — она есть только у старой формы группы.</summary>
      void MigrateV30()
      {
         bool hasLegacyGroupShape = ColumnExists("fem_members", "elem_ids_json");

         if (hasLegacyGroupShape)
         {
            // EnsureCreated мог уже создать пустую fem_member_groups новой формы — она не нужна,
            // переносим на её место старый fem_members со всеми данными.
            MigExec("DROP TABLE IF EXISTS fem_member_groups");
            MigExec("ALTER TABLE fem_members RENAME TO fem_member_groups");
            MigExec("ALTER TABLE fem_member_groups RENAME COLUMN elem_ids_json TO member_tags_json");

            if (TableExists("fem_elements") && ColumnExists("fem_elements", "elem_type"))
            {
               // Аналогично: EnsureCreated мог уже создать пустую fem_members новой формы.
               MigExec("DROP TABLE IF EXISTS fem_members");
               MigExec("ALTER TABLE fem_elements RENAME TO fem_members");
            }
         }

         if (!ColumnExists("fem_members", "cross_section_id"))
            MigExec("ALTER TABLE fem_members ADD COLUMN cross_section_id INTEGER REFERENCES cross_sections(id)");
         if (!ColumnExists("fem_members", "gj_strategy"))
            MigExec("ALTER TABLE fem_members ADD COLUMN gj_strategy TEXT NOT NULL DEFAULT 'manual'");
         if (!ColumnExists("fem_members", "gj_manual_value"))
            MigExec("ALTER TABLE fem_members ADD COLUMN gj_manual_value REAL");
         if (!ColumnExists("fem_members", "gj_torsion_task_id"))
            MigExec("ALTER TABLE fem_members ADD COLUMN gj_torsion_task_id INTEGER REFERENCES calc_tasks(id)");

         if (!hasLegacyGroupShape) return; // fem_member_groups новой формы — переносить нечего

         // Перенос значений сечения/GJ с группы на каждый её элемент.
         var groups = new List<(int Id, string TagsJson, long? CrossSectionId, string GjStrategy, double? GjManualValue, long? GjTorsionTaskId)>();
         using (var groupCmd = _connection.CreateCommand())
         {
            groupCmd.CommandText = "SELECT id, member_tags_json, cross_section_id, gj_strategy, gj_manual_value, gj_torsion_task_id FROM fem_member_groups";
            using var rdr = groupCmd.ExecuteReader();
            while (rdr.Read())
               groups.Add((
                  rdr.GetInt32(0),
                  rdr.GetString(1),
                  rdr.IsDBNull(2) ? null : rdr.GetInt64(2),
                  rdr.GetString(3),
                  rdr.IsDBNull(4) ? null : rdr.GetDouble(4),
                  rdr.IsDBNull(5) ? null : rdr.GetInt64(5)));
         }

         using var updCmd = _connection.CreateCommand();
         updCmd.CommandText = """
            UPDATE fem_members SET cross_section_id=@cs, gj_strategy=@gs, gj_manual_value=@gv, gj_torsion_task_id=@gt
            WHERE schema_id=(SELECT schema_id FROM fem_member_groups WHERE id=@gid) AND elem_tag=@tag
         """;
         updCmd.Parameters.Add("@cs",  Microsoft.Data.Sqlite.SqliteType.Integer);
         updCmd.Parameters.Add("@gs",  Microsoft.Data.Sqlite.SqliteType.Text);
         updCmd.Parameters.Add("@gv",  Microsoft.Data.Sqlite.SqliteType.Real);
         updCmd.Parameters.Add("@gt",  Microsoft.Data.Sqlite.SqliteType.Integer);
         updCmd.Parameters.Add("@gid", Microsoft.Data.Sqlite.SqliteType.Integer);
         updCmd.Parameters.Add("@tag", Microsoft.Data.Sqlite.SqliteType.Text);

         foreach (var g in groups)
         {
            if (g.CrossSectionId is null && g.GjStrategy == "manual" && g.GjManualValue is null && g.GjTorsionTaskId is null)
               continue; // нечего переносить

            var tags = System.Text.Json.JsonSerializer.Deserialize<int[]>(g.TagsJson) ?? [];
            foreach (var tag in tags)
            {
               updCmd.Parameters["@cs"].Value  = (object?)g.CrossSectionId  ?? DBNull.Value;
               updCmd.Parameters["@gs"].Value  = g.GjStrategy;
               updCmd.Parameters["@gv"].Value  = (object?)g.GjManualValue   ?? DBNull.Value;
               updCmd.Parameters["@gt"].Value  = (object?)g.GjTorsionTaskId ?? DBNull.Value;
               updCmd.Parameters["@gid"].Value = g.Id;
               updCmd.Parameters["@tag"].Value = tag.ToString();
               updCmd.ExecuteNonQuery();
            }
         }
      }

      /// <summary>Миграция v31: целевая длина конструктивного элемента и сохранённый FEM-слепок.</summary>
      void MigrateV31()
      {
         if (!ColumnExists("fem_members", "target_mesh_length_m"))
            MigExec("ALTER TABLE fem_members ADD COLUMN target_mesh_length_m REAL");

         if (TableExists("fem_elements") && ColumnExists("fem_elements", "elem_type"))
         {
            MigExec("""
               INSERT INTO fem_members
                  (schema_id, elem_tag, elem_type, node_ids_json, section_tag, material_tag,
                   thickness_m, cross_section_id, gj_strategy, gj_manual_value,
                   gj_torsion_task_id, target_mesh_length_m)
               SELECT legacy.schema_id, legacy.elem_tag, legacy.elem_type, legacy.node_ids_json,
                      legacy.section_tag, legacy.material_tag, legacy.thickness_m,
                      NULL, 'manual', NULL, NULL, NULL
               FROM fem_elements AS legacy
               WHERE NOT EXISTS
                  (SELECT 1 FROM fem_members AS current
                   WHERE current.schema_id = legacy.schema_id
                     AND current.elem_tag = legacy.elem_tag)
               """);

            var backupTable = "fem_elements_legacy_v30";
            for (var suffix = 2; TableExists(backupTable); suffix++)
               backupTable = $"fem_elements_legacy_v30_{suffix}";
            MigExec($"ALTER TABLE fem_elements RENAME TO {backupTable}");
         }

         MigExec("""
            CREATE TABLE IF NOT EXISTS fem_mesh_nodes (
                id                INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id         INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                node_tag          TEXT NOT NULL DEFAULT '',
                x                 REAL NOT NULL DEFAULT 0,
                y                 REAL NOT NULL DEFAULT 0,
                z                 REAL NOT NULL DEFAULT 0,
                source_node_tag   TEXT,
                source_member_tag TEXT
            );
            CREATE TABLE IF NOT EXISTS fem_elements (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id          INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                elem_tag           TEXT NOT NULL DEFAULT '',
                node_ids_json      TEXT NOT NULL DEFAULT '[]',
                source_member_tag  TEXT,
                cross_section_id   INTEGER REFERENCES cross_sections(id),
                gj_strategy        TEXT NOT NULL DEFAULT 'manual',
                gj_manual_value    REAL,
                gj_torsion_task_id INTEGER REFERENCES calc_tasks(id)
            );
            """);
      }

      /// <summary>Миграция v32: именованные определения загружений FEM.</summary>
      void MigrateV32()
      {
         MigExec("""
            CREATE TABLE IF NOT EXISTS fem_load_definitions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag TEXT NOT NULL DEFAULT '',
                description TEXT,
                expression_json TEXT NOT NULL DEFAULT '{}',
                source_kind TEXT NOT NULL DEFAULT 'manual',
                combination_type TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_fem_load_definitions_schema_tag
                ON fem_load_definitions(schema_id, tag);
         """);
      }

      /// <summary>
      /// Миграция v33: восстанавливает thickness_m в конструктивных элементах.
      ///
      /// Ранние версии v30 могли оставлять базу с отметкой актуальной версии,
      /// но без этого столбца, если перестройка fem_members была прервана.
      /// </summary>
      void MigrateV33()
      {
         if (!ColumnExists("fem_members", "thickness_m"))
            MigExec("ALTER TABLE fem_members ADD COLUMN thickness_m REAL");
      }

      /// <summary>
      /// Миграция v34: FemMember получает собственные свойства цели проверки
      /// (plate_section_id, force_set_id, design_params_json) — как у FemMemberGroup, но для
      /// одиночного конструктивного элемента. fem_checks получает element_id (альтернатива
      /// member_id для проверки одного элемента без группы). force_sets получает
      /// source_element_id (аналог source_member_id, для наборов усилий одного элемента).
      /// </summary>
      void MigrateV34()
      {
         if (!ColumnExists("fem_members", "plate_section_id"))
            MigExec("ALTER TABLE fem_members ADD COLUMN plate_section_id INTEGER REFERENCES plate_sections(id)");
         if (!ColumnExists("fem_members", "force_set_id"))
            MigExec("ALTER TABLE fem_members ADD COLUMN force_set_id INTEGER REFERENCES force_sets(id)");
         if (!ColumnExists("fem_members", "design_params_json"))
            MigExec("ALTER TABLE fem_members ADD COLUMN design_params_json TEXT");
         if (!ColumnExists("fem_checks", "element_id"))
            MigExec("ALTER TABLE fem_checks ADD COLUMN element_id INTEGER");
         if (!ColumnExists("force_sets", "source_element_id"))
            MigExec("ALTER TABLE force_sets ADD COLUMN source_element_id INTEGER");
      }

      /// <summary>
      /// Миграция v35: fem_elements получает elem_type/section_tag/material_tag/thickness_m —
      /// чтобы представлять не только 2-узловые стержни (дискретизированные из конструктивной
      /// модели), но и 3/4-узловые пластинчатые КЭ, импортированные напрямую из SCAD/Lira.
      /// </summary>
      void MigrateV35()
      {
         if (!ColumnExists("fem_elements", "elem_type"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN elem_type TEXT NOT NULL DEFAULT 'beam'");
         if (!ColumnExists("fem_elements", "section_tag"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN section_tag TEXT");
         if (!ColumnExists("fem_elements", "material_tag"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN material_tag TEXT");
         if (!ColumnExists("fem_elements", "thickness_m"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN thickness_m REAL");
      }

      /// <summary>Миграция v36: rotation_deg (β-угол локальных осей) в fem_members.</summary>
      void MigrateV36()
      {
         if (!ColumnExists("fem_members", "rotation_deg"))
            MigExec("ALTER TABLE fem_members ADD COLUMN rotation_deg REAL NOT NULL DEFAULT 0");
      }

      /// <summary>Миграция v37: распределённые нагрузки на конструктивных стержнях.</summary>
      void MigrateV37()
      {
         MigExec("""
            CREATE TABLE IF NOT EXISTS fem_member_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                member_id INTEGER NOT NULL REFERENCES fem_members(id) ON DELETE CASCADE,
                coordinate_system TEXT NOT NULL DEFAULT 'local',
                distribution_type TEXT NOT NULL DEFAULT 'uniform',
                start_offset_m REAL NOT NULL DEFAULT 0,
                end_offset_m REAL NOT NULL DEFAULT 0,
                qx_start REAL NOT NULL DEFAULT 0,
                qy_start REAL NOT NULL DEFAULT 0,
                qz_start REAL NOT NULL DEFAULT 0,
                qx_end REAL NOT NULL DEFAULT 0,
                qy_end REAL NOT NULL DEFAULT 0,
                qz_end REAL NOT NULL DEFAULT 0
            );
         """);
      }

      /// <summary>Миграция v38: сосредоточенные нагрузки (момент) на конструктивных стержнях.</summary>
      void MigrateV38()
      {
         if (!ColumnExists("fem_member_loads", "mx"))
            MigExec("ALTER TABLE fem_member_loads ADD COLUMN mx REAL NOT NULL DEFAULT 0");
         if (!ColumnExists("fem_member_loads", "my"))
            MigExec("ALTER TABLE fem_member_loads ADD COLUMN my REAL NOT NULL DEFAULT 0");
         if (!ColumnExists("fem_member_loads", "mz"))
            MigExec("ALTER TABLE fem_member_loads ADD COLUMN mz REAL NOT NULL DEFAULT 0");
      }

      /// <summary>Миграция v39: статические заданные перемещения и повороты узлов.</summary>
      void MigrateV39()
      {
         MigExec("""
            CREATE TABLE IF NOT EXISTS fem_kinematic_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                node_id INTEGER NOT NULL REFERENCES fem_nodes(id) ON DELETE CASCADE,
                dof INTEGER NOT NULL,
                value REAL NOT NULL DEFAULT 0,
                UNIQUE(load_case_id, node_id, dof)
            );
         """);
      }

      /// <summary>Миграция v40: таблица planar_regions + planar_region_id/kind/kind_source на fem_members.</summary>
      void MigrateV40()
      {
         MigExec("""
            CREATE TABLE IF NOT EXISTS planar_regions (
                id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id           INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                tag                 TEXT NOT NULL DEFAULT '',
                wkt                 TEXT NOT NULL DEFAULT '',
                frame_origin_x      REAL NOT NULL DEFAULT 0,
                frame_origin_y      REAL NOT NULL DEFAULT 0,
                frame_origin_z      REAL NOT NULL DEFAULT 0,
                frame_local_x_x     REAL NOT NULL DEFAULT 1,
                frame_local_x_y     REAL NOT NULL DEFAULT 0,
                frame_local_x_z     REAL NOT NULL DEFAULT 0,
                frame_local_y_x     REAL NOT NULL DEFAULT 0,
                frame_local_y_y     REAL NOT NULL DEFAULT 1,
                frame_local_y_z     REAL NOT NULL DEFAULT 0,
                frame_local_z_x     REAL NOT NULL DEFAULT 0,
                frame_local_z_y     REAL NOT NULL DEFAULT 0,
                frame_local_z_z     REAL NOT NULL DEFAULT 1,
                frame_is_recovered  INTEGER NOT NULL DEFAULT 1,
                source_contour_id   INTEGER REFERENCES contours(id),
                geometry_fingerprint TEXT NOT NULL DEFAULT '',
                boundary_segments_json TEXT NOT NULL DEFAULT '[]'
            );
         """);

         if (!ColumnExists("fem_members", "planar_region_id"))
            MigExec("ALTER TABLE fem_members ADD COLUMN planar_region_id INTEGER REFERENCES planar_regions(id)");
         if (!ColumnExists("fem_members", "kind"))
            MigExec("ALTER TABLE fem_members ADD COLUMN kind TEXT");
         if (!ColumnExists("fem_members", "kind_source"))
            MigExec("ALTER TABLE fem_members ADD COLUMN kind_source TEXT NOT NULL DEFAULT 'auto'");
      }

      /// <summary>Миграция v41: rebar_zones_json в plate_sections (PlateRebarField.Zones).</summary>
      void MigrateV41()
      {
         if (!ColumnExists("plate_sections", "rebar_zones_json"))
            MigExec("ALTER TABLE plate_sections ADD COLUMN rebar_zones_json TEXT NOT NULL DEFAULT '[]'");
      }

      /// <summary>Миграция v42: rebar_zones_json в planar_regions (перенесено с PlateSection —
      /// зоны армирования привязаны к геометрии региона, не к переиспользуемому сечению).</summary>
      void MigrateV42()
      {
         if (!ColumnExists("planar_regions", "rebar_zones_json"))
            MigExec("ALTER TABLE planar_regions ADD COLUMN rebar_zones_json TEXT NOT NULL DEFAULT '[]'");
      }

      /// <summary>Миграция v43: rebar_section_grid_step в planar_regions, generated_for_region_id
      /// в plate_sections — генерация секций-комбинаций по пробной сетке точек (срез 4).</summary>
       void MigrateV43()
       {
          if (!ColumnExists("planar_regions", "rebar_section_grid_step"))
             MigExec("ALTER TABLE planar_regions ADD COLUMN rebar_section_grid_step REAL NOT NULL DEFAULT 0.3");
          if (!ColumnExists("plate_sections", "generated_for_region_id"))
             MigExec("ALTER TABLE plate_sections ADD COLUMN generated_for_region_id INTEGER REFERENCES planar_regions(id)");
       }

       /// <summary>Миграция v44: отдельные производные Gmsh-снимки плоских регионов.</summary>
        void MigrateV44() => EnsurePlanarMeshTables();

        /// <summary>Миграция v45: отображения исходных граничных сегментов на рёбра сетки.</summary>
        void MigrateV45() => EnsurePlanarMeshTables();

        /// <summary>Миграция v46: mesh_max_element_size_m в planar_regions (срез 2 Gmsh-сетки —
        /// единственная per-region настройка сетки).</summary>
       void MigrateV46()
       {
           if (!ColumnExists("planar_regions", "mesh_max_element_size_m"))
               MigExec("ALTER TABLE planar_regions ADD COLUMN mesh_max_element_size_m REAL NOT NULL DEFAULT 0.2");
       }

       /// <summary>Миграция v47: внутренние constraint-объекты и mappings MSH 4.1.</summary>
        void MigrateV47()
       {
           if (!ColumnExists("planar_regions", "constraint_objects_json"))
               MigExec("ALTER TABLE planar_regions ADD COLUMN constraint_objects_json TEXT NOT NULL DEFAULT '[]'");
           if (!ColumnExists("planar_mesh_snapshots", "mesh_format_version"))
               MigExec("ALTER TABLE planar_mesh_snapshots ADD COLUMN mesh_format_version TEXT NOT NULL DEFAULT 'msh22'");
           if (!ColumnExists("planar_mesh_snapshots", "entity_provenance_json"))
               MigExec("ALTER TABLE planar_mesh_snapshots ADD COLUMN entity_provenance_json TEXT NOT NULL DEFAULT '[]'");
            EnsurePlanarConstraintMappingTable();
        }

        /// <summary>Миграция v48: source provenance derived constraint mappings.</summary>
         void MigrateV48()
         {
             if (!ColumnExists("planar_mesh_constraint_mappings", "source_references_json"))
                 MigExec("ALTER TABLE planar_mesh_constraint_mappings ADD COLUMN source_references_json TEXT NOT NULL DEFAULT '[]'");
             if (!ColumnExists("planar_mesh_constraint_mappings", "structural_relations_json"))
                 MigExec("ALTER TABLE planar_mesh_constraint_mappings ADD COLUMN structural_relations_json TEXT NOT NULL DEFAULT '[]'");
         }

         /// <summary>Миграция v49: source connections и mappings двух независимых meshes.</summary>
         void MigrateV49() => EnsurePlanarConnectionTables();

         /// <summary>Миграция v51: сырые импортированные напряжения σx/σy/τxy для пластинчатых наборов усилий.</summary>
          void MigrateV51()
          {
             if (!ColumnExists("force_shell_items", "sigma_x"))
                 MigExec("ALTER TABLE force_shell_items ADD COLUMN sigma_x REAL");
             if (!ColumnExists("force_shell_items", "sigma_y"))
                 MigExec("ALTER TABLE force_shell_items ADD COLUMN sigma_y REAL");
              if (!ColumnExists("force_shell_items", "tau_xy"))
                  MigExec("ALTER TABLE force_shell_items ADD COLUMN tau_xy REAL");
          }

          /// <summary>Миграция v52: сохраняемые эквивалентные сечения полосы плиты.</summary>
          void MigrateV52() => MigExec("""
              CREATE TABLE IF NOT EXISTS equivalent_sections (
                  id                      INTEGER PRIMARY KEY AUTOINCREMENT,
                  num                     INTEGER NOT NULL DEFAULT 0,
                  tag                     TEXT NOT NULL DEFAULT '',
                  description             TEXT,
                  source_schema_id        INTEGER NOT NULL DEFAULT 0,
                  source_region_id        INTEGER NOT NULL DEFAULT 0,
                  source_plate_section_id INTEGER NOT NULL DEFAULT 0,
                  source_kind             TEXT NOT NULL DEFAULT 'PlateSectionTangentSnapshot',
                  reduction_policy        TEXT NOT NULL DEFAULT 'ConstitutiveIntegration',
                  width_integration_points INTEGER NOT NULL DEFAULT 2,
                  strip_json              TEXT NOT NULL DEFAULT '{}',
                  embedding_json          TEXT NOT NULL DEFAULT '{}',
                  linearization_json      TEXT NOT NULL DEFAULT '{}',
                  tangent_json            TEXT NOT NULL DEFAULT '[]',
                  diagnostics_json        TEXT NOT NULL DEFAULT '[]',
                  input_fingerprint       TEXT NOT NULL DEFAULT '',
                  result_fingerprint      TEXT NOT NULL DEFAULT '',
                  is_calculable           INTEGER NOT NULL DEFAULT 0,
                  is_stale                INTEGER NOT NULL DEFAULT 0
              );
          """);

          /// <summary>Миграция v53: провенанс/резолвер эквивалентного сечения — станция по
          /// длине полосы и снимок fingerprint исходного PlanarRegion.</summary>
          void MigrateV53()
          {
             if (!ColumnExists("equivalent_sections", "span_station_fraction"))
                MigExec("ALTER TABLE equivalent_sections ADD COLUMN span_station_fraction REAL NOT NULL DEFAULT 0.5");
             if (!ColumnExists("equivalent_sections", "source_region_fingerprint"))
                MigExec("ALTER TABLE equivalent_sections ADD COLUMN source_region_fingerprint TEXT NOT NULL DEFAULT ''");
          }

        void EnsurePlanarMeshTables()
       {
          MigExec("""
              CREATE TABLE IF NOT EXISTS planar_mesh_snapshots (
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  planar_region_id INTEGER NOT NULL REFERENCES planar_regions(id) ON DELETE CASCADE,
                  input_fingerprint TEXT NOT NULL,
                  is_calculable INTEGER NOT NULL DEFAULT 0,
                  settings_json TEXT NOT NULL DEFAULT '{}',
                  provenance_json TEXT NOT NULL DEFAULT '{}',
                  diagnostics_json TEXT NOT NULL DEFAULT '[]',
                  mesh_format_version TEXT NOT NULL DEFAULT 'msh22',
                  entity_provenance_json TEXT NOT NULL DEFAULT '[]'
             );
             CREATE INDEX IF NOT EXISTS idx_planar_mesh_snapshots_region_fingerprint
                 ON planar_mesh_snapshots(planar_region_id, input_fingerprint);
             CREATE TABLE IF NOT EXISTS planar_mesh_nodes (
                 id INTEGER PRIMARY KEY AUTOINCREMENT,
                 snapshot_id INTEGER NOT NULL REFERENCES planar_mesh_snapshots(id) ON DELETE CASCADE,
                 node_index INTEGER NOT NULL,
                 u REAL NOT NULL, v REAL NOT NULL, x REAL NOT NULL, y REAL NOT NULL, z REAL NOT NULL,
                 UNIQUE(snapshot_id, node_index)
             );
              CREATE TABLE IF NOT EXISTS planar_mesh_elements (
                 id INTEGER PRIMARY KEY AUTOINCREMENT,
                 snapshot_id INTEGER NOT NULL REFERENCES planar_mesh_snapshots(id) ON DELETE CASCADE,
                 element_index INTEGER NOT NULL,
                 kind INTEGER NOT NULL,
                 node_indices_json TEXT NOT NULL,
                  UNIQUE(snapshot_id, element_index)
              );
              CREATE TABLE IF NOT EXISTS planar_mesh_boundary_mappings (
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  snapshot_id INTEGER NOT NULL REFERENCES planar_mesh_snapshots(id) ON DELETE CASCADE,
                  loop INTEGER NOT NULL,
                  hole_index INTEGER NOT NULL,
                  start_vertex INTEGER NOT NULL,
                  end_vertex INTEGER NOT NULL,
                  node_indices_json TEXT NOT NULL,
                  UNIQUE(snapshot_id, loop, hole_index, start_vertex, end_vertex)
               );
            """);
           EnsurePlanarConstraintMappingTable();
       }

        void EnsurePlanarConstraintMappingTable()
        {
           MigExec("""
             CREATE TABLE IF NOT EXISTS planar_mesh_constraint_mappings (
                 id INTEGER PRIMARY KEY AUTOINCREMENT,
                 snapshot_id INTEGER NOT NULL REFERENCES planar_mesh_snapshots(id) ON DELETE CASCADE,
                 constraint_id TEXT NOT NULL,
                 point_node_indices_json TEXT NOT NULL DEFAULT '[]',
                 ordered_curve_edges_json TEXT NOT NULL DEFAULT '[]',
                 curve_element_indices_json TEXT NOT NULL DEFAULT '[]',
                 region_node_indices_json TEXT NOT NULL DEFAULT '[]',
                  region_element_indices_json TEXT NOT NULL DEFAULT '[]',
                  entity_provenance_json TEXT NOT NULL DEFAULT '[]',
                  diagnostics_json TEXT NOT NULL DEFAULT '[]',
                  source_references_json TEXT NOT NULL DEFAULT '[]',
                  structural_relations_json TEXT NOT NULL DEFAULT '[]',
                  UNIQUE(snapshot_id, constraint_id)
             );
           """);
        }

        void EnsurePlanarConnectionTables()
        {
           MigExec("""
              CREATE TABLE IF NOT EXISTS planar_connections (
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  region_a_id INTEGER NOT NULL REFERENCES planar_regions(id) ON DELETE CASCADE,
                  region_b_id INTEGER NOT NULL REFERENCES planar_regions(id) ON DELETE CASCADE,
                  tag TEXT NOT NULL DEFAULT '',
                  locus_a_json TEXT NOT NULL DEFAULT '{}',
                  locus_b_json TEXT NOT NULL DEFAULT '{}',
                  mesh_mode INTEGER NOT NULL DEFAULT 1,
                  matching_tolerance_m REAL NOT NULL DEFAULT 1e-8,
                  fingerprint TEXT NOT NULL DEFAULT ''
              );
              CREATE INDEX IF NOT EXISTS idx_planar_connections_region_a
                  ON planar_connections(region_a_id);
              CREATE INDEX IF NOT EXISTS idx_planar_connections_region_b
                  ON planar_connections(region_b_id);
              CREATE TABLE IF NOT EXISTS planar_connection_mappings (
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  connection_id INTEGER NOT NULL REFERENCES planar_connections(id) ON DELETE CASCADE,
                  snapshot_a_id INTEGER NOT NULL REFERENCES planar_mesh_snapshots(id) ON DELETE CASCADE,
                  snapshot_b_id INTEGER NOT NULL REFERENCES planar_mesh_snapshots(id) ON DELETE CASCADE,
                  connection_fingerprint TEXT NOT NULL DEFAULT '',
                  snapshot_a_fingerprint TEXT NOT NULL DEFAULT '',
                  snapshot_b_fingerprint TEXT NOT NULL DEFAULT '',
                  mesh_mode INTEGER NOT NULL DEFAULT 1,
                  mapping_json TEXT NOT NULL DEFAULT '{}',
                  diagnostics_json TEXT NOT NULL DEFAULT '[]',
                  is_calculable INTEGER NOT NULL DEFAULT 0,
                  UNIQUE(connection_id, snapshot_a_id, snapshot_b_id)
              );
              CREATE INDEX IF NOT EXISTS idx_planar_connection_mappings_connection
                  ON planar_connection_mappings(connection_id);
           """);
        }

      /// <summary>Миграция v26: tag, force_set_ids_json, calc_type_override в fem_checks.</summary>
      void MigrateV26()
      {
         if (!ColumnExists("fem_checks", "tag"))
            MigExec("ALTER TABLE fem_checks ADD COLUMN tag TEXT NOT NULL DEFAULT ''");
         if (!ColumnExists("fem_checks", "force_set_ids_json"))
            MigExec("ALTER TABLE fem_checks ADD COLUMN force_set_ids_json TEXT NOT NULL DEFAULT '[]'");
         if (!ColumnExists("fem_checks", "calc_type_override"))
            MigExec("ALTER TABLE fem_checks ADD COLUMN calc_type_override TEXT");
      }

      void MigrateV54() => MigExec("""
         CREATE TABLE IF NOT EXISTS material_area_closed_stirrup_groups (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             area_id INTEGER NOT NULL REFERENCES material_areas(id) ON DELETE CASCADE,
             material_id INTEGER NOT NULL REFERENCES materials(id),
             spacing_m REAL NOT NULL,
             offset_m REAL
         );
         CREATE TABLE IF NOT EXISTS material_area_closed_stirrup_loops (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             group_id INTEGER NOT NULL REFERENCES material_area_closed_stirrup_groups(id) ON DELETE CASCADE,
             centerline_wkt TEXT NOT NULL,
             bar_area_m2 REAL NOT NULL,
             bar_diameter_m REAL NOT NULL,
             source_json TEXT
         );
         """);

      /// <summary>Миграция v55: отступ группы и параметры построения элементов поперечного армирования.</summary>
      void MigrateV55()
      {
         if (!ColumnExists("material_area_closed_stirrup_groups", "offset_m"))
            MigExec("ALTER TABLE material_area_closed_stirrup_groups ADD COLUMN offset_m REAL");
         if (!ColumnExists("material_area_closed_stirrup_loops", "source_json"))
            MigExec("ALTER TABLE material_area_closed_stirrup_loops ADD COLUMN source_json TEXT");
      }

      /// <summary>
      /// Миграция v56: класс арматуры для огнестойкости и снимок входных данных
      /// теплового расчёта (СП 468 с Изм. № 1).
      /// </summary>
      void MigrateV56()
      {
         if (!ColumnExists("materials", "fire_rebar_class"))
            MigExec("ALTER TABLE materials ADD COLUMN fire_rebar_class TEXT NOT NULL DEFAULT ''");
         if (!ColumnExists("fire_thermal_results", "input_json"))
            MigExec("ALTER TABLE fire_thermal_results ADD COLUMN input_json TEXT");
         if (!ColumnExists("fire_thermal_results", "input_hash"))
            MigExec("ALTER TABLE fire_thermal_results ADD COLUMN input_hash TEXT");
         if (!ColumnExists("fire_thermal_results", "snapshot_count"))
            MigExec("ALTER TABLE fire_thermal_results ADD COLUMN snapshot_count INTEGER");
         if (!ColumnExists("fire_thermal_results", "duration_min"))
            MigExec("ALTER TABLE fire_thermal_results ADD COLUMN duration_min REAL");
      }

      /// <summary>Миграция v57: извлечённые прямые стержневые субмодели и их provenance.</summary>
      void MigrateV57() => EnsureSubmodelExtractionTables();

      /// <summary>Миграция v58: источник параметрического ЖБ-сечения и представление арматуры.</summary>
      void MigrateV58()
      {
         if (!ColumnExists("material_areas", "rebar_representation"))
            MigExec("ALTER TABLE material_areas ADD COLUMN rebar_representation INTEGER NOT NULL DEFAULT 0");
         if (!ColumnExists("material_areas", "idealized_axis"))
            MigExec("ALTER TABLE material_areas ADD COLUMN idealized_axis TEXT");
         MigExec("""
            CREATE TABLE IF NOT EXISTS parametric_rc_sections (
               section_id INTEGER PRIMARY KEY REFERENCES cross_sections(id) ON DELETE CASCADE,
               definition_version INTEGER NOT NULL,
               generator_version INTEGER NOT NULL,
               definition_json TEXT NOT NULL,
               generated_fingerprint TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS parametric_rc_generated_areas (
               section_id INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
               area_id INTEGER NOT NULL REFERENCES material_areas(id),
               PRIMARY KEY(section_id, area_id)
            );
         """);
      }

      /// <summary>Создаёт таблицы извлечения субмодели и её неизменяемого provenance.</summary>
      void EnsureSubmodelExtractionTables() => MigExec("""
         CREATE TABLE IF NOT EXISTS submodel_extractions (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             parent_schema_id INTEGER NOT NULL REFERENCES fem_schemas(id),
             submodel_schema_id INTEGER NOT NULL UNIQUE REFERENCES fem_schemas(id),
             parent_analysis_id INTEGER NOT NULL REFERENCES fem_analyses(id),
             parent_result_id INTEGER NOT NULL REFERENCES calc_results(id),
             load_expression_json TEXT NOT NULL DEFAULT '{}',
             reference_scale REAL NOT NULL DEFAULT 1.0,
             tolerances_json TEXT NOT NULL DEFAULT '{}',
             metrics_json TEXT NOT NULL DEFAULT '{}',
             diagnostics_json TEXT NOT NULL DEFAULT '[]',
             created TEXT NOT NULL DEFAULT ''
         );
         CREATE TABLE IF NOT EXISTS submodel_extraction_nodes (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             extraction_id INTEGER NOT NULL REFERENCES submodel_extractions(id),
             submodel_node_id INTEGER NOT NULL REFERENCES fem_mesh_nodes(id),
             submodel_node_tag TEXT NOT NULL,
             parent_node_id INTEGER NOT NULL,
             parent_node_tag TEXT NOT NULL,
             x REAL NOT NULL, y REAL NOT NULL, z REAL NOT NULL,
             source_node_tag TEXT, source_member_tag TEXT,
             UNIQUE(extraction_id, submodel_node_id)
         );
         CREATE TABLE IF NOT EXISTS submodel_extraction_segments (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             extraction_id INTEGER NOT NULL REFERENCES submodel_extractions(id),
             ordinal INTEGER NOT NULL,
             submodel_element_id INTEGER NOT NULL REFERENCES fem_elements(id),
             submodel_element_tag TEXT NOT NULL,
             parent_element_id INTEGER NOT NULL,
             parent_element_tag TEXT NOT NULL,
             source_member_tag TEXT,
             is_reversed INTEGER NOT NULL,
             start_station_m REAL NOT NULL, end_station_m REAL NOT NULL,
             length_m REAL NOT NULL, angle_to_axis_deg REAL NOT NULL,
             beta_deg REAL NOT NULL, beta_source TEXT NOT NULL,
             UNIQUE(extraction_id, ordinal),
             UNIQUE(extraction_id, submodel_element_id)
         );
         CREATE INDEX IF NOT EXISTS idx_submodel_extractions_parent
             ON submodel_extractions(parent_schema_id);
         """);

      /// <summary>Миграция v59: граничные сценарии извлечённых субмоделей.</summary>
      void MigrateV59() => EnsureSubmodelBoundaryScenarioTable();

      /// <summary>Создаёт таблицу граничных сценариев субмодели (нагрузки и концевые действия при λ = 1).</summary>
      void EnsureSubmodelBoundaryScenarioTable() => MigExec("""
         CREATE TABLE IF NOT EXISTS submodel_boundary_scenarios (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             extraction_id INTEGER NOT NULL REFERENCES submodel_extractions(id),
             ordinal INTEGER NOT NULL DEFAULT 0,
             status TEXT NOT NULL,
             load_completeness TEXT NOT NULL,
             scenario_json TEXT NOT NULL,
             diagnostics_json TEXT NOT NULL DEFAULT '[]',
             created TEXT NOT NULL DEFAULT '',
             UNIQUE(extraction_id, ordinal)
         );
         """);

      /// <summary>Миграция v60: материализации граничных сценариев субмоделей.</summary>
      void MigrateV60() => EnsureSubmodelMaterializationTable();

      /// <summary>Создаёт таблицу материализаций: что построено в дочерней схеме из граничного сценария.</summary>
      void EnsureSubmodelMaterializationTable() => MigExec("""
         CREATE TABLE IF NOT EXISTS submodel_materializations (
             id INTEGER PRIMARY KEY AUTOINCREMENT,
             scenario_id INTEGER NOT NULL UNIQUE REFERENCES submodel_boundary_scenarios(id),
             plan_json TEXT NOT NULL,
             created TEXT NOT NULL DEFAULT ''
         );
         """);

      /// <summary>Файл ТЗА ЛИРЫ (.RBT), приложенный к импортированной FEM-схеме: хранится как есть,
      /// разбирается при использовании (LiraRbtReader).</summary>
      void EnsureFemSchemaReinforcementFileTable() => MigExec("""
         CREATE TABLE IF NOT EXISTS fem_schema_reinforcement_files (
             schema_id INTEGER PRIMARY KEY REFERENCES fem_schemas(id) ON DELETE CASCADE,
             file_name TEXT NOT NULL DEFAULT '',
             data BLOB NOT NULL
         );
         """);

      /// <summary>Файл подобранной ЛИРОЙ арматуры (*.asp), приложенный к импортированной FEM-схеме:
      /// хранится как есть, разбирается при использовании (LiraAspReader).</summary>
      void EnsureFemSchemaSelectedReinforcementFileTable() => MigExec("""
         CREATE TABLE IF NOT EXISTS fem_schema_selected_reinforcement_files (
             schema_id INTEGER PRIMARY KEY REFERENCES fem_schemas(id) ON DELETE CASCADE,
             file_name TEXT NOT NULL DEFAULT '',
             data BLOB NOT NULL
         );
         """);

      /// <summary>Миграция v70: индекс КЭ схемы по номеру. Без него обновления по номеру КЭ (жёсткости,
      /// номера ТЗА, оси выдачи, привязка к элементам из кБ) просматривали всю таблицу на каждый КЭ —
      /// на схеме из 33 тыс. КЭ это минуты в потоке интерфейса.</summary>
      void MigrateV70() =>
         MigExec("CREATE INDEX IF NOT EXISTS idx_fem_elements_schema_tag ON fem_elements(schema_id, elem_tag)");

      /// <summary>Миграция v71: путь к файлу проекта-источника схемы (.SPR SCAD) — для дозагрузки усилий
      /// без повторного выбора файла.</summary>
      void MigrateV71()
      {
         if (!ColumnExists("fem_schemas", "source_path"))
            MigExec("ALTER TABLE fem_schemas ADD COLUMN source_path TEXT");
      }

      /// <summary>Миграция v72: индексы строк наборов усилий по набору (set_id, num). Без них удаление
      /// и перезапись набора (DELETE … WHERE set_id) просматривали всю таблицу, а загрузка
      /// (ORDER BY set_id, num) сортировала её целиком — заметно на РСУ SCAD в миллионы строк.</summary>
      void MigrateV72() => MigExec("""
         CREATE INDEX IF NOT EXISTS idx_force_items_set_num ON force_items(set_id, num);
         CREATE INDEX IF NOT EXISTS idx_force_shell_items_set_num ON force_shell_items(set_id, num);
         """);

      /// <summary>Миграция v73: вложения схемы по видам (fem_schema_source_files) — подбор арматуры SCAD
      /// из плагина, ЖБ-группы SCAD.</summary>
      void MigrateV73() => EnsureFemSchemaSourceFileTable();

      /// <summary>Миграция v74: строки результатов проверок по КЭ — отдельной таблицей, а не в data_json
      /// (на РСУ SCAD результат одной проверки занимал около 1 ГБ JSON).</summary>
      void MigrateV74() => EnsureFemCheckRowTables();

      /// <summary>Миграция v75: индексы строк наборов усилий по номеру КЭ (set_id, source_elem_num) — проверка
      /// по КЭ читает строки РСУ порциями по диапазонам КЭ, а не весь набор.</summary>
      void MigrateV75() => MigExec("""
         CREATE INDEX IF NOT EXISTS idx_force_items_set_elem ON force_items(set_id, source_elem_num);
         CREATE INDEX IF NOT EXISTS idx_force_shell_items_set_elem ON force_shell_items(set_id, source_elem_num);
         """);

      /// <summary>Миграция v79: поворот сечения импортного стержня от осей конвенции OpenCS (оси SCAD/ЛИРЫ).</summary>
      void MigrateV79()
      {
         if (!ColumnExists("fem_elements", "beam_rotation_deg"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN beam_rotation_deg REAL");
      }

      /// <summary>Миграция v80: общие шаги сетки схемы (стержни, пластины). Шаг пластины, заданный прежде в её области,
      /// становится локальным шагом КонЭ (<c>fem_members.target_mesh_length_m</c>) — сетки не перестраиваются.</summary>
      void MigrateV80()
      {
         if (!ColumnExists("fem_schemas", "mesh_bar_step_m"))
            MigExec("ALTER TABLE fem_schemas ADD COLUMN mesh_bar_step_m REAL");
         if (!ColumnExists("fem_schemas", "mesh_plate_step_m"))
            MigExec("ALTER TABLE fem_schemas ADD COLUMN mesh_plate_step_m REAL");
         MigExec("""
            UPDATE fem_members SET target_mesh_length_m =
              (SELECT r.mesh_max_element_size_m FROM planar_regions r WHERE r.id = fem_members.planar_region_id)
            WHERE planar_region_id IS NOT NULL AND target_mesh_length_m IS NULL
              AND EXISTS (SELECT 1 FROM planar_regions r WHERE r.id = fem_members.planar_region_id);
            """);
      }

      readonly List<string> _migrationNotices = [];

      /// <summary>Сообщения пользователю от миграций при последнем открытии базы.</summary>
      public IReadOnlyList<string> MigrationNotices => _migrationNotices;

      /// <summary>
      /// Миграция v91: двухстадийные сечения заменены стадийными (части + история в задаче). Миграции
      /// данных нет — удаляются двухстадийные сечения, задачи two_stage_strain(_batch) и задачи на этих
      /// сечениях вместе с результатами; таблицы стадий удаляются. Сечения-«этап 1» остаются.
      /// </summary>
      void MigrateV91()
      {
         const string twoStageTasks = """
            SELECT id FROM calc_tasks
            WHERE kind IN ('two_stage_strain', 'two_stage_strain_batch')
               OR section_id IN (SELECT id FROM cross_sections WHERE type = 'two_stage')
            """;
         MigExec($"DELETE FROM calc_results WHERE task_id IN ({twoStageTasks})");
         MigExec($"DELETE FROM calc_tasks WHERE id IN ({twoStageTasks})");

         using var count = _connection.CreateCommand();
         count.CommandText = "SELECT COUNT(*) FROM cross_sections WHERE type = 'two_stage'";
         long removed = (long)count.ExecuteScalar()!;

         MigExec("DELETE FROM cross_section_areas WHERE section_id IN (SELECT id FROM cross_sections WHERE type = 'two_stage')");
         MigExec("DELETE FROM cross_sections WHERE type = 'two_stage'");
         MigExec("DROP TABLE IF EXISTS cross_section_stages");
         MigExec("DROP TABLE IF EXISTS cross_section_stage_kurvature");
         MigExec("""
            CREATE TABLE IF NOT EXISTS cross_section_parts (
                section_id INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
                part_index INTEGER NOT NULL, tag TEXT NOT NULL DEFAULT '',
                source_section_id INTEGER NULL REFERENCES cross_sections(id),
                PRIMARY KEY (section_id, part_index));
            CREATE TABLE IF NOT EXISTS cross_section_part_areas (
                section_id INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
                part_index INTEGER NOT NULL, area_id INTEGER NOT NULL, sort_order INTEGER NOT NULL DEFAULT 0);
            """);
         if (removed > 0)
            _migrationNotices.Add(string.Format(Loc.S("StagedSectionsRemovedNotice"), removed));
      }

      /// <summary>Миграция v90: параметры авто-АЖТ — флажок и порог угла схемы, режим/маска/вид/явный след стержня.</summary>
      void MigrateV90()
      {
         if (!ColumnExists("fem_schemas", "auto_rigid_junctions"))
            MigExec("ALTER TABLE fem_schemas ADD COLUMN auto_rigid_junctions INTEGER NOT NULL DEFAULT 1");
         if (!ColumnExists("fem_schemas", "rigid_junction_angle_deg"))
            MigExec("ALTER TABLE fem_schemas ADD COLUMN rigid_junction_angle_deg REAL NOT NULL DEFAULT 10");
         if (!ColumnExists("fem_members", "rigid_junction_mode"))
            MigExec("ALTER TABLE fem_members ADD COLUMN rigid_junction_mode TEXT");
         if (!ColumnExists("fem_members", "rigid_junction_mask"))
            MigExec("ALTER TABLE fem_members ADD COLUMN rigid_junction_mask INTEGER");
         if (!ColumnExists("fem_members", "rigid_junction_kind"))
            MigExec("ALTER TABLE fem_members ADD COLUMN rigid_junction_kind TEXT");
         if (!ColumnExists("fem_members", "rigid_junction_trace_json"))
            MigExec("ALTER TABLE fem_members ADD COLUMN rigid_junction_trace_json TEXT");
      }

      /// <summary>Миграция v101: признак фрагмента с сохранённой сеткой родителя у необрезанных КонЭ (спека
      /// 2026-11-10-fragment-keep-parent-mesh).</summary>
      void MigrateV101()
      {
         if (!ColumnExists("fem_schemas", "fragment_keep_parent_mesh"))
            MigExec("ALTER TABLE fem_schemas ADD COLUMN fragment_keep_parent_mesh INTEGER NOT NULL DEFAULT 0");
      }

      /// <summary>Миграция v100: imperfections в force_sets — несовершенства EN 1993-1-1 5.3 усилий второго порядка (теги загружений).</summary>
      void MigrateV100()
      {
         if (!ColumnExists("force_sets", "imperfections"))
            MigExec("ALTER TABLE force_sets ADD COLUMN imperfections TEXT");
      }

      /// <summary>Миграция v89: second_order в force_sets — усилия второго порядка (η в проверках по КЭ не применяется).</summary>
      void MigrateV89()
      {
         if (!ColumnExists("force_sets", "second_order"))
            MigExec("ALTER TABLE force_sets ADD COLUMN second_order INTEGER NOT NULL DEFAULT 0");
      }

      /// <summary>Миграция v87: доля длительной части загружения (пониженное значение по СП 20) для групп CL/NL.</summary>
      void MigrateV87()
      {
         if (!ColumnExists("fem_load_cases", "long_term_share"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN long_term_share REAL");
      }

      /// <summary>Миграция v85: ключ источника армирования полосы плиты (КЭ импортированной схемы:
      /// «assigned», «selected»); пусто — раскладка региона (мост импорта → полоса).</summary>
      void MigrateV85()
      {
         if (!ColumnExists("equivalent_sections", "rebar_source_key"))
            MigExec("ALTER TABLE equivalent_sections ADD COLUMN rebar_source_key TEXT NOT NULL DEFAULT ''");
      }

      /// <summary>Миграция v84: сохраняемые результаты нелинейного прогона полосы плиты (срез 8d).</summary>
      void MigrateV84() => MigExec("""
         CREATE TABLE IF NOT EXISTS strip_nonlinear_results (
             id                  INTEGER PRIMARY KEY AUTOINCREMENT,
             equivalent_section_id       INTEGER NOT NULL DEFAULT 0,
             created_utc             TEXT NOT NULL DEFAULT '',
             equivalent_input_fingerprint TEXT NOT NULL DEFAULT '',
             is_converged            INTEGER NOT NULL DEFAULT 0,
             result_json             TEXT NOT NULL DEFAULT '{}'
         );
         """);

      /// <summary>Миграция v83: жёсткости кручения и сдвига эквивалентного сечения полосы плиты и
      /// формулировка балки (срез 8b). Прежние записи — Эйлер–Бернулли с нулями.</summary>
      void MigrateV83()
      {
         if (!ColumnExists("equivalent_sections", "torsional_stiffness"))
            MigExec("ALTER TABLE equivalent_sections ADD COLUMN torsional_stiffness REAL NOT NULL DEFAULT 0");
         if (!ColumnExists("equivalent_sections", "shear_gay"))
            MigExec("ALTER TABLE equivalent_sections ADD COLUMN shear_gay REAL NOT NULL DEFAULT 0");
         if (!ColumnExists("equivalent_sections", "shear_gaz"))
            MigExec("ALTER TABLE equivalent_sections ADD COLUMN shear_gaz REAL NOT NULL DEFAULT 0");
         if (!ColumnExists("equivalent_sections", "beam_formulation"))
            MigExec("ALTER TABLE equivalent_sections ADD COLUMN beam_formulation TEXT NOT NULL DEFAULT 'EulerBernoulli'");
      }

      /// <summary>Миграция v82: вид жёсткого тела — «rigid» (жёсткое тело) или «coupled» (объединение перемещений ЛИРЫ).</summary>
      void MigrateV82()
      {
         if (!ColumnExists("fem_rigid_bodies", "kind"))
            MigExec("ALTER TABLE fem_rigid_bodies ADD COLUMN kind TEXT NOT NULL DEFAULT 'rigid'");
      }

      /// <summary>Миграция v78: граничные условия сеточного уровня — закрепления узлов сетки, пружины-«земля», жёсткие
      /// тела; у КЭ — освобождения концов стержня и коэффициент постели C1 пластины.</summary>
      void MigrateV78()
      {
         if (!ColumnExists("fem_elements", "release_i"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN release_i INTEGER");
         if (!ColumnExists("fem_elements", "release_j"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN release_j INTEGER");
         if (!ColumnExists("fem_elements", "foundation_c1"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN foundation_c1 REAL");
         MigExec("""
            CREATE TABLE IF NOT EXISTS fem_mesh_node_supports (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                node_tag TEXT NOT NULL,
                mask INTEGER NOT NULL DEFAULT 0,
                origin TEXT NOT NULL DEFAULT 'manual'
            );
            CREATE INDEX IF NOT EXISTS idx_fem_mesh_node_supports_schema ON fem_mesh_node_supports(schema_id);
            CREATE TABLE IF NOT EXISTS fem_springs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                target_kind TEXT NOT NULL DEFAULT 'mesh_node',
                node_tag TEXT NOT NULL,
                kx REAL NOT NULL DEFAULT 0,
                ky REAL NOT NULL DEFAULT 0,
                kz REAL NOT NULL DEFAULT 0,
                kux REAL NOT NULL DEFAULT 0,
                kuy REAL NOT NULL DEFAULT 0,
                kuz REAL NOT NULL DEFAULT 0,
                origin TEXT NOT NULL DEFAULT 'manual',
                source_elem_tag TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_fem_springs_schema ON fem_springs(schema_id);
            CREATE TABLE IF NOT EXISTS fem_rigid_bodies (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                master_node_tag TEXT NOT NULL,
                slave_node_tags_json TEXT NOT NULL DEFAULT '[]',
                mask INTEGER NOT NULL DEFAULT 63,
                origin TEXT NOT NULL DEFAULT 'manual',
                source_elem_tag TEXT,
                kind TEXT NOT NULL DEFAULT 'rigid'
            );
            CREATE INDEX IF NOT EXISTS idx_fem_rigid_bodies_schema ON fem_rigid_bodies(schema_id);
            """);
      }

      /// <summary>Миграция v77: нагрузки сеточного уровня (на КЭ и на узлы сетки), собственный вес загружения, его
      /// происхождение и номер в источнике.</summary>
      void MigrateV77()
      {
         if (!ColumnExists("fem_load_cases", "self_weight_factor"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN self_weight_factor REAL");
         if (!ColumnExists("fem_load_cases", "origin"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN origin TEXT NOT NULL DEFAULT 'manual'");
         if (!ColumnExists("fem_load_cases", "source_load_num"))
            MigExec("ALTER TABLE fem_load_cases ADD COLUMN source_load_num INTEGER");
         MigExec("""
            CREATE TABLE IF NOT EXISTS fem_element_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                origin TEXT NOT NULL DEFAULT 'manual',
                target_kind TEXT NOT NULL DEFAULT 'elements',
                target_tags_json TEXT NOT NULL DEFAULT '[]',
                group_id INTEGER,
                load_kind TEXT NOT NULL DEFAULT 'uniform',
                coordinate_system TEXT NOT NULL DEFAULT 'global',
                axis TEXT NOT NULL DEFAULT 'z',
                values_json TEXT NOT NULL DEFAULT '[]',
                geometry_json TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_fem_element_loads_schema_case ON fem_element_loads(schema_id, load_case_id);
            CREATE TABLE IF NOT EXISTS fem_mesh_node_loads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
                load_case_id INTEGER NOT NULL REFERENCES fem_load_cases(id) ON DELETE CASCADE,
                mesh_node_tag TEXT NOT NULL,
                origin TEXT NOT NULL DEFAULT 'manual',
                fx REAL NOT NULL DEFAULT 0,
                fy REAL NOT NULL DEFAULT 0,
                fz REAL NOT NULL DEFAULT 0,
                mx REAL NOT NULL DEFAULT 0,
                my REAL NOT NULL DEFAULT 0,
                mz REAL NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_fem_mesh_node_loads_schema_case ON fem_mesh_node_loads(schema_id, load_case_id);
            """);
      }

      /// <summary>Миграция v76: вид группы (kind: mesh — номера КЭ сетки, members — теги КонЭ), происхождение
      /// (origin), теги состава строками, коды типов вместо русских имён. Вид старых групп — по прежнему
      /// правилу <c>FemCheckScope.ForGroup</c>: группа КонЭ, только если все её теги — теги КонЭ схемы.</summary>
      void MigrateV76()
      {
         if (!ColumnExists("fem_member_groups", "kind"))
            MigExec("ALTER TABLE fem_member_groups ADD COLUMN kind TEXT NOT NULL DEFAULT 'members'");
         if (!ColumnExists("fem_member_groups", "origin"))
            MigExec("ALTER TABLE fem_member_groups ADD COLUMN origin TEXT NOT NULL DEFAULT 'manual'");
         // Сетка схем SCAD до v76 сохранялась с origin='generated' (v66 исправил только ЛИРУ); КЭ, привязанные
         // к конструктивному элементу, — дискретизация, их не трогаем.
         MigExec("""
            UPDATE fem_elements SET origin='imported'
            WHERE origin<>'imported' AND source_member_tag IS NULL
              AND schema_id IN (SELECT id FROM fem_schemas WHERE source_type='scad');
            UPDATE fem_mesh_nodes SET origin='imported'
            WHERE origin<>'imported' AND source_member_tag IS NULL AND source_node_tag IS NULL
              AND schema_id IN (SELECT id FROM fem_schemas WHERE source_type='scad');
            """);

         var memberTags = new Dictionary<int, HashSet<string>>();
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = "SELECT schema_id, elem_tag FROM fem_members";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               if (!memberTags.TryGetValue(r.GetInt32(0), out var set))
                  memberTags[r.GetInt32(0)] = set = new HashSet<string>(StringComparer.Ordinal);
               set.Add(r.GetString(1));
            }
         }
         var groups = new List<(int Id, int SchemaId, string? Type, string Json, string? Source)>();
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = """
               SELECT g.id, g.schema_id, g.member_type, g.member_tags_json, s.source_type
               FROM fem_member_groups g LEFT JOIN fem_schemas s ON s.id=g.schema_id
               """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
               groups.Add((r.GetInt32(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2),
                  r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
         }
         using var update = _connection.CreateCommand();
         update.CommandText = """
            UPDATE fem_member_groups SET kind=@kind, origin=@origin, member_type=@type, member_tags_json=@tags
            WHERE id=@id
            """;
         foreach (var g in groups)
         {
            var tags = CScore.Fem.FemMemberGroup.ParseTags(g.Json);
            bool imported = g.Source is "lira" or "scad";
            bool isMembers = tags.Count > 0
               ? memberTags.TryGetValue(g.SchemaId, out var set) && tags.All(set.Contains)
               : !imported;
            string kind = isMembers ? CScore.Fem.FemMemberGroup.KindMembers : CScore.Fem.FemMemberGroup.KindMesh;
            string origin = !isMembers && imported
               ? CScore.Fem.FemMemberGroup.ImportOrigin(g.Source!)
               : CScore.Fem.FemMemberGroup.OriginManual;
            update.Parameters.Clear();
            update.Parameters.AddWithValue("@kind", kind);
            update.Parameters.AddWithValue("@origin", origin);
            update.Parameters.AddWithValue("@type", (object?)CScore.Fem.FemMemberTypes.Normalize(g.Type) ?? DBNull.Value);
            update.Parameters.AddWithValue("@tags", JsonSerializer.Serialize(tags));
            update.Parameters.AddWithValue("@id", g.Id);
            update.ExecuteNonQuery();
         }
      }

      /// <summary>Вложения FEM-схемы по видам (<see cref="FemSchemaSourceFileKind"/>): файлы и данные
      /// программы-источника, хранятся как есть и разбираются при использовании.</summary>
      void EnsureFemSchemaSourceFileTable() => MigExec("""
         CREATE TABLE IF NOT EXISTS fem_schema_source_files (
             schema_id INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
             kind TEXT NOT NULL,
             file_name TEXT NOT NULL DEFAULT '',
             data BLOB NOT NULL,
             imported_at TEXT NOT NULL DEFAULT '',
             PRIMARY KEY (schema_id, kind)
         );
         """);

      /// <summary>Миграция v68: угол согласования местных осей пластинчатых КЭ (оси выдачи усилий ЛИРЫ).</summary>
      void MigrateV68()
      {
         if (!ColumnExists("fem_elements", "local_axis_angle_deg"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN local_axis_angle_deg REAL");
      }

      /// <summary>Миграция v67: явный номер КЭ и сечения внешней схемы у строк наборов усилий
      /// (source_elem_num, source_section_num). У строк импортированных наборов заполняется разбором
      /// метки («э.12 с1 к3», «12_С1_К3», «127-1»). Наборы усилий стержней OpenSees переводятся
      /// с source_member_id (группа) на source_element_id (конструктивный элемент).</summary>
      void MigrateV67()
      {
         foreach (string table in (string[])["force_items", "force_shell_items"])
         {
            if (!ColumnExists(table, "source_elem_num"))
               MigExec($"ALTER TABLE {table} ADD COLUMN source_elem_num INTEGER");
            if (!ColumnExists(table, "source_section_num"))
               MigExec($"ALTER TABLE {table} ADD COLUMN source_section_num INTEGER");

            var rows = new List<(int Id, int Elem, int? Section)>();
            var cmd = _connection.CreateCommand();
            cmd.CommandText = $"""
               SELECT i.id, i.label, s.source_type FROM {table} i
               JOIN force_sets s ON s.id = i.set_id
               WHERE s.source_type IS NOT NULL AND i.source_elem_num IS NULL
               """;
            using (var reader = cmd.ExecuteReader())
            {
               while (reader.Read())
               {
                  bool liraHtml = reader.GetString(2) == "lira";
                  if (CScore.Import.ForceRowSourceParser.TryParse(reader.GetString(1), out int elem, out int? sec, liraHtml))
                     rows.Add((reader.GetInt32(0), elem, sec));
               }
            }

            var upd = _connection.CreateCommand();
            upd.CommandText = $"UPDATE {table} SET source_elem_num=$e, source_section_num=$s WHERE id=$id";
            var pe  = upd.Parameters.Add("$e", SqliteType.Integer);
            var ps  = upd.Parameters.Add("$s", SqliteType.Integer);
            var pid = upd.Parameters.Add("$id", SqliteType.Integer);
            foreach (var (id, elem, sec) in rows)
            {
               pe.Value  = elem;
               ps.Value  = (object?)sec ?? DBNull.Value;
               pid.Value = id;
               upd.ExecuteNonQuery();
            }
         }

         // Наборы усилий стержня из расчёта OpenSees хранили id конструктивного элемента в
         // source_member_id — колонке группы. Переносим в source_element_id; признак такого набора —
         // source_element_tag совпадает с тегом элемента с этим id в той же схеме.
         MigExec("""
            UPDATE force_sets
               SET source_element_id = source_member_id, source_member_id = NULL
             WHERE source_element_id IS NULL AND source_member_id IS NOT NULL
               AND source_element_tag IS NOT NULL
               AND EXISTS (SELECT 1 FROM fem_members m
                            WHERE m.id = force_sets.source_member_id
                              AND m.schema_id = force_sets.source_schema_id
                              AND m.elem_tag = force_sets.source_element_tag)
            """);
      }

      /// <summary>Миграция v66: элементы с импортированной сеткой (mesh_source), происхождение строк сетки
      /// (origin: сетка схем ЛИРЫ — imported) и таблица кБ ЛИРЫ при схеме.</summary>
      void MigrateV66()
      {
         if (!ColumnExists("fem_members", "mesh_source"))
            MigExec("ALTER TABLE fem_members ADD COLUMN mesh_source TEXT NOT NULL DEFAULT 'generated'");
         if (!ColumnExists("fem_elements", "origin"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN origin TEXT NOT NULL DEFAULT 'generated'");
         if (!ColumnExists("fem_mesh_nodes", "origin"))
            MigExec("ALTER TABLE fem_mesh_nodes ADD COLUMN origin TEXT NOT NULL DEFAULT 'generated'");
         MigExec("""
            UPDATE fem_elements   SET origin='imported' WHERE schema_id IN (SELECT id FROM fem_schemas WHERE source_type='lira');
            UPDATE fem_mesh_nodes SET origin='imported' WHERE schema_id IN (SELECT id FROM fem_schemas WHERE source_type='lira');
            """);
         EnsureFemSchemaConstructiveBlockTable();
      }

      /// <summary>Конструктивные блоки ЛИРЫ (таблица 31) импортированной схемы — для преобразования в
      /// конструктивные элементы по выбору пользователя.</summary>
      void EnsureFemSchemaConstructiveBlockTable() => MigExec("""
         CREATE TABLE IF NOT EXISTS fem_schema_constructive_blocks (
             schema_id        INTEGER NOT NULL REFERENCES fem_schemas(id) ON DELETE CASCADE,
             block_id         INTEGER NOT NULL,
             type             TEXT NOT NULL DEFAULT '',
             floor            TEXT NOT NULL DEFAULT '',
             mark             TEXT NOT NULL DEFAULT '',
             comment          TEXT NOT NULL DEFAULT '',
             element_ids_json TEXT NOT NULL DEFAULT '[]',
             PRIMARY KEY (schema_id, block_id)
         );
         """);

      /// <summary>Миграция v65: файл подобранной арматуры ЛИРЫ (*.asp) при схеме.</summary>
      void MigrateV65() => EnsureFemSchemaSelectedReinforcementFileTable();

      /// <summary>Миграция v64: ТЗА ЛИРЫ у КЭ сетки и файл описаний ТЗА при схеме.</summary>
      void MigrateV64()
      {
         if (!ColumnExists("fem_elements", "reinforcement_type_ids"))
            MigExec("ALTER TABLE fem_elements ADD COLUMN reinforcement_type_ids TEXT");
         EnsureFemSchemaReinforcementFileTable();
      }

      /// <summary>Миграция v61: источник параметрического стального сечения («Параметрические МК»).</summary>
      void MigrateV61() => MigExec("""
         CREATE TABLE IF NOT EXISTS parametric_steel_sections (
             section_id INTEGER PRIMARY KEY REFERENCES cross_sections(id) ON DELETE CASCADE,
             definition_version INTEGER NOT NULL,
             generator_version INTEGER NOT NULL,
             definition_json TEXT NOT NULL,
             generated_fingerprint TEXT NOT NULL
         );
         CREATE TABLE IF NOT EXISTS parametric_steel_generated_areas (
             section_id INTEGER NOT NULL REFERENCES cross_sections(id) ON DELETE CASCADE,
             area_id INTEGER NOT NULL REFERENCES material_areas(id),
             PRIMARY KEY(section_id, area_id)
         );
         """);

      /// <summary>
      /// Миграция v62: один тепловой расчёт на огневое сечение. Выбранный в огневых задачах
      /// момент температурного поля переводится из номера снимка во время (номер после
      /// пересчёта с другой длительностью указывал бы на другое время), затем у каждого
      /// огневого сечения остаётся только самый свежий расчёт.
      /// </summary>
      void MigrateV62()
      {
         if (TableExists("calc_tasks") && TableExists("fire_thermal_results"))
            MigrateFireTaskSnapshotsToTime();

         if (TableExists("fire_thermal_results"))
            MigExec("""
               DELETE FROM fire_thermal_results
               WHERE id NOT IN (SELECT MAX(id) FROM fire_thermal_results GROUP BY fire_section_id);
               CREATE UNIQUE INDEX IF NOT EXISTS ux_fire_thermal_results_section
                  ON fire_thermal_results(fire_section_id);
               """);
      }

      /// <summary>
      /// <c>snapshot_index</c> ≥ 0 в params_json огневых задач → <c>snapshot_time_min</c> по
      /// времени снимка расчёта, на который ссылалась задача. Расчёт не найден или не
      /// читается — момент сбрасывается на конец расчёта.
      /// </summary>
      void MigrateFireTaskSnapshotsToTime()
      {
         var rows = new List<(long Id, string Json)>();
         using (var sel = _connection.CreateCommand())
         {
            sel.CommandText = """
               SELECT id, params_json FROM calc_tasks
               WHERE kind IN ('fire_r_check','fire_r_check_batch','fire_thermal_curvature')
               """;
            using var r = sel.ExecuteReader();
            while (r.Read())
               if (!r.IsDBNull(1)) rows.Add((r.GetInt64(0), r.GetString(1)));
         }

         foreach (var (id, json) in rows)
         {
            System.Text.Json.Nodes.JsonObject? obj;
            try { obj = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject; }
            catch (JsonException) { continue; }
            if (obj is null) continue;

            int snapshotIndex = obj["snapshot_index"] is { } si && si.GetValueKind() == JsonValueKind.Number
               ? si.GetValue<int>() : -1;
            if (snapshotIndex < 0) continue;

            int thermalId = obj["thermal_result_id"] is { } ti && ti.GetValueKind() == JsonValueKind.Number
               ? ti.GetValue<int>() : 0;
            double? timeMin = null;
            if (thermalId > 0)
            {
               try
               {
                  using var blobCmd = _connection.CreateCommand();
                  blobCmd.CommandText = "SELECT blob FROM fire_thermal_results WHERE id=@id";
                  blobCmd.Parameters.AddWithValue("@id", thermalId);
                  if (blobCmd.ExecuteScalar() is byte[] blob)
                  {
                     var thermal = FireThermalBlobCodec.Unpack(blob);
                     if (snapshotIndex < thermal.TimesMin.Length)
                        timeMin = thermal.TimesMin[snapshotIndex];
                  }
               }
               catch (Exception ex) when (ex is not SqliteException)
               {
                  // Повреждённый BLOB — момент сбрасывается на конец расчёта.
               }
            }

            obj["snapshot_index"] = -1;
            if (timeMin is double t) obj["snapshot_time_min"] = t;
            else obj.Remove("snapshot_time_min");

            using var upd = _connection.CreateCommand();
            upd.CommandText = "UPDATE calc_tasks SET params_json=@p WHERE id=@id";
            upd.Parameters.AddWithValue("@p", obj.ToJsonString());
            upd.Parameters.AddWithValue("@id", id);
            upd.ExecuteNonQuery();
         }
      }

      /// <summary>
      /// Миграция v63: исправление модуля Eb,τ (и εb1, εbt1) в характеристиках NL бетонов,
      /// созданных из ошибочного справочника (см. <see cref="ConcreteLongTermModulusRepair"/>).
      /// </summary>
      void MigrateV63()
      {
         var fixes = new List<(int Id, string Json)>();
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, chars_json FROM materials WHERE type = $type";
         cmd.Parameters.AddWithValue("$type", (int)MatType.Concrete);
         using (var reader = cmd.ExecuteReader())
         {
            while (reader.Read())
            {
               var chars = JsonSerializer.Deserialize<List<MaterialChars>>(reader.GetString(1), _jsonSettings);
               if (chars != null && ConcreteLongTermModulusRepair.TryRepair(chars))
                  fixes.Add((reader.GetInt32(0), JsonSerializer.Serialize(chars, _jsonSettings)));
            }
         }

         foreach (var (id, json) in fixes)
         {
            var upd = _connection.CreateCommand();
            upd.CommandText = "UPDATE materials SET chars_json = $chars WHERE id = $id";
            upd.Parameters.AddWithValue("$chars", json);
            upd.Parameters.AddWithValue("$id", id);
            upd.ExecuteNonQuery();
         }
      }

      /// <summary>Миграция v24: plate_section_id в fem_members.</summary>
      void MigrateV24()
      {
         if (!ColumnExists("fem_members", "plate_section_id"))
            MigExec("ALTER TABLE fem_members ADD COLUMN plate_section_id INTEGER REFERENCES plate_sections(id)");
      }

      public void ChangeDatabase(string dataSource)
      {
          CheckpointAndClose();
          DeleteWalShm(_dataSource);
          _dataSource = dataSource;
          RepairWal(dataSource);
          DeleteWalShm(dataSource);
          _connection = new SqliteConnection($"Data Source={dataSource}");
          try
          {
             _connection.Open();
          }

           catch (SqliteException ex) when (ex.SqliteErrorCode == 26)
          {
             _connection.Dispose();
             throw new Exception("File is not a valid SQLite database. It may have been corrupted during a previous save operation.");
          }
          SetDeleteJournalMode();
          EnsureCreated();
          EnsurePlanarMeshTables();
          Migrate();
      }

      /// <summary>
      /// Закрывает текущее соединение, удаляет файл newPath и открывает его заново как пустую БД.
      /// Используется при создании нового проекта, в том числе когда newPath уже открыт.
      /// </summary>
      public void ReinitializeDatabase(string newPath)
      {
          CheckpointAndClose();
          DeleteWalShm(_dataSource);
          if (File.Exists(newPath)) File.Delete(newPath);
          DeleteWalShm(newPath);
          _dataSource = newPath;
          _connection = new SqliteConnection($"Data Source={newPath}");
          _connection.Open();
          SetDeleteJournalMode();
           EnsureCreated();
           EnsurePlanarMeshTables();
           EnsurePlanarConnectionTables();
           Migrate();
      }
      /// </summary>
      static void RepairWal(string dbPath)
      {
         if (!File.Exists(dbPath)) return;
         try
         {
            using var conn = new SqliteConnection($"Data Source={dbPath}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            cmd.ExecuteNonQuery();
            conn.Close();
         }
         catch { }
         DeleteWalShm(dbPath);
      }

      private void CheckpointAndClose()
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
         cmd.ExecuteNonQuery();
         _connection.Close();
         SqliteConnection.ClearPool(_connection);
         _connection.Dispose();
      }

      static void DeleteWalShm(string dbPath)
      {
         try { if (File.Exists(dbPath + "-wal")) File.Delete(dbPath + "-wal"); } catch { }
         try { if (File.Exists(dbPath + "-shm")) File.Delete(dbPath + "-shm"); } catch { }
      }

      public void SaveAs(string newPath)
      {
         SaveAll();
         CheckpointAndClose();
         DeleteWalShm(_dataSource);
         File.Copy(_dataSource, newPath, overwrite: true);
         DeleteWalShm(newPath);
         _dataSource = newPath;
         _connection = new SqliteConnection($"Data Source={newPath}");
         _connection.Open();
         SetDeleteJournalMode();
         EnsureCreated();
         Migrate();
      }

      public void SaveAll()
      {
         if (_pendingSave.HasFlag(SaveCategory.Materials))
         {
            foreach (var m in Materials) SaveMaterial(m);
         }
         if (_pendingSave.HasFlag(SaveCategory.Contours))
         {
            foreach (var c in Contours) SaveContour(c);
         }
         if (_pendingSave.HasFlag(SaveCategory.Circles))
         {
            foreach (var c in Circles) SaveCircle(c);
         }
         if (_pendingSave.HasFlag(SaveCategory.Diagrams))
         {
            foreach (var d in Diagrams) SaveDiagram(d);
         }
         if (_pendingSave.HasFlag(SaveCategory.CrossSections))
         {
            foreach (var sec in CrossSections) SaveCrossSection(sec);
         }
         foreach (var fs in ForceSets)
         {
            if (fs.IsModified)
               SaveForceSet(fs);
         }
          if (_pendingSave.HasFlag(SaveCategory.PlateSections))
          {
             foreach (var ps in PlateSections) SavePlateSection(ps);
          }
          if (_pendingSave.HasFlag(SaveCategory.EquivalentSections))
          {
             foreach (var es in EquivalentSections) SaveEquivalentSection(es);
          }
         if (_pendingSave.HasFlag(SaveCategory.FireSections))
         {
            foreach (var fire in FireSections) SaveFireSection(fire);
         }
         if (_pendingSave.HasFlag(SaveCategory.CalcTasks))
         {
            foreach (var ct in CalcTasks) SaveCalcTask(ct);
         }
         ClearPendingSave();
      }

      /// <summary>Есть ли несохранённые изменения, требующие SaveAll.</summary>
      public bool NeedsSave =>
         _pendingSave != SaveCategory.None || ForceSets.Any(fs => fs.IsModified);

      public void MarkPending(SaveCategory category) => _pendingSave |= category;

      public void ClearPendingSave()
      {
         _pendingSave = SaveCategory.None;
         foreach (var fs in ForceSets)
            fs.IsModified = false;
      }

      internal void ClearCollections()
      {
         Materials.Clear();
         MaterialChars.Clear();
         Contours.Clear();
         Points.Clear();
         Circles.Clear();
         Fibers.Clear();
         Diagrams.Clear();
         CrossSections.Clear();
         ForceSets.Clear();
          PlateSections.Clear();
          EquivalentSections.Clear();
          StripNonlinearResults.Clear();
         FireSections.Clear();
         MaterialAreas.Clear();
         CalcTasks.Clear();
         CalcResults.Clear();
         FemSchemas.Clear();
         FemChecks.Clear();
         GroundSites.Clear();
      }

      #region Load

      /// <summary>
      /// Загружает все данные из базы данных в ObservableCollection-коллекции.
      /// Вызывать после создания сервиса, перед использованием данных.
      /// </summary>
      public void LoadAll()
      {
         LoadMaterials();
         LoadCircles();
         LoadContours();
         LoadDiagrams();
         LoadMaterialAreas();
         ResolveReferencesForStandaloneAreas();
         LoadCrossSections();
         ResolveReferencesForCrossSections();
         LoadForceSets();
          LoadPlateSections();
          LoadEquivalentSections();
          LoadStripNonlinearResults();
         LoadFireSections();
         LoadCalcTasks();
         LoadCalcResults();
         LoadFemSchemas();
         LoadFemChecks();
         LoadGroundSites();
      }

      void LoadMaterials()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, type, tag, description, e, chars_json, aggregate_type, base_type, custom_diagram_ids, fire_rebar_class FROM materials ORDER BY id";
         using var reader = cmd.ExecuteReader();
         while (reader.Read())
         {
            var m = new Material
            {
               Id = reader.GetInt32(0),
               Type = (MatType)reader.GetInt32(1),
               Tag = reader.GetString(2),
               Description = reader.GetString(3),
               E = reader.GetDouble(4),
               AggregateType    = reader.IsDBNull(6) ? "silicate" : reader.GetString(6),
               BaseType         = reader.IsDBNull(7) ? MatType.None : (MatType)reader.GetInt32(7),
               FireRebarClass   = reader.IsDBNull(9) ? "" : reader.GetString(9)
            };
            var customIdsJson = reader.IsDBNull(8) ? "{}" : reader.GetString(8);
            var customIds     = JsonSerializer.Deserialize<Dictionary<CalcType, int>>(customIdsJson, _jsonSettings);
            if (customIds != null) m.CustomDiagramIds = customIds;
            var charsJson = reader.GetString(5);
             var chars = JsonSerializer.Deserialize<List<MaterialChars>>(charsJson, _jsonSettings);
            if (chars != null && chars.Count == 4)
               m.MaterialChars = chars;
            Materials.Add(m);
            foreach (var c in m.MaterialChars)
               MaterialChars.Add(c);
         }
      }

      void LoadCircles()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, tag, x, y, diameter, radius, area, type, num, geometry_set FROM circles ORDER BY id";
         using var reader = cmd.ExecuteReader();
         while (reader.Read())
         {
            var cp = new CircleP
            {
               Id = reader.GetInt32(0),
               Tag = reader.GetString(1),
               X = reader.GetDouble(2),
               Y = reader.GetDouble(3),
               Diameter = reader.GetDouble(4),
               Radius = reader.GetDouble(5),
               Area = reader.GetDouble(6),
               Type = (PointType)reader.GetInt32(7),
               Num = reader.GetInt32(8)
            };
            if (!reader.IsDBNull(9)) cp.GeometrySet = reader.GetString(9);
            Circles.Add(cp);
         }
      }

      void LoadContours()
      {
         var cmd = _connection.CreateCommand();
          cmd.CommandText = "SELECT id, tag, wkt, type, geometry_set, points_json FROM contours ORDER BY id";
          using var reader = cmd.ExecuteReader();
          while (reader.Read())
          {
             var c = new Contour
             {
                Id = reader.GetInt32(0),
                Tag = reader.IsDBNull(1) ? "" : reader.GetString(1)
             };
             c.WKT = reader.IsDBNull(2) ? "" : reader.GetString(2);
            if (!string.IsNullOrEmpty(c.WKT))
            {
               WktHelper.ParseWKTPolygon(c.WKT, out var ox, out var oy, out _, out _);
               c.X = ox; c.Y = oy;
            }
            c.Type = (ContourType)reader.GetInt32(3);
            if (!reader.IsDBNull(4)) c.GeometrySet = reader.GetString(4);
            var pointsJson = reader.GetString(5);
             var points = JsonSerializer.Deserialize<List<StressPoint>>(pointsJson, _jsonSettings);
            if (points != null)
               foreach (var p in points) { p.Contour = c; c.Points.Add(p); }
            if (c.X.Count == 0 && c.Points.Count >= 4)
               c.PointsToXYs();
            Contours.Add(c);
            foreach (var p in c.Points) Points.Add(p);
         }
      }

      void LoadCrossSections()
      {
         CrossSections.Clear();

         var sections = new Dictionary<int, CrossSection>();
          using (var cmd = _connection.CreateCommand())
          {
            cmd.CommandText = "SELECT id, num, tag, description, type FROM cross_sections ORDER BY num";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               CrossSection cs = r.GetString(4) == "staged" ? new StagedSection() : new CrossSection();
               cs.Id = r.GetInt32(0);
               cs.Num = r.GetInt32(1);
               cs.Tag = r.GetString(2);
               cs.Description = r.IsDBNull(3) ? null : r.GetString(3);
               sections[cs.Id] = cs;
            }
         }

         // Связываем секции с областями из пула через junction-таблицу
         var poolAreaDict = MaterialAreas.ToDictionary(a => a.Id);
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = """
               SELECT section_id, area_id FROM cross_section_areas
               ORDER BY section_id, sort_order
            """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               int sId = r.GetInt32(0), aId = r.GetInt32(1);
               if (sections.TryGetValue(sId, out var sec) && poolAreaDict.TryGetValue(aId, out var area))
                  sec.Areas.Add(area);
            }
         }

         // Части стадийных сечений: ссылка на сечение-источник (живой список его областей) или свои области.
         var parts = new Dictionary<(int Section, int Part), SectionPart>();
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = "SELECT section_id, part_index, tag, source_section_id FROM cross_section_parts ORDER BY section_id, part_index";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               if (!sections.TryGetValue(r.GetInt32(0), out var sec) || sec is not StagedSection st) continue;
               var part = new SectionPart
               {
                  Index = r.GetInt32(1),
                  Tag = r.GetString(2),
                  SourceSectionId = r.IsDBNull(3) ? null : r.GetInt32(3),
               };
               if (part.SourceSectionId is int srcId && sections.TryGetValue(srcId, out var src))
                  part.Areas = src.Areas;
               st.Parts.Add(part);
               parts[(st.Id, part.Index)] = part;
            }
         }
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = "SELECT section_id, part_index, area_id FROM cross_section_part_areas ORDER BY section_id, part_index, sort_order";
            using var r = cmd.ExecuteReader();
            while (r.Read())
               if (parts.TryGetValue((r.GetInt32(0), r.GetInt32(1)), out var part) && part.SourceSectionId is null
                   && poolAreaDict.TryGetValue(r.GetInt32(2), out var area))
                  part.Areas.Add(area);
         }
         foreach (var st in sections.Values.OfType<StagedSection>())
            st.SyncAreas();

         foreach (var sec in sections.Values)
            CrossSections.Add(sec);
      }

      void ResolveReferencesForCrossSections()
      {
         // Материалы и диаграммы областей уже разрешены в пуле (ResolveReferencesForStandaloneAreas).
         // Вызываем ResolveAndBuildDiagramms для правильной привязки HostArea внутри сечения.
         var calc = LoadCalcSettings();
         foreach (var sec in CrossSections)
         {
            sec.ResolveAndBuildDiagramms(calc.Sp63DescEtaMin, pool: Diagrams,
               rebarDifferentialDiagram: calc.RebarDifferentialDiagram, ekbEtaMin: calc.EkbDescEtaMin);
         }
      }

      void ResolveReferencesForStandaloneAreas()
      {
         var calc = LoadCalcSettings();
         foreach (var area in MaterialAreas)
         {
            area.Material = Materials.FirstOrDefault(m => m.Id == area.MaterialId);
            if (area.HostAreaId != null)
               area.HostArea = MaterialAreas.FirstOrDefault(a => a.Id == area.HostAreaId);
            if (area.PoolContourId != null)
            {
               var pc = Contours.FirstOrDefault(c => c.Id == area.PoolContourId);
               if (pc != null)
               {
                  area.PoolContour = pc;
                  area.Hull = pc;
               }
            }
            area.ResolveAndBuildDiagramms(calc.Sp63DescEtaMin, pool: Diagrams,
               rebarDifferentialDiagram: calc.RebarDifferentialDiagram, ekbEtaMin: calc.EkbDescEtaMin);
         }
      }

      void LoadDiagrams()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, tag, type, material_type, calc_type, spline_data_json FROM diagrams ORDER BY id";
         using var reader = cmd.ExecuteReader();
         while (reader.Read())
         {
            var id = reader.GetInt32(0);
            var tag = reader.GetString(1);
            var type = (DiagrammType)reader.GetInt32(2);
            var matType = (MatType)reader.GetInt32(3);
            var calcType = (CalcType)reader.GetInt32(4);
            var splineJson = reader.GetString(5);
             var sd = JsonSerializer.Deserialize<SplineDataJson>(splineJson, _jsonSettings);
            var d = new Diagramm
            {
               Id = id,
               Tag = tag,
               Type = type,
               MaterialType = matType,
               CalcType = calcType,
             Ic = RebuildSpline(sd?.Compression)!,
                It = RebuildSpline(sd?.Tension)!,
               CharacteristicStrains = sd?.CharacteristicStrains ?? new List<double>()
            };
            Diagrams.Add(d);
         }
      }

      static ISpline? RebuildSpline(SplineBranchJson? branch)
      {
         if (branch?.X == null || branch.Y == null) return null;
         return branch.SplineType == "HSpline" && branch.DY != null
            ? new HSpline(branch.X, branch.Y, branch.DY)
            : new LSpline(branch.X, branch.Y) as ISpline;
      }

      #endregion

      #region Save

      public void SaveDiagram(Diagramm d)
      {
         var sd = new SplineDataJson
         {
            Compression = ExtractSpline(d.Ic),
            Tension = ExtractSpline(d.It),
            CharacteristicStrains = d.CharacteristicStrains
         };
          var splineJson = JsonSerializer.Serialize(sd, _jsonSettings);
         var cmd = _connection.CreateCommand();
          if (d.Id == 0)
          {
             cmd.CommandText = @"INSERT INTO diagrams (tag, type, material_type, calc_type, spline_data_json)
                                 VALUES ($tag, $type, $mt, $ct, $spl);
                                 SELECT last_insert_rowid();";
          }
          else
          {
             cmd.CommandText = @"UPDATE diagrams SET tag=$tag, type=$type, material_type=$mt,
                                 calc_type=$ct, spline_data_json=$spl WHERE id=$id";
             cmd.Parameters.AddWithValue("$id", d.Id);
          }
          cmd.Parameters.AddWithValue("$tag", d.Tag ?? "");
          cmd.Parameters.AddWithValue("$type", (int)d.Type);
          cmd.Parameters.AddWithValue("$mt", (int)d.MaterialType);
          cmd.Parameters.AddWithValue("$ct", (int)d.CalcType);
          cmd.Parameters.AddWithValue("$spl", splineJson);
         if (d.Id == 0)
            d.Id = Convert.ToInt32(cmd.ExecuteScalar());
         else
            cmd.ExecuteNonQuery();
      }

      public void DeleteDiagram(Diagramm d)
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM diagrams WHERE id=$id";
         cmd.Parameters.AddWithValue("$id", d.Id);
         cmd.ExecuteNonQuery();
      }

      static SplineBranchJson? ExtractSpline(ISpline? spline)
      {
         if (spline == null) return null;
         return new SplineBranchJson
         {
            SplineType = spline is HSpline ? "HSpline" : "LSpline",
            X = spline.X,
            Y = spline.Y,
            DY = spline.DY
         };
      }

      public void SaveMaterial(Material m)
      {
         var cmd = _connection.CreateCommand();
         if (m.Id == 0)
         {
            cmd.CommandText = @"INSERT INTO materials (type, tag, description, e, chars_json, aggregate_type, base_type, custom_diagram_ids, fire_rebar_class)
                               VALUES ($type, $tag, $desc, $e, $chars, $agg, $bt, $cdi, $frc);
                               SELECT last_insert_rowid();";
         }
         else
         {
            cmd.CommandText = @"UPDATE materials SET type=$type, tag=$tag, description=$desc, e=$e, chars_json=$chars,
                               aggregate_type=$agg, base_type=$bt, custom_diagram_ids=$cdi, fire_rebar_class=$frc
                               WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", m.Id);
         }
         cmd.Parameters.AddWithValue("$type", (int)m.Type);
         cmd.Parameters.AddWithValue("$tag", m.Tag ?? "");
         cmd.Parameters.AddWithValue("$desc", m.Description ?? "");
         cmd.Parameters.AddWithValue("$e", m.E);
          cmd.Parameters.AddWithValue("$chars", JsonSerializer.Serialize(m.MaterialChars, _jsonSettings));
         cmd.Parameters.AddWithValue("$agg", string.IsNullOrWhiteSpace(m.AggregateType) ? "silicate" : m.AggregateType);
         cmd.Parameters.AddWithValue("$bt",  (int)m.BaseType);
         cmd.Parameters.AddWithValue("$cdi", JsonSerializer.Serialize(m.CustomDiagramIds, _jsonSettings));
         cmd.Parameters.AddWithValue("$frc", m.FireRebarClass ?? "");
         if (m.Id == 0)
            m.Id = Convert.ToInt32(cmd.ExecuteScalar());
         else
            cmd.ExecuteNonQuery();
      }

      public void DeleteMaterial(Material m)
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM materials WHERE id=$id";
         cmd.Parameters.AddWithValue("$id", m.Id);
         cmd.ExecuteNonQuery();
         Materials.Remove(m);
         foreach (var chars in m.MaterialChars.ToList())
            MaterialChars.Remove(chars);
      }

      public void SaveContour(Contour c)
      {
         var cmd = _connection.CreateCommand();
         var pointsJson = JsonSerializer.Serialize(c.Points.ToList(), _jsonSettings);

          if (c.Id == 0)
          {
             cmd.CommandText = @"INSERT INTO contours (tag, wkt, type, geometry_set, points_json, regions_json)
                                VALUES ($tag, $wkt, $type, $gset, $pjson, '[]');
                                SELECT last_insert_rowid();";
          }
          else
          {
             cmd.CommandText = @"UPDATE contours SET tag=$tag, wkt=$wkt, type=$type, geometry_set=$gset,
                                points_json=$pjson WHERE id=$id";
             cmd.Parameters.AddWithValue("$id", c.Id);
          }
          cmd.Parameters.AddWithValue("$tag", c.Tag ?? "");
          cmd.Parameters.AddWithValue("$wkt", c.WKT ?? "");
          cmd.Parameters.AddWithValue("$type", (int)c.Type);
          cmd.Parameters.AddWithValue("$gset", (object?)c.GeometrySet ?? DBNull.Value);
          cmd.Parameters.AddWithValue("$pjson", pointsJson);
         if (c.Id == 0)
            c.Id = Convert.ToInt32(cmd.ExecuteScalar());
         else
            cmd.ExecuteNonQuery();
      }

      public void DeleteContour(Contour c)
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM contours WHERE id=$id";
         cmd.Parameters.AddWithValue("$id", c.Id);
         cmd.ExecuteNonQuery();
      }

      public void SaveCircle(CircleP c)
      {
         var cmd = _connection.CreateCommand();
         if (c.Id == 0)
         {
            cmd.CommandText = @"INSERT INTO circles (tag, x, y, diameter, radius, area, type, num, geometry_set)
                               VALUES ($tag, $x, $y, $dia, $rad, $area, $type, $num, $gset);
                               SELECT last_insert_rowid();";
         }
         else
         {
            cmd.CommandText = @"UPDATE circles SET tag=$tag, x=$x, y=$y, diameter=$dia, radius=$rad,
                               area=$area, type=$type, num=$num, geometry_set=$gset WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", c.Id);
         }
         cmd.Parameters.AddWithValue("$tag", c.Tag ?? "");
         cmd.Parameters.AddWithValue("$x", c.X);
         cmd.Parameters.AddWithValue("$y", c.Y);
         cmd.Parameters.AddWithValue("$dia", c.Diameter);
         cmd.Parameters.AddWithValue("$rad", c.Radius);
         cmd.Parameters.AddWithValue("$area", c.Area);
         cmd.Parameters.AddWithValue("$type", (int)c.Type);
         cmd.Parameters.AddWithValue("$num", c.Num);
         cmd.Parameters.AddWithValue("$gset", c.GeometrySet is null ? (object)DBNull.Value : c.GeometrySet);
         if (c.Id == 0)
            c.Id = Convert.ToInt32(cmd.ExecuteScalar());
         else
            cmd.ExecuteNonQuery();
      }

      public void DeleteCircle(CircleP c)
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM circles WHERE id=$id";
         cmd.Parameters.AddWithValue("$id", c.Id);
         cmd.ExecuteNonQuery();
      }

      public void SaveCrossSection(CrossSection section)
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            SaveCrossSectionCore(section);
            tx.Commit();
         }
         catch
         {
            tx.Rollback();
            throw;
         }
      }

      void SaveCrossSectionCore(CrossSection section)
      {
         using var cmd = _connection.CreateCommand();
         bool isNew = section.Id == 0;
         if (isNew)
         {
            cmd.CommandText = """
               INSERT INTO cross_sections (num, tag, description, type)
               VALUES (@num, @tag, @desc, @type);
               SELECT last_insert_rowid();
            """;
         }
         else
         {
            cmd.CommandText = """
               UPDATE cross_sections SET num=@num, tag=@tag, description=@desc, type=@type
               WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", section.Id);
         }
         cmd.Parameters.AddWithValue("@num", section.Num);
         cmd.Parameters.AddWithValue("@tag", section.Tag);
         cmd.Parameters.AddWithValue("@desc", (object?)section.Description ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@type", section is StagedSection ? "staged" : "simple");
         if (isNew) section.Id = (int)(long)cmd.ExecuteScalar()!;
         else cmd.ExecuteNonQuery();

         if (section is StagedSection staged)
            SaveStagedParts(staged);
         else
            SaveSectionAreaJunction(section); // список ссылок на области через junction-таблицу
      }

      /// <summary>Части стадийного сечения: ссылка на сечение-источник или собственные области пула.
      /// Объединённый список Areas в cross_section_areas не пишется — он собирается из частей.</summary>
      void SaveStagedParts(StagedSection staged)
      {
         using var del = _connection.CreateCommand();
         del.CommandText = """
            DELETE FROM cross_section_areas      WHERE section_id = @sid;
            DELETE FROM cross_section_part_areas WHERE section_id = @sid;
            DELETE FROM cross_section_parts      WHERE section_id = @sid;
         """;
         del.Parameters.AddWithValue("@sid", staged.Id);
         del.ExecuteNonQuery();
         for (int p = 0; p < staged.Parts.Count; p++)
         {
            var part = staged.Parts[p];
            part.Index = p;
            using var ins = _connection.CreateCommand();
            ins.CommandText = "INSERT INTO cross_section_parts (section_id, part_index, tag, source_section_id) VALUES (@sid, @pi, @tag, @src)";
            ins.Parameters.AddWithValue("@sid", staged.Id);
            ins.Parameters.AddWithValue("@pi", p);
            ins.Parameters.AddWithValue("@tag", part.Tag ?? "");
            ins.Parameters.AddWithValue("@src", (object?)part.SourceSectionId ?? DBNull.Value);
            ins.ExecuteNonQuery();
            if (part.SourceSectionId != null) continue;
            for (int i = 0; i < part.Areas.Count; i++)
            {
               if (part.Areas[i].Id == 0) continue; // область не сохранена в пуле — пропускаем
               using var pa = _connection.CreateCommand();
               pa.CommandText = "INSERT INTO cross_section_part_areas (section_id, part_index, area_id, sort_order) VALUES (@sid, @pi, @aid, @ord)";
               pa.Parameters.AddWithValue("@sid", staged.Id);
               pa.Parameters.AddWithValue("@pi", p);
               pa.Parameters.AddWithValue("@aid", part.Areas[i].Id);
               pa.Parameters.AddWithValue("@ord", i);
               pa.ExecuteNonQuery();
            }
         }
      }

      void SaveSectionAreaJunction(CrossSection section)
      {
         using var delCmd = _connection.CreateCommand();
         delCmd.CommandText = "DELETE FROM cross_section_areas WHERE section_id = @sid";
         delCmd.Parameters.AddWithValue("@sid", section.Id);
         delCmd.ExecuteNonQuery();

         for (int i = 0; i < section.Areas.Count; i++)
         {
            var area = section.Areas[i];
            if (area.Id == 0) continue; // область не сохранена в пуле — пропускаем
            using var ins = _connection.CreateCommand();
            ins.CommandText = """
               INSERT OR IGNORE INTO cross_section_areas (section_id, area_id, sort_order)
               VALUES (@sid, @aid, @ord);
            """;
            ins.Parameters.AddWithValue("@sid", section.Id);
            ins.Parameters.AddWithValue("@aid", area.Id);
            ins.Parameters.AddWithValue("@ord", i);
            ins.ExecuteNonQuery();
         }
      }

      /// <summary>Стадийные сечения, у которых часть ссылается на сечение <paramref name="sectionId"/>.</summary>
      public IReadOnlyList<StagedSection> SectionsUsingAsPart(int sectionId) =>
         CrossSections.OfType<StagedSection>()
            .Where(s => s.Parts.Any(p => p.SourceSectionId == sectionId)).ToList();

      /// <summary>Удаляет сечение и его дочерние строки (те же ON DELETE CASCADE в схеме, что
      /// не выполняются при PRAGMA foreign_keys=OFF — см. DeleteFemSchema).</summary>
      public void DeleteCrossSection(CrossSection section)
      {
         if (section.Id == 0) return;
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM cross_section_part_areas        WHERE section_id=@id;
               DELETE FROM cross_section_parts             WHERE section_id=@id;
               DELETE FROM cross_section_areas             WHERE section_id=@id;
               DELETE FROM parametric_rc_generated_areas    WHERE section_id=@id;
               DELETE FROM parametric_rc_sections           WHERE section_id=@id;
               DELETE FROM parametric_steel_generated_areas WHERE section_id=@id;
               DELETE FROM parametric_steel_sections        WHERE section_id=@id;
               DELETE FROM cross_sections                  WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", section.Id);
            cmd.ExecuteNonQuery();
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         CrossSections.Remove(section);
      }

      #endregion

      #region ForceSets

      void LoadForceSets()
      {
         ForceSets.Clear();
         var sets = new Dictionary<int, ForceSet>();
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = "SELECT id, num, tag, description, kind, source_type, source_schema_id, source_element_tag, source_member_id, source_element_id, second_order, imperfections FROM force_sets ORDER BY num";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               var fs = new ForceSet
               {
                  Id               = r.GetInt32(0),
                  Num              = r.GetInt32(1),
                  Tag              = r.GetString(2),
                  Description      = r.IsDBNull(3) ? null : r.GetString(3),
                  Kind             = r.IsDBNull(4) ? "bar" : r.GetString(4),
                  SourceType       = r.IsDBNull(5) ? null : r.GetString(5),
                  SourceSchemaId   = r.IsDBNull(6) ? null : r.GetInt32(6),
                  SourceElementTag = r.IsDBNull(7) ? null : r.GetString(7),
                  SourceMemberId   = r.IsDBNull(8) ? null : r.GetInt32(8),
                  SourceElementId  = r.IsDBNull(9) ? null : r.GetInt32(9),
                  SecondOrder      = !r.IsDBNull(10) && r.GetInt32(10) != 0,
                  Imperfections    = r.IsDBNull(11) ? null : r.GetString(11)
               };
               sets[fs.Id] = fs;
            }
          }
         // Строки не читаются: только их число (наборы РСУ бывают в миллионы строк). Строки набора
         // читаются из БД при первом обращении — см. LoadRows.
         var counts = new Dictionary<int, int>();
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = """
               SELECT set_id, COUNT(*) FROM force_items GROUP BY set_id
               UNION ALL
               SELECT set_id, COUNT(*) FROM force_shell_items GROUP BY set_id
               """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
               counts[r.GetInt32(0)] = counts.GetValueOrDefault(r.GetInt32(0)) + r.GetInt32(1);
         }
         foreach (var fs in sets.Values)
            fs.AttachRowSource(this, counts.GetValueOrDefault(fs.Id));
         foreach (var fs in sets.Values)
         {
            fs.IsModified = false;
            ForceSets.Add(fs);
         }
      }

      public void SaveForceSet(ForceSet fs)
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            SaveForceSetCore(fs);
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
      }

      void SaveForceSetCore(ForceSet fs)
      {
         using var cmd = _connection.CreateCommand();
         bool isNew = fs.Id == 0;
         if (isNew)
         {
            cmd.CommandText = """
               INSERT INTO force_sets (num, tag, description, kind, source_type, source_schema_id, source_element_tag, source_member_id, source_element_id, second_order, imperfections)
               VALUES (@num, @tag, @desc, @kind, @stype, @ssid, @setag, @smid, @seid, @so, @imp);
               SELECT last_insert_rowid();
            """;
         }
         else
         {
            cmd.CommandText = """
               UPDATE force_sets SET num=@num, tag=@tag, description=@desc, kind=@kind,
               source_type=@stype, source_schema_id=@ssid, source_element_tag=@setag, source_member_id=@smid,
               source_element_id=@seid, second_order=@so, imperfections=@imp WHERE id=@id
            """;
            cmd.Parameters.AddWithValue("@id", fs.Id);
         }
         cmd.Parameters.AddWithValue("@num",   fs.Num);
         cmd.Parameters.AddWithValue("@tag",   fs.Tag);
         cmd.Parameters.AddWithValue("@desc",  (object?)fs.Description      ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@kind",  fs.Kind);
         cmd.Parameters.AddWithValue("@stype", (object?)fs.SourceType       ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@ssid",  (object?)fs.SourceSchemaId   ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@setag", (object?)fs.SourceElementTag ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@smid",  (object?)fs.SourceMemberId   ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@seid",  (object?)fs.SourceElementId  ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@so",    fs.SecondOrder ? 1 : 0);
         cmd.Parameters.AddWithValue("@imp",   string.IsNullOrEmpty(fs.Imperfections) ? DBNull.Value : (object)fs.Imperfections);
         if (isNew) fs.Id = (int)(long)cmd.ExecuteScalar()!;
         else cmd.ExecuteNonQuery();

         // Строки не загружались — в БД они те же: переписывать нечего (изменён только заголовок).
         if (!fs.RowsLoaded) { fs.IsModified = false; return; }

         using var delCmd = _connection.CreateCommand();
         delCmd.CommandText = "DELETE FROM force_items WHERE set_id = @sid";
         delCmd.Parameters.AddWithValue("@sid", fs.Id);
         delCmd.ExecuteNonQuery();

         for (int i = 0; i < fs.Items.Count; i++)
         {
            var item = fs.Items[i];
            item.Num = i + 1;
            using var ins = _connection.CreateCommand();
            // Сохраняем существующий id, чтобы CalcTask.ForceItemId оставался валидным
            if (item.Id != 0)
            {
               ins.CommandText = """
                  INSERT INTO force_items (id, set_id, num, label, n, mx, my, vx, vy, t, source_elem_num, source_section_num)
                  VALUES (@id, @sid, @num, @lbl, @n, @mx, @my, @vx, @vy, @t, @sen, @ssn);
                  SELECT last_insert_rowid();
               """;
               ins.Parameters.AddWithValue("@id", item.Id);
            }
            else
            {
               ins.CommandText = """
                  INSERT INTO force_items (set_id, num, label, n, mx, my, vx, vy, t, source_elem_num, source_section_num)
                  VALUES (@sid, @num, @lbl, @n, @mx, @my, @vx, @vy, @t, @sen, @ssn);
                  SELECT last_insert_rowid();
               """;
            }
            ins.Parameters.AddWithValue("@sid", fs.Id);
            ins.Parameters.AddWithValue("@num", item.Num);
            ins.Parameters.AddWithValue("@lbl", item.Label);
            ins.Parameters.AddWithValue("@n",   item.N);
            ins.Parameters.AddWithValue("@mx",  item.Mx);
            ins.Parameters.AddWithValue("@my",  item.My);
            ins.Parameters.AddWithValue("@vx",  item.Vx);
            ins.Parameters.AddWithValue("@vy",  item.Vy);
            ins.Parameters.AddWithValue("@t",   item.T);
            ins.Parameters.AddWithValue("@sen", (object?)item.SourceElementNum ?? DBNull.Value);
            ins.Parameters.AddWithValue("@ssn", (object?)item.SourceSectionNum ?? DBNull.Value);
            item.Id = (int)(long)ins.ExecuteScalar()!;
         }

         using var delShell = _connection.CreateCommand();
         delShell.CommandText = "DELETE FROM force_shell_items WHERE set_id = @sid";
         delShell.Parameters.AddWithValue("@sid", fs.Id);
         delShell.ExecuteNonQuery();

         for (int i = 0; i < fs.ShellItems.Count; i++)
         {
            var item = fs.ShellItems[i];
            item.Num = i + 1;
            using var ins = _connection.CreateCommand();
            if (item.Id != 0)
            {
               ins.CommandText = """
                  INSERT INTO force_shell_items (id, set_id, num, label, nx, ny, nxy, mx, my, mxy, qx, qy, sigma_x, sigma_y, tau_xy, source_elem_num, source_section_num)
                  VALUES (@id, @sid, @num, @lbl, @nx, @ny, @nxy, @mx, @my, @mxy, @qx, @qy, @sx, @sy, @txy, @sen, @ssn);
                  SELECT last_insert_rowid();
               """;
               ins.Parameters.AddWithValue("@id", item.Id);
            }
            else
            {
               ins.CommandText = """
                  INSERT INTO force_shell_items (set_id, num, label, nx, ny, nxy, mx, my, mxy, qx, qy, sigma_x, sigma_y, tau_xy, source_elem_num, source_section_num)
                  VALUES (@sid, @num, @lbl, @nx, @ny, @nxy, @mx, @my, @mxy, @qx, @qy, @sx, @sy, @txy, @sen, @ssn);
                  SELECT last_insert_rowid();
               """;
            }
            ins.Parameters.AddWithValue("@sid", fs.Id);
            ins.Parameters.AddWithValue("@num", item.Num);
            ins.Parameters.AddWithValue("@lbl", item.Label);
            ins.Parameters.AddWithValue("@nx",  item.Nx);
            ins.Parameters.AddWithValue("@ny",  item.Ny);
            ins.Parameters.AddWithValue("@nxy", item.Nxy);
            ins.Parameters.AddWithValue("@mx",  item.Mx);
            ins.Parameters.AddWithValue("@my",  item.My);
            ins.Parameters.AddWithValue("@mxy", item.Mxy);
            ins.Parameters.AddWithValue("@qx",  item.Qx);
            ins.Parameters.AddWithValue("@qy",  item.Qy);
            ins.Parameters.AddWithValue("@sx",  (object?)item.SigmaX ?? DBNull.Value);
            ins.Parameters.AddWithValue("@sy",  (object?)item.SigmaY ?? DBNull.Value);
            ins.Parameters.AddWithValue("@txy", (object?)item.TauXY  ?? DBNull.Value);
            ins.Parameters.AddWithValue("@sen", (object?)item.SourceElementNum ?? DBNull.Value);
            ins.Parameters.AddWithValue("@ssn", (object?)item.SourceSectionNum ?? DBNull.Value);
            item.Id = (int)(long)ins.ExecuteScalar()!;
         }
         fs.IsModified = false;
         fs.BindRowSource(this);
      }

      /// <summary>
      /// Удаляет набор усилий и его строки (force_items/force_shell_items) вручную — как и
      /// у DeleteFemSchema, ON DELETE CASCADE не выполняется при PRAGMA foreign_keys=OFF.
      /// </summary>
      public void DeleteForceSet(ForceSet fs)
      {
         if (fs.Id == 0) return;
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM force_items       WHERE set_id=@id;
               DELETE FROM force_shell_items WHERE set_id=@id;
               DELETE FROM force_sets        WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", fs.Id);
            cmd.ExecuteNonQuery();
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         ForceSets.Remove(fs);
      }

      #endregion

      #region Maintenance

      public void Vacuum()
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "VACUUM";
         cmd.ExecuteNonQuery();
      }

      public long GetDbSizeBytes()
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT page_count * page_size FROM pragma_page_count(), pragma_page_size()";
         return (long)(cmd.ExecuteScalar() ?? 0L);
      }

      #endregion

      #region PlateSections

      void LoadPlateSections()
      {
         PlateSections.Clear();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, num, tag, description, h, n_layers,
                   concrete_material_id, rebar_material_id,
                   tension_concrete, softening_model, softening_eps_c2,
                   plate_model, concrete_diagram_type, rebar_layers_json,
                   rebar_zones_json, generated_for_region_id
            FROM plate_sections ORDER BY num
         """;
         using var r = cmd.ExecuteReader();
         while (r.Read())
         {
            var ps = new PlateSection
            {
               Id                  = r.GetInt32(0),
               Num                 = r.GetInt32(1),
               Tag                 = r.GetString(2),
               H                   = r.GetDouble(4),
               NLayers             = r.GetInt32(5),
               ConcreteMaterialId  = r.GetInt32(6),
               RebarMaterialId     = r.GetInt32(7),
               TensionConcrete     = r.GetInt32(8) != 0,
               SofteningModel      = r.GetString(9),
               SofteningEpsC2      = r.GetDouble(10),
               PlateModel          = r.GetString(11),
               ConcreteDiagramType = Enum.TryParse<DiagrammType>(r.GetString(12), out var cdt)
                                     ? cdt : DiagrammType.L3,
               GeneratedForRegionId = r.IsDBNull(15) ? null : r.GetInt32(15),
            };
            var layersJson = r.GetString(13);
            var layers = JsonSerializer.Deserialize<List<PlateRebarLayer>>(layersJson, _jsonSettings);
            if (layers != null) ps.RebarLayers = layers;
            PlateSections.Add(ps);
         }
      }

      public void SavePlateSection(PlateSection ps)
      {
         var layersJson = JsonSerializer.Serialize(ps.RebarLayers, _jsonSettings);
         const string zonesJson = "[]"; // PlateSection.RebarZones удалено (см. PlanarRegion.RebarZones) — колонка мёртвая
         using var cmd = _connection.CreateCommand();
         bool isNew = ps.Id == 0;
         if (isNew)
         {
            cmd.CommandText = """
               INSERT INTO plate_sections
                  (num, tag, description, h, n_layers,
                   concrete_material_id, rebar_material_id,
                   tension_concrete, softening_model, softening_eps_c2,
                   plate_model, concrete_diagram_type, rebar_layers_json, rebar_zones_json,
                   generated_for_region_id)
               VALUES (@num,@tag,@desc,@h,@nl,@cmid,@rmid,@tc,@sm,@sec2,@pm,@cdtype,@rlj,@rzj,@gfrid);
               SELECT last_insert_rowid();
            """;
         }
         else
         {
            cmd.CommandText = """
               UPDATE plate_sections SET
                  num=@num, tag=@tag, description=@desc, h=@h, n_layers=@nl,
                  concrete_material_id=@cmid, rebar_material_id=@rmid,
                  tension_concrete=@tc, softening_model=@sm, softening_eps_c2=@sec2,
                  plate_model=@pm, concrete_diagram_type=@cdtype, rebar_layers_json=@rlj,
                  rebar_zones_json=@rzj, generated_for_region_id=@gfrid
               WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", ps.Id);
         }
         cmd.Parameters.AddWithValue("@num",  ps.Num);
         cmd.Parameters.AddWithValue("@tag",  ps.Tag);
         cmd.Parameters.AddWithValue("@desc", (object?)null ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@h",    ps.H);
         cmd.Parameters.AddWithValue("@nl",   ps.NLayers);
         cmd.Parameters.AddWithValue("@cmid", ps.ConcreteMaterialId);
         cmd.Parameters.AddWithValue("@rmid", ps.RebarMaterialId);
         cmd.Parameters.AddWithValue("@tc",   ps.TensionConcrete ? 1 : 0);
         cmd.Parameters.AddWithValue("@sm",   ps.SofteningModel);
         cmd.Parameters.AddWithValue("@sec2", ps.SofteningEpsC2);
         cmd.Parameters.AddWithValue("@pm",
            string.IsNullOrEmpty(ps.PlateModel) ? "layered" : ps.PlateModel);
         cmd.Parameters.AddWithValue("@cdtype", ps.ConcreteDiagramType.ToString());
         cmd.Parameters.AddWithValue("@rlj",  layersJson);
         cmd.Parameters.AddWithValue("@rzj",  zonesJson);
         cmd.Parameters.AddWithValue("@gfrid", (object?)ps.GeneratedForRegionId ?? DBNull.Value);
         if (isNew) ps.Id = (int)(long)cmd.ExecuteScalar()!;
         else cmd.ExecuteNonQuery();

         if (isNew && !PlateSections.Contains(ps))
            PlateSections.Add(ps);
      }

      public void DeletePlateSection(PlateSection ps)
      {
         if (ps.Id == 0) { PlateSections.Remove(ps); return; }
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM plate_sections WHERE id = @id";
         cmd.Parameters.AddWithValue("@id", ps.Id);
         cmd.ExecuteNonQuery();
         PlateSections.Remove(ps);
      }

      #endregion

       #region EquivalentSections

       void LoadEquivalentSections()
       {
          EquivalentSections.Clear();
          using var cmd = _connection.CreateCommand();
          cmd.CommandText = """
             SELECT id, num, tag, description,
                    source_schema_id, source_region_id, source_plate_section_id,
                    source_kind, reduction_policy, width_integration_points,
                    strip_json, tangent_json, diagnostics_json,
                    input_fingerprint, result_fingerprint, is_calculable, is_stale,
                    span_station_fraction, source_region_fingerprint,
                    torsional_stiffness, shear_gay, shear_gaz, beam_formulation, rebar_source_key
             FROM equivalent_sections ORDER BY num, id
          """;
          using var reader = cmd.ExecuteReader();
          while (reader.Read())
          {
             var strip = JsonSerializer.Deserialize<PlateStripBeamAnalogy>(reader.GetString(10), _jsonSettings)
                         ?? new PlateStripBeamAnalogy();
             var tangent = DeserializeMatrix(reader.GetString(11), 3, 3);
             var diagnostics = JsonSerializer.Deserialize<List<CScore.Fem.FemValidationDiagnostic>>(
                                  reader.GetString(12), _jsonSettings) ?? [];
             var equivalent = new EquivalentSection
             {
                Id = reader.GetInt32(0),
                Num = reader.GetInt32(1),
                Tag = reader.GetString(2),
                Description = reader.IsDBNull(3) ? "" : reader.GetString(3),
                SourceSchemaId = reader.GetInt32(4),
                SourceRegionId = reader.GetInt32(5),
                SourcePlateSectionId = reader.GetInt32(6),
                SourceKind = Enum.TryParse<EquivalentSectionSourceKind>(reader.GetString(7), out var sourceKind)
                             ? sourceKind : EquivalentSectionSourceKind.PlateSectionTangentSnapshot,
                ReductionPolicy = Enum.TryParse<ReductionPolicy>(reader.GetString(8), out var policy)
                                  ? policy : ReductionPolicy.ConstitutiveIntegration,
                WidthIntegrationPoints = reader.GetInt32(9),
                Strip = strip,
                BeamTangent = tangent,
                EA = tangent[0, 0],
                EIy = tangent[1, 1],
                EIz = tangent[2, 2],
                Diagnostics = diagnostics,
                InputFingerprint = reader.GetString(13),
                ResultFingerprint = reader.GetString(14),
                IsCalculable = reader.GetInt32(15) != 0,
                IsStale = reader.GetInt32(16) != 0,
                SpanStationFraction = reader.GetDouble(17),
                SourceRegionFingerprint = reader.GetString(18),
                TorsionalStiffness = reader.GetDouble(19),
                ShearStiffnessGAy = reader.GetDouble(20),
                ShearStiffnessGAz = reader.GetDouble(21),
                BeamFormulation = Enum.TryParse<StripBeamFormulation>(reader.GetString(22), out var formulation)
                                  ? formulation : StripBeamFormulation.EulerBernoulli,
                RebarSourceKey = reader.GetString(23)
             };
             EquivalentSections.Add(equivalent);
          }
       }

       public void SaveEquivalentSection(EquivalentSection equivalent)
       {
          ArgumentNullException.ThrowIfNull(equivalent);
          var stripJson = JsonSerializer.Serialize(equivalent.Strip, _jsonSettings);
          var tangentJson = JsonSerializer.Serialize(MatrixToJagged(equivalent.BeamTangent), _jsonSettings);
          var diagnosticsJson = JsonSerializer.Serialize(equivalent.Diagnostics, _jsonSettings);
          const string embeddingJson = "{}";
          const string linearizationJson = "{}";
          bool isNew = equivalent.Id == 0;

          using var cmd = _connection.CreateCommand();
          if (isNew)
          {
             cmd.CommandText = """
                INSERT INTO equivalent_sections
                   (num, tag, description, source_schema_id, source_region_id,
                    source_plate_section_id, source_kind, reduction_policy,
                    width_integration_points, strip_json, embedding_json, linearization_json,
                    tangent_json, diagnostics_json, input_fingerprint, result_fingerprint,
                    is_calculable, is_stale, span_station_fraction, source_region_fingerprint,
                    torsional_stiffness, shear_gay, shear_gaz, beam_formulation, rebar_source_key)
                VALUES (@num,@tag,@description,@schema,@region,@plate,@sourceKind,@policy,
                        @points,@strip,@embedding,@linearization,@tangent,@diagnostics,
                        @input,@result,@calculable,@stale,@station,@regionFp,
                        @gj,@gay,@gaz,@formulation,@rebarSource);
                SELECT last_insert_rowid();
             """;
          }
          else
          {
             cmd.CommandText = """
                UPDATE equivalent_sections SET
                   num=@num, tag=@tag, description=@description,
                   source_schema_id=@schema, source_region_id=@region,
                   source_plate_section_id=@plate, source_kind=@sourceKind,
                   reduction_policy=@policy, width_integration_points=@points,
                   strip_json=@strip, embedding_json=@embedding, linearization_json=@linearization,
                   tangent_json=@tangent, diagnostics_json=@diagnostics,
                   input_fingerprint=@input, result_fingerprint=@result,
                   is_calculable=@calculable, is_stale=@stale,
                   span_station_fraction=@station, source_region_fingerprint=@regionFp,
                   torsional_stiffness=@gj, shear_gay=@gay, shear_gaz=@gaz, beam_formulation=@formulation,
                   rebar_source_key=@rebarSource
                WHERE id=@id;
             """;
             cmd.Parameters.AddWithValue("@id", equivalent.Id);
          }
          cmd.Parameters.AddWithValue("@num", equivalent.Num);
          cmd.Parameters.AddWithValue("@tag", equivalent.Tag);
          cmd.Parameters.AddWithValue("@description", (object?)equivalent.Description ?? DBNull.Value);
          cmd.Parameters.AddWithValue("@schema", equivalent.SourceSchemaId);
          cmd.Parameters.AddWithValue("@region", equivalent.SourceRegionId);
          cmd.Parameters.AddWithValue("@plate", equivalent.SourcePlateSectionId);
          cmd.Parameters.AddWithValue("@sourceKind", equivalent.SourceKind.ToString());
          cmd.Parameters.AddWithValue("@policy", equivalent.ReductionPolicy.ToString());
          cmd.Parameters.AddWithValue("@points", equivalent.WidthIntegrationPoints);
          cmd.Parameters.AddWithValue("@strip", stripJson);
          cmd.Parameters.AddWithValue("@embedding", embeddingJson);
          cmd.Parameters.AddWithValue("@linearization", linearizationJson);
          cmd.Parameters.AddWithValue("@tangent", tangentJson);
          cmd.Parameters.AddWithValue("@diagnostics", diagnosticsJson);
          cmd.Parameters.AddWithValue("@input", equivalent.InputFingerprint);
          cmd.Parameters.AddWithValue("@result", equivalent.ResultFingerprint);
          cmd.Parameters.AddWithValue("@calculable", equivalent.IsCalculable ? 1 : 0);
          cmd.Parameters.AddWithValue("@stale", equivalent.IsStale ? 1 : 0);
          cmd.Parameters.AddWithValue("@station", equivalent.SpanStationFraction);
          cmd.Parameters.AddWithValue("@regionFp", equivalent.SourceRegionFingerprint);
          cmd.Parameters.AddWithValue("@gj", equivalent.TorsionalStiffness);
          cmd.Parameters.AddWithValue("@gay", equivalent.ShearStiffnessGAy);
          cmd.Parameters.AddWithValue("@gaz", equivalent.ShearStiffnessGAz);
          cmd.Parameters.AddWithValue("@formulation", equivalent.BeamFormulation.ToString());
          cmd.Parameters.AddWithValue("@rebarSource", equivalent.RebarSourceKey);
          if (isNew)
             equivalent.Id = (int)(long)cmd.ExecuteScalar()!;
          else
             cmd.ExecuteNonQuery();
          if (isNew && !EquivalentSections.Contains(equivalent))
             EquivalentSections.Add(equivalent);
       }

       public void DeleteEquivalentSection(EquivalentSection equivalent)
       {
          ArgumentNullException.ThrowIfNull(equivalent);
          if (equivalent.Id == 0)
          {
             EquivalentSections.Remove(equivalent);
             return;
          }
          // Результаты прогонов удаляются явно: ON DELETE CASCADE при foreign_keys=OFF не работает.
          using (var results = _connection.CreateCommand())
          {
             results.CommandText = "DELETE FROM strip_nonlinear_results WHERE equivalent_section_id=@id";
             results.Parameters.AddWithValue("@id", equivalent.Id);
             results.ExecuteNonQuery();
          }
          foreach (var stale in StripNonlinearResults.Where(r => r.EquivalentSectionId == equivalent.Id).ToList())
             StripNonlinearResults.Remove(stale);
          using var cmd = _connection.CreateCommand();
          cmd.CommandText = "DELETE FROM equivalent_sections WHERE id=@id";
          cmd.Parameters.AddWithValue("@id", equivalent.Id);
          cmd.ExecuteNonQuery();
          EquivalentSections.Remove(equivalent);
       }

       /// <summary>Сколько последних прогонов хранится на одно эквивалентное сечение.</summary>
       const int StripNonlinearResultsKept = 10;

       void LoadStripNonlinearResults()
       {
          StripNonlinearResults.Clear();
          using var cmd = _connection.CreateCommand();
          cmd.CommandText = """
             SELECT id, equivalent_section_id, created_utc, equivalent_input_fingerprint, result_json
             FROM strip_nonlinear_results ORDER BY id
          """;
          using var reader = cmd.ExecuteReader();
          while (reader.Read())
          {
             var result = JsonSerializer.Deserialize<StripNonlinearRunResult>(reader.GetString(4), _jsonSettings)
                          ?? new StripNonlinearRunResult();
             result.Id = reader.GetInt32(0);
             result.EquivalentSectionId = reader.GetInt32(1);
             if (DateTime.TryParse(reader.GetString(2), null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var created))
                result.CreatedUtc = created;
             result.EquivalentInputFingerprint = reader.GetString(3);
             StripNonlinearResults.Add(result);
          }
       }

       /// <summary>Сохранить результат прогона; для сечения хранятся последние
       /// <see cref="StripNonlinearResultsKept"/> результатов.</summary>
       public void SaveStripNonlinearResult(StripNonlinearRunResult result)
       {
          ArgumentNullException.ThrowIfNull(result);
          if (result.EquivalentSectionId == 0)
             throw new InvalidOperationException("Результат прогона не привязан к сохранённому эквивалентному сечению.");

          string json = JsonSerializer.Serialize(result, _jsonSettings);
          using (var cmd = _connection.CreateCommand())
          {
             cmd.CommandText = """
                INSERT INTO strip_nonlinear_results
                   (equivalent_section_id, created_utc, equivalent_input_fingerprint, is_converged, result_json)
                VALUES (@section, @created, @fingerprint, @converged, @json);
                SELECT last_insert_rowid();
             """;
             cmd.Parameters.AddWithValue("@section", result.EquivalentSectionId);
             cmd.Parameters.AddWithValue("@created", result.CreatedUtc.ToString("O"));
             cmd.Parameters.AddWithValue("@fingerprint", result.EquivalentInputFingerprint);
             cmd.Parameters.AddWithValue("@converged", result.IsConverged ? 1 : 0);
             cmd.Parameters.AddWithValue("@json", json);
             result.Id = (int)(long)cmd.ExecuteScalar()!;
          }
          StripNonlinearResults.Add(result);

          var surplus = StripNonlinearResults
             .Where(r => r.EquivalentSectionId == result.EquivalentSectionId)
             .OrderByDescending(r => r.Id)
             .Skip(StripNonlinearResultsKept)
             .ToList();
          foreach (var old in surplus)
             DeleteStripNonlinearResult(old);
       }

       public void DeleteStripNonlinearResult(StripNonlinearRunResult result)
       {
          ArgumentNullException.ThrowIfNull(result);
          if (result.Id != 0)
          {
             using var cmd = _connection.CreateCommand();
             cmd.CommandText = "DELETE FROM strip_nonlinear_results WHERE id=@id";
             cmd.Parameters.AddWithValue("@id", result.Id);
             cmd.ExecuteNonQuery();
          }
          StripNonlinearResults.Remove(result);
       }

       /// <summary>Последний результат прогона для сечения или null.</summary>
       public StripNonlinearRunResult? LatestStripNonlinearResult(int equivalentSectionId) =>
          StripNonlinearResults.Where(r => r.EquivalentSectionId == equivalentSectionId)
             .OrderByDescending(r => r.Id).FirstOrDefault();

       static double[][] MatrixToJagged(double[,] matrix)
       {
          var result = new double[matrix.GetLength(0)][];
          for (int i = 0; i < result.Length; i++)
          {
             result[i] = new double[matrix.GetLength(1)];
             for (int j = 0; j < result[i].Length; j++) result[i][j] = matrix[i, j];
          }
          return result;
       }

       static double[,] DeserializeMatrix(string json, int rows, int columns)
       {
          var jagged = JsonSerializer.Deserialize<double[][]>(json, _jsonSettings);
          var matrix = new double[rows, columns];
          if (jagged == null) return matrix;
          for (int i = 0; i < Math.Min(rows, jagged.Length); i++)
             for (int j = 0; j < Math.Min(columns, jagged[i].Length); j++)
                matrix[i, j] = jagged[i][j];
          return matrix;
       }

       #endregion

      #region FireSections

      void LoadFireSections()
      {
         FireSections.Clear();
         var dict = new Dictionary<int, FireSectionDef>();
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = """
               SELECT id, num, tag, section_id, fire_duration_min, fire_curve,
                      mesh_step_m, time_step_s, theta, picard_tol_celsius, picard_max_iter,
                      snapshot_step_min, bc_preset, hole_bc_preset, algorithm, smooth_iter_tri,
                      aggregate_type, mesh_element_type
               FROM fire_sections
               ORDER BY num, id
            """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               var fs = new FireSectionDef
               {
                  Id = r.GetInt32(0),
                  Num = r.GetInt32(1),
                  Tag = r.GetString(2),
                  SectionId = r.GetInt32(3),
                  FireDurationMin = r.GetDouble(4),
                  FireCurve = r.GetString(5),
                  MeshStepM = r.GetDouble(6),
                  TimeStepS = r.GetDouble(7),
                  Theta = r.GetDouble(8),
                  PicardTolCelsius = r.GetDouble(9),
                  PicardMaxIter = r.GetInt32(10),
                  SnapshotStepMin = r.GetDouble(11),
                  BcPreset = r.GetString(12),
                  HoleBcPreset = r.GetString(13),
                  Algorithm = r.GetString(14),
                  SmoothIterTri = r.GetInt32(15),
                  AggregateType = r.IsDBNull(16) ? "" : r.GetString(16),
                  MeshElementType = r.IsDBNull(17) ? "linear" : r.GetString(17)
               };
               dict[fs.Id] = fs;
            }
         }

         if (dict.Count > 0)
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               SELECT fire_section_id, edge_index, contour_type, hole_index, bc_type, alpha_conv, emissivity, t_ambient
               FROM fire_section_edges
               ORDER BY fire_section_id, contour_type, hole_index, edge_index, id
            """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               int sectionId = r.GetInt32(0);
               if (!dict.TryGetValue(sectionId, out var fs)) continue;
               fs.Edges.Add(new FireBoundaryEdgeDef
               {
                  EdgeIndex = r.GetInt32(1),
                  ContourType = r.GetString(2),
                  HoleIndex = r.IsDBNull(3) ? null : r.GetInt32(3),
                  BcType = r.GetString(4),
                  AlphaConv = r.GetDouble(5),
                  Emissivity = r.GetDouble(6),
                  TAmbientCelsius = r.GetDouble(7)
               });
            }
         }

         foreach (var fs in dict.Values.OrderBy(x => x.Num).ThenBy(x => x.Id))
            FireSections.Add(fs);
      }

      /// <summary>
      /// Сохраняет огневое сечение в БД (INSERT/UPDATE) и полностью пересохраняет его граничные рёбра.
      /// </summary>
      public void SaveFireSection(FireSectionDef fs)
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            bool isNew = fs.Id == 0;
            using (var cmd = _connection.CreateCommand())
            {
               if (isNew)
               {
                  cmd.CommandText = """
                     INSERT INTO fire_sections
                        (num, tag, section_id, fire_duration_min, fire_curve, mesh_step_m, time_step_s,
                         theta, picard_tol_celsius, picard_max_iter, snapshot_step_min, bc_preset,
                         hole_bc_preset, algorithm, smooth_iter_tri, aggregate_type, mesh_element_type)
                     VALUES
                        (@num, @tag, @sid, @dur, @curve, @mesh, @dt, @theta, @ptol, @piter, @snap, @bcp, @hbcp, @algo, @smooth, @agg, @meshEl);
                     SELECT last_insert_rowid();
                  """;
               }
               else
               {
                  cmd.CommandText = """
                     UPDATE fire_sections SET
                        num=@num, tag=@tag, section_id=@sid, fire_duration_min=@dur, fire_curve=@curve,
                        mesh_step_m=@mesh, time_step_s=@dt, theta=@theta, picard_tol_celsius=@ptol,
                        picard_max_iter=@piter, snapshot_step_min=@snap, bc_preset=@bcp,
                        hole_bc_preset=@hbcp, algorithm=@algo, smooth_iter_tri=@smooth,
                        aggregate_type=@agg, mesh_element_type=@meshEl
                     WHERE id=@id;
                  """;
                  cmd.Parameters.AddWithValue("@id", fs.Id);
               }

               cmd.Parameters.AddWithValue("@num", fs.Num);
               cmd.Parameters.AddWithValue("@tag", fs.Tag);
               cmd.Parameters.AddWithValue("@sid", fs.SectionId);
               cmd.Parameters.AddWithValue("@dur", fs.FireDurationMin);
               cmd.Parameters.AddWithValue("@curve", fs.FireCurve);
               cmd.Parameters.AddWithValue("@mesh", fs.MeshStepM);
               cmd.Parameters.AddWithValue("@dt", fs.TimeStepS);
               cmd.Parameters.AddWithValue("@theta", fs.Theta);
               cmd.Parameters.AddWithValue("@ptol", fs.PicardTolCelsius);
               cmd.Parameters.AddWithValue("@piter", fs.PicardMaxIter);
               cmd.Parameters.AddWithValue("@snap", fs.SnapshotStepMin);
               cmd.Parameters.AddWithValue("@bcp", fs.BcPreset);
               cmd.Parameters.AddWithValue("@hbcp", fs.HoleBcPreset);
               cmd.Parameters.AddWithValue("@algo", fs.Algorithm);
               cmd.Parameters.AddWithValue("@smooth", fs.SmoothIterTri);
               cmd.Parameters.AddWithValue("@agg", fs.AggregateType ?? "");
               cmd.Parameters.AddWithValue("@meshEl", string.IsNullOrWhiteSpace(fs.MeshElementType) ? "linear" : fs.MeshElementType);

               if (isNew) fs.Id = (int)(long)cmd.ExecuteScalar()!;
               else cmd.ExecuteNonQuery();
            }

            using (var del = _connection.CreateCommand())
            {
               del.CommandText = "DELETE FROM fire_section_edges WHERE fire_section_id=@sid";
               del.Parameters.AddWithValue("@sid", fs.Id);
               del.ExecuteNonQuery();
            }

            foreach (var edge in fs.Edges)
            {
               using var ins = _connection.CreateCommand();
               ins.CommandText = """
                  INSERT INTO fire_section_edges
                     (fire_section_id, edge_index, contour_type, hole_index, bc_type, alpha_conv, emissivity, t_ambient)
                  VALUES
                     (@sid, @edge, @ctype, @hid, @bc, @alpha, @eps, @ta);
               """;
               ins.Parameters.AddWithValue("@sid", fs.Id);
               ins.Parameters.AddWithValue("@edge", edge.EdgeIndex);
               ins.Parameters.AddWithValue("@ctype", edge.ContourType);
               ins.Parameters.AddWithValue("@hid", (object?)edge.HoleIndex ?? DBNull.Value);
               ins.Parameters.AddWithValue("@bc", edge.BcType);
               ins.Parameters.AddWithValue("@alpha", edge.AlphaConv);
               ins.Parameters.AddWithValue("@eps", edge.Emissivity);
               ins.Parameters.AddWithValue("@ta", edge.TAmbientCelsius);
               ins.ExecuteNonQuery();
            }

            tx.Commit();
            if (!FireSections.Contains(fs)) FireSections.Add(fs);
         }
         catch
         {
            tx.Rollback();
            throw;
         }
      }

      /// <summary>
      /// Удаляет огневое сечение по идентификатору.
      /// </summary>
      /// <summary>Удаляет огневое сечение и его дочерние строки (fire_section_edges — рёбра
      /// граничных условий, fire_thermal_results — BLOB'ы результатов теплового расчёта, могут
      /// быть объёмными). Те же ON DELETE CASCADE в схеме, не выполняющиеся при
      /// PRAGMA foreign_keys=OFF (см. DeleteFemSchema).</summary>
      public void DeleteFireSection(int id)
      {
         if (id == 0) return;
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM fire_section_edges   WHERE fire_section_id=@id;
               DELETE FROM fire_thermal_results WHERE fire_section_id=@id;
               DELETE FROM fire_sections        WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         var existing = FireSections.FirstOrDefault(x => x.Id == id);
         if (existing != null) FireSections.Remove(existing);
      }

      /// <summary>Сведения о тепловом расчёте огневого сечения (без BLOB'а поля).</summary>
      /// <param name="Id">Идентификатор строки; меняется при каждом пересчёте.</param>
      /// <param name="FireSectionId">Огневое сечение, которому принадлежит результат.</param>
      /// <param name="Created">Дата и время расчёта.</param>
      /// <param name="InputHash">Хеш снимка входных данных; null для строк до миграции v56.</param>
      /// <param name="SnapshotCount">Число температурных снимков; null для строк до миграции v56.</param>
      /// <param name="DurationMin">Длительность пожара, мин; null для строк до миграции v56.</param>
      public sealed record FireThermalResultInfo(
         int Id, int FireSectionId, string Created,
         string? InputHash, int? SnapshotCount, double? DurationMin);

      /// <summary>
      /// Сохранить результат теплового расчёта вместе со снимком входных данных, заменив
      /// прежний: у огневого сечения хранится ровно один тепловой расчёт. Новая строка
      /// получает новый идентификатор — по нему старые результаты задач отличают
      /// пересчитанное поле от того, на котором они были получены.
      /// </summary>
      public int SaveFireThermalResult(
         int fireSectionId, FireThermalResult result, string inputJson, string inputHash)
      {
         byte[] blob = FireThermalBlobCodec.Pack(result);
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM fire_thermal_results WHERE fire_section_id=@sid;
               INSERT INTO fire_thermal_results
                  (fire_section_id, created, blob, input_json, input_hash, snapshot_count, duration_min)
               VALUES (@sid, @created, @blob, @ij, @ih, @sc, @dm);
               SELECT last_insert_rowid();
               """;
            cmd.Parameters.AddWithValue("@sid", fireSectionId);
            cmd.Parameters.AddWithValue("@created", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("@blob", blob);
            cmd.Parameters.AddWithValue("@ij", inputJson ?? "");
            cmd.Parameters.AddWithValue("@ih", inputHash ?? "");
            cmd.Parameters.AddWithValue("@sc", result.Snapshots.Length);
            cmd.Parameters.AddWithValue("@dm", result.FireDurationMin);
            int id = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
            return id;
         }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>Сведения о тепловом расчёте огневого сечения; null, если расчёт не выполнен.</summary>
      public FireThermalResultInfo? GetFireThermalResultInfo(int fireSectionId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, fire_section_id, created, input_hash, snapshot_count, duration_min
            FROM fire_thermal_results
            WHERE fire_section_id=@sid
            ORDER BY id DESC
            LIMIT 1
            """;
         cmd.Parameters.AddWithValue("@sid", fireSectionId);
         using var r = cmd.ExecuteReader();
         if (!r.Read()) return null;
         return new FireThermalResultInfo(
            r.GetInt32(0),
            r.GetInt32(1),
            r.IsDBNull(2) ? "" : r.GetString(2),
            r.IsDBNull(3) || r.GetString(3).Length == 0 ? null : r.GetString(3),
            r.IsDBNull(4) ? null : r.GetInt32(4),
            r.IsDBNull(5) ? null : r.GetDouble(5));
      }

      /// <summary>Удалить тепловой расчёт огневого сечения.</summary>
      public void DeleteFireThermalResultForSection(int fireSectionId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM fire_thermal_results WHERE fire_section_id=@sid";
         cmd.Parameters.AddWithValue("@sid", fireSectionId);
         cmd.ExecuteNonQuery();
      }

      /// <summary>Существует ли строка теплового расчёта с таким идентификатором.</summary>
      public bool FireThermalResultExists(int resultId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT 1 FROM fire_thermal_results WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", resultId);
         return cmd.ExecuteScalar() is not null;
      }

      /// <summary>Снимок входных данных результата, либо null для строк до миграции v56.</summary>
      public string? GetFireThermalResultInputJson(int resultId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT input_json FROM fire_thermal_results WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", resultId);
         object? value = cmd.ExecuteScalar();
         return value is null or DBNull ? null : value.ToString();
      }

      /// <summary>
      /// Загружает результат огневого теплового расчёта из таблицы BLOB по идентификатору записи.
      /// </summary>
      public FireThermalResult LoadFireThermalResult(int id)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT blob FROM fire_thermal_results WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", id);
         var payload = cmd.ExecuteScalar() as byte[];
         if (payload == null)
            throw new InvalidOperationException($"Результат fire_thermal_results с id={id} не найден.");
         return FireThermalBlobCodec.Unpack(payload);
      }

      #endregion

      #region CalcTask / CalcResult

      void LoadCalcTasks()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, num, tag, kind, section_id, force_set_id, force_item_id, calc_type, params_json FROM calc_tasks ORDER BY num";
         using var reader = cmd.ExecuteReader();
         while (reader.Read())
         {
            var ct = new CalcTask
            {
               Id          = reader.GetInt32(0),
               Num         = reader.GetInt32(1),
               Tag         = reader.GetString(2),
               Kind        = reader.GetString(3),
               SectionId   = reader.GetInt32(4),
               ForceSetId  = reader.GetInt32(5),
               ForceItemId = reader.GetInt32(6),
               CalcType    = Enum.TryParse<CalcType>(reader.GetString(7), out var ct2) ? ct2 : CalcType.C,
               ParamsJson  = reader.IsDBNull(8) ? "{}" : reader.GetString(8)
            };
            CalcTasks.Add(ct);
         }
      }

      void LoadCalcResults()
      {
         var cmd = _connection.CreateCommand();
         // Только результаты расчётных задач дерева. Результаты проверок по КЭ и расчётов схем (task_id = 0)
         // читаются из БД по требованию: они бывают огромными, а в коллекции не нужны.
         cmd.CommandText = "SELECT id, task_id, task_kind, task_tag, created, status, data_json FROM calc_results WHERE task_id <> 0 ORDER BY id";
         using var reader = cmd.ExecuteReader();
         while (reader.Read())
            CalcResults.Add(ReadCalcResult(reader));
      }

      static CalcResult ReadCalcResult(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
      {
         Id       = reader.GetInt32(0),
         TaskId   = reader.GetInt32(1),
         TaskKind = reader.GetString(2),
         TaskTag  = reader.GetString(3),
         Created  = reader.GetString(4),
         Status   = reader.GetString(5),
         DataJson = reader.GetString(6)
      };

      /// <summary>Загружает сохранённый расчёт по идентификатору.</summary>
      public CalcResult? GetCalcResultById(int resultId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, task_id, task_kind, task_tag, created, status, data_json FROM calc_results WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", resultId);
         using var reader = cmd.ExecuteReader();
         return reader.Read() ? ReadCalcResult(reader) : null;
      }

      public void SaveCalcTask(CalcTask ct)
      {
         bool isNew = ct.Id == 0;
         var cmd = _connection.CreateCommand();
         if (isNew)
         {
            cmd.CommandText = @"
               INSERT INTO calc_tasks (num, tag, kind, section_id, force_set_id, force_item_id, calc_type, params_json)
               VALUES (@num, @tag, @kind, @sid, @fsid, @fiid, @ct, @params);
               SELECT last_insert_rowid();";
         }
         else
         {
            cmd.CommandText = @"
               UPDATE calc_tasks SET num=@num, tag=@tag, kind=@kind,
                  section_id=@sid, force_set_id=@fsid, force_item_id=@fiid, calc_type=@ct, params_json=@params
               WHERE id=@id";
            cmd.Parameters.AddWithValue("@id", ct.Id);
         }
         cmd.Parameters.AddWithValue("@num",  ct.Num);
         cmd.Parameters.AddWithValue("@tag",  ct.Tag);
         cmd.Parameters.AddWithValue("@kind", ct.Kind);
         cmd.Parameters.AddWithValue("@sid",  ct.SectionId);
         cmd.Parameters.AddWithValue("@fsid", ct.ForceSetId);
         cmd.Parameters.AddWithValue("@fiid", ct.ForceItemId);
         cmd.Parameters.AddWithValue("@ct",   ct.CalcType.ToString());
         cmd.Parameters.AddWithValue("@params", ct.ParamsJson ?? "{}");
         if (isNew)
         {
            ct.Id = (int)(long)cmd.ExecuteScalar()!;
            if (!CalcTasks.Contains(ct)) CalcTasks.Add(ct);
         }
         else
            cmd.ExecuteNonQuery();
      }

      /// <summary>Удаляет задачу расчёта и её calc_results. В схеме БД для calc_results.task_id
      /// не объявлен FK/ON DELETE CASCADE вовсе (и даже если бы был — PRAGMA foreign_keys=OFF
      /// на соединении всё равно отключает каскад), поэтому удаление выполняется явно.</summary>
      public void DeleteCalcTask(CalcTask ct)
      {
         if (ct.Id == 0) { CalcTasks.Remove(ct); return; }
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM calc_results WHERE task_id=@id;
               DELETE FROM calc_tasks   WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", ct.Id);
            cmd.ExecuteNonQuery();
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         CalcTasks.Remove(ct);
         var toRemove = CalcResults.Where(r => r.TaskId == ct.Id).ToList();
         foreach (var r in toRemove) CalcResults.Remove(r);
      }

      public void SaveCalcResult(CalcResult cr)
      {
         bool isNew = cr.Id == 0;
         var cmd = _connection.CreateCommand();
         if (isNew)
         {
            cmd.CommandText = @"
               INSERT INTO calc_results (task_id, task_kind, task_tag, created, status, data_json)
               VALUES (@tid, @kind, @ttag, @created, @status, @data);
               SELECT last_insert_rowid();";
         }
         else
         {
            cmd.CommandText = @"
               UPDATE calc_results SET status=@status, data_json=@data WHERE id=@id";
            cmd.Parameters.AddWithValue("@id", cr.Id);
         }
         cmd.Parameters.AddWithValue("@tid",     cr.TaskId);
         cmd.Parameters.AddWithValue("@kind",    cr.TaskKind);
         cmd.Parameters.AddWithValue("@ttag",    cr.TaskTag);
         cmd.Parameters.AddWithValue("@created", cr.Created);
         cmd.Parameters.AddWithValue("@status",  cr.Status);
         cmd.Parameters.AddWithValue("@data",    cr.DataJson);
         if (isNew)
         {
            cr.Id = (int)(long)cmd.ExecuteScalar()!;
            if (!CalcResults.Contains(cr)) CalcResults.Add(cr);
         }
         else
            cmd.ExecuteNonQuery();
      }

      public void DeleteCalcResult(CalcResult cr)
      {
         if (cr.Id == 0) { CalcResults.Remove(cr); return; }
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM calc_results WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", cr.Id);
         cmd.ExecuteNonQuery();
         CalcResults.Remove(cr);
      }

      public void DeleteCalcResultsByTaskId(int taskId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM calc_results WHERE task_id=@tid";
         cmd.Parameters.AddWithValue("@tid", taskId);
         cmd.ExecuteNonQuery();
         var toRemove = CalcResults.Where(r => r.TaskId == taskId).ToList();
         foreach (var r in toRemove) CalcResults.Remove(r);
      }

      #endregion

      #region Convenience methods

      public void AddMaterial(Material m) { Materials.Add(m); MaterialChars.Clear(); SaveMaterial(m); foreach (var c in m.MaterialChars) MaterialChars.Add(c); }
      public void AddContour(Contour c) { Contours.Add(c); foreach (var p in c.Points) Points.Add(p); SaveContour(c); }
      public void AddCircle(CircleP c) { Circles.Add(c); SaveCircle(c); }
      public void AddRange(IEnumerable<CircleP> circles) { foreach (var c in circles) AddCircle(c); }
      public void AddRange(IEnumerable<Contour> contours) { foreach (var c in contours) AddContour(c); }

      #endregion

      #region DTO classes for JSON serialization

      class SplineBranchJson
      {
         public string SplineType { get; set; } = "LSpline";
         public double[]? X { get; set; }
         public double[]? Y { get; set; }
         public double[]? DY { get; set; }
      }

      class SplineDataJson
      {
         public SplineBranchJson? Compression { get; set; }
         public SplineBranchJson? Tension { get; set; }
         public List<double>? CharacteristicStrains { get; set; }
      }

      #endregion

      #region Settings

      public CsvExportSettings LoadCsvSettings()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT value_json FROM settings WHERE key='csv'";
         var json = cmd.ExecuteScalar() as string;
         if (json == null)
         {
            var def = CsvExportSettings.Default;
            SaveCsvSettings(def);
            return def;
         }
         return JsonSerializer.Deserialize<CsvExportSettings>(json) ?? CsvExportSettings.Default;
      }

      public void SaveCsvSettings(CsvExportSettings s)
      {
          var json = JsonSerializer.Serialize(s);
          var cmd = _connection.CreateCommand();
         cmd.CommandText = @"INSERT OR REPLACE INTO settings (key, value_json)
                             VALUES ('csv', $json)";
         cmd.Parameters.AddWithValue("$json", json);
         cmd.ExecuteNonQuery();
      }

      public LiraImportSettings LoadLiraImportSettings()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT value_json FROM settings WHERE key='lira_import'";
         var json = cmd.ExecuteScalar() as string;
         if (json == null)
         {
            var def = LiraImportSettings.Default;
            SaveLiraImportSettings(def);
            return def;
         }
         return JsonSerializer.Deserialize<LiraImportSettings>(json) ?? LiraImportSettings.Default;
      }

      public void SaveLiraImportSettings(LiraImportSettings s)
      {
         var json = JsonSerializer.Serialize(s);
         var cmd = _connection.CreateCommand();
         cmd.CommandText = @"INSERT OR REPLACE INTO settings (key, value_json)
                             VALUES ('lira_import', $json)";
         cmd.Parameters.AddWithValue("$json", json);
         cmd.ExecuteNonQuery();
      }

      public ScadApiSettings LoadScadApiSettings()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT value_json FROM settings WHERE key='scad_api'";
         var json = cmd.ExecuteScalar() as string;
         if (json == null) return ScadApiSettings.Default;
         try { return JsonSerializer.Deserialize<ScadApiSettings>(json) ?? ScadApiSettings.Default; }
         catch (JsonException) { return ScadApiSettings.Default; }
      }

      public void SaveScadApiSettings(ScadApiSettings s)
      {
         var json = JsonSerializer.Serialize(s);
         var cmd = _connection.CreateCommand();
         cmd.CommandText = @"INSERT OR REPLACE INTO settings (key, value_json)
                             VALUES ('scad_api', $json)";
         cmd.Parameters.AddWithValue("$json", json);
         cmd.ExecuteNonQuery();
      }

      public AcadImportSettings LoadAcadImportSettings()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT value_json FROM settings WHERE key='acad_import'";
         var json = cmd.ExecuteScalar() as string;
         if (json == null)
         {
            var def = AcadImportSettings.Default;
            SaveAcadImportSettings(def);
            return def;
         }
         return JsonSerializer.Deserialize<AcadImportSettings>(json) ?? AcadImportSettings.Default;
      }

       public void SaveAcadImportSettings(AcadImportSettings s)
      {
         var json = JsonSerializer.Serialize(s);
         var cmd = _connection.CreateCommand();
         cmd.CommandText = @"INSERT OR REPLACE INTO settings (key, value_json)
                              VALUES ('acad_import', $json)";
         cmd.Parameters.AddWithValue("$json", json);
         cmd.ExecuteNonQuery();
      }

      public PlotSettings LoadPlotSettings()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT value_json FROM settings WHERE key='plot'";
         var json = cmd.ExecuteScalar() as string;
         if (json == null)
         {
            var def = PlotSettings.Default;
            SavePlotSettings(def);
            return def;
         }
         var plot = JsonSerializer.Deserialize<PlotSettings>(json) ?? PlotSettings.Default;
         MigrateForceSetColorizeFromCalc(plot, json);
         return plot;
      }

      /// <summary>Перенос forceSetColorize из calc в plot (ранее хранилось в расчётных настройках).</summary>
      void MigrateForceSetColorizeFromCalc(PlotSettings plot, string plotJson)
      {
         if (plotJson.Contains("\"forceSetColorize\"", StringComparison.Ordinal))
            return;

         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT value_json FROM settings WHERE key='calc'";
         var calcJson = cmd.ExecuteScalar() as string;
         if (calcJson == null)
            return;

         using var doc = JsonDocument.Parse(calcJson);
         if (doc.RootElement.TryGetProperty("forceSetColorize", out var prop)
             && prop.ValueKind == JsonValueKind.True)
         {
            plot.ForceSetColorize = true;
            SavePlotSettings(plot);
         }
      }

      public void SavePlotSettings(PlotSettings s)
      {
          var json = JsonSerializer.Serialize(s);
          var cmd = _connection.CreateCommand();
         cmd.CommandText = @"INSERT OR REPLACE INTO settings (key, value_json)
                             VALUES ('plot', $json)";
         cmd.Parameters.AddWithValue("$json", json);
         cmd.ExecuteNonQuery();
      }

      public CalcSettings LoadCalcSettings()
      {
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT value_json FROM settings WHERE key='calc'";
         var json = cmd.ExecuteScalar() as string;
         if (json == null)
         {
            var def = CalcSettings.Default;
            SaveCalcSettings(def);
            return def;
         }
         var settings = JsonSerializer.Deserialize<CalcSettings>(json) ?? CalcSettings.Default;
         ApplyCoreSettings(settings);
         return settings;
      }

      /// <summary>Переносит в ядро настройки, которые читаются при построении диаграмм на любом пути расчёта.</summary>
      static void ApplyCoreSettings(CalcSettings s) =>
         CScore.MaterialChars.RebarCompressionByRs = s.RebarCompressionByRs;

      public void SaveCalcSettings(CalcSettings s)
      {
         ApplyCoreSettings(s);
         var json = JsonSerializer.Serialize(s);
         var cmd = _connection.CreateCommand();
         cmd.CommandText = "INSERT OR REPLACE INTO settings (key, value_json) VALUES ('calc', $json)";
         cmd.Parameters.AddWithValue("$json", json);
         cmd.ExecuteNonQuery();
      }

      #endregion

      #region FEM

      void LoadFemSchemas()
      {
         FemSchemas.Clear();
         var schemas = new Dictionary<int, CScore.Fem.FemSchema>();
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = """
               SELECT id, tag, source_type, created, source_path, mesh_bar_step_m, mesh_plate_step_m, auto_rigid_junctions,
                      rigid_junction_angle_deg, parent_schema_id, fragment_z1, fragment_z2, parent_fingerprint,
                      fragment_build_report_json, parent_source_type, fragment_bc_preset, fragment_lateral_bc_preset,
                      fragment_prism_json, fragment_keep_parent_mesh, wizard_kind, wizard_params_json
               FROM fem_schemas ORDER BY id
               """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               var s = new CScore.Fem.FemSchema
               {
                  Id         = r.GetInt32(0),
                  Tag        = r.GetString(1),
                  SourceType = r.GetString(2),
                  Created    = r.GetString(3),
                  SourcePath = r.IsDBNull(4) ? null : r.GetString(4),
                  MeshBarStepM   = r.IsDBNull(5) ? null : r.GetDouble(5),
                  MeshPlateStepM = r.IsDBNull(6) ? null : r.GetDouble(6),
                  AutoRigidJunctions    = r.GetInt64(7) != 0,
                  RigidJunctionAngleDeg = r.GetDouble(8),
                  ParentSchemaId          = r.IsDBNull(9) ? null : r.GetInt32(9),
                  FragmentZ1              = r.IsDBNull(10) ? null : r.GetDouble(10),
                  FragmentZ2              = r.IsDBNull(11) ? null : r.GetDouble(11),
                  ParentFingerprint       = r.IsDBNull(12) ? null : r.GetString(12),
                  FragmentBuildReportJson = r.IsDBNull(13) ? null : r.GetString(13),
                  ParentSourceType        = r.IsDBNull(14) ? null : r.GetString(14),
                  FragmentBcPreset        = r.IsDBNull(15) ? null : r.GetString(15),
                  FragmentLateralBcPreset = r.IsDBNull(16) ? null : r.GetString(16),
                  FragmentPrismJson       = r.IsDBNull(17) ? null : r.GetString(17),
                  FragmentKeepParentMesh  = !r.IsDBNull(18) && r.GetInt64(18) != 0,
                  WizardKind              = r.IsDBNull(19) ? null : r.GetString(19),
                  WizardParamsJson        = r.IsDBNull(20) ? null : r.GetString(20),
               };
               schemas[s.Id] = s;
            }
         }
         LoadFemSchemaCollections(schemas, null);
         foreach (var s in schemas.Values) FemSchemas.Add(s);
      }

      /// <summary>Читает группы стержней, загружения, определения нагрузок и постановки в объекты схем.
      /// <paramref name="onlySchemaId"/> — только для одной схемы (иначе для всех).</summary>
      void LoadFemSchemaCollections(Dictionary<int, CScore.Fem.FemSchema> schemas, int? onlySchemaId)
      {
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = """
               SELECT id, schema_id, tag, member_type, member_tags_json,
                      plate_section_id, force_set_id, design_params_json, kind, origin
               FROM fem_member_groups WHERE @only IS NULL OR schema_id=@only ORDER BY schema_id, id
            """;
            cmd.Parameters.AddWithValue("@only", (object?)onlySchemaId ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               int sid = r.GetInt32(1);
               if (!schemas.TryGetValue(sid, out var schema)) continue;
               schema.MemberGroups.Add(new CScore.Fem.FemMemberGroup
               {
                  Id               = r.GetInt32(0),
                  SchemaId         = sid,
                  Tag              = r.GetString(2),
                  MemberType       = r.IsDBNull(3) ? null : r.GetString(3),
                  MemberTagsJson   = r.GetString(4),
                  PlateSectionId   = r.IsDBNull(5) ? null : r.GetInt32(5),
                  ForceSetId       = r.IsDBNull(6) ? null : r.GetInt32(6),
                  DesignParamsJson = r.IsDBNull(7) ? null : r.GetString(7),
                  Kind             = r.GetString(8),
                  Origin           = r.GetString(9),
               });
            }
         }
         using (var cmd = _connection.CreateCommand())
         {
            cmd.CommandText = """
               SELECT id, schema_id, tag, load_type, sp20_type, sp20_group,
                      gamma_f_unfav, gamma_f_fav, psi1, psi2, self_weight_factor, origin, source_load_num, long_term_share,
                      parent_load_case_id
               FROM fem_load_cases WHERE @only IS NULL OR schema_id=@only ORDER BY schema_id, id
            """;
            cmd.Parameters.AddWithValue("@only", (object?)onlySchemaId ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               int sid = r.GetInt32(1);
               if (!schemas.TryGetValue(sid, out var schema)) continue;
               schema.LoadCases.Add(new CScore.Fem.FemLoadCase
               {
                  Id          = r.GetInt32(0),
                  SchemaId    = sid,
                  Tag         = r.GetString(2),
                  LoadType    = r.IsDBNull(3) ? null : r.GetString(3),
                  Sp20Type    = r.IsDBNull(4) ? "short_term" : r.GetString(4),
                  Sp20Group   = r.IsDBNull(5) ? null : r.GetString(5),
                  GammaFUnfav = r.IsDBNull(6) ? null : r.GetDouble(6),
                  GammaFFav   = r.IsDBNull(7) ? null : r.GetDouble(7),
                  Psi1        = r.IsDBNull(8) ? null : r.GetDouble(8),
                  Psi2        = r.IsDBNull(9) ? null : r.GetDouble(9),
                  SelfWeightFactor = r.IsDBNull(10) ? null : r.GetDouble(10),
                  Origin      = r.GetString(11),
                  SourceLoadNum = r.IsDBNull(12) ? null : r.GetInt32(12),
                  LongTermShare = r.IsDBNull(13) ? null : r.GetDouble(13),
                  ParentLoadCaseId = r.IsDBNull(14) ? null : r.GetInt32(14)
               });
            }
         }
          using (var cmd = _connection.CreateCommand())
          {
             cmd.CommandText = """
                SELECT id, schema_id, tag, description, expression_json, source_kind, combination_type
                FROM fem_load_definitions WHERE @only IS NULL OR schema_id=@only ORDER BY schema_id, id
             """;
             cmd.Parameters.AddWithValue("@only", (object?)onlySchemaId ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
             while (r.Read())
             {
                int sid = r.GetInt32(1);
                if (!schemas.TryGetValue(sid, out var schema)) continue;
                schema.LoadDefinitions.Add(new CScore.Fem.FemLoadDefinition
                {
                   Id = r.GetInt32(0), SchemaId = sid, Tag = r.GetString(2),
                   Description = r.IsDBNull(3) ? null : r.GetString(3),
                   ExpressionJson = r.GetString(4), SourceKind = r.GetString(5),
                   CombinationType = r.IsDBNull(6) ? null : r.GetString(6)
                });
             }
          }
          using (var cmd = _connection.CreateCommand())
          {
             cmd.CommandText = """
                SELECT id, schema_id, tag, kind, load_expression_json, params_json,
                      status, result_id, created
               FROM fem_analyses WHERE @only IS NULL OR schema_id=@only ORDER BY schema_id, id
            """;
            cmd.Parameters.AddWithValue("@only", (object?)onlySchemaId ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
               int sid = r.GetInt32(1);
               if (!schemas.TryGetValue(sid, out var schema)) continue;
               schema.Analyses.Add(new CScore.Fem.FemAnalysis
               {
                  Id                  = r.GetInt32(0),
                  SchemaId            = sid,
                  Tag                 = r.GetString(2),
                  Kind                = r.GetString(3),
                  LoadExpressionJson  = r.GetString(4),
                  ParamsJson          = r.GetString(5),
                  Status              = r.GetString(6),
                  ResultId            = r.IsDBNull(7) ? null : r.GetInt32(7),
                  Created             = r.GetString(8)
               });
            }
         }
         // Пояснение статуса пакета CSfea в дереве («7 из 128 не дошли до λ = 1») — из сводки его результата.
         foreach (var analysis in schemas.Values.SelectMany(s => s.Analyses))
            if (analysis is { ResultId: int rid, Status: "not_converged" or "partial", Kind: Services.FemCsfeaRunner.AnalysisKind }
                && analysis.ParamsJson.Contains("\"Batch\"", StringComparison.Ordinal) && GetCalcResultById(rid) is { } result)
               analysis.StatusNote = Services.FemCsfeaResultSummary.StatusNote(result);
      }

      /// <summary>Перечитывает из БД кэшированные коллекции схемы (группы, загружения, определения,
      /// постановки) после прямой замены её слоя SQL-командами.</summary>
      void ReloadFemSchemaCollections(CScore.Fem.FemSchema schema)
      {
         schema.MemberGroups.Clear();
         schema.LoadCases.Clear();
         schema.LoadDefinitions.Clear();
         schema.Analyses.Clear();
         LoadFemSchemaCollections(new Dictionary<int, CScore.Fem.FemSchema> { [schema.Id] = schema }, schema.Id);
      }

      /// <summary>Id всех calc_results постановок и проверок схемы (включая исторические результаты
      /// проверок по fem_check_id). Выполняется внутри текущей транзакции.</summary>
      List<int> CollectFemSchemaResultIds(int schemaId)
      {
         var ids = new List<int>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT result_id FROM fem_analyses WHERE schema_id=@sid AND result_id IS NOT NULL
            UNION SELECT result_id FROM fem_checks WHERE schema_id=@sid AND result_id IS NOT NULL
            UNION SELECT id FROM calc_results WHERE fem_check_id IN (SELECT id FROM fem_checks WHERE schema_id=@sid)
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var r = cmd.ExecuteReader();
         while (r.Read()) ids.Add(r.GetInt32(0));
         return ids;
      }

      /// <summary>Удаляет calc_results по списку Id (внутри текущей транзакции).</summary>
      void DeleteCalcResultsByIds(IReadOnlyCollection<int> ids)
      {
         if (ids.Count == 0) return;
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = $"DELETE FROM calc_results WHERE id IN ({string.Join(",", ids)})";
         cmd.ExecuteNonQuery();
      }

      /// <summary>После commit убирает из кэшей процесса удалённые результаты и проверки схемы.</summary>
      void ForgetFemSchemaResults(int schemaId, IReadOnlyCollection<int> resultIds)
      {
         var removed = resultIds.ToHashSet();
         foreach (var r in CalcResults.Where(r => removed.Contains(r.Id)).ToList()) CalcResults.Remove(r);
         foreach (var c in FemChecks.Where(c => c.SchemaId == schemaId).ToList()) FemChecks.Remove(c);
      }

      void LoadFemChecks()
      {
         // clear member Checks collections first
         foreach (var s in FemSchemas)
            foreach (var m in s.MemberGroups)
               m.Checks.Clear();

         FemChecks.Clear();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, schema_id, member_id, norm_code, params_json, result_id, tag, force_set_ids_json, calc_type_override, element_id FROM fem_checks ORDER BY id";
         using var r = cmd.ExecuteReader();
         while (r.Read())
         {
            var check = new CScore.Fem.FemCheck
            {
               Id               = r.GetInt32(0),
               SchemaId         = r.GetInt32(1),
               MemberId         = r.GetInt32(2),
               NormCode         = r.GetString(3),
               ParamsJson       = r.IsDBNull(4) ? null : r.GetString(4),
               ResultId         = r.IsDBNull(5) ? null : r.GetInt32(5),
               Tag              = r.IsDBNull(6) ? "" : r.GetString(6),
               ForceSetIdsJson  = r.IsDBNull(7) ? "[]" : r.GetString(7),
               CalcTypeOverride = r.IsDBNull(8) ? null : r.GetString(8),
               ElementId        = r.IsDBNull(9) ? null : r.GetInt32(9),
            };
            FemChecks.Add(check);
            var schema = FemSchemas.FirstOrDefault(s => s.Id == check.SchemaId);
            if (!check.TargetsElement)
               schema?.MemberGroups.FirstOrDefault(m => m.Id == check.MemberId)?.Checks.Add(check);
         }
      }

      /// <summary>Общие шаги сетки схемы из БД (стержни, пластины), м; null — не заданы.</summary>
      public (double? Bar, double? Plate) GetFemSchemaMeshSteps(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT mesh_bar_step_m, mesh_plate_step_m FROM fem_schemas WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", schemaId);
         using var r = cmd.ExecuteReader();
         if (!r.Read()) return (null, null);
         return (r.IsDBNull(0) ? null : r.GetDouble(0), r.IsDBNull(1) ? null : r.GetDouble(1));
      }

      /// <summary>Записать общие шаги сетки схемы (стержни, пластины).</summary>
      public void UpdateFemSchemaMeshSteps(CScore.Fem.FemSchema schema)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "UPDATE fem_schemas SET mesh_bar_step_m=@bar, mesh_plate_step_m=@plate WHERE id=@id";
         cmd.Parameters.AddWithValue("@bar", (object?)schema.MeshBarStepM ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@plate", (object?)schema.MeshPlateStepM ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@id", schema.Id);
         cmd.ExecuteNonQuery();
      }

      /// <summary>Параметры авто-АЖТ схемы из БД: флажок и порог угла, град.</summary>
      public (bool Auto, double AngleDeg) GetFemSchemaRigidJunctions(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT auto_rigid_junctions, rigid_junction_angle_deg FROM fem_schemas WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", schemaId);
         using var r = cmd.ExecuteReader();
         if (!r.Read()) return (true, 10);
         return (r.GetInt64(0) != 0, r.GetDouble(1));
      }

      /// <summary>Записать параметры авто-АЖТ схемы (флажок, порог угла).</summary>
      public void UpdateFemSchemaRigidJunctions(CScore.Fem.FemSchema schema)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "UPDATE fem_schemas SET auto_rigid_junctions=@auto, rigid_junction_angle_deg=@angle WHERE id=@id";
         cmd.Parameters.AddWithValue("@auto", schema.AutoRigidJunctions ? 1 : 0);
         cmd.Parameters.AddWithValue("@angle", schema.RigidJunctionAngleDeg);
         cmd.Parameters.AddWithValue("@id", schema.Id);
         cmd.ExecuteNonQuery();
      }

      /// <summary>Записать только путь к файлу проекта-источника (без пересохранения групп схемы).</summary>
      public void UpdateFemSchemaSourcePath(CScore.Fem.FemSchema schema, string? path)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "UPDATE fem_schemas SET source_path=@path WHERE id=@id";
         cmd.Parameters.AddWithValue("@path", (object?)path ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@id", schema.Id);
         cmd.ExecuteNonQuery();
         schema.SourcePath = path;
      }

      public void SaveFemSchema(CScore.Fem.FemSchema schema)
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            if (schema.Id == 0)
            {
               cmd.CommandText = """
                  INSERT INTO fem_schemas (tag, source_type, created, source_path, auto_rigid_junctions, rigid_junction_angle_deg,
                                           parent_schema_id, fragment_z1, fragment_z2, parent_fingerprint, fragment_build_report_json, parent_source_type,
                                           fragment_bc_preset, fragment_lateral_bc_preset, fragment_prism_json, fragment_keep_parent_mesh)
                  VALUES (@tag, @src, @created, @path, @auto, @angle, @parent, @z1, @z2, @fp, @report, @pst, @bcp, @lbcp, @prism, @keep);
                  SELECT last_insert_rowid();
               """;
               AddFemSchemaFragmentParameters(cmd, schema);
               cmd.Parameters.AddWithValue("@tag",     schema.Tag);
               cmd.Parameters.AddWithValue("@src",     schema.SourceType);
               cmd.Parameters.AddWithValue("@created", schema.Created);
               cmd.Parameters.AddWithValue("@path",    (object?)schema.SourcePath ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@auto",    schema.AutoRigidJunctions ? 1 : 0);
               cmd.Parameters.AddWithValue("@angle",   schema.RigidJunctionAngleDeg);
               schema.Id = (int)(long)cmd.ExecuteScalar()!;
               FemSchemas.Add(schema);
            }
            else
            {
               cmd.CommandText = "UPDATE fem_schemas SET tag=@tag, source_type=@src, source_path=@path WHERE id=@id";
               cmd.Parameters.AddWithValue("@tag", schema.Tag);
               cmd.Parameters.AddWithValue("@src", schema.SourceType);
               cmd.Parameters.AddWithValue("@path", (object?)schema.SourcePath ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@id",  schema.Id);
               cmd.ExecuteNonQuery();
            }
            foreach (var g in schema.MemberGroups)
               SaveFemMemberGroupCore(g, schema.Id);
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>
      /// Удаляет схему МКЭ и все дочерние строки по schema_id вручную — ON DELETE CASCADE в
      /// объявлениях FK не выполняется, т.к. на соединении PRAGMA foreign_keys=OFF (см.
      /// SetDeleteJournalMode). Без явного удаления узлы/элементы импортированной сетки
      /// (обычно самая объёмная часть) оставались бы «осиротевшими» строками в БД — файл
      /// не уменьшался бы даже после VACUUM.
      /// </summary>
      public void DeleteFemSchema(CScore.Fem.FemSchema schema)
      {
         if (schema.Id == 0) return;
         List<int> resultIds;
         List<int> pinned = [];
         using var tx = _connection.BeginTransaction();
         try
         {
            using (var guard = _connection.CreateCommand())
            {
               guard.CommandText = "SELECT EXISTS(SELECT 1 FROM submodel_extractions WHERE parent_schema_id=@id)";
               guard.Parameters.AddWithValue("@id", schema.Id);
               if (Convert.ToInt64(guard.ExecuteScalar()) != 0)
                  throw new InvalidOperationException("Нельзя удалить родительскую FEM-схему, пока существуют извлечённые субмодели.");
            }
            resultIds = CollectFemSchemaResultIds(schema.Id);
            DeleteCalcResultsByIds(resultIds);
            // Схема — субмодель: результаты родителя, удержанные её извлечением, после удаления освобождаются.
            using (var pin = _connection.CreateCommand())
            {
               pin.CommandText = "SELECT parent_result_id FROM submodel_extractions WHERE submodel_schema_id=@id";
               pin.Parameters.AddWithValue("@id", schema.Id);
               using var pr = pin.ExecuteReader();
               while (pr.Read()) pinned.Add(pr.GetInt32(0));
            }
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM coordinate_grids      WHERE owner_schema_id=@id;
               DELETE FROM fem_checks            WHERE schema_id=@id;
               DELETE FROM fem_analyses           WHERE schema_id=@id;
               DELETE FROM fem_load_definitions   WHERE schema_id=@id;
               DELETE FROM fem_imperfections      WHERE schema_id=@id;
               DELETE FROM fem_node_loads         WHERE schema_id=@id;
               DELETE FROM fem_member_loads       WHERE schema_id=@id;
               DELETE FROM fem_kinematic_loads    WHERE schema_id=@id;
               DELETE FROM fem_element_loads      WHERE schema_id=@id;
               DELETE FROM fem_mesh_node_loads    WHERE schema_id=@id;
               DELETE FROM fem_mesh_node_supports WHERE schema_id=@id;
               DELETE FROM fem_springs            WHERE schema_id=@id;
               DELETE FROM fem_line_supports      WHERE schema_id=@id;
               DELETE FROM fem_field_values       WHERE field_id IN (SELECT id FROM fem_fields WHERE schema_id=@id);
               DELETE FROM fem_fields             WHERE schema_id=@id;
               DELETE FROM fem_param_overrides    WHERE schema_id=@id;
               DELETE FROM fem_rigid_bodies       WHERE schema_id=@id;
               DELETE FROM fem_node_rigid_bodies  WHERE schema_id=@id;
               DELETE FROM fem_load_cases         WHERE schema_id=@id;
               DELETE FROM fem_member_groups      WHERE schema_id=@id;
               DELETE FROM submodel_materializations
                 WHERE scenario_id IN (SELECT id FROM submodel_boundary_scenarios
                   WHERE extraction_id IN (SELECT id FROM submodel_extractions WHERE submodel_schema_id=@id));
               DELETE FROM submodel_boundary_scenarios
                 WHERE extraction_id IN (SELECT id FROM submodel_extractions WHERE submodel_schema_id=@id);
               DELETE FROM submodel_extraction_nodes
                 WHERE extraction_id IN (SELECT id FROM submodel_extractions WHERE submodel_schema_id=@id);
               DELETE FROM submodel_extraction_segments
                 WHERE extraction_id IN (SELECT id FROM submodel_extractions WHERE submodel_schema_id=@id);
               DELETE FROM submodel_extractions   WHERE submodel_schema_id=@id;
               DELETE FROM fem_elements           WHERE schema_id=@id;
               DELETE FROM fem_schema_reinforcement_files WHERE schema_id=@id;
               DELETE FROM fem_schema_selected_reinforcement_files WHERE schema_id=@id;
               DELETE FROM fem_schema_source_files WHERE schema_id=@id;
               DELETE FROM fem_schema_stiffnesses WHERE schema_id=@id;
               DELETE FROM fem_fragment_mask_items   WHERE mask_id IN (SELECT id FROM fem_fragment_masks WHERE schema_id=@id);
               DELETE FROM fem_fragment_masks        WHERE schema_id=@id;
               DELETE FROM fem_fragment_cut_bc       WHERE cut_id IN (SELECT id FROM fem_fragment_cuts WHERE schema_id=@id);
               DELETE FROM fem_fragment_cuts         WHERE schema_id=@id;
               DELETE FROM fem_fragment_ref_elements WHERE schema_id=@id;
               DELETE FROM fem_fragment_field_loads  WHERE schema_id=@id;
               DELETE FROM fem_fragment_rebar_sources WHERE schema_id=@id;
               DELETE FROM planar_connection_mappings WHERE connection_id IN (SELECT id FROM planar_connections
                 WHERE region_a_id IN (SELECT id FROM planar_regions WHERE schema_id=@id)
                    OR region_b_id IN (SELECT id FROM planar_regions WHERE schema_id=@id));
               DELETE FROM planar_connections
                 WHERE region_a_id IN (SELECT id FROM planar_regions WHERE schema_id=@id)
                    OR region_b_id IN (SELECT id FROM planar_regions WHERE schema_id=@id);
               DELETE FROM planar_regions         WHERE schema_id=@id;
               DELETE FROM fem_mesh_nodes         WHERE schema_id=@id;
               DELETE FROM fem_members            WHERE schema_id=@id;
               DELETE FROM fem_nodes              WHERE schema_id=@id;
               DELETE FROM fem_schemas            WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", schema.Id);
            cmd.ExecuteNonQuery();
            resultIds.AddRange(DeleteReleasedFemResults(pinned));
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         FemSchemas.Remove(schema);
         ForgetFemSchemaResults(schema.Id, resultIds);
      }

      public List<CScore.Fem.FemLoadCase> GetFemLoadCases(int schemaId)
      {
         var result = new List<CScore.Fem.FemLoadCase>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, tag, load_type, sp20_type, sp20_group,
                   gamma_f_unfav, gamma_f_fav, psi1, psi2, self_weight_factor, origin, source_load_num, long_term_share,
                   parent_load_case_id
            FROM fem_load_cases WHERE schema_id=@sid ORDER BY id
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var r = cmd.ExecuteReader();
         while (r.Read())
            result.Add(new CScore.Fem.FemLoadCase
            {
               Id          = r.GetInt32(0),
               SchemaId    = schemaId,
               Tag         = r.GetString(1),
               LoadType    = r.IsDBNull(2) ? null : r.GetString(2),
               Sp20Type    = r.IsDBNull(3) ? "short_term" : r.GetString(3),
               Sp20Group   = r.IsDBNull(4) ? null : r.GetString(4),
               GammaFUnfav = r.IsDBNull(5) ? null : r.GetDouble(5),
               GammaFFav   = r.IsDBNull(6) ? null : r.GetDouble(6),
               Psi1        = r.IsDBNull(7) ? null : r.GetDouble(7),
               Psi2        = r.IsDBNull(8) ? null : r.GetDouble(8),
               SelfWeightFactor = r.IsDBNull(9) ? null : r.GetDouble(9),
               Origin      = r.GetString(10),
               SourceLoadNum = r.IsDBNull(11) ? null : r.GetInt32(11),
               LongTermShare = r.IsDBNull(12) ? null : r.GetDouble(12),
               ParentLoadCaseId = r.IsDBNull(13) ? null : r.GetInt32(13)
            });
         return result;
      }

      public void SaveFemLoadCase(CScore.Fem.FemLoadCase loadCase)
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            if (loadCase.Id == 0)
            {
               cmd.CommandText = """
                  INSERT INTO fem_load_cases
                     (schema_id, tag, load_type, sp20_type, sp20_group,
                      gamma_f_unfav, gamma_f_fav, psi1, psi2, self_weight_factor, origin, source_load_num, long_term_share, parent_load_case_id)
                  VALUES (@sid, @tag, @lt, @st, @sg, @gu, @gf, @p1, @p2, @swf, @origin, @sln, @lts, @plc);
                  SELECT last_insert_rowid();
               """;
               AddFemLoadCaseParameters(cmd, loadCase);
               loadCase.Id = (int)(long)cmd.ExecuteScalar()!;
            }
            else
            {
               cmd.CommandText = """
                  UPDATE fem_load_cases SET tag=@tag, load_type=@lt, sp20_type=@st,
                     sp20_group=@sg, gamma_f_unfav=@gu, gamma_f_fav=@gf,
                     psi1=@p1, psi2=@p2, self_weight_factor=@swf, origin=@origin, source_load_num=@sln, long_term_share=@lts
                     WHERE id=@id AND schema_id=@sid
               """;
               AddFemLoadCaseParameters(cmd, loadCase);
               cmd.Parameters.AddWithValue("@id", loadCase.Id);
               cmd.ExecuteNonQuery();
            }

            var schema = FemSchemas.FirstOrDefault(s => s.Id == loadCase.SchemaId);
            if (schema != null && !schema.LoadCases.Contains(loadCase))
               schema.LoadCases.Add(loadCase);
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
      }

      public void DeleteFemLoadCase(CScore.Fem.FemLoadCase loadCase)
      {
         if (loadCase.Id == 0) return;
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM fem_node_loads      WHERE load_case_id=@id;
               DELETE FROM fem_member_loads    WHERE load_case_id=@id;
               DELETE FROM fem_kinematic_loads WHERE load_case_id=@id;
               DELETE FROM fem_element_loads   WHERE load_case_id=@id;
               DELETE FROM fem_mesh_node_loads WHERE load_case_id=@id;
               DELETE FROM fem_imperfections   WHERE load_case_id=@id;
               DELETE FROM fem_load_cases      WHERE id=@id;
               """;
            cmd.Parameters.AddWithValue("@id", loadCase.Id);
            cmd.ExecuteNonQuery();
            tx.Commit();
            FemSchemas.FirstOrDefault(s => s.Id == loadCase.SchemaId)?.LoadCases.Remove(loadCase);
         }
         catch { tx.Rollback(); throw; }
      }

      static void AddFemLoadCaseParameters(SqliteCommand cmd, CScore.Fem.FemLoadCase loadCase)
      {
         cmd.Parameters.AddWithValue("@sid", loadCase.SchemaId);
         cmd.Parameters.AddWithValue("@tag", loadCase.Tag);
         cmd.Parameters.AddWithValue("@lt", (object?)loadCase.LoadType ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@st", loadCase.Sp20Type);
         cmd.Parameters.AddWithValue("@sg", (object?)loadCase.Sp20Group ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@gu", (object?)loadCase.GammaFUnfav ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@gf", (object?)loadCase.GammaFFav ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@p1", (object?)loadCase.Psi1 ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@p2", (object?)loadCase.Psi2 ?? DBNull.Value);
         AddFemLoadCaseExtraParameters(cmd, loadCase);
      }

      /// <summary>Параметры v77: @swf (коэффициент собственного веса), @origin, @sln (номер в источнике); v87: @lts (доля
      /// длительной части).</summary>
      static void AddFemLoadCaseExtraParameters(SqliteCommand cmd, CScore.Fem.FemLoadCase loadCase)
      {
         cmd.Parameters.AddWithValue("@swf", (object?)loadCase.SelfWeightFactor ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@origin", loadCase.Origin);
         cmd.Parameters.AddWithValue("@sln", (object?)loadCase.SourceLoadNum ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@lts", (object?)loadCase.LongTermShare ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@plc", (object?)loadCase.ParentLoadCaseId ?? DBNull.Value);
      }

      public List<CScore.Fem.FemNodeLoad> GetFemNodeLoads(int schemaId, int? loadCaseId = null)
      {
         var result = new List<CScore.Fem.FemNodeLoad>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, load_case_id, node_id, fx, fy, fz, mx, my, mz
            FROM fem_node_loads
            WHERE schema_id=@sid AND (@lc IS NULL OR load_case_id=@lc)
            ORDER BY id
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@lc", (object?)loadCaseId ?? DBNull.Value);
         using var r = cmd.ExecuteReader();
         while (r.Read())
            result.Add(new CScore.Fem.FemNodeLoad
            {
               Id         = r.GetInt32(0), SchemaId = schemaId,
               LoadCaseId = r.GetInt32(1), NodeId = r.GetInt32(2),
               Fx = r.GetDouble(3), Fy = r.GetDouble(4), Fz = r.GetDouble(5),
               Mx = r.GetDouble(6), My = r.GetDouble(7), Mz = r.GetDouble(8)
            });
         return result;
      }

      /// <summary>Возвращает статические заданные перемещения и повороты узлов схемы.</summary>
      public List<CScore.Fem.FemKinematicLoad> GetFemKinematicLoads(int schemaId, int? loadCaseId = null)
      {
         var result = new List<CScore.Fem.FemKinematicLoad>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, load_case_id, node_id, dof, value
            FROM fem_kinematic_loads
            WHERE schema_id=@sid AND (@lc IS NULL OR load_case_id=@lc)
            ORDER BY id
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@lc", (object?)loadCaseId ?? DBNull.Value);
         using var r = cmd.ExecuteReader();
         while (r.Read())
            result.Add(new CScore.Fem.FemKinematicLoad
            {
               Id = r.GetInt32(0), SchemaId = schemaId,
               LoadCaseId = r.GetInt32(1), NodeId = r.GetInt32(2),
               Dof = r.GetInt32(3), Value = r.GetDouble(4)
            });
         return result;
      }

      /// <summary>Возвращает распределённые нагрузки конструктивных стержней схемы.</summary>
      public List<CScore.Fem.FemMemberLoad> GetFemMemberLoads(int schemaId, int? loadCaseId = null)
      {
         var result = new List<CScore.Fem.FemMemberLoad>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, load_case_id, member_id, coordinate_system, distribution_type,
                   start_offset_m, end_offset_m, qx_start, qy_start, qz_start,
                   qx_end, qy_end, qz_end, mx, my, mz
            FROM fem_member_loads
            WHERE schema_id=@sid AND (@lc IS NULL OR load_case_id=@lc)
            ORDER BY id
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@lc", (object?)loadCaseId ?? DBNull.Value);
         using var r = cmd.ExecuteReader();
         while (r.Read())
            result.Add(new CScore.Fem.FemMemberLoad
            {
               Id = r.GetInt32(0), SchemaId = schemaId,
               LoadCaseId = r.GetInt32(1), MemberId = r.GetInt32(2),
               CoordinateSystem = r.GetString(3), DistributionType = r.GetString(4),
               StartOffsetM = r.GetDouble(5), EndOffsetM = r.GetDouble(6),
               QxStart = r.GetDouble(7), QyStart = r.GetDouble(8), QzStart = r.GetDouble(9),
               QxEnd = r.GetDouble(10), QyEnd = r.GetDouble(11), QzEnd = r.GetDouble(12),
               Mx = r.GetDouble(13), My = r.GetDouble(14), Mz = r.GetDouble(15)
            });
         return result;
      }

      public List<CScore.Fem.FemLoadDefinition> GetFemLoadDefinitions(int schemaId)
      {
         var result = new List<CScore.Fem.FemLoadDefinition>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, tag, description, expression_json, source_kind, combination_type
            FROM fem_load_definitions WHERE schema_id=@sid ORDER BY id
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var r = cmd.ExecuteReader();
         while (r.Read())
            result.Add(new CScore.Fem.FemLoadDefinition
            {
               Id = r.GetInt32(0), SchemaId = schemaId, Tag = r.GetString(1),
               Description = r.IsDBNull(2) ? null : r.GetString(2), ExpressionJson = r.GetString(3),
               SourceKind = r.GetString(4), CombinationType = r.IsDBNull(5) ? null : r.GetString(5)
            });
         return result;
      }

      public void SaveFemLoadDefinition(CScore.Fem.FemLoadDefinition definition)
      {
         using var cmd = _connection.CreateCommand();
         if (definition.Id <= 0)
         {
            cmd.CommandText = """
               INSERT INTO fem_load_definitions (schema_id, tag, description, expression_json, source_kind, combination_type)
               VALUES (@sid, @tag, @desc, @expr, @source, @type); SELECT last_insert_rowid();
            """;
            AddFemLoadDefinitionParameters(cmd, definition);
            definition.Id = (int)(long)cmd.ExecuteScalar()!;
         }
         else
         {
            cmd.CommandText = """
               UPDATE fem_load_definitions SET tag=@tag, description=@desc, expression_json=@expr,
                   source_kind=@source, combination_type=@type WHERE id=@id AND schema_id=@sid
            """;
            AddFemLoadDefinitionParameters(cmd, definition);
            cmd.Parameters.AddWithValue("@id", definition.Id);
            cmd.ExecuteNonQuery();
         }
      }

      public void DeleteFemLoadDefinition(CScore.Fem.FemLoadDefinition definition)
      {
         if (definition.Id != 0)
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM fem_load_definitions WHERE id=@id AND schema_id=@sid";
            cmd.Parameters.AddWithValue("@id", definition.Id);
            cmd.Parameters.AddWithValue("@sid", definition.SchemaId);
            cmd.ExecuteNonQuery();
         }
         FemSchemas.FirstOrDefault(schema => schema.Id == definition.SchemaId)?.LoadDefinitions.Remove(definition);
      }

      static void AddFemLoadDefinitionParameters(SqliteCommand cmd, CScore.Fem.FemLoadDefinition definition)
      {
         cmd.Parameters.AddWithValue("@sid", definition.SchemaId);
         cmd.Parameters.AddWithValue("@tag", definition.Tag);
         cmd.Parameters.AddWithValue("@desc", (object?)definition.Description ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@expr", definition.ExpressionJson);
         cmd.Parameters.AddWithValue("@source", definition.SourceKind);
         cmd.Parameters.AddWithValue("@type", (object?)definition.CombinationType ?? DBNull.Value);
      }

      public void SaveFemNodeLoad(CScore.Fem.FemNodeLoad load)
      {
         ValidateFemNodeLoadReferences(load);
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            if (load.Id == 0)
            {
               cmd.CommandText = """
                  INSERT INTO fem_node_loads
                     (schema_id, load_case_id, node_id, fx, fy, fz, mx, my, mz)
                  VALUES (@sid, @lc, @nid, @fx, @fy, @fz, @mx, @my, @mz);
                  SELECT last_insert_rowid();
               """;
               AddFemNodeLoadParameters(cmd, load);
               load.Id = (int)(long)cmd.ExecuteScalar()!;
            }
            else
            {
               cmd.CommandText = """
                  UPDATE fem_node_loads SET load_case_id=@lc, node_id=@nid,
                     fx=@fx, fy=@fy, fz=@fz, mx=@mx, my=@my, mz=@mz
                  WHERE id=@id AND schema_id=@sid
               """;
               AddFemNodeLoadParameters(cmd, load);
               cmd.Parameters.AddWithValue("@id", load.Id);
               cmd.ExecuteNonQuery();
            }
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
      }

      public void DeleteFemNodeLoad(CScore.Fem.FemNodeLoad load)
      {
         if (load.Id == 0) return;
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM fem_node_loads WHERE id=@id";
         cmd.Parameters.AddWithValue("@id", load.Id);
         cmd.ExecuteNonQuery();
      }

      /// <summary>Сохраняет или обновляет заданное перемещение/поворот узла.</summary>
      public void SaveFemKinematicLoad(CScore.Fem.FemKinematicLoad load)
      {
         ValidateFemKinematicLoadReferences(load);
         if (load.Dof is < 1 or > 6 || !double.IsFinite(load.Value))
            throw new InvalidOperationException("Кинематическая нагрузка должна иметь DOF от 1 до 6 и конечное значение.");
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            if (load.Id == 0)
            {
               cmd.CommandText = """
                  INSERT INTO fem_kinematic_loads (schema_id, load_case_id, node_id, dof, value)
                  VALUES (@sid, @lc, @nid, @dof, @value);
                  SELECT last_insert_rowid();
               """;
               AddFemKinematicLoadParameters(cmd, load);
               load.Id = (int)(long)cmd.ExecuteScalar()!;
            }
            else
            {
               cmd.CommandText = """
                  UPDATE fem_kinematic_loads SET load_case_id=@lc, node_id=@nid, dof=@dof, value=@value
                  WHERE id=@id AND schema_id=@sid
               """;
               AddFemKinematicLoadParameters(cmd, load);
               cmd.Parameters.AddWithValue("@id", load.Id);
               cmd.ExecuteNonQuery();
            }
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>Удаляет заданное перемещение/поворот узла.</summary>
      public void DeleteFemKinematicLoad(CScore.Fem.FemKinematicLoad load)
      {
         if (load.Id == 0) return;
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM fem_kinematic_loads WHERE id=@id AND schema_id=@sid";
         cmd.Parameters.AddWithValue("@id", load.Id);
         cmd.Parameters.AddWithValue("@sid", load.SchemaId);
         cmd.ExecuteNonQuery();
      }

      /// <summary>Сохраняет или обновляет распределённую нагрузку стержня.</summary>
      public void SaveFemMemberLoad(CScore.Fem.FemMemberLoad load)
      {
         ValidateFemMemberLoadReferences(load);
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            if (load.Id == 0)
            {
               cmd.CommandText = """
                  INSERT INTO fem_member_loads
                     (schema_id, load_case_id, member_id, coordinate_system, distribution_type,
                      start_offset_m, end_offset_m, qx_start, qy_start, qz_start,
                      qx_end, qy_end, qz_end, mx, my, mz)
                  VALUES (@sid, @lc, @mid, @cs, @dt, @so, @eo, @qxs, @qys, @qzs, @qxe, @qye, @qze, @mx, @my, @mz);
                  SELECT last_insert_rowid();
               """;
               AddFemMemberLoadParameters(cmd, load);
               load.Id = (int)(long)cmd.ExecuteScalar()!;
            }
            else
            {
               cmd.CommandText = """
                  UPDATE fem_member_loads SET load_case_id=@lc, member_id=@mid,
                     coordinate_system=@cs, distribution_type=@dt,
                     start_offset_m=@so, end_offset_m=@eo,
                     qx_start=@qxs, qy_start=@qys, qz_start=@qzs,
                     qx_end=@qxe, qy_end=@qye, qz_end=@qze,
                     mx=@mx, my=@my, mz=@mz
                  WHERE id=@id AND schema_id=@sid
               """;
               AddFemMemberLoadParameters(cmd, load);
               cmd.Parameters.AddWithValue("@id", load.Id);
               cmd.ExecuteNonQuery();
            }
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>Удаляет распределённую нагрузку стержня.</summary>
      public void DeleteFemMemberLoad(CScore.Fem.FemMemberLoad load)
      {
         if (load.Id == 0) return;
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "DELETE FROM fem_member_loads WHERE id=@id AND schema_id=@sid";
         cmd.Parameters.AddWithValue("@id", load.Id);
         cmd.Parameters.AddWithValue("@sid", load.SchemaId);
         cmd.ExecuteNonQuery();
      }

      static void AddFemMemberLoadParameters(SqliteCommand cmd, CScore.Fem.FemMemberLoad load)
      {
         cmd.Parameters.AddWithValue("@sid", load.SchemaId);
         cmd.Parameters.AddWithValue("@lc", load.LoadCaseId);
         cmd.Parameters.AddWithValue("@mid", load.MemberId);
         cmd.Parameters.AddWithValue("@cs", load.CoordinateSystem);
         cmd.Parameters.AddWithValue("@dt", load.DistributionType);
         cmd.Parameters.AddWithValue("@so", load.StartOffsetM);
         cmd.Parameters.AddWithValue("@eo", load.EndOffsetM);
         cmd.Parameters.AddWithValue("@qxs", load.QxStart);
         cmd.Parameters.AddWithValue("@qys", load.QyStart);
         cmd.Parameters.AddWithValue("@qzs", load.QzStart);
         cmd.Parameters.AddWithValue("@qxe", load.QxEnd);
         cmd.Parameters.AddWithValue("@qye", load.QyEnd);
         cmd.Parameters.AddWithValue("@qze", load.QzEnd);
         cmd.Parameters.AddWithValue("@mx", load.Mx);
         cmd.Parameters.AddWithValue("@my", load.My);
         cmd.Parameters.AddWithValue("@mz", load.Mz);
      }

      static void AddFemNodeLoadParameters(SqliteCommand cmd, CScore.Fem.FemNodeLoad load)
      {
         cmd.Parameters.AddWithValue("@sid", load.SchemaId);
         cmd.Parameters.AddWithValue("@lc", load.LoadCaseId);
         cmd.Parameters.AddWithValue("@nid", load.NodeId);
         cmd.Parameters.AddWithValue("@fx", load.Fx);
         cmd.Parameters.AddWithValue("@fy", load.Fy);
         cmd.Parameters.AddWithValue("@fz", load.Fz);
         cmd.Parameters.AddWithValue("@mx", load.Mx);
         cmd.Parameters.AddWithValue("@my", load.My);
         cmd.Parameters.AddWithValue("@mz", load.Mz);
      }

      static void AddFemKinematicLoadParameters(SqliteCommand cmd, CScore.Fem.FemKinematicLoad load)
      {
         cmd.Parameters.AddWithValue("@sid", load.SchemaId);
         cmd.Parameters.AddWithValue("@lc", load.LoadCaseId);
         cmd.Parameters.AddWithValue("@nid", load.NodeId);
         cmd.Parameters.AddWithValue("@dof", load.Dof);
         cmd.Parameters.AddWithValue("@value", load.Value);
      }

      public List<CScore.Fem.FemAnalysis> GetFemAnalyses(int schemaId)
      {
         var result = new List<CScore.Fem.FemAnalysis>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, tag, kind, load_expression_json, params_json, status, result_id, created
            FROM fem_analyses WHERE schema_id=@sid ORDER BY id
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var r = cmd.ExecuteReader();
         while (r.Read())
            result.Add(ReadFemAnalysis(r, schemaId));
         return result;
      }

      public CScore.Fem.FemAnalysis? GetFemAnalysis(int id)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, schema_id, tag, kind, load_expression_json, params_json, status, result_id, created
            FROM fem_analyses WHERE id=@id
         """;
         cmd.Parameters.AddWithValue("@id", id);
         using var r = cmd.ExecuteReader();
         return r.Read() ? ReadFemAnalysis(r, r.GetInt32(1), hasSchemaColumn: true) : null;
      }

      static CScore.Fem.FemAnalysis ReadFemAnalysis(SqliteDataReader r, int schemaId, bool hasSchemaColumn = false)
      {
         int offset = hasSchemaColumn ? 1 : 0;
         return new CScore.Fem.FemAnalysis
         {
            Id                 = r.GetInt32(0),
            SchemaId           = schemaId,
            Tag                = r.GetString(1 + offset),
            Kind               = r.GetString(2 + offset),
            LoadExpressionJson = r.GetString(3 + offset),
            ParamsJson         = r.GetString(4 + offset),
            Status             = r.GetString(5 + offset),
            ResultId           = r.IsDBNull(6 + offset) ? null : r.GetInt32(6 + offset),
            Created            = r.GetString(7 + offset)
         };
      }

      public void SaveFemAnalysis(CScore.Fem.FemAnalysis analysis)
      {
         List<int> released = [];
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            if (analysis.Id == 0)
            {
               cmd.CommandText = """
                  INSERT INTO fem_analyses
                     (schema_id, tag, kind, load_expression_json, params_json, status, result_id, created)
                  VALUES (@sid, @tag, @kind, @expr, @params, @status, @rid, @created);
                  SELECT last_insert_rowid();
               """;
               AddFemAnalysisParameters(cmd, analysis);
               analysis.Id = (int)(long)cmd.ExecuteScalar()!;
            }
            else
            {
               int? previousResult = StoredFemAnalysisResultId(analysis.Id);
               cmd.CommandText = """
                  UPDATE fem_analyses SET tag=@tag, kind=@kind, load_expression_json=@expr,
                     params_json=@params, status=@status, result_id=@rid WHERE id=@id AND schema_id=@sid
               """;
               AddFemAnalysisParameters(cmd, analysis);
               cmd.Parameters.AddWithValue("@id", analysis.Id);
               cmd.ExecuteNonQuery();
               // Сброс или новый расчёт: прежний результат удаляется, если на него больше никто не ссылается.
               if (previousResult is int prev && prev != analysis.ResultId)
                  released = DeleteReleasedFemResults([prev]);
            }
            var schema = FemSchemas.FirstOrDefault(s => s.Id == analysis.SchemaId);
            if (schema != null && !schema.Analyses.Contains(analysis))
            {
               // Та же постановка, прочитанная из БД заново (служебные «Маски фрагмента»), — замена, а не вторая строка дерева.
               int same = schema.Analyses.ToList().FindIndex(a => a.Id == analysis.Id);
               if (same >= 0) schema.Analyses[same] = analysis;
               else schema.Analyses.Add(analysis);
            }
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         ForgetCalcResults(released);
      }

      /// <summary>Удаляет постановку расчёта и её calc_results (может содержать полные данные
      /// по всем узлам/элементам большой схемы — без явного удаления оставался бы «осиротевшим»,
      /// как и в DeleteFemSchema/DeleteForceSet).</summary>
      public void DeleteFemAnalysis(CScore.Fem.FemAnalysis analysis)
      {
         if (analysis.Id == 0) return;
         List<int> released;
         using var tx = _connection.BeginTransaction();
         try
         {
            int? stored = StoredFemAnalysisResultId(analysis.Id);
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM fem_analyses WHERE id=@id";
            cmd.Parameters.AddWithValue("@id", analysis.Id);
            cmd.ExecuteNonQuery();
            // Результат, на который ссылается извлечение субмодели, остаётся до удаления субмодели.
            released = DeleteReleasedFemResults(new[] { stored, analysis.ResultId }.OfType<int>());
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         ForgetCalcResults(released);
         FemSchemas.FirstOrDefault(s => s.Id == analysis.SchemaId)?.Analyses.Remove(analysis);
      }

      static void AddFemAnalysisParameters(SqliteCommand cmd, CScore.Fem.FemAnalysis analysis)
      {
         cmd.Parameters.AddWithValue("@sid", analysis.SchemaId);
         cmd.Parameters.AddWithValue("@tag", analysis.Tag);
         cmd.Parameters.AddWithValue("@kind", analysis.Kind);
         cmd.Parameters.AddWithValue("@expr", analysis.LoadExpressionJson);
         cmd.Parameters.AddWithValue("@params", analysis.ParamsJson);
         cmd.Parameters.AddWithValue("@status", analysis.Status);
         cmd.Parameters.AddWithValue("@rid", (object?)analysis.ResultId ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@created", analysis.Created);
      }

      void ValidateFemNodeLoadReferences(CScore.Fem.FemNodeLoad load)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT
              (SELECT schema_id FROM fem_nodes WHERE id=@nid),
              (SELECT schema_id FROM fem_load_cases WHERE id=@lc)
         """;
         cmd.Parameters.AddWithValue("@nid", load.NodeId);
         cmd.Parameters.AddWithValue("@lc", load.LoadCaseId);
         using var r = cmd.ExecuteReader();
         if (!r.Read() || r.IsDBNull(0) || r.IsDBNull(1))
            throw new InvalidOperationException("Узловая нагрузка ссылается на неизвестный узел или загружение.");
         if (r.GetInt32(0) != load.SchemaId || r.GetInt32(1) != load.SchemaId)
            throw new InvalidOperationException("Узел, загружение и узловая нагрузка должны принадлежать одной FEM-схеме.");
      }

      void ValidateFemKinematicLoadReferences(CScore.Fem.FemKinematicLoad load)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT
              (SELECT schema_id FROM fem_nodes WHERE id=@nid),
              (SELECT schema_id FROM fem_load_cases WHERE id=@lc)
         """;
         cmd.Parameters.AddWithValue("@nid", load.NodeId);
         cmd.Parameters.AddWithValue("@lc", load.LoadCaseId);
         using var r = cmd.ExecuteReader();
         if (!r.Read() || r.IsDBNull(0) || r.IsDBNull(1))
            throw new InvalidOperationException("Кинематическая нагрузка ссылается на неизвестный узел или загружение.");
         if (r.GetInt32(0) != load.SchemaId || r.GetInt32(1) != load.SchemaId)
            throw new InvalidOperationException("Узел, загружение и кинематическая нагрузка должны принадлежать одной FEM-схеме.");
      }

      void ValidateFemMemberLoadReferences(CScore.Fem.FemMemberLoad load)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT
              (SELECT schema_id FROM fem_members WHERE id=@mid),
              (SELECT schema_id FROM fem_load_cases WHERE id=@lc)
         """;
         cmd.Parameters.AddWithValue("@mid", load.MemberId);
         cmd.Parameters.AddWithValue("@lc", load.LoadCaseId);
         using var r = cmd.ExecuteReader();
         if (!r.Read() || r.IsDBNull(0) || r.IsDBNull(1))
            throw new InvalidOperationException("Распределённая нагрузка ссылается на неизвестный стержень или загружение.");
         if (r.GetInt32(0) != load.SchemaId || r.GetInt32(1) != load.SchemaId)
            throw new InvalidOperationException("Стержень, загружение и распределённая нагрузка должны принадлежать одной FEM-схеме.");
      }

      /// <summary>Массовая вставка узлов и элементов МКЭ-схемы. Существующие записи для schemaId удаляются.</summary>
      public void SaveFemTopology(
         int schemaId,
         IReadOnlyList<CScore.Fem.FemNode>        nodes,
         IReadOnlyList<CScore.Fem.FemMember>      members,
         IReadOnlyList<CScore.Fem.FemMemberGroup> memberGroups)
      {
         var oldNodesById = GetFemNodes(schemaId).ToDictionary(node => node.Id);
         var oldMembersById = GetFemMembers(schemaId).ToDictionary(member => member.Id);
         var newTags = nodes.Select(node => node.NodeTag).ToList();
         if (newTags.Count != newTags.Distinct(StringComparer.Ordinal).Count())
            throw new InvalidOperationException("Теги узлов FEM-схемы должны быть уникальными.");

         var preservedLoads = new List<(string NodeTag, CScore.Fem.FemNodeLoad Load)>();
         foreach (var load in GetFemNodeLoads(schemaId))
         {
            if (!oldNodesById.TryGetValue(load.NodeId, out var oldNode))
               throw new InvalidOperationException($"Узловая нагрузка {load.Id} ссылается на отсутствующий узел {load.NodeId}.");
            if (!newTags.Contains(oldNode.NodeTag, StringComparer.Ordinal))
               throw new InvalidOperationException($"Нельзя удалить загруженный узел с тегом '{oldNode.NodeTag}'.");
            preservedLoads.Add((oldNode.NodeTag, load));
         }

         var preservedKinematicLoads = new List<(string NodeTag, CScore.Fem.FemKinematicLoad Load)>();
         foreach (var load in GetFemKinematicLoads(schemaId))
         {
            if (!oldNodesById.TryGetValue(load.NodeId, out var oldNode))
               throw new InvalidOperationException($"Кинематическая нагрузка {load.Id} ссылается на отсутствующий узел.");
            if (!newTags.Contains(oldNode.NodeTag, StringComparer.Ordinal))
               throw new InvalidOperationException($"Нельзя удалить узел с кинематической нагрузкой, тег '{oldNode.NodeTag}'.");
            preservedKinematicLoads.Add((oldNode.NodeTag, load));
         }

         var preservedMemberLoads = new List<(string MemberTag, CScore.Fem.FemMemberLoad Load)>();
         foreach (var load in GetFemMemberLoads(schemaId))
         {
            if (!oldMembersById.TryGetValue(load.MemberId, out var oldMember))
               throw new InvalidOperationException($"Распределённая нагрузка {load.Id} ссылается на отсутствующий стержень.");
            if (!members.Any(member => member.ElemTag == oldMember.ElemTag))
               throw new InvalidOperationException($"Нельзя удалить нагруженный стержень с тегом '{oldMember.ElemTag}'.");
            preservedMemberLoads.Add((oldMember.ElemTag, load));
         }

         List<int> removedGroupIds = [];
         using var tx = _connection.BeginTransaction();
         try
         {
            using var delCmd = _connection.CreateCommand();
            delCmd.CommandText = """
               DELETE FROM fem_member_loads  WHERE schema_id=@sid;
               DELETE FROM fem_kinematic_loads WHERE schema_id=@sid;
               DELETE FROM fem_members       WHERE schema_id=@sid;
               DELETE FROM fem_node_loads WHERE schema_id=@sid;
               DELETE FROM fem_nodes    WHERE schema_id=@sid;
            """;
            delCmd.Parameters.AddWithValue("@sid", schemaId);
            delCmd.ExecuteNonQuery();

            using var nodeCmd = _connection.CreateCommand();
            nodeCmd.CommandText = """
               INSERT INTO fem_nodes (schema_id, node_tag, x, y, z, dof_mask)
               VALUES (@sid, @tag, @x, @y, @z, @dm)
            """;
            nodeCmd.Parameters.Add("@sid", Microsoft.Data.Sqlite.SqliteType.Integer);
            nodeCmd.Parameters.Add("@tag", Microsoft.Data.Sqlite.SqliteType.Text);
            nodeCmd.Parameters.Add("@x",   Microsoft.Data.Sqlite.SqliteType.Real);
            nodeCmd.Parameters.Add("@y",   Microsoft.Data.Sqlite.SqliteType.Real);
            nodeCmd.Parameters.Add("@z",   Microsoft.Data.Sqlite.SqliteType.Real);
            nodeCmd.Parameters.Add("@dm",  Microsoft.Data.Sqlite.SqliteType.Integer);
            nodeCmd.CommandText += "; SELECT last_insert_rowid();";
            var newNodeIds = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var n in nodes)
            {
               nodeCmd.Parameters["@sid"].Value = schemaId;
               nodeCmd.Parameters["@tag"].Value = n.NodeTag;
               nodeCmd.Parameters["@x"].Value   = n.X;
               nodeCmd.Parameters["@y"].Value   = n.Y;
               nodeCmd.Parameters["@z"].Value   = n.Z;
               nodeCmd.Parameters["@dm"].Value  = n.DofMask;
               newNodeIds[n.NodeTag] = (int)(long)nodeCmd.ExecuteScalar()!;
            }

            using var loadCmd = _connection.CreateCommand();
            loadCmd.CommandText = """
               INSERT INTO fem_node_loads
                  (schema_id, load_case_id, node_id, fx, fy, fz, mx, my, mz)
               VALUES (@sid, @lc, @nid, @fx, @fy, @fz, @mx, @my, @mz)
            """;
            loadCmd.Parameters.Add("@sid", Microsoft.Data.Sqlite.SqliteType.Integer);
            loadCmd.Parameters.Add("@lc",  Microsoft.Data.Sqlite.SqliteType.Integer);
            loadCmd.Parameters.Add("@nid", Microsoft.Data.Sqlite.SqliteType.Integer);
            loadCmd.Parameters.Add("@fx",  Microsoft.Data.Sqlite.SqliteType.Real);
            loadCmd.Parameters.Add("@fy",  Microsoft.Data.Sqlite.SqliteType.Real);
            loadCmd.Parameters.Add("@fz",  Microsoft.Data.Sqlite.SqliteType.Real);
            loadCmd.Parameters.Add("@mx",  Microsoft.Data.Sqlite.SqliteType.Real);
            loadCmd.Parameters.Add("@my",  Microsoft.Data.Sqlite.SqliteType.Real);
            loadCmd.Parameters.Add("@mz",  Microsoft.Data.Sqlite.SqliteType.Real);
            foreach (var (nodeTag, load) in preservedLoads)
            {
               loadCmd.Parameters["@sid"].Value = schemaId;
               loadCmd.Parameters["@lc"].Value  = load.LoadCaseId;
               loadCmd.Parameters["@nid"].Value = newNodeIds[nodeTag];
               loadCmd.Parameters["@fx"].Value  = load.Fx;
               loadCmd.Parameters["@fy"].Value  = load.Fy;
               loadCmd.Parameters["@fz"].Value  = load.Fz;
               loadCmd.Parameters["@mx"].Value  = load.Mx;
               loadCmd.Parameters["@my"].Value  = load.My;
               loadCmd.Parameters["@mz"].Value  = load.Mz;
               loadCmd.ExecuteNonQuery();
            }

            using var kinematicLoadCmd = _connection.CreateCommand();
            kinematicLoadCmd.CommandText = """
               INSERT INTO fem_kinematic_loads (schema_id, load_case_id, node_id, dof, value)
               VALUES (@sid, @lc, @nid, @dof, @value)
            """;
            foreach (var (nodeTag, load) in preservedKinematicLoads)
            {
               kinematicLoadCmd.Parameters.Clear();
               kinematicLoadCmd.Parameters.AddWithValue("@sid", schemaId);
               kinematicLoadCmd.Parameters.AddWithValue("@lc", load.LoadCaseId);
               kinematicLoadCmd.Parameters.AddWithValue("@nid", newNodeIds[nodeTag]);
               kinematicLoadCmd.Parameters.AddWithValue("@dof", load.Dof);
               kinematicLoadCmd.Parameters.AddWithValue("@value", load.Value);
               kinematicLoadCmd.ExecuteNonQuery();
            }

            using var elemCmd = _connection.CreateCommand();
            elemCmd.CommandText = """
               INSERT INTO fem_members (schema_id, elem_tag, elem_type, node_ids_json, section_tag, material_tag, thickness_m,
                                         cross_section_id, gj_strategy, gj_manual_value, gj_torsion_task_id,
                                         target_mesh_length_m)
               VALUES (@sid, @tag, @etype, @nids, @stag, @mtag, @thk, @csid, @gjs, @gjv, @gjt, @tml);
               SELECT last_insert_rowid();
            """;
            elemCmd.Parameters.Add("@sid",  Microsoft.Data.Sqlite.SqliteType.Integer);
            elemCmd.Parameters.Add("@tag",  Microsoft.Data.Sqlite.SqliteType.Text);
            elemCmd.Parameters.Add("@etype",Microsoft.Data.Sqlite.SqliteType.Text);
            elemCmd.Parameters.Add("@nids", Microsoft.Data.Sqlite.SqliteType.Text);
            elemCmd.Parameters.Add("@stag", Microsoft.Data.Sqlite.SqliteType.Text);
            elemCmd.Parameters.Add("@mtag", Microsoft.Data.Sqlite.SqliteType.Text);
            elemCmd.Parameters.Add("@thk",  Microsoft.Data.Sqlite.SqliteType.Real);
            elemCmd.Parameters.Add("@csid", Microsoft.Data.Sqlite.SqliteType.Integer);
            elemCmd.Parameters.Add("@gjs",  Microsoft.Data.Sqlite.SqliteType.Text);
            elemCmd.Parameters.Add("@gjv",  Microsoft.Data.Sqlite.SqliteType.Real);
            elemCmd.Parameters.Add("@gjt",  Microsoft.Data.Sqlite.SqliteType.Integer);
            elemCmd.Parameters.Add("@tml",  Microsoft.Data.Sqlite.SqliteType.Real);
            var newMemberIds = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in members)
            {
               elemCmd.Parameters["@sid"].Value   = schemaId;
               elemCmd.Parameters["@tag"].Value   = e.ElemTag;
               elemCmd.Parameters["@etype"].Value = e.ElemType;
               elemCmd.Parameters["@nids"].Value  = e.NodeIdsJson;
               elemCmd.Parameters["@stag"].Value  = (object?)e.SectionTag ?? DBNull.Value;
               elemCmd.Parameters["@mtag"].Value  = (object?)e.MaterialTag ?? DBNull.Value;
               elemCmd.Parameters["@thk"].Value   = e.ThicknessM.HasValue ? e.ThicknessM.Value : DBNull.Value;
               elemCmd.Parameters["@csid"].Value  = (object?)e.CrossSectionId ?? DBNull.Value;
               elemCmd.Parameters["@gjs"].Value   = e.GjStrategy;
               elemCmd.Parameters["@gjv"].Value   = (object?)e.GjManualValue ?? DBNull.Value;
               elemCmd.Parameters["@gjt"].Value   = (object?)e.GjTorsionTaskId ?? DBNull.Value;
               elemCmd.Parameters["@tml"].Value   = (object?)e.TargetMeshLengthM ?? DBNull.Value;
               newMemberIds[e.ElemTag] = (int)(long)elemCmd.ExecuteScalar()!;
            }

            using var memberLoadCmd = _connection.CreateCommand();
            memberLoadCmd.CommandText = """
               INSERT INTO fem_member_loads
                  (schema_id, load_case_id, member_id, coordinate_system, distribution_type,
                   start_offset_m, end_offset_m, qx_start, qy_start, qz_start, qx_end, qy_end, qz_end,
                   mx, my, mz)
               VALUES (@sid, @lc, @mid, @cs, @dt, @so, @eo, @qxs, @qys, @qzs, @qxe, @qye, @qze, @mx, @my, @mz)
            """;
            foreach (var (memberTag, load) in preservedMemberLoads)
            {
               memberLoadCmd.Parameters.Clear();
               memberLoadCmd.Parameters.AddWithValue("@sid", schemaId);
               memberLoadCmd.Parameters.AddWithValue("@lc", load.LoadCaseId);
               memberLoadCmd.Parameters.AddWithValue("@mid", newMemberIds[memberTag]);
               memberLoadCmd.Parameters.AddWithValue("@cs", load.CoordinateSystem);
               memberLoadCmd.Parameters.AddWithValue("@dt", load.DistributionType);
               memberLoadCmd.Parameters.AddWithValue("@so", load.StartOffsetM);
               memberLoadCmd.Parameters.AddWithValue("@eo", load.EndOffsetM);
               memberLoadCmd.Parameters.AddWithValue("@qxs", load.QxStart);
               memberLoadCmd.Parameters.AddWithValue("@qys", load.QyStart);
               memberLoadCmd.Parameters.AddWithValue("@qzs", load.QzStart);
               memberLoadCmd.Parameters.AddWithValue("@qxe", load.QxEnd);
               memberLoadCmd.Parameters.AddWithValue("@qye", load.QyEnd);
               memberLoadCmd.Parameters.AddWithValue("@qze", load.QzEnd);
               memberLoadCmd.Parameters.AddWithValue("@mx", load.Mx);
               memberLoadCmd.Parameters.AddWithValue("@my", load.My);
               memberLoadCmd.Parameters.AddWithValue("@mz", load.Mz);
               memberLoadCmd.ExecuteNonQuery();
            }

            var schema = FemSchemas.FirstOrDefault(s => s.Id == schemaId);
            removedGroupIds = SyncFemMemberGroupsCore(schemaId, memberGroups);

            if (schema != null)
            {
               schema.MemberGroups.Clear();
               foreach (var g in memberGroups.Where(g => g.SchemaId == schemaId))
                  schema.MemberGroups.Add(g);
            }

            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         ForgetFemChecksOfGroups(removedGroupIds);
      }

      /// <summary>
      /// Атомарно заменяет группы конструктивных элементов схемы, не затрагивая узлы/элементы —
      /// используется импортом топологии напрямую в сетку (SaveFemMeshSnapshot), где узлы и
      /// элементы конструктивного слоя (fem_nodes/fem_members) не участвуют.
      /// </summary>
      public void SaveFemMemberGroups(int schemaId, IReadOnlyList<CScore.Fem.FemMemberGroup> memberGroups)
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            using (var delCmd = _connection.CreateCommand())
            {
               delCmd.CommandText = "DELETE FROM fem_member_groups WHERE schema_id=@sid";
               delCmd.Parameters.AddWithValue("@sid", schemaId);
               delCmd.ExecuteNonQuery();
            }

            foreach (var g in memberGroups)
            {
               g.Id = 0;
               SaveFemMemberGroupCore(g, schemaId);
            }

            var schema = FemSchemas.FirstOrDefault(s => s.Id == schemaId);
            if (schema != null)
            {
               schema.MemberGroups.Clear();
               foreach (var g in memberGroups.Where(g => g.SchemaId == schemaId))
                  schema.MemberGroups.Add(g);
            }

            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>
      /// Атомарно заменяет узлы, элементы, члены, загружения и узловые нагрузки схемы
      /// слепком из FemSchemaEditSession. В отличие от SaveFemTopology, не консервирует
      /// старые нагрузки по тегу — сессия уже несёт актуальный набор.
      /// </summary>
      public void SaveFemSchemaEdit(
         int schemaId,
         IReadOnlyList<CScore.Fem.FemNode>        nodes,
         IReadOnlyList<CScore.Fem.FemMember>      members,
         IReadOnlyList<CScore.Fem.FemMemberGroup> memberGroups,
         IReadOnlyList<CScore.Fem.FemLoadCase>    loadCases,
         IReadOnlyList<CScore.Fem.FemNodeLoad>    nodeLoads,
         IReadOnlyList<CScore.Fem.FemLoadDefinition>? definitions = null)
         => SaveFemSchemaEdit(schemaId, nodes, members, memberGroups, loadCases, nodeLoads, [], [], definitions);

      /// <summary>Атомарно сохраняет FEM-схему вместе с узловыми и распределёнными нагрузками.</summary>
      public void SaveFemSchemaEdit(
         int schemaId,
         IReadOnlyList<CScore.Fem.FemNode>        nodes,
         IReadOnlyList<CScore.Fem.FemMember>      members,
         IReadOnlyList<CScore.Fem.FemMemberGroup> memberGroups,
         IReadOnlyList<CScore.Fem.FemLoadCase>    loadCases,
         IReadOnlyList<CScore.Fem.FemNodeLoad>    nodeLoads,
         IReadOnlyList<CScore.Fem.FemMemberLoad>  memberLoads,
         IReadOnlyList<CScore.Fem.FemLoadDefinition>? definitions = null)
         => SaveFemSchemaEdit(schemaId, nodes, members, memberGroups, loadCases, nodeLoads, memberLoads, [], definitions);

      public void SaveFemSchemaEdit(
         int schemaId,
         IReadOnlyList<CScore.Fem.FemNode>        nodes,
         IReadOnlyList<CScore.Fem.FemMember>      members,
         IReadOnlyList<CScore.Fem.FemMemberGroup> memberGroups,
         IReadOnlyList<CScore.Fem.FemLoadCase>    loadCases,
         IReadOnlyList<CScore.Fem.FemNodeLoad>    nodeLoads,
         IReadOnlyList<CScore.Fem.FemMemberLoad>  memberLoads,
         IReadOnlyList<CScore.Fem.FemKinematicLoad> kinematicLoads,
         IReadOnlyList<CScore.Fem.FemLoadDefinition>? definitions = null,
         IReadOnlyList<CScore.Fem.FemElementLoad>? elementLoads = null,
         IReadOnlyList<CScore.Fem.FemMeshNodeLoad>? meshNodeLoads = null,
         IReadOnlyList<CScore.Fem.FemLineSupport>? lineSupports = null,
         IReadOnlyList<CScore.Fem.FemSpring>? nodeSprings = null)
      {
         // Нагрузки сеточного уровня передаются парой: обе — полная замена, ни одной — сохраняются (с переводом Id загружений).
         if ((elementLoads == null) != (meshNodeLoads == null))
            throw new ArgumentException("Нагрузки на КЭ и на узлы сетки передаются вместе.");
         var newTags = nodes.Select(n => n.NodeTag).ToList();
         if (newTags.Count != newTags.Distinct(StringComparer.Ordinal).Count())
            throw new InvalidOperationException("Теги узлов FEM-схемы должны быть уникальными.");

         List<int> removedGroupIds = [];
         using var tx = _connection.BeginTransaction();
         try
         {
            // Загружения схемы до записи: новые (их нет среди прежних) дописываются в постановки «по всем загружениям»
            var priorLoadCaseIds = new HashSet<int>();
            using (var priorCmd = _connection.CreateCommand())
            {
               priorCmd.CommandText = "SELECT id FROM fem_load_cases WHERE schema_id=@sid";
               priorCmd.Parameters.AddWithValue("@sid", schemaId);
               using var rdr = priorCmd.ExecuteReader();
               while (rdr.Read()) priorLoadCaseIds.Add(rdr.GetInt32(0));
            }
            var loadCaseWasPrior = loadCases.Select(lc => priorLoadCaseIds.Contains(lc.Id)).ToList();

            using (var delCmd = _connection.CreateCommand())
            {
               delCmd.CommandText = """
                  DELETE FROM fem_node_loads    WHERE schema_id=@sid;
                  DELETE FROM fem_member_loads  WHERE schema_id=@sid;
                  DELETE FROM fem_kinematic_loads WHERE schema_id=@sid;
                  DELETE FROM fem_load_definitions WHERE schema_id=@sid;
                  DELETE FROM fem_load_cases    WHERE schema_id=@sid;
                  DELETE FROM fem_members       WHERE schema_id=@sid;
                  DELETE FROM fem_nodes         WHERE schema_id=@sid;
               """;
               delCmd.Parameters.AddWithValue("@sid", schemaId);
               delCmd.ExecuteNonQuery();
            }

            var newNodeIdByOld = new Dictionary<int, int>();
            using (var nodeCmd = _connection.CreateCommand())
            {
               nodeCmd.CommandText = """
                  INSERT INTO fem_nodes (schema_id, node_tag, x, y, z, dof_mask)
                  VALUES (@sid, @tag, @x, @y, @z, @dm);
                  SELECT last_insert_rowid();
               """;
               nodeCmd.Parameters.Add("@sid", Microsoft.Data.Sqlite.SqliteType.Integer);
               nodeCmd.Parameters.Add("@tag", Microsoft.Data.Sqlite.SqliteType.Text);
               nodeCmd.Parameters.Add("@x",   Microsoft.Data.Sqlite.SqliteType.Real);
               nodeCmd.Parameters.Add("@y",   Microsoft.Data.Sqlite.SqliteType.Real);
               nodeCmd.Parameters.Add("@z",   Microsoft.Data.Sqlite.SqliteType.Real);
               nodeCmd.Parameters.Add("@dm",  Microsoft.Data.Sqlite.SqliteType.Integer);
               foreach (var n in nodes)
               {
                  int oldId = n.Id;
                  nodeCmd.Parameters["@sid"].Value = schemaId;
                  nodeCmd.Parameters["@tag"].Value = n.NodeTag;
                  nodeCmd.Parameters["@x"].Value   = n.X;
                  nodeCmd.Parameters["@y"].Value   = n.Y;
                  nodeCmd.Parameters["@z"].Value   = n.Z;
                  nodeCmd.Parameters["@dm"].Value  = n.DofMask;
                  int newId = (int)(long)nodeCmd.ExecuteScalar()!;
                  newNodeIdByOld[oldId] = newId;
                  n.Id = newId;
                  n.SchemaId = schemaId;
               }
            }

            var newMemberIdByOld = new Dictionary<int, int>();
            using (var elemCmd = _connection.CreateCommand())
            {
               elemCmd.CommandText = """
                  INSERT INTO fem_members (schema_id, elem_tag, elem_type, node_ids_json, section_tag, material_tag, thickness_m,
                                            cross_section_id, gj_strategy, gj_manual_value, gj_torsion_task_id,
                                            target_mesh_length_m, rotation_deg, plate_section_id, force_set_id,
                                            design_params_json, planar_region_id, kind, kind_source, mesh_source,
                                            rigid_junction_mode, rigid_junction_mask, rigid_junction_kind, rigid_junction_trace_json,
                                            release_i, release_j)
                  VALUES (@sid, @tag, @etype, @nids, @stag, @mtag, @thk, @csid, @gjs, @gjv, @gjt, @tml, @rot,
                          @psid, @fsid, @dp, @prid, @kind, @ksrc, @msrc, @rjm, @rjk, @rjv, @rjt, @ri, @rj);
                  SELECT last_insert_rowid();
               """;
               elemCmd.Parameters.Add("@sid",  Microsoft.Data.Sqlite.SqliteType.Integer);
               elemCmd.Parameters.Add("@tag",  Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@etype",Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@nids", Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@stag", Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@mtag", Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@thk",  Microsoft.Data.Sqlite.SqliteType.Real);
               elemCmd.Parameters.Add("@csid", Microsoft.Data.Sqlite.SqliteType.Integer);
               elemCmd.Parameters.Add("@gjs",  Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@gjv",  Microsoft.Data.Sqlite.SqliteType.Real);
               elemCmd.Parameters.Add("@gjt",  Microsoft.Data.Sqlite.SqliteType.Integer);
               elemCmd.Parameters.Add("@tml",  Microsoft.Data.Sqlite.SqliteType.Real);
               elemCmd.Parameters.Add("@rot",  Microsoft.Data.Sqlite.SqliteType.Real);
               elemCmd.Parameters.Add("@psid", Microsoft.Data.Sqlite.SqliteType.Integer);
               elemCmd.Parameters.Add("@fsid", Microsoft.Data.Sqlite.SqliteType.Integer);
               elemCmd.Parameters.Add("@dp",   Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@prid", Microsoft.Data.Sqlite.SqliteType.Integer);
               elemCmd.Parameters.Add("@kind", Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@ksrc", Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@msrc", Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@rjm",  Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@rjk",  Microsoft.Data.Sqlite.SqliteType.Integer);
               elemCmd.Parameters.Add("@rjv",  Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@rjt",  Microsoft.Data.Sqlite.SqliteType.Text);
               elemCmd.Parameters.Add("@ri",   Microsoft.Data.Sqlite.SqliteType.Integer);
               elemCmd.Parameters.Add("@rj",   Microsoft.Data.Sqlite.SqliteType.Integer);
               foreach (var e in members)
               {
                  elemCmd.Parameters["@sid"].Value   = schemaId;
                  elemCmd.Parameters["@tag"].Value   = e.ElemTag;
                  elemCmd.Parameters["@etype"].Value = e.ElemType;
                  elemCmd.Parameters["@nids"].Value  = e.NodeIdsJson;
                  elemCmd.Parameters["@stag"].Value  = (object?)e.SectionTag ?? DBNull.Value;
                  elemCmd.Parameters["@mtag"].Value  = (object?)e.MaterialTag ?? DBNull.Value;
                  elemCmd.Parameters["@thk"].Value   = e.ThicknessM.HasValue ? e.ThicknessM.Value : DBNull.Value;
                  elemCmd.Parameters["@csid"].Value  = (object?)e.CrossSectionId ?? DBNull.Value;
                  elemCmd.Parameters["@gjs"].Value   = e.GjStrategy;
                  elemCmd.Parameters["@gjv"].Value   = (object?)e.GjManualValue ?? DBNull.Value;
                  elemCmd.Parameters["@gjt"].Value   = (object?)e.GjTorsionTaskId ?? DBNull.Value;
                  elemCmd.Parameters["@tml"].Value   = (object?)e.TargetMeshLengthM ?? DBNull.Value;
                  elemCmd.Parameters["@rot"].Value   = e.RotationDeg;
                  elemCmd.Parameters["@psid"].Value  = (object?)e.PlateSectionId ?? DBNull.Value;
                  elemCmd.Parameters["@fsid"].Value  = (object?)e.ForceSetId ?? DBNull.Value;
                  elemCmd.Parameters["@dp"].Value    = (object?)e.DesignParamsJson ?? DBNull.Value;
                  elemCmd.Parameters["@prid"].Value  = (object?)e.PlanarRegionId ?? DBNull.Value;
                  elemCmd.Parameters["@kind"].Value  = (object?)e.Kind ?? DBNull.Value;
                  elemCmd.Parameters["@ksrc"].Value  = e.KindSource;
                  elemCmd.Parameters["@msrc"].Value  = e.MeshSource;
                  elemCmd.Parameters["@rjm"].Value   = (object?)e.RigidJunctionMode ?? DBNull.Value;
                  elemCmd.Parameters["@rjk"].Value   = (object?)e.RigidJunctionMask ?? DBNull.Value;
                  elemCmd.Parameters["@rjv"].Value   = (object?)e.RigidJunctionKind ?? DBNull.Value;
                  elemCmd.Parameters["@rjt"].Value   = (object?)e.RigidJunctionTraceJson ?? DBNull.Value;
                  elemCmd.Parameters["@ri"].Value    = (object?)e.ReleaseI ?? DBNull.Value;
                  elemCmd.Parameters["@rj"].Value    = (object?)e.ReleaseJ ?? DBNull.Value;
                  int newId = (int)(long)elemCmd.ExecuteScalar()!;
                  newMemberIdByOld[e.Id] = newId;
                  e.Id = newId;
                  e.SchemaId = schemaId;
               }
            }

            // Новые группы (Id ≤ 0, у консоли — временные отрицательные) получают Id при записи — нагрузки на группу
            // переводятся следом.
            var groupIdsBefore = memberGroups.Select(g => g.Id).ToList();
            removedGroupIds = SyncFemMemberGroupsCore(schemaId, memberGroups);
            var newGroupIdByOld = new Dictionary<int, int>();
            for (int gi = 0; gi < memberGroups.Count; gi++)
               if (groupIdsBefore[gi] != 0 && groupIdsBefore[gi] != memberGroups[gi].Id) newGroupIdByOld[groupIdsBefore[gi]] = memberGroups[gi].Id;

            // Удалённый элемент с импортированной сеткой: его КЭ остаются в сетке, но больше ему не принадлежат.
            using (var unlink = _connection.CreateCommand())
            {
               unlink.CommandText = """
                  UPDATE fem_elements SET source_member_tag=NULL
                  WHERE schema_id=@sid AND origin='imported' AND source_member_tag IS NOT NULL
                    AND source_member_tag NOT IN (SELECT elem_tag FROM fem_members WHERE schema_id=@sid)
               """;
               unlink.Parameters.AddWithValue("@sid", schemaId);
               unlink.ExecuteNonQuery();
            }

            var newLoadCaseIdByOld = new Dictionary<int, int>();
            using (var lcCmd = _connection.CreateCommand())
            {
               lcCmd.CommandText = """
                  INSERT INTO fem_load_cases
                     (schema_id, tag, load_type, sp20_type, sp20_group, gamma_f_unfav, gamma_f_fav, psi1, psi2,
                      self_weight_factor, origin, source_load_num, long_term_share, parent_load_case_id)
                  VALUES (@sid, @tag, @lt, @st, @sg, @gu, @gf, @p1, @p2, @swf, @origin, @sln, @lts, @plc);
                  SELECT last_insert_rowid();
               """;
               foreach (var lc in loadCases)
               {
                  lcCmd.Parameters.Clear();
                  lcCmd.Parameters.AddWithValue("@sid", schemaId);
                  lcCmd.Parameters.AddWithValue("@tag", lc.Tag);
                  lcCmd.Parameters.AddWithValue("@lt",  (object?)lc.LoadType   ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@st",  lc.Sp20Type);
                  lcCmd.Parameters.AddWithValue("@sg",  (object?)lc.Sp20Group ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@gu",  (object?)lc.GammaFUnfav ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@gf",  (object?)lc.GammaFFav   ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@p1",  (object?)lc.Psi1 ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@p2",  (object?)lc.Psi2 ?? DBNull.Value);
                  AddFemLoadCaseExtraParameters(lcCmd, lc);
                  int newId = (int)(long)lcCmd.ExecuteScalar()!;
                  newLoadCaseIdByOld[lc.Id] = newId;
                  lc.Id = newId;
                  lc.SchemaId = schemaId;
               }
            }
            RemapFragmentParentLoadCases(schemaId, newLoadCaseIdByOld);
            RemapFemImperfectionsCore(schemaId, newLoadCaseIdByOld);

            using (var loadCmd = _connection.CreateCommand())
            {
               loadCmd.CommandText = """
                  INSERT INTO fem_node_loads (schema_id, load_case_id, node_id, fx, fy, fz, mx, my, mz)
                  VALUES (@sid, @lc, @nid, @fx, @fy, @fz, @mx, @my, @mz)
               """;
               foreach (var load in nodeLoads)
               {
                  loadCmd.Parameters.Clear();
                  loadCmd.Parameters.AddWithValue("@sid", schemaId);
                  loadCmd.Parameters.AddWithValue("@lc",  newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out var lcId) ? lcId : load.LoadCaseId);
                  if (!newNodeIdByOld.TryGetValue(load.NodeId, out int nodeId))
                     throw new InvalidOperationException($"Узловая нагрузка ссылается на отсутствующий узел {load.NodeId}.");
                  loadCmd.Parameters.AddWithValue("@nid", nodeId);
                  loadCmd.Parameters.AddWithValue("@fx", load.Fx);
                  loadCmd.Parameters.AddWithValue("@fy", load.Fy);
                  loadCmd.Parameters.AddWithValue("@fz", load.Fz);
                  loadCmd.Parameters.AddWithValue("@mx", load.Mx);
                  loadCmd.Parameters.AddWithValue("@my", load.My);
                  loadCmd.Parameters.AddWithValue("@mz", load.Mz);
                  loadCmd.ExecuteNonQuery();
                  load.NodeId = nodeId;
                  load.LoadCaseId = newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out var mappedLoadCaseId)
                     ? mappedLoadCaseId : load.LoadCaseId;
               }
            }

            using (var memberLoadCmd = _connection.CreateCommand())
            {
               memberLoadCmd.CommandText = """
                  INSERT INTO fem_member_loads
                     (schema_id, load_case_id, member_id, coordinate_system, distribution_type,
                      start_offset_m, end_offset_m, qx_start, qy_start, qz_start,
                      qx_end, qy_end, qz_end, mx, my, mz)
                  VALUES (@sid, @lc, @mid, @cs, @dt, @so, @eo, @qxs, @qys, @qzs, @qxe, @qye, @qze, @mx, @my, @mz);
                  SELECT last_insert_rowid();
               """;
               foreach (var load in memberLoads)
               {
                  if (!newMemberIdByOld.TryGetValue(load.MemberId, out int memberId))
                     throw new InvalidOperationException($"Распределённая нагрузка ссылается на отсутствующий стержень {load.MemberId}.");
                  memberLoadCmd.Parameters.Clear();
                  memberLoadCmd.Parameters.AddWithValue("@sid", schemaId);
                  memberLoadCmd.Parameters.AddWithValue("@lc", newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out var lcId) ? lcId : load.LoadCaseId);
                  memberLoadCmd.Parameters.AddWithValue("@mid", memberId);
                  memberLoadCmd.Parameters.AddWithValue("@cs", load.CoordinateSystem);
                  memberLoadCmd.Parameters.AddWithValue("@dt", load.DistributionType);
                  memberLoadCmd.Parameters.AddWithValue("@so", load.StartOffsetM);
                  memberLoadCmd.Parameters.AddWithValue("@eo", load.EndOffsetM);
                  memberLoadCmd.Parameters.AddWithValue("@qxs", load.QxStart);
                  memberLoadCmd.Parameters.AddWithValue("@qys", load.QyStart);
                  memberLoadCmd.Parameters.AddWithValue("@qzs", load.QzStart);
                  memberLoadCmd.Parameters.AddWithValue("@qxe", load.QxEnd);
                  memberLoadCmd.Parameters.AddWithValue("@qye", load.QyEnd);
                  memberLoadCmd.Parameters.AddWithValue("@qze", load.QzEnd);
                  memberLoadCmd.Parameters.AddWithValue("@mx", load.Mx);
                  memberLoadCmd.Parameters.AddWithValue("@my", load.My);
                  memberLoadCmd.Parameters.AddWithValue("@mz", load.Mz);
                  load.Id = (int)(long)memberLoadCmd.ExecuteScalar()!;
                  load.SchemaId = schemaId;
                  load.MemberId = memberId;
                  load.LoadCaseId = newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out var mappedLoadCaseId)
                     ? mappedLoadCaseId : load.LoadCaseId;
               }
            }

            using (var kinematicLoadCmd = _connection.CreateCommand())
            {
               kinematicLoadCmd.CommandText = """
                  INSERT INTO fem_kinematic_loads (schema_id, load_case_id, node_id, dof, value)
                  VALUES (@sid, @lc, @nid, @dof, @value);
                  SELECT last_insert_rowid();
               """;
               foreach (var load in kinematicLoads)
               {
                  if (!newNodeIdByOld.TryGetValue(load.NodeId, out int nodeId))
                     throw new InvalidOperationException($"Кинематическая нагрузка ссылается на отсутствующий узел {load.NodeId}.");
                  kinematicLoadCmd.Parameters.Clear();
                  kinematicLoadCmd.Parameters.AddWithValue("@sid", schemaId);
                  kinematicLoadCmd.Parameters.AddWithValue("@lc", newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out var lcId) ? lcId : load.LoadCaseId);
                  kinematicLoadCmd.Parameters.AddWithValue("@nid", nodeId);
                  kinematicLoadCmd.Parameters.AddWithValue("@dof", load.Dof);
                  kinematicLoadCmd.Parameters.AddWithValue("@value", load.Value);
                  load.Id = (int)(long)kinematicLoadCmd.ExecuteScalar()!;
                  load.SchemaId = schemaId;
                  load.NodeId = nodeId;
                  load.LoadCaseId = newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out var mappedLoadCaseId)
                     ? mappedLoadCaseId : load.LoadCaseId;
               }
            }

            if (elementLoads != null)
            {
               DeleteFemMeshLevelLoadsCore(schemaId);
               InsertFemMeshLevelLoadsCore(schemaId, elementLoads, meshNodeLoads!,
                  id => newLoadCaseIdByOld.TryGetValue(id, out var mapped) ? mapped : id,
                  group => group is int g && newGroupIdByOld.TryGetValue(g, out int mappedGroup) ? mappedGroup : group);
            }
            else RemapFemMeshLevelLoadsCore(schemaId, newLoadCaseIdByOld);

            // Линейные связи — полная замена, если переданы (ключ — тег КонЭ, Id КонЭ не нужны).
            if (lineSupports != null) ReplaceFemLineSupportsCore(schemaId, lineSupports);

            // Пружины узлов КонЭ — полная замена, если переданы; пружины удалённых узлов не пишутся.
            if (nodeSprings != null) ReplaceFemNodeSpringsCore(schemaId, nodeSprings, newTags);

            var savedDefinitions = definitions ?? [];
            using (var definitionCmd = _connection.CreateCommand())
            {
               definitionCmd.CommandText = """
                  INSERT INTO fem_load_definitions (schema_id, tag, description, expression_json, source_kind, combination_type)
                  VALUES (@sid, @tag, @desc, @expr, @source, @type); SELECT last_insert_rowid();
               """;
               foreach (var definition in savedDefinitions)
               {
                  var expression = definition.GetExpression();
                  var rewritten = expression.RemapLoadCases(id => newLoadCaseIdByOld.TryGetValue(id, out var mapped) ? mapped : id);
                  definition.SetExpression(rewritten);
                  definitionCmd.Parameters.Clear();
                  AddFemLoadDefinitionParameters(definitionCmd, definition);
                  definition.Id = (int)(long)definitionCmd.ExecuteScalar()!;
                  definition.SchemaId = schemaId;
               }
            }

            using (var analysisCmd = _connection.CreateCommand())
            {
               analysisCmd.CommandText = "SELECT id, load_expression_json, params_json, kind FROM fem_analyses WHERE schema_id=@sid";
               analysisCmd.Parameters.AddWithValue("@sid", schemaId);
               var analysesToUpdate = new List<(int Id, string Json, string ParamsJson, string Kind)>();
               using (var rdr = analysisCmd.ExecuteReader())
               {
                  while (rdr.Read())
                  {
                     if (!rdr.IsDBNull(1))
                        analysesToUpdate.Add((rdr.GetInt32(0), rdr.GetString(1), rdr.IsDBNull(2) ? "{}" : rdr.GetString(2),
                           rdr.IsDBNull(3) ? "" : rdr.GetString(3)));
                  }
               }
               // Линейная постановка по всем загружениям получает и новые (кроме несовершенств): добавленное в редакторе
               // загружение считается без «Редактировать постановку»
               var priorCases = new List<int>();
               var addedCases = new List<(int Id, string Tag)>();
               for (int i = 0; i < loadCases.Count; i++)
               {
                  if (CScore.Fem.FemSp20Types.IsImperfection(loadCases[i])) continue;
                  if (loadCaseWasPrior[i]) priorCases.Add(loadCases[i].Id);
                  else addedCases.Add((loadCases[i].Id, loadCases[i].Tag));
               }
               foreach (var a in analysesToUpdate)
               {
                  var expression = System.Text.Json.JsonSerializer.Deserialize<CScore.Fem.FemLoadExpression>(a.Json);
                  if (expression != null)
                  {
                     var rewritten = expression.RemapLoadCases(id => newLoadCaseIdByOld.TryGetValue(id, out var mapped) ? mapped : id);
                     
                     var newJson = System.Text.Json.JsonSerializer.Serialize(rewritten);
                     string newParamsJson = a.ParamsJson;
                     bool paramsChanged = false;
                     var parameters = OpenCS.Tasks.FemAnalysisParams.Parse(a.ParamsJson);
                     // Стадии и пакет CSfea (варианты, несовершенства) — те же Id загружений.
                     paramsChanged = parameters.RemapLoadCases(id => newLoadCaseIdByOld.TryGetValue(id, out var mapped) ? mapped : id);
                     // Узлы пути OpenSees (DisplacementControl/ArcLength) — по Id узлов КонЭ, которые тоже выданы заново.
                     paramsChanged |= parameters.RemapNodes(newNodeIdByOld);
                     if (a.Kind == "csfea_linear") paramsChanged |= parameters.AppendNewLoadCases(priorCases, addedCases);
                     if (paramsChanged) newParamsJson = parameters.ToJson();

                     if (newJson != a.Json || paramsChanged)
                     {
                        using var updateCmd = _connection.CreateCommand();
                        updateCmd.CommandText = "UPDATE fem_analyses SET load_expression_json=@json, params_json=@params WHERE id=@id";
                        updateCmd.Parameters.AddWithValue("@json", newJson);
                        updateCmd.Parameters.AddWithValue("@params", newParamsJson);
                        updateCmd.Parameters.AddWithValue("@id", a.Id);
                        updateCmd.ExecuteNonQuery();
                        
                        var sc = FemSchemas.FirstOrDefault(s => s.Id == schemaId);
                        if (sc != null)
                        {
                           var analysisObj = sc.Analyses.FirstOrDefault(an => an.Id == a.Id);
                           if (analysisObj != null)
                           {
                              analysisObj.LoadExpressionJson = newJson;
                              analysisObj.ParamsJson = newParamsJson;
                           }
                        }
                     }
                  }
               }
            }

            var schema = FemSchemas.FirstOrDefault(s => s.Id == schemaId);
            if (schema != null)
            {
               schema.MemberGroups.Clear();
               foreach (var g in memberGroups) schema.MemberGroups.Add(g);
               schema.LoadCases.Clear();
               foreach (var lc in loadCases) schema.LoadCases.Add(lc);
               schema.LoadDefinitions.Clear();
               foreach (var definition in savedDefinitions) schema.LoadDefinitions.Add(definition);
            }

            tx.Commit();
            NoteFemLoadCaseRenumbering(newLoadCaseIdByOld);
         }
         catch { tx.Rollback(); throw; }
         ForgetFemChecksOfGroups(removedGroupIds);
      }

      /// <summary>
      /// Приводит группы схемы к списку сеанса, не пересоздавая их: на Id групп ссылаются проверки
      /// (fem_checks.member_id), а при PRAGMA foreign_keys=OFF пересоздание молча оставило бы их без группы.
      /// Группы, которых нет в списке, удаляются вместе со своими проверками (как при удалении из дерева).
      /// Вызывается внутри транзакции; возвращает Id удалённых групп.
      /// </summary>
      List<int> SyncFemMemberGroupsCore(int schemaId, IReadOnlyList<CScore.Fem.FemMemberGroup> memberGroups)
      {
         var storedIds = new HashSet<int>();
         using (var idCmd = _connection.CreateCommand())
         {
            idCmd.CommandText = "SELECT id FROM fem_member_groups WHERE schema_id=@sid";
            idCmd.Parameters.AddWithValue("@sid", schemaId);
            using var reader = idCmd.ExecuteReader();
            while (reader.Read()) storedIds.Add(reader.GetInt32(0));
         }
         foreach (var g in memberGroups)
         {
            // Id не из этой схемы (строки нет) — UPDATE молча ничего бы не записал.
            if (!storedIds.Contains(g.Id)) g.Id = 0;
            SaveFemMemberGroupCore(g, schemaId);
         }
         var removed = storedIds.Except(memberGroups.Select(g => g.Id)).ToList();
         foreach (int id in removed)
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM calc_results WHERE fem_check_id IN
                  (SELECT id FROM fem_checks WHERE member_id=@id AND (element_id IS NULL OR element_id<=0))
                  OR id IN
                  (SELECT result_id FROM fem_checks WHERE member_id=@id AND (element_id IS NULL OR element_id<=0));
               DELETE FROM fem_checks WHERE member_id=@id AND (element_id IS NULL OR element_id<=0);
               DELETE FROM fem_member_groups WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
         }
         return removed;
      }

      /// <summary>Убирает из списка в памяти проверки удалённых групп (после фиксации транзакции).</summary>
      void ForgetFemChecksOfGroups(IReadOnlyCollection<int> groupIds)
      {
         if (groupIds.Count == 0) return;
         foreach (var c in FemChecks.Where(c => groupIds.Contains(c.MemberId) && !c.TargetsElement).ToList())
            FemChecks.Remove(c);
      }

      void SaveFemMemberGroupCore(CScore.Fem.FemMemberGroup g, int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         if (g.Id == 0)
         {
            cmd.CommandText = """
               INSERT INTO fem_member_groups
                   (schema_id, tag, member_type, member_tags_json, plate_section_id, force_set_id, design_params_json, kind, origin)
               VALUES (@sid, @tag, @mtype, @mtags, @psid, @fsid, @dp, @kind, @origin);
               SELECT last_insert_rowid();
            """;
            cmd.Parameters.AddWithValue("@sid",   schemaId);
            cmd.Parameters.AddWithValue("@tag",   g.Tag);
            cmd.Parameters.AddWithValue("@mtype", (object?)g.MemberType       ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@mtags", JsonSerializer.Serialize(g.Tags));
            cmd.Parameters.AddWithValue("@kind",  g.Kind);
            cmd.Parameters.AddWithValue("@origin", g.Origin);
            cmd.Parameters.AddWithValue("@psid",  (object?)g.PlateSectionId   ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@fsid",  (object?)g.ForceSetId       ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@dp",    (object?)g.DesignParamsJson ?? DBNull.Value);
            g.Id = (int)(long)cmd.ExecuteScalar()!;
            g.SchemaId = schemaId;
         }
         else
         {
            cmd.CommandText = """
               UPDATE fem_member_groups SET tag=@tag, member_type=@mtype, member_tags_json=@mtags,
               plate_section_id=@psid, force_set_id=@fsid, design_params_json=@dp, kind=@kind, origin=@origin WHERE id=@id
            """;
            cmd.Parameters.AddWithValue("@tag",   g.Tag);
            cmd.Parameters.AddWithValue("@mtype", (object?)g.MemberType       ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@mtags", JsonSerializer.Serialize(g.Tags));
            cmd.Parameters.AddWithValue("@kind",  g.Kind);
            cmd.Parameters.AddWithValue("@origin", g.Origin);
            cmd.Parameters.AddWithValue("@psid",  (object?)g.PlateSectionId   ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@fsid",  (object?)g.ForceSetId       ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@dp",    (object?)g.DesignParamsJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id",    g.Id);
            cmd.ExecuteNonQuery();
         }
      }

      /// <summary>Дублирует схему целиком: топология (узлы/стержни/группы), нагрузки (случаи +
      /// узловые/распределённые/кинематические, элементы несовершенства), определения нагрузок, сетка и её ГУ. НЕ копируются
      /// постановки расчётов (fem_analyses) и чек-листы (fem_checks) — специфичны для конкретного
      /// прогона/проверки. Теговые ссылки (node_ids_json у стержней и сетки, source_node_tag/
      /// source_member_tag у сетки) копируются без изменений — они хранят числовой ТЕГ узла, а не
      /// SQL id (см. CScore/Fem/FemMeshDiscretizer.cs), и не меняются при копировании. Настоящие
      /// FK-столбцы (node_id/member_id/load_case_id в таблицах нагрузок, LoadCaseIds внутри
      /// expression_json) пересчитываются через словари oldId→newId — по образцу SaveFemSchemaEdit.</summary>
      public CScore.Fem.FemSchema DuplicateFemSchema(int sourceSchemaId, string newTag)
      {
         var sourceSchema = FemSchemas.FirstOrDefault(s => s.Id == sourceSchemaId)
            ?? throw new InvalidOperationException($"Схема {sourceSchemaId} не найдена.");

         var nodes           = GetFemNodes(sourceSchemaId);
         var members         = GetFemMembers(sourceSchemaId);
         var loadCases       = GetFemLoadCases(sourceSchemaId);
         var nodeLoads       = GetFemNodeLoads(sourceSchemaId);
         var memberLoads     = GetFemMemberLoads(sourceSchemaId);
         var kinematicLoads  = GetFemKinematicLoads(sourceSchemaId);
         var loadDefinitions = GetFemLoadDefinitions(sourceSchemaId);
         var meshNodes       = GetFemMeshNodes(sourceSchemaId);
         var meshElements    = GetFemMeshElements(sourceSchemaId);
         var elementLoads    = GetFemElementLoads(sourceSchemaId);
         var meshNodeLoads   = GetFemMeshNodeLoads(sourceSchemaId);
         var meshSupports    = GetFemMeshNodeSupports(sourceSchemaId);
         var springs         = GetFemSprings(sourceSchemaId);
         var rigidBodies     = GetFemRigidBodies(sourceSchemaId);
         var nodeRigidBodies = GetFemNodeRigidBodies(sourceSchemaId);
         var lineSupports    = GetFemLineSupports(sourceSchemaId);
         var fields          = GetFemFields(sourceSchemaId);
         var paramOverrides  = GetFemParamOverrides(sourceSchemaId);
         var regions         = GetPlanarRegions(sourceSchemaId);
         var imperfections   = GetFemImperfections(sourceSchemaId);

         using var tx = _connection.BeginTransaction();
         try
         {
            var newSchema = new CScore.Fem.FemSchema
            {
               Tag = newTag,
               SourceType = sourceSchema.SourceType,
               SourcePath = sourceSchema.SourcePath,
               Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
               MeshBarStepM = sourceSchema.MeshBarStepM,
               MeshPlateStepM = sourceSchema.MeshPlateStepM,
               AutoRigidJunctions    = sourceSchema.AutoRigidJunctions,
               RigidJunctionAngleDeg = sourceSchema.RigidJunctionAngleDeg,
               ParentSchemaId          = sourceSchema.ParentSchemaId,
               FragmentZ1              = sourceSchema.FragmentZ1,
               FragmentZ2              = sourceSchema.FragmentZ2,
               ParentFingerprint       = sourceSchema.ParentFingerprint,
               FragmentBuildReportJson = sourceSchema.FragmentBuildReportJson,
               ParentSourceType        = sourceSchema.ParentSourceType,
               FragmentBcPreset        = sourceSchema.FragmentBcPreset,
               FragmentLateralBcPreset = sourceSchema.FragmentLateralBcPreset,
               FragmentPrismJson       = sourceSchema.FragmentPrismJson,
               FragmentKeepParentMesh  = sourceSchema.FragmentKeepParentMesh,
            };
            using (var schemaCmd = _connection.CreateCommand())
            {
               schemaCmd.CommandText = """
                  INSERT INTO fem_schemas (tag, source_type, created, source_path, mesh_bar_step_m, mesh_plate_step_m,
                                           auto_rigid_junctions, rigid_junction_angle_deg,
                                           parent_schema_id, fragment_z1, fragment_z2, parent_fingerprint, fragment_build_report_json, parent_source_type,
                                           fragment_bc_preset, fragment_lateral_bc_preset, fragment_prism_json, fragment_keep_parent_mesh)
                  VALUES (@tag, @src, @created, @path, @bar, @plate, @auto, @angle, @parent, @z1, @z2, @fp, @report, @pst, @bcp, @lbcp, @prism, @keep);
                  SELECT last_insert_rowid();
               """;
               AddFemSchemaFragmentParameters(schemaCmd, newSchema);
               schemaCmd.Parameters.AddWithValue("@tag", newSchema.Tag);
               schemaCmd.Parameters.AddWithValue("@src", newSchema.SourceType);
               schemaCmd.Parameters.AddWithValue("@created", newSchema.Created);
               schemaCmd.Parameters.AddWithValue("@path", (object?)newSchema.SourcePath ?? DBNull.Value);
               schemaCmd.Parameters.AddWithValue("@bar", (object?)newSchema.MeshBarStepM ?? DBNull.Value);
               schemaCmd.Parameters.AddWithValue("@plate", (object?)newSchema.MeshPlateStepM ?? DBNull.Value);
               schemaCmd.Parameters.AddWithValue("@auto", newSchema.AutoRigidJunctions ? 1 : 0);
               schemaCmd.Parameters.AddWithValue("@angle", newSchema.RigidJunctionAngleDeg);
               newSchema.Id = (int)(long)schemaCmd.ExecuteScalar()!;
            }
            newSchema.WizardKind = sourceSchema.WizardKind;
            newSchema.WizardParamsJson = sourceSchema.WizardParamsJson;
            UpdateFemSchemaWizard(newSchema);
            int newSchemaId = newSchema.Id;

            var newNodeIdByOld = new Dictionary<int, int>();
            using (var nodeCmd = _connection.CreateCommand())
            {
               nodeCmd.CommandText = """
                  INSERT INTO fem_nodes (schema_id, node_tag, x, y, z, dof_mask)
                  VALUES (@sid, @tag, @x, @y, @z, @dm);
                  SELECT last_insert_rowid();
               """;
               nodeCmd.Parameters.Add("@sid", Microsoft.Data.Sqlite.SqliteType.Integer);
               nodeCmd.Parameters.Add("@tag", Microsoft.Data.Sqlite.SqliteType.Text);
               nodeCmd.Parameters.Add("@x",   Microsoft.Data.Sqlite.SqliteType.Real);
               nodeCmd.Parameters.Add("@y",   Microsoft.Data.Sqlite.SqliteType.Real);
               nodeCmd.Parameters.Add("@z",   Microsoft.Data.Sqlite.SqliteType.Real);
               nodeCmd.Parameters.Add("@dm",  Microsoft.Data.Sqlite.SqliteType.Integer);
               foreach (var n in nodes)
               {
                  nodeCmd.Parameters["@sid"].Value = newSchemaId;
                  nodeCmd.Parameters["@tag"].Value = n.NodeTag;
                  nodeCmd.Parameters["@x"].Value   = n.X;
                  nodeCmd.Parameters["@y"].Value   = n.Y;
                  nodeCmd.Parameters["@z"].Value   = n.Z;
                  nodeCmd.Parameters["@dm"].Value  = n.DofMask;
                  int newId = (int)(long)nodeCmd.ExecuteScalar()!;
                  newNodeIdByOld[n.Id] = newId;
               }
            }

            // Области КонЭ-пластин — своими копиями; КонЭ копии ссылаются на них.
            var newRegionIdByOld = new Dictionary<int, int>();
            foreach (var region in regions)
            {
               int oldRegionId = region.Id;
               newRegionIdByOld[oldRegionId] = AddPlanarRegion(region, newSchemaId);
            }

            var newMemberIdByOld = new Dictionary<int, int>();
            using (var memberCmd = _connection.CreateCommand())
            {
               memberCmd.CommandText = """
                  INSERT INTO fem_members (schema_id, elem_tag, elem_type, node_ids_json, section_tag, material_tag, thickness_m,
                                            cross_section_id, gj_strategy, gj_manual_value, gj_torsion_task_id,
                                            target_mesh_length_m, plate_section_id, force_set_id, design_params_json, rotation_deg,
                                            kind, kind_source, mesh_source,
                                            rigid_junction_mode, rigid_junction_mask, rigid_junction_kind, rigid_junction_trace_json,
                                            planar_region_id, release_i, release_j)
                  VALUES (@sid, @tag, @etype, @nids, @stag, @mtag, @thk, @csid, @gjs, @gjv, @gjt, @tml, @psid, @fsid, @dp, @rot,
                          @kind, @ksrc, @msrc, @rjm, @rjk, @rjv, @rjt, @prid, @ri, @rj);
                  SELECT last_insert_rowid();
               """;
               memberCmd.Parameters.Add("@prid", Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@ri",   Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@rj",   Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@sid",  Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@tag",  Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@etype",Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@nids", Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@stag", Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@mtag", Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@thk",  Microsoft.Data.Sqlite.SqliteType.Real);
               memberCmd.Parameters.Add("@csid", Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@gjs",  Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@gjv",  Microsoft.Data.Sqlite.SqliteType.Real);
               memberCmd.Parameters.Add("@gjt",  Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@tml",  Microsoft.Data.Sqlite.SqliteType.Real);
               memberCmd.Parameters.Add("@psid", Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@fsid", Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@dp",   Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@rot",  Microsoft.Data.Sqlite.SqliteType.Real);
               memberCmd.Parameters.Add("@kind", Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@ksrc", Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@msrc", Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@rjm",  Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@rjk",  Microsoft.Data.Sqlite.SqliteType.Integer);
               memberCmd.Parameters.Add("@rjv",  Microsoft.Data.Sqlite.SqliteType.Text);
               memberCmd.Parameters.Add("@rjt",  Microsoft.Data.Sqlite.SqliteType.Text);
               foreach (var m in members)
               {
                  memberCmd.Parameters["@sid"].Value   = newSchemaId;
                  memberCmd.Parameters["@tag"].Value   = m.ElemTag;
                  memberCmd.Parameters["@etype"].Value = m.ElemType;
                  memberCmd.Parameters["@nids"].Value  = m.NodeIdsJson;
                  memberCmd.Parameters["@stag"].Value  = (object?)m.SectionTag ?? DBNull.Value;
                  memberCmd.Parameters["@mtag"].Value  = (object?)m.MaterialTag ?? DBNull.Value;
                  memberCmd.Parameters["@thk"].Value   = m.ThicknessM.HasValue ? m.ThicknessM.Value : DBNull.Value;
                  memberCmd.Parameters["@csid"].Value  = (object?)m.CrossSectionId ?? DBNull.Value;
                  memberCmd.Parameters["@gjs"].Value   = m.GjStrategy;
                  memberCmd.Parameters["@gjv"].Value   = m.GjManualValue.HasValue ? m.GjManualValue.Value : DBNull.Value;
                  memberCmd.Parameters["@gjt"].Value   = (object?)m.GjTorsionTaskId ?? DBNull.Value;
                  memberCmd.Parameters["@tml"].Value   = m.TargetMeshLengthM.HasValue ? m.TargetMeshLengthM.Value : DBNull.Value;
                  memberCmd.Parameters["@psid"].Value  = (object?)m.PlateSectionId ?? DBNull.Value;
                  memberCmd.Parameters["@fsid"].Value  = (object?)m.ForceSetId ?? DBNull.Value;
                  memberCmd.Parameters["@dp"].Value    = (object?)m.DesignParamsJson ?? DBNull.Value;
                  memberCmd.Parameters["@rot"].Value   = m.RotationDeg;
                  memberCmd.Parameters["@kind"].Value  = (object?)m.Kind ?? DBNull.Value;
                  memberCmd.Parameters["@ksrc"].Value  = m.KindSource;
                  memberCmd.Parameters["@msrc"].Value  = m.MeshSource;
                  memberCmd.Parameters["@rjm"].Value   = (object?)m.RigidJunctionMode ?? DBNull.Value;
                  memberCmd.Parameters["@rjk"].Value   = (object?)m.RigidJunctionMask ?? DBNull.Value;
                  memberCmd.Parameters["@rjv"].Value   = (object?)m.RigidJunctionKind ?? DBNull.Value;
                  memberCmd.Parameters["@rjt"].Value   = (object?)m.RigidJunctionTraceJson ?? DBNull.Value;
                  memberCmd.Parameters["@ri"].Value    = (object?)m.ReleaseI ?? DBNull.Value;
                  memberCmd.Parameters["@rj"].Value    = (object?)m.ReleaseJ ?? DBNull.Value;
                  memberCmd.Parameters["@prid"].Value  = m.PlanarRegionId is int rid && newRegionIdByOld.TryGetValue(rid, out int newRid)
                     ? newRid : DBNull.Value;
                  int newId = (int)(long)memberCmd.ExecuteScalar()!;
                  newMemberIdByOld[m.Id] = newId;
               }
            }

            var newGroupIdByOld = new Dictionary<int, int>();
            foreach (var g in sourceSchema.MemberGroups)
            {
               var groupCopy = new CScore.Fem.FemMemberGroup
               {
                  Tag = g.Tag, MemberType = g.MemberType, MemberTagsJson = g.MemberTagsJson,
                  Kind = g.Kind, Origin = g.Origin,
                  PlateSectionId = g.PlateSectionId, ForceSetId = g.ForceSetId, DesignParamsJson = g.DesignParamsJson
               };
               SaveFemMemberGroupCore(groupCopy, newSchemaId);
               newGroupIdByOld[g.Id] = groupCopy.Id;
               newSchema.MemberGroups.Add(groupCopy);
            }

            var newLoadCaseIdByOld = new Dictionary<int, int>();
            using (var lcCmd = _connection.CreateCommand())
            {
               lcCmd.CommandText = """
                  INSERT INTO fem_load_cases
                     (schema_id, tag, load_type, sp20_type, sp20_group, gamma_f_unfav, gamma_f_fav, psi1, psi2,
                      self_weight_factor, origin, source_load_num, long_term_share, parent_load_case_id)
                  VALUES (@sid, @tag, @lt, @st, @sg, @gu, @gf, @p1, @p2, @swf, @origin, @sln, @lts, @plc);
                  SELECT last_insert_rowid();
               """;
               foreach (var lc in loadCases)
               {
                  lcCmd.Parameters.Clear();
                  lcCmd.Parameters.AddWithValue("@sid", newSchemaId);
                  lcCmd.Parameters.AddWithValue("@tag", lc.Tag);
                  lcCmd.Parameters.AddWithValue("@lt",  (object?)lc.LoadType ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@st",  lc.Sp20Type);
                  lcCmd.Parameters.AddWithValue("@sg",  (object?)lc.Sp20Group ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@gu",  (object?)lc.GammaFUnfav ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@gf",  (object?)lc.GammaFFav ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@p1",  (object?)lc.Psi1 ?? DBNull.Value);
                  lcCmd.Parameters.AddWithValue("@p2",  (object?)lc.Psi2 ?? DBNull.Value);
                  AddFemLoadCaseExtraParameters(lcCmd, lc);
                  int newId = (int)(long)lcCmd.ExecuteScalar()!;
                  newLoadCaseIdByOld[lc.Id] = newId;
                  newSchema.LoadCases.Add(new CScore.Fem.FemLoadCase
                  {
                     Id = newId, SchemaId = newSchemaId, Tag = lc.Tag, LoadType = lc.LoadType,
                     Sp20Type = lc.Sp20Type, Sp20Group = lc.Sp20Group, GammaFUnfav = lc.GammaFUnfav,
                     GammaFFav = lc.GammaFFav, Psi1 = lc.Psi1, Psi2 = lc.Psi2,
                     SelfWeightFactor = lc.SelfWeightFactor, Origin = lc.Origin, SourceLoadNum = lc.SourceLoadNum,
                     LongTermShare = lc.LongTermShare, ParentLoadCaseId = lc.ParentLoadCaseId
                  });
               }
            }

            using (var nodeLoadCmd = _connection.CreateCommand())
            {
               nodeLoadCmd.CommandText = """
                  INSERT INTO fem_node_loads (schema_id, load_case_id, node_id, fx, fy, fz, mx, my, mz)
                  VALUES (@sid, @lc, @nid, @fx, @fy, @fz, @mx, @my, @mz)
               """;
               foreach (var load in nodeLoads)
               {
                  if (!newNodeIdByOld.TryGetValue(load.NodeId, out int nodeId))
                     throw new InvalidOperationException($"Узловая нагрузка ссылается на отсутствующий узел {load.NodeId}.");
                  if (!newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out int lcId))
                     throw new InvalidOperationException($"Узловая нагрузка ссылается на отсутствующий случай нагружения {load.LoadCaseId}.");
                  nodeLoadCmd.Parameters.Clear();
                  nodeLoadCmd.Parameters.AddWithValue("@sid", newSchemaId);
                  nodeLoadCmd.Parameters.AddWithValue("@lc", lcId);
                  nodeLoadCmd.Parameters.AddWithValue("@nid", nodeId);
                  nodeLoadCmd.Parameters.AddWithValue("@fx", load.Fx);
                  nodeLoadCmd.Parameters.AddWithValue("@fy", load.Fy);
                  nodeLoadCmd.Parameters.AddWithValue("@fz", load.Fz);
                  nodeLoadCmd.Parameters.AddWithValue("@mx", load.Mx);
                  nodeLoadCmd.Parameters.AddWithValue("@my", load.My);
                  nodeLoadCmd.Parameters.AddWithValue("@mz", load.Mz);
                  nodeLoadCmd.ExecuteNonQuery();
               }
            }

            using (var memberLoadCmd = _connection.CreateCommand())
            {
               memberLoadCmd.CommandText = """
                  INSERT INTO fem_member_loads
                     (schema_id, load_case_id, member_id, coordinate_system, distribution_type,
                      start_offset_m, end_offset_m, qx_start, qy_start, qz_start,
                      qx_end, qy_end, qz_end, mx, my, mz)
                  VALUES (@sid, @lc, @mid, @cs, @dt, @so, @eo, @qxs, @qys, @qzs, @qxe, @qye, @qze, @mx, @my, @mz)
               """;
               foreach (var load in memberLoads)
               {
                  if (!newMemberIdByOld.TryGetValue(load.MemberId, out int memberId))
                     throw new InvalidOperationException($"Распределённая нагрузка ссылается на отсутствующий стержень {load.MemberId}.");
                  if (!newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out int lcId))
                     throw new InvalidOperationException($"Распределённая нагрузка ссылается на отсутствующий случай нагружения {load.LoadCaseId}.");
                  memberLoadCmd.Parameters.Clear();
                  memberLoadCmd.Parameters.AddWithValue("@sid", newSchemaId);
                  memberLoadCmd.Parameters.AddWithValue("@lc", lcId);
                  memberLoadCmd.Parameters.AddWithValue("@mid", memberId);
                  memberLoadCmd.Parameters.AddWithValue("@cs", load.CoordinateSystem);
                  memberLoadCmd.Parameters.AddWithValue("@dt", load.DistributionType);
                  memberLoadCmd.Parameters.AddWithValue("@so", load.StartOffsetM);
                  memberLoadCmd.Parameters.AddWithValue("@eo", load.EndOffsetM);
                  memberLoadCmd.Parameters.AddWithValue("@qxs", load.QxStart);
                  memberLoadCmd.Parameters.AddWithValue("@qys", load.QyStart);
                  memberLoadCmd.Parameters.AddWithValue("@qzs", load.QzStart);
                  memberLoadCmd.Parameters.AddWithValue("@qxe", load.QxEnd);
                  memberLoadCmd.Parameters.AddWithValue("@qye", load.QyEnd);
                  memberLoadCmd.Parameters.AddWithValue("@qze", load.QzEnd);
                  memberLoadCmd.Parameters.AddWithValue("@mx", load.Mx);
                  memberLoadCmd.Parameters.AddWithValue("@my", load.My);
                  memberLoadCmd.Parameters.AddWithValue("@mz", load.Mz);
                  memberLoadCmd.ExecuteNonQuery();
               }
            }

            using (var kinematicLoadCmd = _connection.CreateCommand())
            {
               kinematicLoadCmd.CommandText = """
                  INSERT INTO fem_kinematic_loads (schema_id, load_case_id, node_id, dof, value)
                  VALUES (@sid, @lc, @nid, @dof, @value)
               """;
               foreach (var load in kinematicLoads)
               {
                  if (!newNodeIdByOld.TryGetValue(load.NodeId, out int nodeId))
                     throw new InvalidOperationException($"Кинематическая нагрузка ссылается на отсутствующий узел {load.NodeId}.");
                  if (!newLoadCaseIdByOld.TryGetValue(load.LoadCaseId, out int lcId))
                     throw new InvalidOperationException($"Кинематическая нагрузка ссылается на отсутствующий случай нагружения {load.LoadCaseId}.");
                  kinematicLoadCmd.Parameters.Clear();
                  kinematicLoadCmd.Parameters.AddWithValue("@sid", newSchemaId);
                  kinematicLoadCmd.Parameters.AddWithValue("@lc", lcId);
                  kinematicLoadCmd.Parameters.AddWithValue("@nid", nodeId);
                  kinematicLoadCmd.Parameters.AddWithValue("@dof", load.Dof);
                  kinematicLoadCmd.Parameters.AddWithValue("@value", load.Value);
                  kinematicLoadCmd.ExecuteNonQuery();
               }
            }

            InsertFemMeshLevelLoadsCore(newSchemaId, elementLoads, meshNodeLoads,
               id => newLoadCaseIdByOld.TryGetValue(id, out int lcId) ? lcId
                  : throw new InvalidOperationException($"Нагрузка сеточного уровня ссылается на отсутствующий случай нагружения {id}."),
               group => group is { } g && newGroupIdByOld.TryGetValue(g, out int mapped) ? mapped : null,
               updateObjects: false);
            InsertFemBoundaryCore(newSchemaId, meshSupports, springs, rigidBodies, updateObjects: false);
            InsertRigidBodiesCore("fem_node_rigid_bodies", newSchemaId, nodeRigidBodies, updateObjects: false);
            ReplaceFemLineSupportsCore(newSchemaId, lineSupports.Select(x => x.Clone()).ToList());
            CopyFemFieldsCore(fields, paramOverrides, newSchemaId, newGroupIdByOld, newLoadCaseIdByOld);
            CopyFemImperfectionsCore(imperfections, newSchemaId, newLoadCaseIdByOld);
            CopyCoordinateGridsCore(sourceSchemaId, newSchemaId);

            using (var definitionCmd = _connection.CreateCommand())
            {
               definitionCmd.CommandText = """
                  INSERT INTO fem_load_definitions (schema_id, tag, description, expression_json, source_kind, combination_type)
                  VALUES (@sid, @tag, @desc, @expr, @source, @type);
                  SELECT last_insert_rowid();
               """;
               foreach (var def in loadDefinitions)
               {
                  // Роль и режим слагаемых (авто-коэффициенты СП 20) сохраняются.
                  string rewrittenJson = CScore.Fem.Fragment.FragmentLoadCopy.RemapLoadCases(def, newLoadCaseIdByOld).ExpressionJson;
                  definitionCmd.Parameters.Clear();
                  definitionCmd.Parameters.AddWithValue("@sid", newSchemaId);
                  definitionCmd.Parameters.AddWithValue("@tag", def.Tag);
                  definitionCmd.Parameters.AddWithValue("@desc", (object?)def.Description ?? DBNull.Value);
                  definitionCmd.Parameters.AddWithValue("@expr", rewrittenJson);
                  definitionCmd.Parameters.AddWithValue("@source", def.SourceKind);
                  definitionCmd.Parameters.AddWithValue("@type", (object?)def.CombinationType ?? DBNull.Value);
                  int newId = (int)(long)definitionCmd.ExecuteScalar()!;
                  newSchema.LoadDefinitions.Add(new CScore.Fem.FemLoadDefinition
                  {
                     Id = newId, SchemaId = newSchemaId, Tag = def.Tag, Description = def.Description,
                     ExpressionJson = rewrittenJson, SourceKind = def.SourceKind, CombinationType = def.CombinationType
                  });
               }
            }

            using (var meshNodeCmd = _connection.CreateCommand())
            {
               meshNodeCmd.CommandText = """
                  INSERT INTO fem_mesh_nodes (schema_id, node_tag, x, y, z, source_node_tag, source_member_tag, origin)
                  VALUES (@sid, @tag, @x, @y, @z, @snt, @smt, @origin)
               """;
               foreach (var mn in meshNodes)
               {
                  meshNodeCmd.Parameters.Clear();
                  meshNodeCmd.Parameters.AddWithValue("@sid", newSchemaId);
                  meshNodeCmd.Parameters.AddWithValue("@tag", mn.NodeTag);
                  meshNodeCmd.Parameters.AddWithValue("@x", mn.X);
                  meshNodeCmd.Parameters.AddWithValue("@y", mn.Y);
                  meshNodeCmd.Parameters.AddWithValue("@z", mn.Z);
                  meshNodeCmd.Parameters.AddWithValue("@snt", (object?)mn.SourceNodeTag ?? DBNull.Value);
                  meshNodeCmd.Parameters.AddWithValue("@smt", (object?)mn.SourceMemberTag ?? DBNull.Value);
                  meshNodeCmd.Parameters.AddWithValue("@origin", mn.Origin);
                  meshNodeCmd.ExecuteNonQuery();
               }
            }

            using (var meshElemCmd = _connection.CreateCommand())
            {
               meshElemCmd.CommandText = """
                  INSERT INTO fem_elements (schema_id, elem_tag, elem_type, node_ids_json, source_member_tag,
                                             cross_section_id, gj_strategy, gj_manual_value, gj_torsion_task_id,
                                             section_tag, material_tag, thickness_m, reinforcement_type_ids,
                                             local_axis_angle_deg, stiffness_num, origin, release_i, release_j, foundation_c1,
                                             beam_rotation_deg)
                  VALUES (@sid, @tag, @etype, @nids, @smt, @csid, @gjs, @gjv, @gjt, @stag, @mtag, @thk, @rti, @laa, @snum, @origin,
                          @ri, @rj, @c1, @brd)
               """;
               foreach (var el in meshElements)
               {
                  meshElemCmd.Parameters.Clear();
                  meshElemCmd.Parameters.AddWithValue("@sid", newSchemaId);
                  meshElemCmd.Parameters.AddWithValue("@tag", el.ElemTag);
                  meshElemCmd.Parameters.AddWithValue("@etype", el.ElemType);
                  meshElemCmd.Parameters.AddWithValue("@nids", el.NodeIdsJson);
                  meshElemCmd.Parameters.AddWithValue("@smt", (object?)el.SourceMemberTag ?? DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@csid", (object?)el.CrossSectionId ?? DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@gjs", el.GjStrategy);
                  meshElemCmd.Parameters.AddWithValue("@gjv", el.GjManualValue.HasValue ? el.GjManualValue.Value : DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@gjt", (object?)el.GjTorsionTaskId ?? DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@stag", (object?)el.SectionTag ?? DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@mtag", (object?)el.MaterialTag ?? DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@thk", el.ThicknessM.HasValue ? el.ThicknessM.Value : DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@rti", (object?)el.ReinforcementTypeIds ?? DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@laa", (object?)el.LocalAxisAngleDeg ?? DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@snum", (object?)el.StiffnessNum ?? DBNull.Value);
                  meshElemCmd.Parameters.AddWithValue("@origin", el.Origin);
                  AddFemElementBoundaryParameters(meshElemCmd, el);
                  meshElemCmd.ExecuteNonQuery();
               }
            }

            CopyStoreyFragmentDataCore(sourceSchemaId, newSchemaId,
               id => newLoadCaseIdByOld.TryGetValue(id, out int lcId) ? lcId
                  : throw new InvalidOperationException($"Нагрузка-поле фрагмента ссылается на отсутствующий случай нагружения {id}."),
               sourceSchema.IsFragment);

            FemSchemas.Add(newSchema);
            tx.Commit();
            return newSchema;
         }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>
      /// Создаёт заглушки FemMember для элементов из списка, которых ещё нет в схеме.
      /// Используется при импорте усилий из ЛИРЫ без предварительного импорта топологии.
      /// </summary>
      public void AddFemElementStubs(int schemaId, IReadOnlyList<int> liraElemIds)
      {
         if (liraElemIds.Count == 0) return;
         var existing = GetFemMembers(schemaId)
            .Select(e => e.ElemTag)
            .ToHashSet();

         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               INSERT INTO fem_members (schema_id, elem_tag, elem_type, node_ids_json, material_tag, target_mesh_length_m)
               VALUES (@sid, @tag, 'beam', '[]', NULL, NULL)
            """;
            cmd.Parameters.Add("@sid", Microsoft.Data.Sqlite.SqliteType.Integer);
            cmd.Parameters.Add("@tag", Microsoft.Data.Sqlite.SqliteType.Text);
            cmd.Parameters["@sid"].Value = schemaId;
            foreach (int id in liraElemIds)
            {
               var tag = id.ToString();
               if (existing.Contains(tag)) continue;
               cmd.Parameters["@tag"].Value = tag;
               cmd.ExecuteNonQuery();
               existing.Add(tag);
            }
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>Возвращает все узлы схемы.</summary>
      public List<CScore.Fem.FemNode> GetFemNodes(int schemaId)
      {
         var result = new List<CScore.Fem.FemNode>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, node_tag, x, y, z, dof_mask FROM fem_nodes WHERE schema_id=@sid ORDER BY CAST(node_tag AS INTEGER)";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var rdr = cmd.ExecuteReader();
         while (rdr.Read())
            result.Add(new CScore.Fem.FemNode
            {
               Id       = rdr.GetInt32(0),
               SchemaId = schemaId,
               NodeTag  = rdr.GetString(1),
               X        = rdr.GetDouble(2),
               Y        = rdr.GetDouble(3),
               Z        = rdr.GetDouble(4),
               DofMask  = rdr.GetInt32(5),
            });
         return result;
      }

      /// <summary>Возвращает все конструктивные элементы схемы (без загрузки в наблюдаемые коллекции).</summary>
      public List<CScore.Fem.FemMember> GetFemMembers(int schemaId)
      {
         var result = new List<CScore.Fem.FemMember>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, elem_tag, elem_type, node_ids_json, section_tag, material_tag, thickness_m, cross_section_id, gj_strategy, gj_manual_value, gj_torsion_task_id, target_mesh_length_m, plate_section_id, force_set_id, design_params_json, rotation_deg, planar_region_id, kind, kind_source, mesh_source, rigid_junction_mode, rigid_junction_mask, rigid_junction_kind, rigid_junction_trace_json, release_i, release_j FROM fem_members WHERE schema_id=@sid";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var rdr = cmd.ExecuteReader();
         while (rdr.Read())
            result.Add(new CScore.Fem.FemMember
            {
               Id          = rdr.GetInt32(0),
               SchemaId    = schemaId,
               ElemTag     = rdr.GetString(1),
               ElemType    = rdr.GetString(2),
               NodeIdsJson = rdr.GetString(3),
               SectionTag  = rdr.IsDBNull(4) ? null : rdr.GetString(4),
               MaterialTag = rdr.IsDBNull(5) ? null : rdr.GetString(5),
               ThicknessM  = rdr.IsDBNull(6) ? null : rdr.GetDouble(6),
               CrossSectionId  = rdr.IsDBNull(7) ? null : rdr.GetInt32(7),
               GjStrategy      = rdr.GetString(8),
               GjManualValue   = rdr.IsDBNull(9) ? null : rdr.GetDouble(9),
               GjTorsionTaskId = rdr.IsDBNull(10) ? null : rdr.GetInt32(10),
               TargetMeshLengthM = rdr.IsDBNull(11) ? null : rdr.GetDouble(11),
               PlateSectionId    = rdr.IsDBNull(12) ? null : rdr.GetInt32(12),
               ForceSetId        = rdr.IsDBNull(13) ? null : rdr.GetInt32(13),
               DesignParamsJson  = rdr.IsDBNull(14) ? null : rdr.GetString(14),
               RotationDeg       = rdr.GetDouble(15),
               PlanarRegionId    = rdr.IsDBNull(16) ? null : rdr.GetInt32(16),
               Kind              = rdr.IsDBNull(17) ? null : rdr.GetString(17),
               KindSource        = rdr.GetString(18),
               MeshSource        = rdr.GetString(19),
               RigidJunctionMode      = rdr.IsDBNull(20) ? null : rdr.GetString(20),
               RigidJunctionMask      = rdr.IsDBNull(21) ? null : rdr.GetInt32(21),
               RigidJunctionKind      = rdr.IsDBNull(22) ? null : rdr.GetString(22),
               RigidJunctionTraceJson = rdr.IsDBNull(23) ? null : rdr.GetString(23),
               ReleaseI               = rdr.IsDBNull(24) ? null : rdr.GetInt32(24),
               ReleaseJ               = rdr.IsDBNull(25) ? null : rdr.GetInt32(25),
            });
         return result;
      }

      /// <summary>Атомарно заменяет сохранённый mesh-слепок FEM-схемы.</summary>
      public void SaveFemMeshSnapshot(
         int schemaId,
         IReadOnlyList<CScore.Fem.FemMeshNode> nodes,
         IReadOnlyList<CScore.Fem.FemElement> elements)
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            using (var deleteCmd = _connection.CreateCommand())
            {
               deleteCmd.CommandText = """
                  DELETE FROM fem_elements    WHERE schema_id=@sid;
                  DELETE FROM fem_mesh_nodes  WHERE schema_id=@sid;
               """;
               deleteCmd.Parameters.AddWithValue("@sid", schemaId);
               deleteCmd.ExecuteNonQuery();
            }

            InsertFemMeshSnapshot(schemaId, nodes, elements);

            tx.Commit();
         }
         catch
         {
            tx.Rollback();
            throw;
         }
      }

      /// <summary>Создаёт автономную схему прямой цепочки вместе с её provenance.</summary>
      public SubmodelExtraction CreateStraightBeamSubmodel(StraightBeamSubmodelRequest request)
      {
         ArgumentException.ThrowIfNullOrWhiteSpace(request.SubmodelTag);
         ArgumentNullException.ThrowIfNull(request.Draft);
         using var tx = _connection.BeginTransaction();
         try
         {
            using (var parentSchema = _connection.CreateCommand())
            {
               parentSchema.CommandText = "SELECT EXISTS(SELECT 1 FROM fem_schemas WHERE id=@id)";
               parentSchema.Parameters.AddWithValue("@id", request.ParentSchemaId);
               if (Convert.ToInt64(parentSchema.ExecuteScalar()) == 0)
                  throw new InvalidOperationException("submodel_persistence_parent_schema_missing");
            }
            var analysis = GetFemAnalysis(request.ParentAnalysisId);
            if (analysis is null || analysis.SchemaId != request.ParentSchemaId)
               throw new InvalidOperationException("submodel_persistence_parent_analysis_invalid");
            if (analysis.ResultId != request.ExpectedParentResultId || GetCalcResultById(request.ExpectedParentResultId) is null)
               throw new InvalidOperationException("submodel_persistence_parent_result_stale");
            if (request.Draft.ParentSchemaId != request.ParentSchemaId)
               throw new InvalidOperationException("submodel_persistence_draft_parent_mismatch");
            ValidateSubmodelDraft(request.Draft);

            var schema = new CScore.Fem.FemSchema { Tag = request.SubmodelTag, SourceType = "submodel" };
            using (var command = _connection.CreateCommand())
            {
               command.CommandText = "INSERT INTO fem_schemas (tag, source_type, created) VALUES (@tag,@source,@created); SELECT last_insert_rowid();";
               command.Parameters.AddWithValue("@tag", schema.Tag);
               command.Parameters.AddWithValue("@source", schema.SourceType);
               command.Parameters.AddWithValue("@created", schema.Created);
               schema.Id = (int)(long)command.ExecuteScalar()!;
            }
            InsertFemMeshSnapshot(schema.Id, request.Draft.MeshNodes, request.Draft.MeshElements);
            CopyCoordinateGridsCore(request.ParentSchemaId, schema.Id);

            int extractionId;
            using (var command = _connection.CreateCommand())
            {
               command.CommandText = """
                  INSERT INTO submodel_extractions (parent_schema_id,submodel_schema_id,parent_analysis_id,parent_result_id,load_expression_json,reference_scale,tolerances_json,metrics_json,diagnostics_json,created)
                  VALUES (@parent,@submodel,@analysis,@result,@load,1.0,@tolerances,@metrics,@diagnostics,@created);
                  SELECT last_insert_rowid();
                  """;
               command.Parameters.AddWithValue("@parent", request.ParentSchemaId); command.Parameters.AddWithValue("@submodel", schema.Id);
               command.Parameters.AddWithValue("@analysis", analysis.Id); command.Parameters.AddWithValue("@result", request.ExpectedParentResultId);
               command.Parameters.AddWithValue("@load", analysis.LoadExpressionJson); command.Parameters.AddWithValue("@tolerances", JsonSerializer.Serialize(request.Draft.Tolerances, _jsonSettings));
               command.Parameters.AddWithValue("@metrics", JsonSerializer.Serialize(request.Draft.Metrics, _jsonSettings)); command.Parameters.AddWithValue("@diagnostics", JsonSerializer.Serialize(request.Draft.Diagnostics, _jsonSettings));
               command.Parameters.AddWithValue("@created", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")); extractionId = (int)(long)command.ExecuteScalar()!;
            }
            var nodes = request.Draft.MeshNodes.ToDictionary(x => x.NodeTag, StringComparer.Ordinal);
            var elements = request.Draft.MeshElements.ToDictionary(x => x.ElemTag, StringComparer.Ordinal);
            foreach (var mapping in request.Draft.Nodes)
            {
               var node = nodes[mapping.SubmodelNode.NodeTag];
               using var command = _connection.CreateCommand();
               command.CommandText = "INSERT INTO submodel_extraction_nodes (extraction_id,submodel_node_id,submodel_node_tag,parent_node_id,parent_node_tag,x,y,z,source_node_tag,source_member_tag) VALUES (@e,@sid,@stag,@pid,@ptag,@x,@y,@z,@snt,@smt)";
               command.Parameters.AddWithValue("@e", extractionId); command.Parameters.AddWithValue("@sid", node.Id); command.Parameters.AddWithValue("@stag", node.NodeTag); command.Parameters.AddWithValue("@pid", mapping.ParentNodeId); command.Parameters.AddWithValue("@ptag", mapping.ParentNodeTag);
               command.Parameters.AddWithValue("@x", node.X); command.Parameters.AddWithValue("@y", node.Y); command.Parameters.AddWithValue("@z", node.Z); command.Parameters.AddWithValue("@snt", (object?)mapping.SourceNodeTag ?? DBNull.Value); command.Parameters.AddWithValue("@smt", (object?)mapping.SourceMemberTag ?? DBNull.Value); command.ExecuteNonQuery();
            }
            foreach (var mapping in request.Draft.Segments)
            {
               var element = elements[mapping.SubmodelElement.ElemTag];
               using var command = _connection.CreateCommand();
               command.CommandText = "INSERT INTO submodel_extraction_segments (extraction_id,ordinal,submodel_element_id,submodel_element_tag,parent_element_id,parent_element_tag,source_member_tag,is_reversed,start_station_m,end_station_m,length_m,angle_to_axis_deg,beta_deg,beta_source) VALUES (@e,@o,@sid,@stag,@pid,@ptag,@smt,@r,@start,@end,@length,@angle,@beta,@source)";
               command.Parameters.AddWithValue("@e", extractionId); command.Parameters.AddWithValue("@o", mapping.Ordinal); command.Parameters.AddWithValue("@sid", element.Id); command.Parameters.AddWithValue("@stag", element.ElemTag); command.Parameters.AddWithValue("@pid", mapping.ParentElementId); command.Parameters.AddWithValue("@ptag", mapping.ParentElementTag); command.Parameters.AddWithValue("@smt", (object?)mapping.SourceMemberTag ?? DBNull.Value); command.Parameters.AddWithValue("@r", mapping.IsReversed ? 1 : 0); command.Parameters.AddWithValue("@start", mapping.StartStationM); command.Parameters.AddWithValue("@end", mapping.EndStationM); command.Parameters.AddWithValue("@length", mapping.LengthM); command.Parameters.AddWithValue("@angle", mapping.AngleToAxisDeg); command.Parameters.AddWithValue("@beta", mapping.BetaDeg); command.Parameters.AddWithValue("@source", mapping.BetaSource.ToString()); command.ExecuteNonQuery();
            }
            tx.Commit(); FemSchemas.Add(schema);
            return GetSubmodelExtractionBySubmodelSchema(schema.Id)!;
         }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>Вставляет mesh-слепок в уже открытую транзакцию без удаления прежних строк.</summary>
      void InsertFemMeshSnapshot(int schemaId, IReadOnlyList<CScore.Fem.FemMeshNode> nodes, IReadOnlyList<CScore.Fem.FemElement> elements)
      {
         foreach (var node in nodes)
         {
            using var command = _connection.CreateCommand(); command.CommandText = "INSERT INTO fem_mesh_nodes (schema_id,node_tag,x,y,z,source_node_tag,source_member_tag,origin) VALUES (@sid,@tag,@x,@y,@z,@snt,@smt,@origin); SELECT last_insert_rowid();"; command.Parameters.AddWithValue("@origin", node.Origin);
            command.Parameters.AddWithValue("@sid", schemaId); command.Parameters.AddWithValue("@tag", node.NodeTag); command.Parameters.AddWithValue("@x", node.X); command.Parameters.AddWithValue("@y", node.Y); command.Parameters.AddWithValue("@z", node.Z); command.Parameters.AddWithValue("@snt", (object?)node.SourceNodeTag ?? DBNull.Value); command.Parameters.AddWithValue("@smt", (object?)node.SourceMemberTag ?? DBNull.Value); node.Id = (int)(long)command.ExecuteScalar()!; node.SchemaId = schemaId;
         }
         foreach (var element in elements)
         {
            using var command = _connection.CreateCommand(); command.CommandText = "INSERT INTO fem_elements (schema_id,elem_tag,node_ids_json,source_member_tag,cross_section_id,gj_strategy,gj_manual_value,gj_torsion_task_id,elem_type,section_tag,material_tag,thickness_m,reinforcement_type_ids,local_axis_angle_deg,stiffness_num,origin,release_i,release_j,foundation_c1,beam_rotation_deg) VALUES (@sid,@tag,@nodes,@smt,@section,@gj,@gjvalue,@task,@type,@sectiontag,@material,@thickness,@rti,@laa,@snum,@origin,@ri,@rj,@c1,@brd); SELECT last_insert_rowid();"; command.Parameters.AddWithValue("@origin", element.Origin); AddFemElementBoundaryParameters(command, element); command.Parameters.AddWithValue("@snum", (object?)element.StiffnessNum ?? DBNull.Value); command.Parameters.AddWithValue("@laa", (object?)element.LocalAxisAngleDeg ?? DBNull.Value);
            command.Parameters.AddWithValue("@sid", schemaId); command.Parameters.AddWithValue("@tag", element.ElemTag); command.Parameters.AddWithValue("@nodes", element.NodeIdsJson); command.Parameters.AddWithValue("@smt", (object?)element.SourceMemberTag ?? DBNull.Value); command.Parameters.AddWithValue("@section", (object?)element.CrossSectionId ?? DBNull.Value); command.Parameters.AddWithValue("@gj", element.GjStrategy); command.Parameters.AddWithValue("@gjvalue", (object?)element.GjManualValue ?? DBNull.Value); command.Parameters.AddWithValue("@task", (object?)element.GjTorsionTaskId ?? DBNull.Value); command.Parameters.AddWithValue("@type", element.ElemType); command.Parameters.AddWithValue("@sectiontag", (object?)element.SectionTag ?? DBNull.Value); command.Parameters.AddWithValue("@material", (object?)element.MaterialTag ?? DBNull.Value); command.Parameters.AddWithValue("@thickness", (object?)element.ThicknessM ?? DBNull.Value); command.Parameters.AddWithValue("@rti", (object?)element.ReinforcementTypeIds ?? DBNull.Value); element.Id = (int)(long)command.ExecuteScalar()!; element.SchemaId = schemaId;
         }
      }

      static void ValidateSubmodelDraft(SubmodelExtractionDraft draft)
      {
         if (draft.MeshNodes.Select(x => x.NodeTag).Distinct(StringComparer.Ordinal).Count() != draft.MeshNodes.Count ||
             draft.MeshElements.Select(x => x.ElemTag).Distinct(StringComparer.Ordinal).Count() != draft.MeshElements.Count)
            throw new InvalidOperationException("submodel_persistence_mesh_tags_duplicate");

         var nodeTags = draft.MeshNodes.Select(x => x.NodeTag).ToHashSet(StringComparer.Ordinal);
         foreach (var element in draft.MeshElements)
         {
            int[]? elementNodeTags;
            try { elementNodeTags = JsonSerializer.Deserialize<int[]>(element.NodeIdsJson, _jsonSettings); }
            catch (JsonException) { throw new InvalidOperationException("submodel_persistence_mesh_nodes_invalid"); }
            if (elementNodeTags is null || elementNodeTags.Length != 2 ||
                elementNodeTags.Any(x => !nodeTags.Contains(x.ToString())))
               throw new InvalidOperationException("submodel_persistence_mesh_nodes_invalid");
         }
      }

      /// <summary>Возвращает provenance извлечения по идентификатору дочерней схемы.</summary>
      public SubmodelExtraction? GetSubmodelExtractionBySubmodelSchema(int schemaId)
      {
         using var command = _connection.CreateCommand();
         command.CommandText = "SELECT id,parent_schema_id,submodel_schema_id,parent_analysis_id,parent_result_id,load_expression_json,reference_scale,tolerances_json,metrics_json,diagnostics_json FROM submodel_extractions WHERE submodel_schema_id=@id";
         command.Parameters.AddWithValue("@id", schemaId);
         int id, parentSchemaId, submodelSchemaId, parentAnalysisId, parentResultId;
         string loadExpressionJson, tolerancesJson, metricsJson, diagnosticsJson;
         double referenceScale;
         using (var reader = command.ExecuteReader())
         {
            if (!reader.Read()) return null;
            id = reader.GetInt32(0); parentSchemaId = reader.GetInt32(1); submodelSchemaId = reader.GetInt32(2);
            parentAnalysisId = reader.GetInt32(3); parentResultId = reader.GetInt32(4); loadExpressionJson = reader.GetString(5);
            referenceScale = reader.GetDouble(6); tolerancesJson = reader.GetString(7); metricsJson = reader.GetString(8); diagnosticsJson = reader.GetString(9);
         }
         var nodes = new List<SubmodelExtractionNode>(); var segments = new List<SubmodelExtractionSegment>();
         using (var n = _connection.CreateCommand())
         {
            n.CommandText = "SELECT id,submodel_node_id,submodel_node_tag,parent_node_id,parent_node_tag,x,y,z,source_node_tag,source_member_tag FROM submodel_extraction_nodes WHERE extraction_id=@id ORDER BY id"; n.Parameters.AddWithValue("@id", id); using var r = n.ExecuteReader();
            while (r.Read()) nodes.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetInt32(3), r.GetString(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9)));
         }
         using (var s = _connection.CreateCommand())
         {
            s.CommandText = "SELECT id,ordinal,submodel_element_id,submodel_element_tag,parent_element_id,parent_element_tag,source_member_tag,is_reversed,start_station_m,end_station_m,length_m,angle_to_axis_deg,beta_deg,beta_source FROM submodel_extraction_segments WHERE extraction_id=@id ORDER BY ordinal"; s.Parameters.AddWithValue("@id", id); using var r = s.ExecuteReader();
            while (r.Read()) segments.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetString(3), r.GetInt32(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetInt32(7) != 0, r.GetDouble(8), r.GetDouble(9), r.GetDouble(10), r.GetDouble(11), r.GetDouble(12), Enum.Parse<BetaSource>(r.GetString(13))));
         }
         return new SubmodelExtraction { Id=id, ParentSchemaId=parentSchemaId, SubmodelSchemaId=submodelSchemaId, ParentAnalysisId=parentAnalysisId, ParentResultId=parentResultId, LoadExpressionJson=loadExpressionJson, ReferenceScale=referenceScale, Tolerances=JsonSerializer.Deserialize<ResolvedTolerances>(tolerancesJson,_jsonSettings)!, Metrics=JsonSerializer.Deserialize<ChainMetrics>(metricsJson,_jsonSettings)!, Diagnostics=JsonSerializer.Deserialize<List<CScore.Fem.FemValidationDiagnostic>>(diagnosticsJson,_jsonSettings)??[], Nodes=nodes, Segments=segments };
      }

      /// <summary>
      /// Сохраняет граничный сценарий извлечения (ordinal 0, замена существующего). Проверяет, что
      /// извлечение существует и родительский анализ всё ещё указывает на тот же результат.
      /// </summary>
      public SubmodelBoundaryScenario SaveSubmodelBoundaryScenario(int extractionId, BoundaryScenario scenario)
      {
         ArgumentNullException.ThrowIfNull(scenario);
         if (scenario.ExtractionId != extractionId)
            throw new InvalidOperationException("submodel_boundary_extraction_mismatch");
         using var tx = _connection.BeginTransaction();
         try
         {
            int analysisId, resultId;
            using (var extraction = _connection.CreateCommand())
            {
               extraction.CommandText = "SELECT parent_analysis_id, parent_result_id FROM submodel_extractions WHERE id=@id";
               extraction.Parameters.AddWithValue("@id", extractionId);
               using var reader = extraction.ExecuteReader();
               if (!reader.Read()) throw new InvalidOperationException("submodel_boundary_extraction_missing");
               analysisId = reader.GetInt32(0); resultId = reader.GetInt32(1);
            }
            if (GetFemAnalysis(analysisId)?.ResultId != resultId)
               throw new InvalidOperationException(BoundaryScenarioDiagnostics.ExtractionStale);

            const int ordinal = 0;
            string created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            int id;
            using (var command = _connection.CreateCommand())
            {
               command.CommandText = """
                  DELETE FROM submodel_materializations
                    WHERE scenario_id IN (SELECT id FROM submodel_boundary_scenarios WHERE extraction_id=@e AND ordinal=@o);
                  DELETE FROM submodel_boundary_scenarios WHERE extraction_id=@e AND ordinal=@o;
                  INSERT INTO submodel_boundary_scenarios (extraction_id,ordinal,status,load_completeness,scenario_json,diagnostics_json,created)
                  VALUES (@e,@o,@status,@completeness,@scenario,@diagnostics,@created);
                  SELECT last_insert_rowid();
                  """;
               command.Parameters.AddWithValue("@e", extractionId); command.Parameters.AddWithValue("@o", ordinal);
               command.Parameters.AddWithValue("@status", scenario.Status.ToString());
               command.Parameters.AddWithValue("@completeness", scenario.LoadCompleteness.ToString());
               command.Parameters.AddWithValue("@scenario", JsonSerializer.Serialize(scenario, _jsonSettings));
               command.Parameters.AddWithValue("@diagnostics", JsonSerializer.Serialize(scenario.Diagnostics, _jsonSettings));
               command.Parameters.AddWithValue("@created", created);
               id = (int)(long)command.ExecuteScalar()!;
            }
            tx.Commit();
            return new SubmodelBoundaryScenario(id, extractionId, ordinal, scenario.Status, scenario.LoadCompleteness, scenario, created);
         }
         catch
         {
            tx.Rollback();
            throw;
         }
      }

      /// <summary>Сохранённые граничные сценарии извлечения по возрастанию ordinal.</summary>
      public List<SubmodelBoundaryScenario> GetSubmodelBoundaryScenarios(int extractionId)
      {
         var result = new List<SubmodelBoundaryScenario>();
         using var command = _connection.CreateCommand();
         command.CommandText = "SELECT id,ordinal,status,load_completeness,scenario_json,created FROM submodel_boundary_scenarios WHERE extraction_id=@e ORDER BY ordinal";
         command.Parameters.AddWithValue("@e", extractionId);
         using var reader = command.ExecuteReader();
         while (reader.Read())
            result.Add(new SubmodelBoundaryScenario(reader.GetInt32(0), extractionId, reader.GetInt32(1),
               Enum.Parse<ScenarioStatus>(reader.GetString(2)), Enum.Parse<LoadCompleteness>(reader.GetString(3)),
               JsonSerializer.Deserialize<BoundaryScenario>(reader.GetString(4), _jsonSettings)!, reader.GetString(5)));
         return result;
      }

      /// <summary>
      /// Заменяет конструктивный слой дочерней схемы материализованным граничным сценарием и
      /// записывает сводку. Одна транзакция: результаты и проверки, постановки, нагрузки, загружения,
      /// группы, стержни и узлы ребёнка удаляются, план вставляется с перенумерацией временных Id,
      /// у mesh-снимка переписываются только Source*-теги. Кэши процесса синхронизируются после commit.
      /// </summary>
      public SubmodelMaterialization ApplySubmodelMaterialization(int submodelSchemaId, int scenarioId,
         SubmodelMaterializationPlan plan)
      {
         ArgumentNullException.ThrowIfNull(plan);
         var extraction = GetSubmodelExtractionBySubmodelSchema(submodelSchemaId)
            ?? throw new InvalidOperationException("submodel_materialization_extraction_missing");
         if (plan.Summary.ExtractionId != extraction.Id)
            throw new InvalidOperationException("submodel_materialization_plan_mismatch");
         if (GetSubmodelBoundaryScenarios(extraction.Id).All(s => s.Id != scenarioId))
            throw new InvalidOperationException("submodel_materialization_scenario_mismatch");
         if (GetFemAnalysis(extraction.ParentAnalysisId)?.ResultId != extraction.ParentResultId)
            throw new InvalidOperationException(SubmodelMaterializationDiagnostics.Stale);
         if (IsSubmodelParent(submodelSchemaId))
            throw new InvalidOperationException("submodel_materialization_child_is_parent");
         var meshNodes = GetFemMeshNodes(submodelSchemaId);
         var meshElements = GetFemMeshElements(submodelSchemaId);
         if (SubmodelMeshIntegrity.Check(extraction, meshNodes, meshElements, checkIds: true).Count > 0
             || !meshNodes.Select(n => n.Id).ToHashSet().SetEquals(plan.MeshNodes.Select(n => n.Id))
             || !meshElements.Select(e => e.Id).ToHashSet().SetEquals(plan.MeshElements.Select(e => e.Id)))
            throw new InvalidOperationException(SubmodelMaterializationDiagnostics.MeshStale);

         List<int> resultIds;
         SubmodelMaterialization stored;
         using var tx = _connection.BeginTransaction();
         try
         {
            resultIds = CollectFemSchemaResultIds(submodelSchemaId);
            DeleteCalcResultsByIds(resultIds);
            using (var delete = _connection.CreateCommand())
            {
               delete.CommandText = """
                  DELETE FROM fem_checks           WHERE schema_id=@sid;
                  DELETE FROM fem_analyses         WHERE schema_id=@sid;
                  DELETE FROM fem_load_definitions WHERE schema_id=@sid;
                  DELETE FROM fem_imperfections    WHERE schema_id=@sid;
                  DELETE FROM fem_node_loads       WHERE schema_id=@sid;
                  DELETE FROM fem_member_loads     WHERE schema_id=@sid;
                  DELETE FROM fem_kinematic_loads  WHERE schema_id=@sid;
                  DELETE FROM fem_element_loads    WHERE schema_id=@sid;
                  DELETE FROM fem_mesh_node_loads  WHERE schema_id=@sid;
                  DELETE FROM fem_mesh_node_supports WHERE schema_id=@sid;
                  DELETE FROM fem_springs          WHERE schema_id=@sid;
                  DELETE FROM fem_line_supports    WHERE schema_id=@sid;
                  DELETE FROM fem_field_values     WHERE field_id IN (SELECT id FROM fem_fields WHERE schema_id=@sid);
                  DELETE FROM fem_fields           WHERE schema_id=@sid;
                  DELETE FROM fem_param_overrides  WHERE schema_id=@sid;
                  DELETE FROM fem_rigid_bodies     WHERE schema_id=@sid;
                  DELETE FROM fem_load_cases       WHERE schema_id=@sid;
                  DELETE FROM fem_member_groups    WHERE schema_id=@sid;
                  DELETE FROM fem_members          WHERE schema_id=@sid;
                  DELETE FROM fem_nodes            WHERE schema_id=@sid;
               """;
               delete.Parameters.AddWithValue("@sid", submodelSchemaId);
               delete.ExecuteNonQuery();
            }

            var nodeIds = new Dictionary<int, int>();
            foreach (var node in plan.Nodes)
            {
               using var command = _connection.CreateCommand();
               command.CommandText = """
                  INSERT INTO fem_nodes (schema_id, node_tag, x, y, z, dof_mask) VALUES (@sid, @tag, @x, @y, @z, @dm);
                  SELECT last_insert_rowid();
               """;
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.Parameters.AddWithValue("@tag", node.NodeTag);
               command.Parameters.AddWithValue("@x", node.X);
               command.Parameters.AddWithValue("@y", node.Y);
               command.Parameters.AddWithValue("@z", node.Z);
               command.Parameters.AddWithValue("@dm", node.DofMask);
               nodeIds[node.Id] = (int)(long)command.ExecuteScalar()!;
            }

            var memberIds = new Dictionary<int, int>();
            foreach (var member in plan.Members)
            {
               using var command = _connection.CreateCommand();
               command.CommandText = """
                  INSERT INTO fem_members (schema_id, elem_tag, elem_type, node_ids_json, section_tag, material_tag, thickness_m,
                                           cross_section_id, gj_strategy, gj_manual_value, gj_torsion_task_id, rotation_deg)
                  VALUES (@sid, @tag, @etype, @nids, @stag, @mtag, @thk, @csid, @gjs, @gjv, @gjt, @rot);
                  SELECT last_insert_rowid();
               """;
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.Parameters.AddWithValue("@tag", member.ElemTag);
               command.Parameters.AddWithValue("@etype", member.ElemType);
               command.Parameters.AddWithValue("@nids", member.NodeIdsJson);
               command.Parameters.AddWithValue("@stag", (object?)member.SectionTag ?? DBNull.Value);
               command.Parameters.AddWithValue("@mtag", (object?)member.MaterialTag ?? DBNull.Value);
               command.Parameters.AddWithValue("@thk", (object?)member.ThicknessM ?? DBNull.Value);
               command.Parameters.AddWithValue("@csid", (object?)member.CrossSectionId ?? DBNull.Value);
               command.Parameters.AddWithValue("@gjs", member.GjStrategy);
               command.Parameters.AddWithValue("@gjv", (object?)member.GjManualValue ?? DBNull.Value);
               command.Parameters.AddWithValue("@gjt", (object?)member.GjTorsionTaskId ?? DBNull.Value);
               command.Parameters.AddWithValue("@rot", member.RotationDeg);
               memberIds[member.Id] = (int)(long)command.ExecuteScalar()!;
            }

            int loadCaseId;
            using (var command = _connection.CreateCommand())
            {
               command.CommandText = """
                  INSERT INTO fem_load_cases (schema_id, tag, load_type, sp20_type, sp20_group, gamma_f_unfav, gamma_f_fav, psi1, psi2)
                  VALUES (@sid, @tag, @lt, @st, @sg, @gu, @gf, @p1, @p2);
                  SELECT last_insert_rowid();
               """;
               var lc = plan.LoadCase;
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.Parameters.AddWithValue("@tag", lc.Tag);
               command.Parameters.AddWithValue("@lt", (object?)lc.LoadType ?? DBNull.Value);
               command.Parameters.AddWithValue("@st", lc.Sp20Type);
               command.Parameters.AddWithValue("@sg", (object?)lc.Sp20Group ?? DBNull.Value);
               command.Parameters.AddWithValue("@gu", (object?)lc.GammaFUnfav ?? DBNull.Value);
               command.Parameters.AddWithValue("@gf", (object?)lc.GammaFFav ?? DBNull.Value);
               command.Parameters.AddWithValue("@p1", (object?)lc.Psi1 ?? DBNull.Value);
               command.Parameters.AddWithValue("@p2", (object?)lc.Psi2 ?? DBNull.Value);
               loadCaseId = (int)(long)command.ExecuteScalar()!;
            }
            int LoadCase(int temporary) => temporary == plan.LoadCase.Id
               ? loadCaseId
               : throw new InvalidOperationException($"submodel_materialization_plan_invalid: загружение {temporary}");

            foreach (var load in plan.NodeLoads)
            {
               using var command = _connection.CreateCommand();
               command.CommandText = """
                  INSERT INTO fem_node_loads (schema_id, load_case_id, node_id, fx, fy, fz, mx, my, mz)
                  VALUES (@sid, @lc, @nid, @fx, @fy, @fz, @mx, @my, @mz)
               """;
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.Parameters.AddWithValue("@lc", LoadCase(load.LoadCaseId));
               command.Parameters.AddWithValue("@nid", nodeIds[load.NodeId]);
               command.Parameters.AddWithValue("@fx", load.Fx);
               command.Parameters.AddWithValue("@fy", load.Fy);
               command.Parameters.AddWithValue("@fz", load.Fz);
               command.Parameters.AddWithValue("@mx", load.Mx);
               command.Parameters.AddWithValue("@my", load.My);
               command.Parameters.AddWithValue("@mz", load.Mz);
               command.ExecuteNonQuery();
            }
            foreach (var load in plan.KinematicLoads)
            {
               using var command = _connection.CreateCommand();
               command.CommandText = """
                  INSERT INTO fem_kinematic_loads (schema_id, load_case_id, node_id, dof, value)
                  VALUES (@sid, @lc, @nid, @dof, @value)
               """;
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.Parameters.AddWithValue("@lc", LoadCase(load.LoadCaseId));
               command.Parameters.AddWithValue("@nid", nodeIds[load.NodeId]);
               command.Parameters.AddWithValue("@dof", load.Dof);
               command.Parameters.AddWithValue("@value", load.Value);
               command.ExecuteNonQuery();
            }
            foreach (var load in plan.MemberLoads)
            {
               using var command = _connection.CreateCommand();
               command.CommandText = """
                  INSERT INTO fem_member_loads
                     (schema_id, load_case_id, member_id, coordinate_system, distribution_type,
                      start_offset_m, end_offset_m, qx_start, qy_start, qz_start, qx_end, qy_end, qz_end, mx, my, mz)
                  VALUES (@sid, @lc, @mid, @cs, @dt, @so, @eo, @qxs, @qys, @qzs, @qxe, @qye, @qze, @mx, @my, @mz)
               """;
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.Parameters.AddWithValue("@lc", LoadCase(load.LoadCaseId));
               command.Parameters.AddWithValue("@mid", memberIds[load.MemberId]);
               command.Parameters.AddWithValue("@cs", load.CoordinateSystem);
               command.Parameters.AddWithValue("@dt", load.DistributionType);
               command.Parameters.AddWithValue("@so", load.StartOffsetM);
               command.Parameters.AddWithValue("@eo", load.EndOffsetM);
               command.Parameters.AddWithValue("@qxs", load.QxStart);
               command.Parameters.AddWithValue("@qys", load.QyStart);
               command.Parameters.AddWithValue("@qzs", load.QzStart);
               command.Parameters.AddWithValue("@qxe", load.QxEnd);
               command.Parameters.AddWithValue("@qye", load.QyEnd);
               command.Parameters.AddWithValue("@qze", load.QzEnd);
               command.Parameters.AddWithValue("@mx", load.Mx);
               command.Parameters.AddWithValue("@my", load.My);
               command.Parameters.AddWithValue("@mz", load.Mz);
               command.ExecuteNonQuery();
            }

            var expression = plan.LinearAnalysis.GetLoadExpression();
            var remapped = expression.RemapLoadCases(LoadCase);
            string created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            using (var command = _connection.CreateCommand())
            {
               command.CommandText = """
                  INSERT INTO fem_analyses (schema_id, tag, kind, load_expression_json, params_json, status, result_id, created)
                  VALUES (@sid, @tag, @kind, @expr, @params, 'created', NULL, @created)
               """;
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.Parameters.AddWithValue("@tag", plan.LinearAnalysis.Tag);
               command.Parameters.AddWithValue("@kind", plan.LinearAnalysis.Kind);
               command.Parameters.AddWithValue("@expr", remapped.ToJson());
               command.Parameters.AddWithValue("@params", plan.LinearAnalysis.ParamsJson);
               command.Parameters.AddWithValue("@created", created);
               command.ExecuteNonQuery();
            }

            foreach (var node in plan.MeshNodes)
            {
               using var command = _connection.CreateCommand();
               command.CommandText = "UPDATE fem_mesh_nodes SET source_node_tag=@snt, source_member_tag=@smt WHERE id=@id AND schema_id=@sid";
               command.Parameters.AddWithValue("@snt", (object?)node.SourceNodeTag ?? DBNull.Value);
               command.Parameters.AddWithValue("@smt", (object?)node.SourceMemberTag ?? DBNull.Value);
               command.Parameters.AddWithValue("@id", node.Id);
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.ExecuteNonQuery();
            }
            foreach (var element in plan.MeshElements)
            {
               using var command = _connection.CreateCommand();
               command.CommandText = "UPDATE fem_elements SET source_member_tag=@smt WHERE id=@id AND schema_id=@sid";
               command.Parameters.AddWithValue("@smt", (object?)element.SourceMemberTag ?? DBNull.Value);
               command.Parameters.AddWithValue("@id", element.Id);
               command.Parameters.AddWithValue("@sid", submodelSchemaId);
               command.ExecuteNonQuery();
            }

            using (var command = _connection.CreateCommand())
            {
               command.CommandText = """
                  DELETE FROM submodel_materializations WHERE scenario_id=@s;
                  INSERT INTO submodel_materializations (scenario_id, plan_json, created) VALUES (@s, @plan, @created);
                  SELECT last_insert_rowid();
               """;
               command.Parameters.AddWithValue("@s", scenarioId);
               command.Parameters.AddWithValue("@plan", JsonSerializer.Serialize(plan.Summary, _jsonSettings));
               command.Parameters.AddWithValue("@created", created);
               stored = new SubmodelMaterialization((int)(long)command.ExecuteScalar()!, scenarioId, plan.Summary, created);
            }
            tx.Commit();
         }
         catch
         {
            tx.Rollback();
            throw;
         }

         if (FemSchemas.FirstOrDefault(s => s.Id == submodelSchemaId) is { } schema)
            ReloadFemSchemaCollections(schema);
         ForgetFemSchemaResults(submodelSchemaId, resultIds);
         return stored;
      }

      /// <summary>Материализация граничного сценария; null — сценарий не материализован.</summary>
      public SubmodelMaterialization? GetSubmodelMaterialization(int scenarioId)
      {
         using var command = _connection.CreateCommand();
         command.CommandText = "SELECT id, plan_json, created FROM submodel_materializations WHERE scenario_id=@s";
         command.Parameters.AddWithValue("@s", scenarioId);
         using var reader = command.ExecuteReader();
         if (!reader.Read()) return null;
         return new SubmodelMaterialization(reader.GetInt32(0), scenarioId,
            JsonSerializer.Deserialize<SubmodelMaterializationSummary>(reader.GetString(1), _jsonSettings)!, reader.GetString(2));
      }

      /// <summary>Является ли схема родителем какого-либо извлечения субмодели.</summary>
      bool IsSubmodelParent(int schemaId)
      {
         using var command = _connection.CreateCommand();
         command.CommandText = "SELECT EXISTS(SELECT 1 FROM submodel_extractions WHERE parent_schema_id=@id)";
         command.Parameters.AddWithValue("@id", schemaId);
         return Convert.ToInt64(command.ExecuteScalar()) != 0;
      }

      /// <summary>Возвращает сохранённые узлы mesh-слепка FEM-схемы.</summary>
      public List<CScore.Fem.FemMeshNode> GetFemMeshNodes(int schemaId) => QueryFemMeshNodes(schemaId, "1");

      /// <summary>Узлы сетки схемы с дополнительным условием SQL <paramref name="where"/> (параметр @sid задан).</summary>
      List<CScore.Fem.FemMeshNode> QueryFemMeshNodes(int schemaId, string where)
      {
         var result = new List<CScore.Fem.FemMeshNode>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = $"""
            SELECT id, node_tag, x, y, z, source_node_tag, source_member_tag, origin
            FROM fem_mesh_nodes
            WHERE schema_id=@sid AND ({where})
            ORDER BY id
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var rdr = cmd.ExecuteReader();
         while (rdr.Read())
            result.Add(new CScore.Fem.FemMeshNode
            {
               Id = rdr.GetInt32(0),
               SchemaId = schemaId,
               NodeTag = rdr.GetString(1),
               X = rdr.GetDouble(2),
               Y = rdr.GetDouble(3),
               Z = rdr.GetDouble(4),
               SourceNodeTag = rdr.IsDBNull(5) ? null : rdr.GetString(5),
               SourceMemberTag = rdr.IsDBNull(6) ? null : rdr.GetString(6),
               Origin = rdr.GetString(7),
            });
         return result;
      }

      /// <summary>Возвращает сохранённые конечные элементы mesh-слепка FEM-схемы.</summary>
      public List<CScore.Fem.FemElement> GetFemMeshElements(int schemaId) => QueryFemMeshElements(schemaId, "1");

      /// <summary>КЭ сетки схемы с дополнительным условием SQL <paramref name="where"/> (параметр @sid задан).</summary>
      List<CScore.Fem.FemElement> QueryFemMeshElements(int schemaId, string where)
      {
         var result = new List<CScore.Fem.FemElement>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = $"""
            SELECT id, elem_tag, node_ids_json, source_member_tag, cross_section_id,
                   gj_strategy, gj_manual_value, gj_torsion_task_id, elem_type, section_tag,
                   material_tag, thickness_m, reinforcement_type_ids, origin, local_axis_angle_deg, stiffness_num,
                   release_i, release_j, foundation_c1, beam_rotation_deg
            FROM fem_elements
            WHERE schema_id=@sid AND ({where})
            ORDER BY id
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var rdr = cmd.ExecuteReader();
         while (rdr.Read())
            result.Add(new CScore.Fem.FemElement
            {
               Id = rdr.GetInt32(0),
               SchemaId = schemaId,
               ElemTag = rdr.GetString(1),
               NodeIdsJson = rdr.GetString(2),
               SourceMemberTag = rdr.IsDBNull(3) ? null : rdr.GetString(3),
               CrossSectionId = rdr.IsDBNull(4) ? null : rdr.GetInt32(4),
               GjStrategy = rdr.GetString(5),
               GjManualValue = rdr.IsDBNull(6) ? null : rdr.GetDouble(6),
               GjTorsionTaskId = rdr.IsDBNull(7) ? null : rdr.GetInt32(7),
               ElemType = rdr.GetString(8),
               SectionTag = rdr.IsDBNull(9) ? null : rdr.GetString(9),
               MaterialTag = rdr.IsDBNull(10) ? null : rdr.GetString(10),
               ThicknessM = rdr.IsDBNull(11) ? null : rdr.GetDouble(11),
               ReinforcementTypeIds = rdr.IsDBNull(12) ? null : rdr.GetString(12),
               Origin = rdr.GetString(13),
               LocalAxisAngleDeg = rdr.IsDBNull(14) ? null : rdr.GetDouble(14),
               StiffnessNum = rdr.IsDBNull(15) ? null : rdr.GetInt32(15),
               ReleaseI = rdr.IsDBNull(16) ? null : rdr.GetInt32(16),
               ReleaseJ = rdr.IsDBNull(17) ? null : rdr.GetInt32(17),
               FoundationC1 = rdr.IsDBNull(18) ? null : rdr.GetDouble(18),
               BeamRotationDeg = rdr.IsDBNull(19) ? null : rdr.GetDouble(19),
            });
         return result;
      }

      /// <summary>
      /// Заменить углы согласования местных осей у импортированных пластинчатых КЭ схемы (таблица
      /// «местные оси пластин» ЛИРЫ): КЭ из словаря получают свой угол, остальные — «угол неизвестен».
      /// </summary>
      /// <param name="angleByElemTag">Угол, град, по тегу КЭ.</param>
      /// <returns>Число КЭ схемы, получивших угол.</returns>
      public int ReplaceFemElementLocalAxisAngles(int schemaId, IReadOnlyDictionary<string, double> angleByElemTag)
      {
         using var tx = _connection.BeginTransaction();
         using (var clear = _connection.CreateCommand())
         {
            clear.Transaction = tx;
            clear.CommandText = "UPDATE fem_elements SET local_axis_angle_deg=NULL WHERE schema_id=@sid AND origin=@origin";
            clear.Parameters.AddWithValue("@sid", schemaId);
            clear.Parameters.AddWithValue("@origin", CScore.Fem.FemMember.MeshSourceImported);
            clear.ExecuteNonQuery();
         }
         int updated = 0;
         using (var cmd = _connection.CreateCommand())
         {
            cmd.Transaction = tx;
            cmd.CommandText = """
               UPDATE fem_elements SET local_axis_angle_deg=@angle
               WHERE schema_id=@sid AND origin=@origin AND elem_type='shell' AND elem_tag=@tag
            """;
            cmd.Parameters.AddWithValue("@sid", schemaId);
            cmd.Parameters.AddWithValue("@origin", CScore.Fem.FemMember.MeshSourceImported);
            var angle = cmd.Parameters.Add("@angle", Microsoft.Data.Sqlite.SqliteType.Real);
            var tag = cmd.Parameters.Add("@tag", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var (elemTag, value) in angleByElemTag)
            {
               angle.Value = value;
               tag.Value = elemTag;
               updated += cmd.ExecuteNonQuery();
            }
         }
         tx.Commit();
         return updated;
      }

      /// <summary>Сохранить (заменить) файл ТЗА ЛИРЫ (.RBT) FEM-схемы.</summary>
      public void SaveFemSchemaReinforcementFile(int schemaId, string fileName, byte[] data)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            INSERT OR REPLACE INTO fem_schema_reinforcement_files (schema_id, file_name, data)
            VALUES (@sid, @name, @data)
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@name", fileName);
         cmd.Parameters.AddWithValue("@data", data);
         cmd.ExecuteNonQuery();
      }

      /// <summary>Файл ТЗА ЛИРЫ FEM-схемы; null — не приложен.</summary>
      public (string FileName, byte[] Data)? GetFemSchemaReinforcementFile(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT file_name, data FROM fem_schema_reinforcement_files WHERE schema_id=@sid";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var rdr = cmd.ExecuteReader();
         if (!rdr.Read()) return null;
         return (rdr.GetString(0), (byte[])rdr.GetValue(1));
      }

      /// <summary>
      /// Заменить номера ТЗА у импортированных КЭ схемы (таблица «Элементы - ТЗА» ЛИРЫ): КЭ из словаря
      /// получают свои номера, остальные импортированные КЭ — «ТЗА нет».
      /// </summary>
      /// <param name="typeIdsByElemTag">Номера ТЗА через пробел по тегу КЭ.</param>
      /// <returns>Число КЭ схемы, получивших номера ТЗА.</returns>
      public int ReplaceFemElementReinforcementTypes(int schemaId, IReadOnlyDictionary<string, string> typeIdsByElemTag)
      {
         using var tx = _connection.BeginTransaction();
         using (var clear = _connection.CreateCommand())
         {
            clear.Transaction = tx;
            clear.CommandText = "UPDATE fem_elements SET reinforcement_type_ids=NULL WHERE schema_id=@sid AND origin=@origin";
            clear.Parameters.AddWithValue("@sid", schemaId);
            clear.Parameters.AddWithValue("@origin", CScore.Fem.FemMember.MeshSourceImported);
            clear.ExecuteNonQuery();
         }
         int updated = 0;
         using (var cmd = _connection.CreateCommand())
         {
            cmd.Transaction = tx;
            cmd.CommandText = """
               UPDATE fem_elements SET reinforcement_type_ids=@ids
               WHERE schema_id=@sid AND origin=@origin AND elem_tag=@tag
            """;
            cmd.Parameters.AddWithValue("@sid", schemaId);
            cmd.Parameters.AddWithValue("@origin", CScore.Fem.FemMember.MeshSourceImported);
            var ids = cmd.Parameters.Add("@ids", Microsoft.Data.Sqlite.SqliteType.Text);
            var tag = cmd.Parameters.Add("@tag", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var (elemTag, typeIds) in typeIdsByElemTag)
            {
               ids.Value = typeIds;
               tag.Value = elemTag;
               updated += cmd.ExecuteNonQuery();
            }
         }
         tx.Commit();
         return updated;
      }

      /// <summary>Сохранить (заменить) файл подобранной арматуры ЛИРЫ (*.asp) FEM-схемы.</summary>
      public void SaveFemSchemaSelectedReinforcementFile(int schemaId, string fileName, byte[] data)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            INSERT OR REPLACE INTO fem_schema_selected_reinforcement_files (schema_id, file_name, data)
            VALUES (@sid, @name, @data)
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@name", fileName);
         cmd.Parameters.AddWithValue("@data", data);
         cmd.ExecuteNonQuery();
      }

      /// <summary>Файл подобранной арматуры ЛИРЫ (*.asp) FEM-схемы; null — не приложен.</summary>
      public (string FileName, byte[] Data)? GetFemSchemaSelectedReinforcementFile(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT file_name, data FROM fem_schema_selected_reinforcement_files WHERE schema_id=@sid";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var rdr = cmd.ExecuteReader();
         if (!rdr.Read()) return null;
         return (rdr.GetString(0), (byte[])rdr.GetValue(1));
      }

      /// <summary>Программа-источник FEM-схемы (lira, scad, internal …); null — схемы нет.</summary>
      public string? GetFemSchemaSourceType(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT source_type FROM fem_schemas WHERE id=@sid";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         return cmd.ExecuteScalar() as string;
      }

      /// <summary>Сохранить (заменить) вложение FEM-схемы вида <paramref name="kind"/>.</summary>
      public void SaveFemSchemaSourceFile(int schemaId, string kind, string fileName, byte[] data)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            INSERT OR REPLACE INTO fem_schema_source_files (schema_id, kind, file_name, data, imported_at)
            VALUES (@sid, @kind, @name, @data, @at)
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@kind", kind);
         cmd.Parameters.AddWithValue("@name", fileName);
         cmd.Parameters.AddWithValue("@data", data);
         cmd.Parameters.AddWithValue("@at", DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
         cmd.ExecuteNonQuery();
      }

      /// <summary>Есть ли у FEM-схемы вложение вида <paramref name="kind"/> (без чтения данных).</summary>
      public bool HasFemSchemaSourceFile(int schemaId, string kind)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT 1 FROM fem_schema_source_files WHERE schema_id=@sid AND kind=@kind LIMIT 1";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@kind", kind);
         return cmd.ExecuteScalar() != null;
      }

      /// <summary>Вложение FEM-схемы вида <paramref name="kind"/>; null — нет.</summary>
      public (string FileName, byte[] Data, string ImportedAt)? GetFemSchemaSourceFile(int schemaId, string kind)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT file_name, data, imported_at FROM fem_schema_source_files WHERE schema_id=@sid AND kind=@kind";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@kind", kind);
         using var rdr = cmd.ExecuteReader();
         if (!rdr.Read()) return null;
         return (rdr.GetString(0), (byte[])rdr.GetValue(1), rdr.GetString(2));
      }

      /// <summary>Имя и дата вложения FEM-схемы вида <paramref name="kind"/> без данных; null — нет.</summary>
      public (string FileName, string ImportedAt)? GetFemSchemaSourceFileInfo(int schemaId, string kind)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT file_name, imported_at FROM fem_schema_source_files WHERE schema_id=@sid AND kind=@kind";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@kind", kind);
         using var rdr = cmd.ExecuteReader();
         if (!rdr.Read()) return null;
         return (rdr.GetString(0), rdr.GetString(1));
      }

      /// <summary>Возвращает (nodeCount, barCount, shellCount) для быстрого отображения в дереве.</summary>
      public (int nodes, int bars, int shells) GetFemTopologyCounts(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT
              (SELECT COUNT(*) FROM fem_nodes   WHERE schema_id=@sid),
              (SELECT COUNT(*) FROM fem_members WHERE schema_id=@sid AND elem_type='beam'),
              (SELECT COUNT(*) FROM fem_members WHERE schema_id=@sid AND elem_type='shell')
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var r = cmd.ExecuteReader();
         if (!r.Read()) return (0, 0, 0);
         return (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
      }

      /// <summary>Возвращает число узлов и элементов сохранённой расчётной сетки.</summary>
      /// <summary>Возвращает число узлов, стержневых и пластинчатых элементов сохранённой расчётной сетки.</summary>
      public (int nodes, int bars, int shells) GetFemMeshSnapshotCounts(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT
              (SELECT COUNT(*) FROM fem_mesh_nodes WHERE schema_id=@sid),
              (SELECT COUNT(*) FROM fem_elements   WHERE schema_id=@sid AND elem_type='beam'),
              (SELECT COUNT(*) FROM fem_elements   WHERE schema_id=@sid AND elem_type='shell')
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var r = cmd.ExecuteReader();
         if (!r.Read()) return (0, 0, 0);
         return (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
      }

      /// <summary>Теги конструктивных элементов, чьи пластины уже материализованы в сетку схемы
      /// («Построить сетку схемы»; импортные КЭ не в счёт).</summary>
      public HashSet<string> GetFemMeshGeneratedShellMemberTags(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT DISTINCT source_member_tag FROM fem_elements
            WHERE schema_id=@sid AND elem_type='shell' AND origin<>@origin AND source_member_tag IS NOT NULL
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@origin", CScore.Fem.FemMember.MeshSourceImported);
         var tags = new HashSet<string>(StringComparer.Ordinal);
         using var r = cmd.ExecuteReader();
         while (r.Read()) tags.Add(r.GetString(0));
         return tags;
      }

      /// <summary>У схемы есть КЭ сетки, импортированные из внешней программы.</summary>
      public bool HasFemImportedMesh(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM fem_elements WHERE schema_id=@sid AND origin=@origin)";
         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@origin", CScore.Fem.FemMember.MeshSourceImported);
         return Convert.ToInt64(cmd.ExecuteScalar()) != 0;
      }

      public void SaveFemMemberGroup(CScore.Fem.FemMemberGroup g)
      {
         using var tx = _connection.BeginTransaction();
         try { SaveFemMemberGroupCore(g, g.SchemaId); tx.Commit(); }
         catch { tx.Rollback(); throw; }
      }

      /// <summary>Удаляет группу вместе с её проверками и их calc_results (ON DELETE CASCADE не
      /// выполняется при PRAGMA foreign_keys=OFF — см. DeleteFemCheck).</summary>
      public void DeleteFemMemberGroup(CScore.Fem.FemMemberGroup g)
      {
         if (g.Id == 0) return;
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM calc_results WHERE fem_check_id IN
                  (SELECT id FROM fem_checks WHERE member_id=@id AND (element_id IS NULL OR element_id<=0))
                  OR id IN
                  (SELECT result_id FROM fem_checks WHERE member_id=@id AND (element_id IS NULL OR element_id<=0));
               DELETE FROM fem_checks WHERE member_id=@id AND (element_id IS NULL OR element_id<=0);
               DELETE FROM fem_member_groups WHERE id = @id;
            """;
            cmd.Parameters.AddWithValue("@id", g.Id);
            cmd.ExecuteNonQuery();
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         foreach (var c in FemChecks.Where(c => c.MemberId == g.Id && !c.TargetsElement).ToList())
            FemChecks.Remove(c);
         g.Checks.Clear();
         var schema = FemSchemas.FirstOrDefault(s => s.Id == g.SchemaId);
         schema?.MemberGroups.Remove(g);
      }

      /// <summary>
      /// true, если у схемы нет конструктивного слоя (fem_nodes/fem_members пусты) — так выглядят схемы,
      /// импортированные из ЛИРА/SCAD: топология записана сразу в слой сетки (fem_mesh_nodes/fem_elements).
      /// </summary>
      public bool IsFemConstructiveLayerEmpty(int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT NOT EXISTS (SELECT 1 FROM fem_nodes   WHERE schema_id=@sid)
               AND NOT EXISTS (SELECT 1 FROM fem_members WHERE schema_id=@sid)
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         return Convert.ToInt64(cmd.ExecuteScalar()) != 0;
      }

      /// <summary>Состав группы как цели проверки: её конструктивные элементы и КЭ сетки
      /// (см. <see cref="CScore.Fem.FemCheckScope.ForGroup"/>).</summary>
      public CScore.Fem.FemCheckScope GetFemCheckScope(CScore.Fem.FemMemberGroup group) =>
         CScore.Fem.FemCheckScope.ForGroup(group, GetFemMembers(group.SchemaId), GetFemMeshElements(group.SchemaId));

      /// <summary>Состав конструктивного элемента как цели проверки: КЭ сетки, построенные из него
      /// или привязанные к нему (кБ ЛИРЫ).</summary>
      public CScore.Fem.FemCheckScope GetFemCheckScope(CScore.Fem.FemMember member) =>
         CScore.Fem.FemCheckScope.ForMember(member, GetFemMeshElements(member.SchemaId));

      /// <summary>
      /// Сечение группы — первое назначенное у её элементов. Элементы группы — конструктивные FemMember;
      /// у групп импортированных схем (ЛИРА/SCAD, в т.ч. кБ) — КЭ сетки с теми же номерами.
      /// </summary>
      public int? GetFemMemberGroupCrossSectionId(CScore.Fem.FemMemberGroup group)
      {
         var scope = GetFemCheckScope(group);
         return scope.RefersToMeshElements
            ? scope.Elements.Select(e => e.Element.CrossSectionId).FirstOrDefault(id => id != null)
            : scope.Members.Select(e => e.CrossSectionId).FirstOrDefault(id => id != null);
      }

      /// <summary>
      /// Массово назначает сечение всем элементам группы (без хранения связи «группа → сечение»).
      /// У групп, ссылающихся на номера КЭ сетки, пишет в КЭ сетки: создавать там FemMember нельзя — 3D-вид,
      /// расчёт и «Дискретизировать» переключились бы на неполный конструктивный слой.
      /// </summary>
      public void SetFemMemberGroupCrossSection(CScore.Fem.FemMemberGroup group, int? crossSectionId)
      {
         var scope = GetFemCheckScope(group);
         if (!scope.RefersToMeshElements)
         {
            foreach (var e in scope.Members)
            {
               e.CrossSectionId = crossSectionId;
               SaveFemMember(e);
            }
            return;
         }

         using var tx = _connection.BeginTransaction();
         using var cmd = _connection.CreateCommand();
         cmd.Transaction = tx;
         cmd.CommandText = "UPDATE fem_elements SET cross_section_id=@cs WHERE id=@id";
         cmd.Parameters.AddWithValue("@cs", (object?)crossSectionId ?? DBNull.Value);
         var idParam = cmd.Parameters.Add("@id", SqliteType.Integer);
         foreach (var e in scope.Elements)
         {
            idParam.Value = e.Element.Id;
            cmd.ExecuteNonQuery();
         }
         tx.Commit();
      }

      /// <summary>
      /// Назначает сечения КЭ сетки одной транзакцией (сечения стержней импортированных схем). Объекты КЭ в памяти
      /// получают те же <c>CrossSectionId</c>.
      /// </summary>
      public void SetFemElementCrossSections(IEnumerable<(CScore.Fem.FemElement Element, int? SectionId)> assignments)
      {
         using var tx = _connection.BeginTransaction();
         using var cmd = _connection.CreateCommand();
         cmd.Transaction = tx;
         cmd.CommandText = "UPDATE fem_elements SET cross_section_id=@cs WHERE id=@id";
         var csParam = cmd.Parameters.Add("@cs", SqliteType.Integer);
         var idParam = cmd.Parameters.Add("@id", SqliteType.Integer);
         foreach (var (element, sectionId) in assignments)
         {
            csParam.Value = (object?)sectionId ?? DBNull.Value;
            idParam.Value = element.Id;
            cmd.ExecuteNonQuery();
            element.CrossSectionId = sectionId;
         }
         tx.Commit();
      }

      /// <summary>Сохраняет один конструктивный элемент (INSERT/UPDATE по m.Id). Используется точечными
      /// операциями вне полной пересборки топологии — например, массовым назначением сечения всем
      /// элементам группы из FemMemberEditorPage.</summary>
      public void SaveFemMember(CScore.Fem.FemMember m)
      {
         using var cmd = _connection.CreateCommand();
         cmd.Parameters.AddWithValue("@ri", (object?)m.ReleaseI ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@rj", (object?)m.ReleaseJ ?? DBNull.Value);
         if (m.Id == 0)
         {
            cmd.CommandText = """
               INSERT INTO fem_members (schema_id, elem_tag, elem_type, node_ids_json, section_tag, material_tag, thickness_m,
                                         cross_section_id, gj_strategy, gj_manual_value, gj_torsion_task_id,
                                         target_mesh_length_m, plate_section_id, force_set_id, design_params_json, rotation_deg,
                                         planar_region_id, kind, kind_source, mesh_source,
                                         rigid_junction_mode, rigid_junction_mask, rigid_junction_kind, rigid_junction_trace_json,
                                         release_i, release_j)
               VALUES (@sid, @tag, @etype, @nids, @stag, @mtag, @thk, @csid, @gjs, @gjv, @gjt, @tml, @psid, @fsid, @dp, @rot,
                       @prid, @kind, @ksrc, @msrc, @rjm, @rjk, @rjv, @rjt, @ri, @rj);
               SELECT last_insert_rowid();
            """;
            cmd.Parameters.AddWithValue("@sid",   m.SchemaId);
            cmd.Parameters.AddWithValue("@tag",   m.ElemTag);
            cmd.Parameters.AddWithValue("@etype", m.ElemType);
            cmd.Parameters.AddWithValue("@nids",  m.NodeIdsJson);
            cmd.Parameters.AddWithValue("@stag",  (object?)m.SectionTag ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@mtag",  (object?)m.MaterialTag ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@thk",   m.ThicknessM.HasValue ? m.ThicknessM.Value : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@csid",  (object?)m.CrossSectionId  ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@gjs",   m.GjStrategy);
            cmd.Parameters.AddWithValue("@gjv",   (object?)m.GjManualValue   ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@gjt",   (object?)m.GjTorsionTaskId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@tml",   (object?)m.TargetMeshLengthM ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@psid",  (object?)m.PlateSectionId   ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@fsid",  (object?)m.ForceSetId       ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@dp",    (object?)m.DesignParamsJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rot",   m.RotationDeg);
            cmd.Parameters.AddWithValue("@prid",  (object?)m.PlanarRegionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@kind",  (object?)m.Kind ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ksrc",  m.KindSource);
            cmd.Parameters.AddWithValue("@msrc",  m.MeshSource);
            cmd.Parameters.AddWithValue("@rjm",   (object?)m.RigidJunctionMode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rjk",   (object?)m.RigidJunctionMask ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rjv",   (object?)m.RigidJunctionKind ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rjt",   (object?)m.RigidJunctionTraceJson ?? DBNull.Value);
            m.Id = (int)(long)cmd.ExecuteScalar()!;
         }
         else
         {
            cmd.CommandText = """
               UPDATE fem_members SET elem_tag=@tag, elem_type=@etype, node_ids_json=@nids, section_tag=@stag,
               material_tag=@mtag, thickness_m=@thk, cross_section_id=@csid, gj_strategy=@gjs, gj_manual_value=@gjv,
               gj_torsion_task_id=@gjt, target_mesh_length_m=@tml, plate_section_id=@psid, force_set_id=@fsid,
               design_params_json=@dp, rotation_deg=@rot, planar_region_id=@prid, kind=@kind, kind_source=@ksrc,
               mesh_source=@msrc, rigid_junction_mode=@rjm, rigid_junction_mask=@rjk, rigid_junction_kind=@rjv,
               rigid_junction_trace_json=@rjt, release_i=@ri, release_j=@rj
               WHERE id=@id
            """;
            cmd.Parameters.AddWithValue("@tag",   m.ElemTag);
            cmd.Parameters.AddWithValue("@etype", m.ElemType);
            cmd.Parameters.AddWithValue("@nids",  m.NodeIdsJson);
            cmd.Parameters.AddWithValue("@stag",  (object?)m.SectionTag ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@mtag",  (object?)m.MaterialTag ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@thk",   m.ThicknessM.HasValue ? m.ThicknessM.Value : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@csid",  (object?)m.CrossSectionId  ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@gjs",   m.GjStrategy);
            cmd.Parameters.AddWithValue("@gjv",   (object?)m.GjManualValue   ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@gjt",   (object?)m.GjTorsionTaskId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@tml",   (object?)m.TargetMeshLengthM ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@psid",  (object?)m.PlateSectionId   ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@fsid",  (object?)m.ForceSetId       ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@dp",    (object?)m.DesignParamsJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rot",   m.RotationDeg);
            cmd.Parameters.AddWithValue("@prid",  (object?)m.PlanarRegionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@kind",  (object?)m.Kind ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ksrc",  m.KindSource);
            cmd.Parameters.AddWithValue("@msrc",  m.MeshSource);
            cmd.Parameters.AddWithValue("@rjm",   (object?)m.RigidJunctionMode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rjk",   (object?)m.RigidJunctionMask ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rjv",   (object?)m.RigidJunctionKind ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rjt",   (object?)m.RigidJunctionTraceJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id",    m.Id);
            cmd.ExecuteNonQuery();
         }
      }

      public void DeleteFemMember(CScore.Fem.FemMember m)
      {
         if (m.Id == 0) return;
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            DELETE FROM fem_line_supports WHERE schema_id = @sid AND member_tag = @tag;
            DELETE FROM fem_members WHERE id = @id;
            """;
         cmd.Parameters.AddWithValue("@id", m.Id);
         cmd.Parameters.AddWithValue("@sid", m.SchemaId);
         cmd.Parameters.AddWithValue("@tag", m.ElemTag);
         cmd.ExecuteNonQuery();
      }

      public int AddPlanarRegion(CScore.Planar.PlanarRegion region, int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            INSERT INTO planar_regions
               (schema_id, tag, wkt, frame_origin_x, frame_origin_y, frame_origin_z,
                frame_local_x_x, frame_local_x_y, frame_local_x_z,
                frame_local_y_x, frame_local_y_y, frame_local_y_z,
                frame_local_z_x, frame_local_z_y, frame_local_z_z,
                 frame_is_recovered, source_contour_id, geometry_fingerprint, boundary_segments_json,
                 rebar_zones_json, rebar_section_grid_step, mesh_max_element_size_m, constraint_objects_json, yield_lines_json)
            VALUES
               (@sid, @tag, @wkt, @fox, @foy, @foz,
                @fxx, @fxy, @fxz, @fyx, @fyy, @fyz, @fzx, @fzy, @fzz,
                 @rec, @scid, @fp, @bsj, @rzj, @rsgs, @mmes, @coj, @ylj);
            SELECT last_insert_rowid();
         """;
         AddPlanarRegionParameters(cmd, region, schemaId);
         region.Id = (int)(long)cmd.ExecuteScalar()!;
         return region.Id;
      }

      public void UpdatePlanarRegion(CScore.Planar.PlanarRegion region, int schemaId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            UPDATE planar_regions SET tag=@tag, wkt=@wkt, frame_origin_x=@fox, frame_origin_y=@foy, frame_origin_z=@foz,
               frame_local_x_x=@fxx, frame_local_x_y=@fxy, frame_local_x_z=@fxz,
               frame_local_y_x=@fyx, frame_local_y_y=@fyy, frame_local_y_z=@fyz,
               frame_local_z_x=@fzx, frame_local_z_y=@fzy, frame_local_z_z=@fzz,
               frame_is_recovered=@rec, source_contour_id=@scid, geometry_fingerprint=@fp, boundary_segments_json=@bsj,
                rebar_zones_json=@rzj, rebar_section_grid_step=@rsgs, mesh_max_element_size_m=@mmes
                , constraint_objects_json=@coj, yield_lines_json=@ylj
            WHERE id=@id
         """;
         AddPlanarRegionParameters(cmd, region, schemaId);
         cmd.Parameters.AddWithValue("@id", region.Id);
         cmd.ExecuteNonQuery();
      }

      static void AddPlanarRegionParameters(SqliteCommand cmd, CScore.Planar.PlanarRegion region, int schemaId)
      {
          region.RecalcFingerprint();
         var holes = region.Holes
            .Select(h => Enumerable.Range(0, h.X.Count).Select(i => (h.X[i], h.Y[i])).ToList())
            .ToList();
         var hull = region.RequireHull();
         string wkt = WktHelper.PolygonToWKT(hull.X, hull.Y, holes.Count > 0 ? holes : null);
         string segmentsJson = JsonSerializer.Serialize(region.BoundarySegments);
          string zonesJson = JsonSerializer.Serialize(region.RebarZones);
          string constraintsJson = JsonSerializer.Serialize(region.ConstraintObjects, _jsonSettings);

         cmd.Parameters.AddWithValue("@sid", schemaId);
         cmd.Parameters.AddWithValue("@tag", region.Tag);
         cmd.Parameters.AddWithValue("@wkt", wkt);
         cmd.Parameters.AddWithValue("@fox", region.Frame.Origin.X);
         cmd.Parameters.AddWithValue("@foy", region.Frame.Origin.Y);
         cmd.Parameters.AddWithValue("@foz", region.Frame.Origin.Z);
         cmd.Parameters.AddWithValue("@fxx", region.Frame.LocalX.X);
         cmd.Parameters.AddWithValue("@fxy", region.Frame.LocalX.Y);
         cmd.Parameters.AddWithValue("@fxz", region.Frame.LocalX.Z);
         cmd.Parameters.AddWithValue("@fyx", region.Frame.LocalY.X);
         cmd.Parameters.AddWithValue("@fyy", region.Frame.LocalY.Y);
         cmd.Parameters.AddWithValue("@fyz", region.Frame.LocalY.Z);
         cmd.Parameters.AddWithValue("@fzx", region.Frame.LocalZ.X);
         cmd.Parameters.AddWithValue("@fzy", region.Frame.LocalZ.Y);
         cmd.Parameters.AddWithValue("@fzz", region.Frame.LocalZ.Z);
         cmd.Parameters.AddWithValue("@rec", region.FrameIsRecovered ? 1 : 0);
         cmd.Parameters.AddWithValue("@scid", (object?)region.SourceContourId ?? DBNull.Value);
         cmd.Parameters.AddWithValue("@fp", region.GeometryFingerprint);
         cmd.Parameters.AddWithValue("@bsj", segmentsJson);
         cmd.Parameters.AddWithValue("@rzj", zonesJson);
         cmd.Parameters.AddWithValue("@rsgs", region.RebarSectionGridStep);
          cmd.Parameters.AddWithValue("@mmes", region.MeshMaxElementSizeM);
          cmd.Parameters.AddWithValue("@coj", constraintsJson);
          cmd.Parameters.AddWithValue("@ylj", JsonSerializer.Serialize(region.YieldLines));
      }

      public List<CScore.Planar.PlanarRegion> GetPlanarRegions(int schemaId)
      {
         var result = new List<CScore.Planar.PlanarRegion>();
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT id, tag, wkt, frame_origin_x, frame_origin_y, frame_origin_z,
                   frame_local_x_x, frame_local_x_y, frame_local_x_z,
                   frame_local_y_x, frame_local_y_y, frame_local_y_z,
                   frame_local_z_x, frame_local_z_y, frame_local_z_z,
                   frame_is_recovered, source_contour_id, geometry_fingerprint, boundary_segments_json,
                    rebar_zones_json, rebar_section_grid_step, mesh_max_element_size_m
                    , constraint_objects_json, yield_lines_json
            FROM planar_regions WHERE schema_id=@sid
         """;
         cmd.Parameters.AddWithValue("@sid", schemaId);
         using var rdr = cmd.ExecuteReader();
         while (rdr.Read())
         {
            WktHelper.ParseWKTPolygon(rdr.GetString(2), out var ox, out var oy, out var holeXs, out var holeYs);

            var region = new CScore.Planar.PlanarRegion
            {
               Id  = rdr.GetInt32(0),
               Tag = rdr.GetString(1),
               Frame = new CScore.Planar.Frame3D(
                  new CScore.Planar.PlanarVector3(rdr.GetDouble(3), rdr.GetDouble(4), rdr.GetDouble(5)),
                  new CScore.Planar.PlanarVector3(rdr.GetDouble(6), rdr.GetDouble(7), rdr.GetDouble(8)),
                  new CScore.Planar.PlanarVector3(rdr.GetDouble(9), rdr.GetDouble(10), rdr.GetDouble(11)),
                  new CScore.Planar.PlanarVector3(rdr.GetDouble(12), rdr.GetDouble(13), rdr.GetDouble(14))),
               FrameIsRecovered = rdr.GetInt32(15) != 0,
               SourceContourId  = rdr.IsDBNull(16) ? null : rdr.GetInt32(16),
               GeometryFingerprint = rdr.GetString(17),
               RebarSectionGridStep = rdr.IsDBNull(20) ? 0.3 : rdr.GetDouble(20),
             MeshMaxElementSizeM = rdr.IsDBNull(21) ? 0.2 : rdr.GetDouble(21),
             };
            region.Contours.Add(new Contour { X = ox, Y = oy, Type = ContourType.Hull, Tag = region.Tag });
            for (int i = 0; i < holeXs.Count; i++)
               region.Contours.Add(new Contour { X = holeXs[i], Y = holeYs[i], Type = ContourType.Hole });

            var segments = JsonSerializer.Deserialize<List<CScore.Planar.BoundarySegment>>(rdr.GetString(18));
            if (segments != null) region.BoundarySegments = segments;
            var zones = JsonSerializer.Deserialize<List<CScore.PlateRebar.RebarZone>>(rdr.GetString(19));
             if (zones != null) region.RebarZones = zones;
             var constraints = JsonSerializer.Deserialize<List<CScore.Planar.PlanarConstraintObject>>(
                rdr.IsDBNull(22) ? "[]" : rdr.GetString(22), _jsonSettings);
             if (constraints != null) region.ConstraintObjects = constraints;
             var lines = JsonSerializer.Deserialize<List<CScore.Planar.YieldLinePolyline>>(
                rdr.IsDBNull(23) ? "[]" : rdr.GetString(23));
             if (lines != null) region.YieldLines = lines;

            result.Add(region);
         }
         return result;
      }

       public void DeletePlanarRegion(int id)
       {
          using var tx = _connection.BeginTransaction();
          try
          {
             using (var mappings = _connection.CreateCommand())
             {
                mappings.CommandText = "DELETE FROM planar_connection_mappings WHERE connection_id IN (SELECT id FROM planar_connections WHERE region_a_id=@id OR region_b_id=@id)";
                mappings.Parameters.AddWithValue("@id", id);
                mappings.ExecuteNonQuery();
             }
             using (var connections = _connection.CreateCommand())
             {
                connections.CommandText = "DELETE FROM planar_connections WHERE region_a_id=@id OR region_b_id=@id";
                connections.Parameters.AddWithValue("@id", id);
                connections.ExecuteNonQuery();
             }
             using (var region = _connection.CreateCommand())
             {
                region.CommandText = "DELETE FROM planar_regions WHERE id=@id";
                region.Parameters.AddWithValue("@id", id);
                region.ExecuteNonQuery();
             }
             tx.Commit();
          }
          catch
          {
             tx.Rollback();
             throw;
          }
       }

       /// <summary>Добавляет source connection и назначает ему SQLite ID.</summary>
       public int AddPlanarConnection(CScore.Planar.PlanarConnection connection)
       {
          ArgumentNullException.ThrowIfNull(connection);
          using var tx = _connection.BeginTransaction();
          try
          {
             using var command = _connection.CreateCommand();
             command.CommandText = """
                INSERT INTO planar_connections
                   (id, region_a_id, region_b_id, tag, locus_a_json, locus_b_json, mesh_mode, matching_tolerance_m, fingerprint)
                VALUES (@id, @regionA, @regionB, @tag, @locusA, @locusB, @mode, @tolerance, @fingerprint);
                SELECT last_insert_rowid();
             """;
             command.Parameters.AddWithValue("@id", connection.Id > 0 ? connection.Id : (object)DBNull.Value);
             command.Parameters.AddWithValue("@regionA", connection.SideA.RegionId);
             command.Parameters.AddWithValue("@regionB", connection.SideB.RegionId);
             command.Parameters.AddWithValue("@tag", connection.Tag);
             command.Parameters.AddWithValue("@locusA", JsonSerializer.Serialize(connection.SideA, _jsonSettings));
             command.Parameters.AddWithValue("@locusB", JsonSerializer.Serialize(connection.SideB, _jsonSettings));
             command.Parameters.AddWithValue("@mode", (int)connection.MeshMode);
             command.Parameters.AddWithValue("@tolerance", connection.MatchingToleranceM);
             command.Parameters.AddWithValue("@fingerprint", "");
             connection.Id = (int)(long)command.ExecuteScalar()!;
             connection.Fingerprint = CScore.Planar.PlanarConnectionFingerprint.Compute(connection);
             using var fingerprint = _connection.CreateCommand();
             fingerprint.CommandText = "UPDATE planar_connections SET fingerprint=@fingerprint WHERE id=@id";
             fingerprint.Parameters.AddWithValue("@fingerprint", connection.Fingerprint);
             fingerprint.Parameters.AddWithValue("@id", connection.Id);
             fingerprint.ExecuteNonQuery();
             tx.Commit();
             return connection.Id;
          }
          catch
          {
             tx.Rollback();
             throw;
          }
       }

       /// <summary>Обновляет source contract уже сохранённой связи.</summary>
       public void UpdatePlanarConnection(CScore.Planar.PlanarConnection connection)
       {
          ArgumentNullException.ThrowIfNull(connection);
          if (connection.Id <= 0) throw new ArgumentException("Connection должен иметь положительный ID.", nameof(connection));
          connection.Fingerprint = CScore.Planar.PlanarConnectionFingerprint.Compute(connection);
          using var command = _connection.CreateCommand();
          command.CommandText = """
             UPDATE planar_connections SET region_a_id=@regionA, region_b_id=@regionB, tag=@tag,
                locus_a_json=@locusA, locus_b_json=@locusB, mesh_mode=@mode,
                matching_tolerance_m=@tolerance, fingerprint=@fingerprint
             WHERE id=@id
          """;
          command.Parameters.AddWithValue("@id", connection.Id);
          command.Parameters.AddWithValue("@regionA", connection.SideA.RegionId);
          command.Parameters.AddWithValue("@regionB", connection.SideB.RegionId);
          command.Parameters.AddWithValue("@tag", connection.Tag);
          command.Parameters.AddWithValue("@locusA", JsonSerializer.Serialize(connection.SideA, _jsonSettings));
          command.Parameters.AddWithValue("@locusB", JsonSerializer.Serialize(connection.SideB, _jsonSettings));
          command.Parameters.AddWithValue("@mode", (int)connection.MeshMode);
          command.Parameters.AddWithValue("@tolerance", connection.MatchingToleranceM);
          command.Parameters.AddWithValue("@fingerprint", connection.Fingerprint);
          command.ExecuteNonQuery();
       }

       /// <summary>Возвращает связи, относящиеся к FEM schema через их регионы.</summary>
       public List<CScore.Planar.PlanarConnection> GetPlanarConnections(int schemaId)
       {
          var result = new List<CScore.Planar.PlanarConnection>();
          using var command = _connection.CreateCommand();
          command.CommandText = """
             SELECT c.id, c.tag, c.region_a_id, c.region_b_id, c.locus_a_json, c.locus_b_json,
                    c.mesh_mode, c.matching_tolerance_m, c.fingerprint
             FROM planar_connections c
             JOIN planar_regions a ON a.id=c.region_a_id
             JOIN planar_regions b ON b.id=c.region_b_id
             WHERE a.schema_id=@schema AND b.schema_id=@schema
             ORDER BY c.id
          """;
          command.Parameters.AddWithValue("@schema", schemaId);
          using var reader = command.ExecuteReader();
          while (reader.Read())
          {
             result.Add(new CScore.Planar.PlanarConnection
             {
                Id = reader.GetInt32(0),
                Tag = reader.GetString(1),
                SideA = JsonSerializer.Deserialize<CScore.Planar.ConnectionLocus>(reader.GetString(4), _jsonSettings) ?? new( reader.GetInt32(2), []),
                SideB = JsonSerializer.Deserialize<CScore.Planar.ConnectionLocus>(reader.GetString(5), _jsonSettings) ?? new( reader.GetInt32(3), []),
                MeshMode = (CScore.Planar.PlanarConnectionMeshMode)reader.GetInt32(6),
                MatchingToleranceM = reader.GetDouble(7),
                Fingerprint = reader.GetString(8)
             });
          }
          return result;
       }

       /// <summary>Удаляет connection и его производные mappings.</summary>
       public void DeletePlanarConnection(int id)
       {
          using var tx = _connection.BeginTransaction();
          try
          {
             using (var mappings = _connection.CreateCommand())
             {
                mappings.CommandText = "DELETE FROM planar_connection_mappings WHERE connection_id=@id";
                mappings.Parameters.AddWithValue("@id", id);
                mappings.ExecuteNonQuery();
             }
             using (var connection = _connection.CreateCommand())
             {
                connection.CommandText = "DELETE FROM planar_connections WHERE id=@id";
                connection.Parameters.AddWithValue("@id", id);
                connection.ExecuteNonQuery();
             }
             tx.Commit();
          }
          catch
          {
             tx.Rollback();
             throw;
          }
       }

       /// <summary>Сохраняет mapping connection и его provenance атомарно.</summary>
       public void SavePlanarConnectionMeshMapping(CScore.Planar.PlanarConnectionMeshMapping mapping)
       {
          ArgumentNullException.ThrowIfNull(mapping);
          using var command = _connection.CreateCommand();
          command.CommandText = """
             INSERT INTO planar_connection_mappings
                (connection_id, snapshot_a_id, snapshot_b_id, connection_fingerprint,
                 snapshot_a_fingerprint, snapshot_b_fingerprint, mesh_mode, mapping_json,
                 diagnostics_json, is_calculable)
             VALUES (@connection, @snapshotA, @snapshotB, @connectionFingerprint,
                     @snapshotAFingerprint, @snapshotBFingerprint, @mode, @mapping,
                     @diagnostics, @calculable)
             ON CONFLICT(connection_id, snapshot_a_id, snapshot_b_id) DO UPDATE SET
                 connection_fingerprint=excluded.connection_fingerprint,
                 snapshot_a_fingerprint=excluded.snapshot_a_fingerprint,
                 snapshot_b_fingerprint=excluded.snapshot_b_fingerprint,
                 mesh_mode=excluded.mesh_mode,
                 mapping_json=excluded.mapping_json,
                 diagnostics_json=excluded.diagnostics_json,
                 is_calculable=excluded.is_calculable
          """;
          command.Parameters.AddWithValue("@connection", mapping.ConnectionId);
          command.Parameters.AddWithValue("@snapshotA", mapping.SideASnapshotId);
          command.Parameters.AddWithValue("@snapshotB", mapping.SideBSnapshotId);
          command.Parameters.AddWithValue("@connectionFingerprint", mapping.ConnectionFingerprint);
          command.Parameters.AddWithValue("@snapshotAFingerprint", mapping.SideAFingerprint);
          command.Parameters.AddWithValue("@snapshotBFingerprint", mapping.SideBFingerprint);
          command.Parameters.AddWithValue("@mode", (int)mapping.MeshMode);
          command.Parameters.AddWithValue("@mapping", JsonSerializer.Serialize(mapping, _jsonSettings));
          command.Parameters.AddWithValue("@diagnostics", JsonSerializer.Serialize(mapping.Diagnostics, _jsonSettings));
          command.Parameters.AddWithValue("@calculable", mapping.IsCalculable ? 1 : 0);
          command.ExecuteNonQuery();
       }

       /// <summary>Возвращает все mappings конкретной связи, включая старые snapshots.</summary>
       public List<CScore.Planar.PlanarConnectionMeshMapping> GetPlanarConnectionMeshMappings(int connectionId)
       {
          var result = new List<CScore.Planar.PlanarConnectionMeshMapping>();
          using var command = _connection.CreateCommand();
          command.CommandText = "SELECT mapping_json FROM planar_connection_mappings WHERE connection_id=@connection ORDER BY id";
          command.Parameters.AddWithValue("@connection", connectionId);
          using var reader = command.ExecuteReader();
          while (reader.Read())
          {
             var mapping = JsonSerializer.Deserialize<CScore.Planar.PlanarConnectionMeshMapping>(reader.GetString(0), _jsonSettings);
             if (mapping is not null) result.Add(mapping);
          }
          return result;
       }

       public GmshSettings LoadGmshSettings()
       {
          using var cmd = _connection.CreateCommand();
          cmd.CommandText = "SELECT value_json FROM settings WHERE key='gmsh'";
          var json = cmd.ExecuteScalar() as string;
          if (json is null)
          {
             var settings = new GmshSettings();
             SaveGmshSettings(settings);
             return settings;
          }
          var loaded = JsonSerializer.Deserialize<GmshSettings>(json) ?? new GmshSettings();
          // Допуск шва вне диапазона (ручная правка базы) — к ближайшей границе: вывод ограничений его не примет.
          loaded.SeamToleranceM = double.IsFinite(loaded.SeamToleranceM)
             ? Math.Clamp(loaded.SeamToleranceM, CScore.Fem.FemPlanarMeshPlan.MinSeamToleranceM, CScore.Fem.FemPlanarMeshPlan.MaxSeamToleranceM)
             : CScore.Fem.FemPlanarMeshPlan.SeamToleranceM;
          return loaded;
       }

       public void SaveGmshSettings(GmshSettings settings)
       {
          using var cmd = _connection.CreateCommand();
          cmd.CommandText = "INSERT OR REPLACE INTO settings (key, value_json) VALUES ('gmsh', $json)";
          cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(settings));
          cmd.ExecuteNonQuery();
       }

       /// <summary>Сохраняет новый производный снимок сетки, не заменяя импортированную FEM-сетку.</summary>
       public void SavePlanarMeshSnapshot(CScore.Planar.PlanarMeshSnapshot snapshot)
       {
          using var tx = _connection.BeginTransaction();
          try
          {
             using var header = _connection.CreateCommand();
             header.CommandText = """
                INSERT INTO planar_mesh_snapshots
                    (planar_region_id, input_fingerprint, is_calculable, settings_json, provenance_json, diagnostics_json,
                     mesh_format_version, entity_provenance_json)
                 VALUES (@region, @fingerprint, @calculable, @settings, @provenance, @diagnostics,
                         @format, @entities);
                SELECT last_insert_rowid();
             """;
             header.Parameters.AddWithValue("@region", snapshot.RegionId);
             header.Parameters.AddWithValue("@fingerprint", snapshot.InputFingerprint);
             header.Parameters.AddWithValue("@calculable", snapshot.IsCalculable ? 1 : 0);
             header.Parameters.AddWithValue("@settings", JsonSerializer.Serialize(snapshot.Settings, _jsonSettings));
              header.Parameters.AddWithValue("@provenance", JsonSerializer.Serialize(snapshot.Provenance, _jsonSettings));
              header.Parameters.AddWithValue("@diagnostics", JsonSerializer.Serialize(snapshot.Diagnostics, _jsonSettings));
              header.Parameters.AddWithValue("@format", snapshot.MeshFormatVersion);
              header.Parameters.AddWithValue("@entities", JsonSerializer.Serialize(snapshot.EntityProvenance, _jsonSettings));
             snapshot.Id = (int)(long)header.ExecuteScalar()!;

             using var node = _connection.CreateCommand();
             node.CommandText = "INSERT INTO planar_mesh_nodes(snapshot_id,node_index,u,v,x,y,z) VALUES(@id,@index,@u,@v,@x,@y,@z)";
             foreach (var item in snapshot.Nodes)
             {
                node.Parameters.Clear();
                node.Parameters.AddWithValue("@id", snapshot.Id); node.Parameters.AddWithValue("@index", item.Index);
                node.Parameters.AddWithValue("@u", item.U); node.Parameters.AddWithValue("@v", item.V);
                node.Parameters.AddWithValue("@x", item.X); node.Parameters.AddWithValue("@y", item.Y); node.Parameters.AddWithValue("@z", item.Z);
                node.ExecuteNonQuery();
             }
             using var element = _connection.CreateCommand();
             element.CommandText = "INSERT INTO planar_mesh_elements(snapshot_id,element_index,kind,node_indices_json) VALUES(@id,@index,@kind,@nodes)";
              foreach (var item in snapshot.Elements)
             {
                element.Parameters.Clear();
                element.Parameters.AddWithValue("@id", snapshot.Id); element.Parameters.AddWithValue("@index", item.Index);
                element.Parameters.AddWithValue("@kind", (int)item.Kind); element.Parameters.AddWithValue("@nodes", JsonSerializer.Serialize(item.NodeIndices, _jsonSettings));
                 element.ExecuteNonQuery();
              }
              using var mapping = _connection.CreateCommand();
              mapping.CommandText = "INSERT INTO planar_mesh_boundary_mappings(snapshot_id,loop,hole_index,start_vertex,end_vertex,node_indices_json) VALUES(@id,@loop,@hole,@start,@end,@nodes)";
               foreach (var item in snapshot.BoundaryMappings)
              {
                 mapping.Parameters.Clear();
                 mapping.Parameters.AddWithValue("@id", snapshot.Id);
                 mapping.Parameters.AddWithValue("@loop", (int)item.Key.Loop);
                 mapping.Parameters.AddWithValue("@hole", item.Key.HoleIndex);
                 mapping.Parameters.AddWithValue("@start", item.Key.StartVertex);
                 mapping.Parameters.AddWithValue("@end", item.Key.EndVertex);
                 mapping.Parameters.AddWithValue("@nodes", JsonSerializer.Serialize(item.NodeIndices, _jsonSettings));
                  mapping.ExecuteNonQuery();
               }
               using var constraintMapping = _connection.CreateCommand();
               constraintMapping.CommandText = """
                  INSERT INTO planar_mesh_constraint_mappings
                     (snapshot_id, constraint_id, point_node_indices_json, ordered_curve_edges_json,
                      curve_element_indices_json, region_node_indices_json, region_element_indices_json,
                       entity_provenance_json, diagnostics_json, source_references_json, structural_relations_json)
                   VALUES (@id, @constraint, @point, @edges, @curveElements, @regionNodes, @regionElements, @entities, @diagnostics, @sources, @relations)
               """;
               foreach (var item in snapshot.ConstraintMappings)
               {
                  constraintMapping.Parameters.Clear();
                  constraintMapping.Parameters.AddWithValue("@id", snapshot.Id);
                  constraintMapping.Parameters.AddWithValue("@constraint", item.ConstraintObjectId);
                  constraintMapping.Parameters.AddWithValue("@point", JsonSerializer.Serialize(item.PointNodeIndices, _jsonSettings));
                  constraintMapping.Parameters.AddWithValue("@edges", JsonSerializer.Serialize(item.OrderedCurveEdges, _jsonSettings));
                  constraintMapping.Parameters.AddWithValue("@curveElements", JsonSerializer.Serialize(item.CurveElementIndices, _jsonSettings));
                  constraintMapping.Parameters.AddWithValue("@regionNodes", JsonSerializer.Serialize(item.RegionNodeIndices, _jsonSettings));
                  constraintMapping.Parameters.AddWithValue("@regionElements", JsonSerializer.Serialize(item.RegionElementIndices, _jsonSettings));
                   constraintMapping.Parameters.AddWithValue("@entities", JsonSerializer.Serialize(item.EntityProvenance, _jsonSettings));
                   constraintMapping.Parameters.AddWithValue("@diagnostics", JsonSerializer.Serialize(item.Diagnostics, _jsonSettings));
                   constraintMapping.Parameters.AddWithValue("@sources", JsonSerializer.Serialize(item.SourceReferences, _jsonSettings));
                   constraintMapping.Parameters.AddWithValue("@relations", JsonSerializer.Serialize(item.StructuralRelations, _jsonSettings));
                  constraintMapping.ExecuteNonQuery();
               }
               PrunePlanarMeshSnapshots(snapshot.RegionId);
               tx.Commit();
          }
          catch { tx.Rollback(); throw; }
       }

       /// <summary>
       /// Удаляет прежние снимки сетки области (<paramref name="regionId"/>; null — всех областей): остаются последний,
       /// последний расчётный (на него откатывается 3D-вид, если последний сбойный) и снимки сопряжений областей. Каждая
       /// пересборка добавляет снимок, и без чистки БД росла на сотни МБ (решение пользователя 30.10). Дочерние строки —
       /// явно: ON DELETE CASCADE при PRAGMA foreign_keys=OFF не выполняется. Файл не сжимается — это <see cref="Vacuum"/>.
       /// </summary>
       void PrunePlanarMeshSnapshots(int? regionId)
       {
          using var command = _connection.CreateCommand();
          command.CommandText = """
             CREATE TEMP TABLE IF NOT EXISTS stale_planar_snapshots (id INTEGER PRIMARY KEY);
             DELETE FROM stale_planar_snapshots;
             INSERT INTO stale_planar_snapshots (id)
                SELECT s.id FROM planar_mesh_snapshots s
                WHERE (@region IS NULL OR s.planar_region_id = @region)
                  AND s.id <> (SELECT MAX(t.id) FROM planar_mesh_snapshots t WHERE t.planar_region_id = s.planar_region_id)
                  AND s.id <> IFNULL((SELECT MAX(t.id) FROM planar_mesh_snapshots t
                                      WHERE t.planar_region_id = s.planar_region_id AND t.is_calculable = 1), -1)
                  AND s.id NOT IN (SELECT snapshot_a_id FROM planar_connection_mappings
                                   UNION SELECT snapshot_b_id FROM planar_connection_mappings);
             DELETE FROM planar_mesh_nodes WHERE snapshot_id IN (SELECT id FROM stale_planar_snapshots);
             DELETE FROM planar_mesh_elements WHERE snapshot_id IN (SELECT id FROM stale_planar_snapshots);
             DELETE FROM planar_mesh_boundary_mappings WHERE snapshot_id IN (SELECT id FROM stale_planar_snapshots);
             DELETE FROM planar_mesh_constraint_mappings WHERE snapshot_id IN (SELECT id FROM stale_planar_snapshots);
             DELETE FROM planar_mesh_snapshots WHERE id IN (SELECT id FROM stale_planar_snapshots);
             DELETE FROM stale_planar_snapshots;
          """;
          command.Parameters.AddWithValue("@region", (object?)regionId ?? DBNull.Value);
          command.ExecuteNonQuery();
       }

       /// <summary>Возвращает все сохранённые снимки сетки региона без смешения с fem_mesh_*.</summary>
       public List<CScore.Planar.PlanarMeshSnapshot> GetPlanarMeshSnapshots(int regionId) =>
          ReadPlanarMeshSnapshots("planar_region_id=@key ORDER BY id", regionId);

       /// <summary>Снимок сетки по его Id (null — нет такого).</summary>
       public CScore.Planar.PlanarMeshSnapshot? GetPlanarMeshSnapshot(int snapshotId) =>
          ReadPlanarMeshSnapshots("id=@key", snapshotId).SingleOrDefault();

       /// <summary>Заголовок последнего снимка сетки региона без узлов, КЭ и сопоставлений — для проверки устаревания по
       /// отпечатку (null — снимков нет). Снимки не удаляются при пересборке: читать их все ради последнего отпечатка
       /// дорого (фрагмент «Музея» — 25 с на 88 областей).</summary>
       public (int Id, string InputFingerprint, bool IsCalculable)? GetLatestPlanarMeshSnapshotHeader(int regionId)
       {
          using var command = _connection.CreateCommand();
          command.CommandText = "SELECT id,input_fingerprint,is_calculable FROM planar_mesh_snapshots WHERE planar_region_id=@region ORDER BY id DESC LIMIT 1";
          command.Parameters.AddWithValue("@region", regionId);
          using var reader = command.ExecuteReader();
          return reader.Read() ? (reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2) != 0) : null;
       }

       /// <summary>Последний снимок сетки региона (null — снимков нет).</summary>
       public CScore.Planar.PlanarMeshSnapshot? GetLatestPlanarMeshSnapshot(int regionId) =>
          GetLatestPlanarMeshSnapshotHeader(regionId) is { } header ? GetPlanarMeshSnapshot(header.Id) : null;

       List<CScore.Planar.PlanarMeshSnapshot> ReadPlanarMeshSnapshots(string where, int key)
       {
          var result = new List<CScore.Planar.PlanarMeshSnapshot>();
          using var header = _connection.CreateCommand();
           header.CommandText = "SELECT id,input_fingerprint,is_calculable,settings_json,provenance_json,diagnostics_json,mesh_format_version,entity_provenance_json,planar_region_id FROM planar_mesh_snapshots WHERE " + where;
          header.Parameters.AddWithValue("@key", key);
          using var reader = header.ExecuteReader();
          while (reader.Read())
          {
             var id = reader.GetInt32(0);
             var regionId = reader.GetInt32(8);
             var nodes = new List<CScore.Planar.PlanarMeshNode>();
             using (var command = _connection.CreateCommand())
             {
                command.CommandText = "SELECT node_index,u,v,x,y,z FROM planar_mesh_nodes WHERE snapshot_id=@id ORDER BY node_index";
                command.Parameters.AddWithValue("@id", id);
                using var rows = command.ExecuteReader();
                while (rows.Read()) nodes.Add(new(rows.GetInt32(0), rows.GetDouble(1), rows.GetDouble(2), rows.GetDouble(3), rows.GetDouble(4), rows.GetDouble(5)));
             }
              var elements = new List<CScore.Planar.PlanarMeshElement>();
             using (var command = _connection.CreateCommand())
             {
                command.CommandText = "SELECT element_index,kind,node_indices_json FROM planar_mesh_elements WHERE snapshot_id=@id ORDER BY element_index";
                command.Parameters.AddWithValue("@id", id);
                using var rows = command.ExecuteReader();
                 while (rows.Read()) elements.Add(new(rows.GetInt32(0), (CScore.Planar.PlanarMeshElementKind)rows.GetInt32(1), JsonSerializer.Deserialize<int[]>(rows.GetString(2)) ?? []));
              }
               var mappings = new List<CScore.Planar.PlanarMeshBoundaryMapping>();
              using (var command = _connection.CreateCommand())
              {
                 command.CommandText = "SELECT loop,hole_index,start_vertex,end_vertex,node_indices_json FROM planar_mesh_boundary_mappings WHERE snapshot_id=@id ORDER BY loop,hole_index,start_vertex";
                 command.Parameters.AddWithValue("@id", id);
                 using var rows = command.ExecuteReader();
                 while (rows.Read())
                 {
                    mappings.Add(new()
                    {
                       Key = new((CScore.Planar.BoundaryLoop)rows.GetInt32(0), rows.GetInt32(1), rows.GetInt32(2), rows.GetInt32(3)),
                       NodeIndices = JsonSerializer.Deserialize<int[]>(rows.GetString(4)) ?? []
                    });
                 }
               }
               var constraintMappings = new List<CScore.Planar.PlanarConstraintMeshMapping>();
               using (var command = _connection.CreateCommand())
               {
                  command.CommandText = """
                     SELECT constraint_id, point_node_indices_json, ordered_curve_edges_json,
                             curve_element_indices_json, region_node_indices_json, region_element_indices_json,
                             entity_provenance_json, diagnostics_json, source_references_json, structural_relations_json
                     FROM planar_mesh_constraint_mappings
                     WHERE snapshot_id=@id ORDER BY constraint_id
                  """;
                  command.Parameters.AddWithValue("@id", id);
                  using var rows = command.ExecuteReader();
                  while (rows.Read())
                  {
                     constraintMappings.Add(new()
                     {
                        ConstraintObjectId = rows.GetString(0),
                        PointNodeIndices = JsonSerializer.Deserialize<int[]>(rows.GetString(1), _jsonSettings) ?? [],
                        OrderedCurveEdges = JsonSerializer.Deserialize<CScore.Planar.PlanarMeshEdge[]>(rows.GetString(2), _jsonSettings) ?? [],
                        CurveElementIndices = JsonSerializer.Deserialize<int[]>(rows.GetString(3), _jsonSettings) ?? [],
                        RegionNodeIndices = JsonSerializer.Deserialize<int[]>(rows.GetString(4), _jsonSettings) ?? [],
                         RegionElementIndices = JsonSerializer.Deserialize<int[]>(rows.GetString(5), _jsonSettings) ?? [],
                         EntityProvenance = JsonSerializer.Deserialize<CScore.Planar.PlanarMeshEntityProvenance[]>(rows.GetString(6), _jsonSettings) ?? [],
                         Diagnostics = JsonSerializer.Deserialize<List<CScore.Fem.FemValidationDiagnostic>>(rows.GetString(7), _jsonSettings) ?? [],
                         SourceReferences = JsonSerializer.Deserialize<CScore.Planar.PlanarSourceReference[]>(rows.IsDBNull(8) ? "[]" : rows.GetString(8), _jsonSettings) ?? [],
                         StructuralRelations = JsonSerializer.Deserialize<CScore.Planar.PlanarStructuralRelation[]>(rows.IsDBNull(9) ? "[]" : rows.GetString(9), _jsonSettings) ?? []
                     });
                  }
               }
               result.Add(new CScore.Planar.PlanarMeshSnapshot
             {
                Id = id, RegionId = regionId, InputFingerprint = reader.GetString(1), IsCalculable = reader.GetInt32(2) != 0,
                Settings = JsonSerializer.Deserialize<CScore.Planar.PlanarMeshSettings>(reader.GetString(3), _jsonSettings),
                Provenance = JsonSerializer.Deserialize<CScore.Planar.PlanarMeshProvenance>(reader.GetString(4), _jsonSettings),
                 Diagnostics = JsonSerializer.Deserialize<List<CScore.Fem.FemValidationDiagnostic>>(reader.GetString(5), _jsonSettings) ?? [],
                 MeshFormatVersion = reader.IsDBNull(6) ? "msh22" : reader.GetString(6),
                 EntityProvenance = JsonSerializer.Deserialize<List<CScore.Planar.PlanarMeshEntityProvenance>>(reader.IsDBNull(7) ? "[]" : reader.GetString(7), _jsonSettings) ?? [],
                 Nodes = nodes, Elements = elements, BoundaryMappings = mappings, ConstraintMappings = constraintMappings
             });
          }
          return result;
       }

      /// <summary>
      /// Записывает проверку: новую — INSERT, существующую — полный UPDATE, в том числе схема и цель (группа или
      /// конструктивный элемент). <paramref name="resetResult"/> — вход проверки изменился: её результаты удаляются (как
      /// при удалении проверки). Проверка переносится в коллекции групп; <paramref name="refreshTree"/> — правка цели,
      /// имени или вида: проверка перевставляется в <see cref="FemChecks"/>, узлы дерева перестраиваются (запись
      /// результата расчёта дерево не трогает).
      /// </summary>
      public void SaveFemCheck(CScore.Fem.FemCheck check, bool resetResult = false, bool refreshTree = false)
      {
         bool inserted = check.Id == 0;
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            if (check.Id == 0)
            {
               cmd.CommandText = """
                  INSERT INTO fem_checks (schema_id, member_id, norm_code, params_json, result_id,
                                          tag, force_set_ids_json, calc_type_override, element_id)
                  VALUES (@sid, @mid, @nc, @pj, @rid, @tag, @fsids, @cto, @eid);
                  SELECT last_insert_rowid();
               """;
               cmd.Parameters.AddWithValue("@sid",  check.SchemaId);
               cmd.Parameters.AddWithValue("@mid",  check.MemberId);
               cmd.Parameters.AddWithValue("@nc",   check.NormCode);
               cmd.Parameters.AddWithValue("@pj",   (object?)check.ParamsJson ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@rid",  (object?)check.ResultId   ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@tag",  check.Tag);
               cmd.Parameters.AddWithValue("@fsids", check.ForceSetIdsJson);
               cmd.Parameters.AddWithValue("@cto",  (object?)check.CalcTypeOverride ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@eid",  (object?)check.ElementId ?? DBNull.Value);
               check.Id = (int)(long)cmd.ExecuteScalar()!;
               FemChecks.Add(check);
            }
            else
            {
               if (resetResult)
               {
                  using var del = _connection.CreateCommand();
                  del.CommandText = "DELETE FROM calc_results WHERE fem_check_id=@id OR id=@rid";
                  del.Parameters.AddWithValue("@id", check.Id);
                  del.Parameters.AddWithValue("@rid", (object?)check.ResultId ?? DBNull.Value);
                  del.ExecuteNonQuery();
                  check.ResultId = null;
               }
               cmd.CommandText = """
                  UPDATE fem_checks SET schema_id=@sid, member_id=@mid, element_id=@eid, norm_code=@nc, params_json=@pj,
                  result_id=@rid, tag=@tag, force_set_ids_json=@fsids, calc_type_override=@cto WHERE id=@id
               """;
               cmd.Parameters.AddWithValue("@sid",  check.SchemaId);
               cmd.Parameters.AddWithValue("@mid",  check.MemberId);
               cmd.Parameters.AddWithValue("@eid",  (object?)check.ElementId ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@nc",   check.NormCode);
               cmd.Parameters.AddWithValue("@pj",   (object?)check.ParamsJson ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@rid",  (object?)check.ResultId   ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@tag",  check.Tag);
               cmd.Parameters.AddWithValue("@fsids", check.ForceSetIdsJson);
               cmd.Parameters.AddWithValue("@cto",  (object?)check.CalcTypeOverride ?? DBNull.Value);
               cmd.Parameters.AddWithValue("@id",   check.Id);
               cmd.ExecuteNonQuery();
            }
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         RouteFemCheckToGroup(check, refreshTree);
         if (!inserted && refreshTree && FemChecks.IndexOf(check) is int at and >= 0)
         {
            // Без INotifyPropertyChanged у FemCheck: перевставка перестраивает узлы дерева (цель, имя, вид).
            FemChecks.RemoveAt(at);
            FemChecks.Insert(at, check);
         }
      }

      /// <summary>
      /// Проверка группы — в коллекции <see cref="CScore.Fem.FemMemberGroup.Checks"/> своей группы и только в ней (узел
      /// группы в дереве); <paramref name="refresh"/> — перевставить на то же место (подпись после переименования).
      /// </summary>
      void RouteFemCheckToGroup(CScore.Fem.FemCheck check, bool refresh = false)
      {
         foreach (var s in FemSchemas)
            foreach (var g in s.MemberGroups)
            {
               bool own = !check.TargetsElement && s.Id == check.SchemaId && g.Id == check.MemberId;
               int at = g.Checks.IndexOf(check);
               if (own && at < 0) g.Checks.Add(check);
               else if (own && refresh)
               {
                  g.Checks.RemoveAt(at);
                  g.Checks.Insert(at, check);
               }
               else if (!own && at >= 0) g.Checks.RemoveAt(at);
            }
      }

      /// <summary>Удаляет проверку и все её calc_results (см. DeleteFemAnalysis — тот же паттерн).
      /// calc_results.fem_check_id — обратная ссылка, может указывать на несколько исторических
      /// результатов одной проверки, не только на текущий check.ResultId.</summary>
      public void DeleteFemCheck(CScore.Fem.FemCheck check)
      {
         if (check.Id == 0) return;
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM calc_results WHERE fem_check_id=@id OR id=@rid;
               DELETE FROM fem_checks   WHERE id=@id;
            """;
            cmd.Parameters.AddWithValue("@id", check.Id);
            cmd.Parameters.AddWithValue("@rid", (object?)check.ResultId ?? DBNull.Value);
            cmd.ExecuteNonQuery();
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         FemChecks.Remove(check);
         foreach (var s in FemSchemas)
            foreach (var g in s.MemberGroups)
               g.Checks.Remove(check);
      }

      /// <summary>Удаляет все проверки схемы(схем) вместе с их calc_results.</summary>
      public void DeleteAllFemChecks()
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
               DELETE FROM calc_results WHERE fem_check_id IN (SELECT id FROM fem_checks)
                                            OR id IN (SELECT result_id FROM fem_checks WHERE result_id IS NOT NULL);
               DELETE FROM fem_checks;
            """;
            cmd.ExecuteNonQuery();
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         foreach (var s in FemSchemas)
            foreach (var m in s.MemberGroups)
               m.Checks.Clear();
         FemChecks.Clear();
      }

      /// <summary>Заголовок последнего результата проверки по КЭ (id, статус, дата) без данных — для списков.</summary>
      public CalcResult? GetCalcResultHeaderByFemCheck(int femCheckId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, task_id, task_kind, task_tag, created, status FROM calc_results WHERE fem_check_id = @fid ORDER BY id DESC LIMIT 1";
         cmd.Parameters.AddWithValue("@fid", femCheckId);
         using var r = cmd.ExecuteReader();
         if (!r.Read()) return null;
         return new CalcResult
         {
            Id       = r.GetInt32(0),
            TaskId   = r.GetInt32(1),
            TaskKind = r.GetString(2),
            TaskTag  = r.GetString(3),
            Created  = r.GetString(4),
            Status   = r.GetString(5)
         };
      }

      /// <summary>Загружает последний CalcResult для указанного FemCheck по fem_check_id.</summary>
      public CalcResult? GetCalcResultByFemCheck(int femCheckId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT id, task_id, task_kind, task_tag, created, status, data_json FROM calc_results WHERE fem_check_id = @fid ORDER BY id DESC LIMIT 1";
         cmd.Parameters.AddWithValue("@fid", femCheckId);
         using var r = cmd.ExecuteReader();
         if (!r.Read()) return null;
         return new CalcResult
         {
            Id       = r.GetInt32(0),
            TaskId   = r.GetInt32(1),
            TaskKind = r.GetString(2),
            TaskTag  = r.GetString(3),
            Created  = r.GetString(4),
            Status   = r.GetString(5),
            DataJson = r.GetString(6)
         };
      }

      /// <summary>
      /// Сохраняет CalcResult, связанный с FemCheck (task_id = 0, sentinel), вместе с его строками
      /// (<see cref="CalcResult.FemCheckRows"/> — отдельной таблицей). Прежние результаты этой проверки
      /// удаляются: показывается всегда последний, а копии на больших РСУ занимают сотни мегабайт.
      /// В <see cref="CalcResults"/> результат не попадает — его читают по требованию.
      /// </summary>
      public void SaveCalcResultRaw(CalcResult r, int femCheckId)
      {
         using var tx = _connection.BeginTransaction();
         try
         {
            using (var del = _connection.CreateCommand())
            {
               del.CommandText = """
                  DELETE FROM calc_results WHERE fem_check_id = @fid
                     OR id = (SELECT result_id FROM fem_checks WHERE id = @fid);
               """;
               del.Parameters.AddWithValue("@fid", femCheckId);
               del.ExecuteNonQuery();
            }
            using (var cmd = _connection.CreateCommand())
            {
               cmd.CommandText = """
                  INSERT INTO calc_results (task_id, task_kind, task_tag, created, status, data_json, fem_check_id)
                  VALUES (0, @kind, @tag, @created, @status, @data, @fid);
                  SELECT last_insert_rowid();
               """;
               cmd.Parameters.AddWithValue("@kind",    r.TaskKind);
               cmd.Parameters.AddWithValue("@tag",     r.TaskTag);
               cmd.Parameters.AddWithValue("@created", r.Created);
               cmd.Parameters.AddWithValue("@status",  r.Status);
               cmd.Parameters.AddWithValue("@data",    r.DataJson);
               cmd.Parameters.AddWithValue("@fid",     femCheckId);
               r.Id = (int)(long)cmd.ExecuteScalar()!;
            }
            if (r.FemCheckRows is { Count: > 0 } rows)
               InsertFemCheckRows(r.Id, rows);
            tx.Commit();
         }
         catch { tx.Rollback(); throw; }
         r.FemCheckRows = null;
      }

      /// <summary>Миграция v50: таблицы для хранения агрегатов фрагментов стен и их результатов.</summary>
      void MigrateV50()
      {
         MigExec("""
            CREATE TABLE IF NOT EXISTS planar_wall_fragments (
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                fragment_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS planar_wall_fragment_results (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                fragment_id INTEGER NOT NULL,
                snapshot_fingerprint TEXT NOT NULL,
                result_json TEXT NOT NULL,
                audit_report_json TEXT NOT NULL,
                computed_at TEXT NOT NULL,
                FOREIGN KEY(fragment_id) REFERENCES planar_wall_fragments(id) ON DELETE CASCADE
            );
         """);
      }

      public void SaveVerticalPlanarFragment(VerticalPlanarFragment fragment)
      {
         if (fragment == null) return;
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            INSERT OR REPLACE INTO planar_wall_fragments (id, name, fragment_json, created_at)
            VALUES (@id, @name, @json, @created);
         """;
         cmd.Parameters.AddWithValue("@id", fragment.FragmentId);
         cmd.Parameters.AddWithValue("@name", fragment.Name);
         cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(fragment, _jsonSettings));
         cmd.Parameters.AddWithValue("@created", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
         cmd.ExecuteNonQuery();
      }

      public VerticalPlanarFragment? GetVerticalPlanarFragment(int fragmentId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = "SELECT fragment_json FROM planar_wall_fragments WHERE id = @id";
         cmd.Parameters.AddWithValue("@id", fragmentId);
         var json = cmd.ExecuteScalar() as string;
         if (string.IsNullOrEmpty(json)) return null;
         return JsonSerializer.Deserialize<VerticalPlanarFragment>(json, _jsonSettings);
      }

      public void SaveVerticalPlanarFragmentResult(int fragmentId, string snapshotFingerprint, VerticalPlanarFragmentResult result)
      {
         if (result == null) return;
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            INSERT INTO planar_wall_fragment_results
               (fragment_id, snapshot_fingerprint, result_json, audit_report_json, computed_at)
            VALUES (@fragmentId, @fingerprint, @resultJson, @auditJson, @computed);
         """;
         cmd.Parameters.AddWithValue("@fragmentId", fragmentId);
         cmd.Parameters.AddWithValue("@fingerprint", snapshotFingerprint);
         cmd.Parameters.AddWithValue("@resultJson", JsonSerializer.Serialize(result, _jsonSettings));
         cmd.Parameters.AddWithValue("@auditJson", JsonSerializer.Serialize(result.AuditReport, _jsonSettings));
         cmd.Parameters.AddWithValue("@computed", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
         cmd.ExecuteNonQuery();
      }

      public VerticalPlanarFragmentResult? GetLatestVerticalPlanarFragmentResult(int fragmentId)
      {
         using var cmd = _connection.CreateCommand();
         cmd.CommandText = """
            SELECT result_json FROM planar_wall_fragment_results
            WHERE fragment_id = @fragmentId
            ORDER BY id DESC LIMIT 1;
         """;
         cmd.Parameters.AddWithValue("@fragmentId", fragmentId);
         var json = cmd.ExecuteScalar() as string;
         if (string.IsNullOrEmpty(json)) return null;
         return JsonSerializer.Deserialize<VerticalPlanarFragmentResult>(json, _jsonSettings);
      }

      #endregion

      public void Dispose()
      {
         CheckpointAndClose();
      }
   }
}
