namespace OpenCS.Utilites
{
    public partial class DatabaseService
    {
        void MigrateV119()
        {
            MigExec("""
                CREATE TABLE IF NOT EXISTS ground_bearing (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    site_id INTEGER NOT NULL REFERENCES ground_sites(id) ON DELETE CASCADE,
                    structure_id INTEGER NOT NULL,
                    study_id TEXT NOT NULL,
                    is_run INTEGER NOT NULL,
                    payload TEXT NOT NULL
                )
                """);
            MigExec("CREATE INDEX IF NOT EXISTS bearing_scope ON ground_bearing(site_id,structure_id,id)");
        }

        void MigrateV118()
        {
            if (!ColumnExists("ground_sites", "deformation_check"))
                MigExec("ALTER TABLE ground_sites ADD COLUMN deformation_check TEXT");
        }

        void MigrateV117()
        {
            if (!ColumnExists("ground_sites", "geology_variants"))
                MigExec("ALTER TABLE ground_sites ADD COLUMN geology_variants TEXT NOT NULL DEFAULT '[]'");
        }

        void MigrateV116()
        {
            if (!ColumnExists("ground_sites", "use_terrain"))
                MigExec("ALTER TABLE ground_sites ADD COLUMN use_terrain INTEGER NOT NULL DEFAULT 1");
        }

        void MigrateV115() => MigExec("""
            CREATE TABLE IF NOT EXISTS ground_pits (
                id INTEGER PRIMARY KEY,
                structure_id INTEGER NOT NULL REFERENCES ground_structures(id) ON DELETE CASCADE,
                name TEXT NOT NULL,
                design INTEGER NOT NULL,
                bottom REAL NOT NULL,
                margin REAL NOT NULL CHECK(margin >= 0),
                slope REAL NOT NULL CHECK(slope >= 0),
                step REAL NOT NULL CHECK(step > 0),
                UNIQUE(structure_id, name)
            );
            """);

        /// <summary>Проектная поверхность независима от природной съёмки версии 113.</summary>
        void MigrateV114()
        {
            if (!ColumnExists("ground_sites", "design_survey_json"))
                MigExec("ALTER TABLE ground_sites ADD COLUMN design_survey_json TEXT");
            if (!ColumnExists("ground_sites", "terrain_view_json"))
                MigExec("ALTER TABLE ground_sites ADD COLUMN terrain_view_json TEXT");
        }

        /// <summary>Тексты топоплана площадки загружаются отдельно от перечня площадок.</summary>
        void MigrateV113()
        {
            if (!ColumnExists("ground_sites", "survey_json"))
                MigExec("ALTER TABLE ground_sites ADD COLUMN survey_json TEXT");
        }

        /// <summary>Миграция v112: признак определяющего сочетания нагрузок для поля контактных давлений и взаимовлияния.</summary>
        void MigrateV112()
        {
            if (!ColumnExists("ground_foundation_loads", "is_governing"))
                MigExec("ALTER TABLE ground_foundation_loads ADD COLUMN is_governing INTEGER NOT NULL DEFAULT 0");
        }

        /// <summary>Контур 0 — внешний, положительные номера — отверстия. Старые вершины сохраняются.</summary>
        void MigrateV111()
        {
            if (!ColumnExists("ground_planning_vertices", "ring_index"))
                MigExec("ALTER TABLE ground_planning_vertices ADD COLUMN ring_index INTEGER NOT NULL DEFAULT 0");
        }

        /// <summary>Миграция v110: создание 11 таблиц подсистемы «Грунт» (ground_*).</summary>
        void MigrateV110()
        {
            MigExec("""
                CREATE TABLE IF NOT EXISTS ground_sites (
                    id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    num             INTEGER NOT NULL DEFAULT 0,
                    name            TEXT NOT NULL DEFAULT '',
                    description     TEXT NOT NULL DEFAULT '',
                    interp_strategy INTEGER NOT NULL DEFAULT 2,
                    idw_power       REAL NOT NULL DEFAULT 2.0,
                    s3_dz           REAL NOT NULL DEFAULT 0.1,
                    dxf_offset_x    REAL NOT NULL DEFAULT 0,
                    dxf_offset_y    REAL NOT NULL DEFAULT 0,
                    dxf_scale       REAL NOT NULL DEFAULT 1,
                    dxf_rotation    REAL NOT NULL DEFAULT 0,
                    sld_meta_json   TEXT NOT NULL DEFAULT '{}'
                );

                CREATE TABLE IF NOT EXISTS ground_iges (
                    id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    site_id         INTEGER NOT NULL REFERENCES ground_sites(id) ON DELETE CASCADE,
                    num             INTEGER NOT NULL DEFAULT 0,
                    code            TEXT NOT NULL DEFAULT '',
                    ground_type     TEXT NOT NULL DEFAULT '',
                    ground_type_idx INTEGER NOT NULL DEFAULT 0,
                    ro_ii           REAL,
                    fi_ii           REAL,
                    c_ii            REAL,
                    e               REAL,
                    nu              REAL,
                    ys              REAL,
                    ke              REAL,
                    il              REAL,
                    r0              REAL,
                    w_saturation    INTEGER NOT NULL DEFAULT 0,
                    color           TEXT NOT NULL DEFAULT '#C2B280',
                    description     TEXT NOT NULL DEFAULT '',
                    sp24_props_json TEXT NOT NULL DEFAULT '{}'
                );
                CREATE INDEX IF NOT EXISTS idx_ground_iges_site ON ground_iges(site_id);

                CREATE TABLE IF NOT EXISTS ground_bores (
                    id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    site_id     INTEGER NOT NULL REFERENCES ground_sites(id) ON DELETE CASCADE,
                    num         INTEGER NOT NULL DEFAULT 0,
                    name        TEXT NOT NULL DEFAULT '',
                    x           REAL NOT NULL,
                    y           REAL NOT NULL,
                    z_top       REAL NOT NULL,
                    wl          REAL,
                    dz          REAL NOT NULL DEFAULT 0,
                    description TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS idx_ground_bores_site ON ground_bores(site_id);

                CREATE TABLE IF NOT EXISTS ground_bore_layers (
                    id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    bore_id     INTEGER NOT NULL REFERENCES ground_bores(id) ON DELETE CASCADE,
                    sort_order  INTEGER NOT NULL DEFAULT 0,
                    ige_id      INTEGER NOT NULL REFERENCES ground_iges(id),
                    depth_from  REAL NOT NULL,
                    depth_to    REAL NOT NULL,
                    description TEXT NOT NULL DEFAULT '',
                    props_json  TEXT NOT NULL DEFAULT '{}'
                );
                CREATE INDEX IF NOT EXISTS idx_ground_bore_layers_bore ON ground_bore_layers(bore_id);

                CREATE TABLE IF NOT EXISTS ground_sections (
                    id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    site_id     INTEGER NOT NULL REFERENCES ground_sites(id) ON DELETE CASCADE,
                    num         INTEGER NOT NULL DEFAULT 0,
                    name        TEXT NOT NULL DEFAULT '',
                    points_json TEXT NOT NULL DEFAULT '[]',
                    step_m      REAL NOT NULL DEFAULT 1.0,
                    description TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS idx_ground_sections_site ON ground_sections(site_id);

                CREATE TABLE IF NOT EXISTS ground_structures (
                    id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    site_id     INTEGER NOT NULL REFERENCES ground_sites(id) ON DELETE CASCADE,
                    num         INTEGER NOT NULL DEFAULT 0,
                    name        TEXT NOT NULL DEFAULT '',
                    description TEXT NOT NULL DEFAULT '',
                    flex_type   INTEGER NOT NULL DEFAULT 0,
                    length      REAL,
                    height      REAL,
                    null_level  REAL
                );
                CREATE INDEX IF NOT EXISTS idx_ground_structures_site ON ground_structures(site_id);

                CREATE TABLE IF NOT EXISTS ground_planning_vertices (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    structure_id INTEGER NOT NULL REFERENCES ground_structures(id) ON DELETE CASCADE,
                    kind         TEXT NOT NULL CHECK (kind IN ('red', 'black')),
                    x            REAL NOT NULL,
                    y            REAL NOT NULL,
                    z            REAL NOT NULL DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS idx_ground_planning_structure ON ground_planning_vertices(structure_id);

                CREATE TABLE IF NOT EXISTS ground_foundations (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    structure_id INTEGER NOT NULL REFERENCES ground_structures(id) ON DELETE CASCADE,
                    num          INTEGER NOT NULL DEFAULT 0,
                    name         TEXT NOT NULL DEFAULT '',
                    kind         TEXT NOT NULL CHECK (kind IN ('column', 'strip', 'raft', 'pile')),
                    basement     INTEGER NOT NULL DEFAULT 0,
                    b            REAL,
                    l            REAL,
                    db           REAL,
                    d1           REAL,
                    h            REAL,
                    alfa_deg     REAL,
                    hs           REAL,
                    hcf          REAL,
                    ycf          REAL,
                    x            REAL,
                    y            REAL,
                    fl           REAL,
                    dl           REAL,
                    nl           REAL,
                    contour_json TEXT NOT NULL DEFAULT '[]',
                    params_json  TEXT NOT NULL DEFAULT '{}'
                );
                CREATE INDEX IF NOT EXISTS idx_ground_foundations_structure ON ground_foundations(structure_id);

                CREATE TABLE IF NOT EXISTS ground_foundation_loads (
                    id               INTEGER PRIMARY KEY AUTOINCREMENT,
                    foundation_id    INTEGER NOT NULL REFERENCES ground_foundations(id) ON DELETE CASCADE,
                    num              INTEGER NOT NULL DEFAULT 0,
                    name             TEXT NOT NULL DEFAULT '',
                    n                REAL NOT NULL DEFAULT 0,
                    mx               REAL NOT NULL DEFAULT 0,
                    my               REAL NOT NULL DEFAULT 0,
                    qx               REAL NOT NULL DEFAULT 0,
                    qy               REAL NOT NULL DEFAULT 0,
                    q                REAL NOT NULL DEFAULT 0,
                    nc               REAL NOT NULL DEFAULT 0,
                    mxc              REAL NOT NULL DEFAULT 0,
                    myc              REAL NOT NULL DEFAULT 0,
                    qxc              REAL NOT NULL DEFAULT 0,
                    qyc              REAL NOT NULL DEFAULT 0,
                    in_foot          INTEGER NOT NULL DEFAULT 0,
                    source_meta_json TEXT NOT NULL DEFAULT '{}'
                );
                CREATE INDEX IF NOT EXISTS idx_ground_foundation_loads_foundation ON ground_foundation_loads(foundation_id);

                CREATE TABLE IF NOT EXISTS ground_piles (
                    id             INTEGER PRIMARY KEY AUTOINCREMENT,
                    foundation_id  INTEGER NOT NULL REFERENCES ground_foundations(id) ON DELETE CASCADE,
                    num            INTEGER NOT NULL DEFAULT 0,
                    name           TEXT NOT NULL DEFAULT '',
                    x              REAL NOT NULL DEFAULT 0,
                    y              REAL NOT NULL DEFAULT 0,
                    pile_type      TEXT NOT NULL DEFAULT 'driven',
                    section_shape  TEXT NOT NULL DEFAULT 'square',
                    size_a         REAL NOT NULL DEFAULT 0.3,
                    size_b         REAL NOT NULL DEFAULT 0.3,
                    length_m       REAL NOT NULL DEFAULT 10.0,
                    z_head         REAL,
                    z_tip          REAL,
                    concrete_grade TEXT NOT NULL DEFAULT '',
                    working_mode   TEXT NOT NULL DEFAULT 'friction',
                    gamma_c        REAL NOT NULL DEFAULT 1.0,
                    gamma_cr       REAL NOT NULL DEFAULT 1.0,
                    gamma_cf       REAL NOT NULL DEFAULT 1.0,
                    params_json    TEXT NOT NULL DEFAULT '{}'
                );
                CREATE INDEX IF NOT EXISTS idx_ground_piles_foundation ON ground_piles(foundation_id);

                CREATE TABLE IF NOT EXISTS ground_calc_results (
                    id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                    site_id             INTEGER NOT NULL REFERENCES ground_sites(id) ON DELETE CASCADE,
                    target_type         TEXT NOT NULL CHECK (target_type IN ('foundation', 'site', 'bore')),
                    target_id           INTEGER NOT NULL,
                    calc_kind           TEXT NOT NULL,
                    name                TEXT NOT NULL DEFAULT '',
                    created_at          TEXT NOT NULL DEFAULT (datetime('now')),
                    input_snapshot_json TEXT NOT NULL DEFAULT '{}',
                    result_json         TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_ground_calc_results_site ON ground_calc_results(site_id);
                CREATE INDEX IF NOT EXISTS idx_ground_calc_results_target ON ground_calc_results(target_type, target_id);
                """);
        }
    }
}
