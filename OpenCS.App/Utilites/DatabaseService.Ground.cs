using System.Text.Json;
using CSground.Domain;
using CSground.Formats.Sld;
using Microsoft.Data.Sqlite;

namespace OpenCS.Utilites
{
    /// <summary>Видимость слоёв общего плана площадки.</summary>
    public sealed record TerrainViewSettings(bool Background, bool Points, bool Labels, bool Mesh, bool Fill,
        bool Contours, bool Bores, bool Sections, bool Foundations);

    /// <summary>CRUD подсистемы «Грунт» (таблицы ground_*). Все удаления дочерних записей явные (PRAGMA foreign_keys=OFF).</summary>
    public partial class DatabaseService
    {
        static object DbVal(double? value) => value.HasValue ? value.Value : DBNull.Value;
        static double? GetNullableDouble(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);

        int LastInsertId(SqliteTransaction? tx = null)
        {
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT last_insert_rowid()";
            return (int)Convert.ToInt64(cmd.ExecuteScalar());
        }

        void ExecNonQuery(string sql, int id, SqliteTransaction tx)
        {
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        void LoadGroundSites()
        {
            GroundSites.Clear();
            foreach (var site in GetGroundSites())
                GroundSites.Add(site);
        }

        #region ground_sites

        public Services.Cad.SurveyDrawing? GetSurvey(int siteId, bool design = false)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = design ? "SELECT design_survey_json FROM ground_sites WHERE id=$id" : "SELECT survey_json FROM ground_sites WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", siteId);
            return cmd.ExecuteScalar() is string json
                ? JsonSerializer.Deserialize<Services.Cad.SurveyDrawing>(json) : null;
        }

        public void SetSurvey(int siteId, Services.Cad.SurveyDrawing? drawing, bool design = false)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = design ? "UPDATE ground_sites SET design_survey_json=$data WHERE id=$id" : "UPDATE ground_sites SET survey_json=$data WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", siteId);
            cmd.Parameters.AddWithValue("$data", drawing == null ? DBNull.Value : JsonSerializer.Serialize(drawing));
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException(Loc.S("GroundErrSiteNotFound"));
        }

        public TerrainViewSettings? GetTerrainView(int siteId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT terrain_view_json FROM ground_sites WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", siteId);
            return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<TerrainViewSettings>(json) : null;
        }

        public void SetTerrainView(int siteId, TerrainViewSettings view)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE ground_sites SET terrain_view_json=$data WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", siteId);
            cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(view));
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException(Loc.S("GroundErrSiteNotFound"));
        }

        public List<GroundSite> GetGroundSites()
        {
            var list = new List<GroundSite>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, num, name, description, interp_strategy, idw_power, s3_dz,
                       dxf_offset_x, dxf_offset_y, dxf_scale, dxf_rotation, sld_meta_json, use_terrain
                FROM ground_sites ORDER BY num, id
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundSite
                {
                    Id = r.GetInt32(0),
                    Num = r.GetInt32(1),
                    Name = r.GetString(2),
                    Description = r.GetString(3),
                    InterpStrategy = Enum.IsDefined((GroundInterpStrategy)r.GetInt32(4)) ? (GroundInterpStrategy)r.GetInt32(4) : GroundInterpStrategy.S2,
                    IdwPower = r.GetDouble(5),
                    S3Dz = r.GetDouble(6),
                    DxfOffsetX = r.GetDouble(7),
                    DxfOffsetY = r.GetDouble(8),
                    DxfScale = r.GetDouble(9),
                    DxfRotation = r.GetDouble(10),
                    SldMetaJson = r.GetString(11),
                    UseTerrain = r.GetInt32(12) != 0
                });
            }
            return list;
        }

        public GroundSite? GetGroundSite(int siteId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, num, name, description, interp_strategy, idw_power, s3_dz,
                       dxf_offset_x, dxf_offset_y, dxf_scale, dxf_rotation, sld_meta_json, use_terrain
                FROM ground_sites WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", siteId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new GroundSite
            {
                Id = r.GetInt32(0),
                Num = r.GetInt32(1),
                Name = r.GetString(2),
                Description = r.GetString(3),
                InterpStrategy = Enum.IsDefined((GroundInterpStrategy)r.GetInt32(4)) ? (GroundInterpStrategy)r.GetInt32(4) : GroundInterpStrategy.S2,
                IdwPower = r.GetDouble(5),
                S3Dz = r.GetDouble(6),
                DxfOffsetX = r.GetDouble(7),
                DxfOffsetY = r.GetDouble(8),
                DxfScale = r.GetDouble(9),
                DxfRotation = r.GetDouble(10),
                SldMetaJson = r.GetString(11),
                UseTerrain = r.GetInt32(12) != 0
            };
        }

        public int InsertGroundSite(GroundSite site)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_sites (num, name, description, interp_strategy, idw_power, s3_dz,
                                          dxf_offset_x, dxf_offset_y, dxf_scale, dxf_rotation, sld_meta_json, use_terrain)
                VALUES ($num, $name, $desc, $strat, $power, $dz, $ox, $oy, $scale, $rot, $meta, $terrain)
                """;
            cmd.Parameters.AddWithValue("$num", site.Num);
            cmd.Parameters.AddWithValue("$name", site.Name);
            cmd.Parameters.AddWithValue("$desc", site.Description);
            cmd.Parameters.AddWithValue("$strat", (int)site.InterpStrategy);
            cmd.Parameters.AddWithValue("$power", site.IdwPower);
            cmd.Parameters.AddWithValue("$dz", site.S3Dz);
            cmd.Parameters.AddWithValue("$ox", site.DxfOffsetX);
            cmd.Parameters.AddWithValue("$oy", site.DxfOffsetY);
            cmd.Parameters.AddWithValue("$scale", site.DxfScale);
            cmd.Parameters.AddWithValue("$rot", site.DxfRotation);
            cmd.Parameters.AddWithValue("$terrain", site.UseTerrain);
            cmd.Parameters.AddWithValue("$meta", site.SldMetaJson ?? "{}");
            cmd.ExecuteNonQuery();
            site.Id = LastInsertId();
            GroundSites.Add(site);
            return site.Id;
        }

        public void UpdateGroundSite(GroundSite site)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE ground_sites
                SET num = $num, name = $name, description = $desc, interp_strategy = $strat,
                    idw_power = $power, s3_dz = $dz, dxf_offset_x = $ox, dxf_offset_y = $oy,
                    dxf_scale = $scale, dxf_rotation = $rot, sld_meta_json = $meta, use_terrain = $terrain
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", site.Id);
            cmd.Parameters.AddWithValue("$num", site.Num);
            cmd.Parameters.AddWithValue("$name", site.Name);
            cmd.Parameters.AddWithValue("$desc", site.Description);
            cmd.Parameters.AddWithValue("$strat", (int)site.InterpStrategy);
            cmd.Parameters.AddWithValue("$power", site.IdwPower);
            cmd.Parameters.AddWithValue("$dz", site.S3Dz);
            cmd.Parameters.AddWithValue("$ox", site.DxfOffsetX);
            cmd.Parameters.AddWithValue("$oy", site.DxfOffsetY);
            cmd.Parameters.AddWithValue("$scale", site.DxfScale);
            cmd.Parameters.AddWithValue("$rot", site.DxfRotation);
            cmd.Parameters.AddWithValue("$terrain", site.UseTerrain);
            cmd.Parameters.AddWithValue("$meta", site.SldMetaJson ?? "{}");
            cmd.ExecuteNonQuery();

            var idx = -1;
            for (var i = 0; i < GroundSites.Count; i++)
            {
                if (GroundSites[i].Id == site.Id) { idx = i; break; }
            }
            if (idx >= 0 && !ReferenceEquals(GroundSites[idx], site))
                GroundSites[idx] = site;
        }

        /// <summary>Удаляет площадку и все связанные с ней записи в 10 дочерних таблицах ground_*.</summary>
        public void DeleteGroundSite(int siteId)
        {
            using var tx = _connection.BeginTransaction();
            ExecNonQuery("DELETE FROM ground_calc_results WHERE site_id = $id", siteId, tx);
            ExecNonQuery("""
                DELETE FROM ground_piles WHERE foundation_id IN (
                    SELECT f.id FROM ground_foundations f
                    JOIN ground_structures s ON s.id = f.structure_id
                    WHERE s.site_id = $id)
                """, siteId, tx);
            ExecNonQuery("""
                DELETE FROM ground_foundation_loads WHERE foundation_id IN (
                    SELECT f.id FROM ground_foundations f
                    JOIN ground_structures s ON s.id = f.structure_id
                    WHERE s.site_id = $id)
                """, siteId, tx);
            ExecNonQuery("""
                DELETE FROM ground_foundations WHERE structure_id IN (
                    SELECT id FROM ground_structures WHERE site_id = $id)
                """, siteId, tx);
            ExecNonQuery("""
                DELETE FROM ground_planning_vertices WHERE structure_id IN (
                    SELECT id FROM ground_structures WHERE site_id = $id)
                """, siteId, tx);
            ExecNonQuery("DELETE FROM ground_pits WHERE structure_id IN (SELECT id FROM ground_structures WHERE site_id = $id)", siteId, tx);
            ExecNonQuery("DELETE FROM ground_structures WHERE site_id = $id", siteId, tx);
            ExecNonQuery("DELETE FROM ground_sections WHERE site_id = $id", siteId, tx);
            ExecNonQuery("""
                DELETE FROM ground_bore_layers WHERE bore_id IN (
                    SELECT id FROM ground_bores WHERE site_id = $id)
                """, siteId, tx);
            ExecNonQuery("DELETE FROM ground_bores WHERE site_id = $id", siteId, tx);
            ExecNonQuery("DELETE FROM ground_iges WHERE site_id = $id", siteId, tx);
            ExecNonQuery("DELETE FROM ground_bearing WHERE site_id = $id", siteId, tx);
            ExecNonQuery("DELETE FROM ground_sites WHERE id = $id", siteId, tx);
            tx.Commit();

            var existing = GroundSites.FirstOrDefault(s => s.Id == siteId);
            if (existing != null)
                GroundSites.Remove(existing);
        }

        #endregion

        #region ground_iges

        public List<GroundIge> GetGroundIges(int siteId)
        {
            var list = new List<GroundIge>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, site_id, num, code, ground_type, ground_type_idx,
                       ro_ii, fi_ii, c_ii, e, nu, ys, ke, il, r0,
                       w_saturation, color, description, sp24_props_json
                FROM ground_iges WHERE site_id = $siteId ORDER BY num, id
                """;
            cmd.Parameters.AddWithValue("$siteId", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundIge
                {
                    Id = r.GetInt32(0),
                    SiteId = r.GetInt32(1),
                    Num = r.GetInt32(2),
                    Code = r.GetString(3),
                    GroundType = r.GetString(4),
                    GroundTypeIdx = r.GetInt32(5),
                    RoII = GetNullableDouble(r, 6),
                    FiII = GetNullableDouble(r, 7),
                    CII = GetNullableDouble(r, 8),
                    E = GetNullableDouble(r, 9),
                    Nu = GetNullableDouble(r, 10),
                    Ys = GetNullableDouble(r, 11),
                    Ke = GetNullableDouble(r, 12),
                    IL = GetNullableDouble(r, 13),
                    R0 = GetNullableDouble(r, 14),
                    WSaturation = r.GetInt32(15) != 0,
                    Color = r.GetString(16),
                    Description = r.GetString(17),
                    Sp24PropsJson = r.GetString(18)
                });
            }
            return list;
        }

        public int InsertGroundIge(GroundIge ige)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_iges (site_id, num, code, ground_type, ground_type_idx,
                                         ro_ii, fi_ii, c_ii, e, nu, ys, ke, il, r0,
                                         w_saturation, color, description, sp24_props_json)
                VALUES ($siteId, $num, $code, $gt, $gti, $ro, $fi, $c, $e, $nu, $ys, $ke, $il, $r0,
                        $ws, $color, $desc, $sp24)
                """;
            BindIgeParams(cmd, ige);
            cmd.ExecuteNonQuery();
            ige.Id = LastInsertId();
            return ige.Id;
        }

        public void UpdateGroundIge(GroundIge ige)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE ground_iges
                SET site_id = $siteId, num = $num, code = $code, ground_type = $gt, ground_type_idx = $gti,
                    ro_ii = $ro, fi_ii = $fi, c_ii = $c, e = $e, nu = $nu, ys = $ys, ke = $ke, il = $il, r0 = $r0,
                    w_saturation = $ws, color = $color, description = $desc, sp24_props_json = $sp24
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", ige.Id);
            BindIgeParams(cmd, ige);
            cmd.ExecuteNonQuery();
        }

        static void BindIgeParams(SqliteCommand cmd, GroundIge ige)
        {
            cmd.Parameters.AddWithValue("$siteId", ige.SiteId);
            cmd.Parameters.AddWithValue("$num", ige.Num);
            cmd.Parameters.AddWithValue("$code", ige.Code);
            cmd.Parameters.AddWithValue("$gt", ige.GroundType);
            cmd.Parameters.AddWithValue("$gti", ige.GroundTypeIdx);
            cmd.Parameters.AddWithValue("$ro", DbVal(ige.RoII));
            cmd.Parameters.AddWithValue("$fi", DbVal(ige.FiII));
            cmd.Parameters.AddWithValue("$c", DbVal(ige.CII));
            cmd.Parameters.AddWithValue("$e", DbVal(ige.E));
            cmd.Parameters.AddWithValue("$nu", DbVal(ige.Nu));
            cmd.Parameters.AddWithValue("$ys", DbVal(ige.Ys));
            cmd.Parameters.AddWithValue("$ke", DbVal(ige.Ke));
            cmd.Parameters.AddWithValue("$il", DbVal(ige.IL));
            cmd.Parameters.AddWithValue("$r0", DbVal(ige.R0));
            cmd.Parameters.AddWithValue("$ws", ige.WSaturation ? 1 : 0);
            cmd.Parameters.AddWithValue("$color", ige.Color);
            cmd.Parameters.AddWithValue("$desc", ige.Description);
            cmd.Parameters.AddWithValue("$sp24", ige.Sp24PropsJson ?? "{}");
        }

        public int CountBoreLayersUsingIge(int igeId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM ground_bore_layers WHERE ige_id = $id";
            cmd.Parameters.AddWithValue("$id", igeId);
            return (int)Convert.ToInt64(cmd.ExecuteScalar());
        }

        public void DeleteGroundIge(int igeId)
        {
            if (UsedByGeology(ige: igeId)) throw new InvalidOperationException(Loc.S("GeoInUse"));
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM ground_iges WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", igeId);
            cmd.ExecuteNonQuery();
        }

        #endregion

        #region ground_bores and ground_bore_layers

        public List<GroundBore> GetGroundBores(int siteId, bool includeLayers = true)
        {
            var list = new List<GroundBore>();
            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT id, site_id, num, name, x, y, z_top, wl, dz, description
                    FROM ground_bores WHERE site_id = $siteId ORDER BY num, id
                    """;
                cmd.Parameters.AddWithValue("$siteId", siteId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new GroundBore
                    {
                        Id = r.GetInt32(0),
                        SiteId = r.GetInt32(1),
                        Num = r.GetInt32(2),
                        Name = r.GetString(3),
                        X = r.GetDouble(4),
                        Y = r.GetDouble(5),
                        ZTop = r.GetDouble(6),
                        Wl = GetNullableDouble(r, 7),
                        Dz = r.GetDouble(8),
                        Description = r.GetString(9)
                    });
                }
            }

            if (includeLayers && list.Count > 0)
            {
                var byBore = list.ToDictionary(b => b.Id);
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT l.id, l.bore_id, l.sort_order, l.ige_id, l.depth_from, l.depth_to, l.description, l.props_json
                    FROM ground_bore_layers l
                    JOIN ground_bores b ON b.id = l.bore_id
                    WHERE b.site_id = $siteId
                    ORDER BY l.bore_id, l.sort_order, l.id
                    """;
                cmd.Parameters.AddWithValue("$siteId", siteId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var boreId = r.GetInt32(1);
                    if (byBore.TryGetValue(boreId, out var bore))
                    {
                        bore.Layers.Add(new GroundBoreLayer
                        {
                            Id = r.GetInt32(0),
                            BoreId = boreId,
                            SortOrder = r.GetInt32(2),
                            IgeId = r.GetInt32(3),
                            DepthFrom = r.GetDouble(4),
                            DepthTo = r.GetDouble(5),
                            Description = r.GetString(6),
                            PropsJson = r.GetString(7)
                        });
                    }
                }
            }
            return list;
        }

        public List<GroundBoreLayer> GetGroundBoreLayers(int boreId)
        {
            var list = new List<GroundBoreLayer>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, bore_id, sort_order, ige_id, depth_from, depth_to, description, props_json
                FROM ground_bore_layers WHERE bore_id = $boreId ORDER BY sort_order, id
                """;
            cmd.Parameters.AddWithValue("$boreId", boreId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundBoreLayer
                {
                    Id = r.GetInt32(0),
                    BoreId = r.GetInt32(1),
                    SortOrder = r.GetInt32(2),
                    IgeId = r.GetInt32(3),
                    DepthFrom = r.GetDouble(4),
                    DepthTo = r.GetDouble(5),
                    Description = r.GetString(6),
                    PropsJson = r.GetString(7)
                });
            }
            return list;
        }

        public int InsertGroundBore(GroundBore bore)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_bores (site_id, num, name, x, y, z_top, wl, dz, description)
                VALUES ($siteId, $num, $name, $x, $y, $zTop, $wl, $dz, $desc)
                """;
            cmd.Parameters.AddWithValue("$siteId", bore.SiteId);
            cmd.Parameters.AddWithValue("$num", bore.Num);
            cmd.Parameters.AddWithValue("$name", bore.Name);
            cmd.Parameters.AddWithValue("$x", bore.X);
            cmd.Parameters.AddWithValue("$y", bore.Y);
            cmd.Parameters.AddWithValue("$zTop", bore.ZTop);
            cmd.Parameters.AddWithValue("$wl", DbVal(bore.Wl));
            cmd.Parameters.AddWithValue("$dz", bore.Dz);
            cmd.Parameters.AddWithValue("$desc", bore.Description);
            cmd.ExecuteNonQuery();
            bore.Id = LastInsertId();
            return bore.Id;
        }

        public void UpdateGroundBore(GroundBore bore)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE ground_bores
                SET site_id = $siteId, num = $num, name = $name, x = $x, y = $y,
                    z_top = $zTop, wl = $wl, dz = $dz, description = $desc
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", bore.Id);
            cmd.Parameters.AddWithValue("$siteId", bore.SiteId);
            cmd.Parameters.AddWithValue("$num", bore.Num);
            cmd.Parameters.AddWithValue("$name", bore.Name);
            cmd.Parameters.AddWithValue("$x", bore.X);
            cmd.Parameters.AddWithValue("$y", bore.Y);
            cmd.Parameters.AddWithValue("$zTop", bore.ZTop);
            cmd.Parameters.AddWithValue("$wl", DbVal(bore.Wl));
            cmd.Parameters.AddWithValue("$dz", bore.Dz);
            cmd.Parameters.AddWithValue("$desc", bore.Description);
            cmd.ExecuteNonQuery();
        }

        public void DeleteGroundBore(int boreId)
        {
            using var tx = _connection.BeginTransaction();
            ExecNonQuery("DELETE FROM ground_bore_layers WHERE bore_id = $id", boreId, tx);
            ExecNonQuery("DELETE FROM ground_bores WHERE id = $id", boreId, tx);
            tx.Commit();
        }

        public void ReplaceGroundBoreLayers(int boreId, IReadOnlyList<GroundBoreLayer> layers)
        {
            using var tx = _connection.BeginTransaction();
            ExecNonQuery("DELETE FROM ground_bore_layers WHERE bore_id = $id", boreId, tx);
            for (var i = 0; i < layers.Count; i++)
            {
                var l = layers[i];
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO ground_bore_layers (bore_id, sort_order, ige_id, depth_from, depth_to, description, props_json)
                    VALUES ($boreId, $order, $igeId, $from, $to, $desc, $props)
                    """;
                cmd.Parameters.AddWithValue("$boreId", boreId);
                cmd.Parameters.AddWithValue("$order", i);
                cmd.Parameters.AddWithValue("$igeId", l.IgeId);
                cmd.Parameters.AddWithValue("$from", l.DepthFrom);
                cmd.Parameters.AddWithValue("$to", l.DepthTo);
                cmd.Parameters.AddWithValue("$desc", l.Description ?? "");
                cmd.Parameters.AddWithValue("$props", l.PropsJson ?? "{}");
                cmd.ExecuteNonQuery();
                l.BoreId = boreId;
                l.SortOrder = i;
                l.Id = LastInsertId(tx);
            }
            tx.Commit();
        }

        #endregion

        #region ground_sections

        public List<GroundSection> GetGroundSections(int siteId)
        {
            var list = new List<GroundSection>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, site_id, num, name, points_json, step_m, description
                FROM ground_sections WHERE site_id = $siteId ORDER BY num, id
                """;
            cmd.Parameters.AddWithValue("$siteId", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundSection
                {
                    Id = r.GetInt32(0),
                    SiteId = r.GetInt32(1),
                    Num = r.GetInt32(2),
                    Name = r.GetString(3),
                    PointsJson = r.GetString(4),
                    StepM = r.GetDouble(5),
                    Description = r.GetString(6)
                });
            }
            return list;
        }

        public int InsertGroundSection(GroundSection section)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_sections (site_id, num, name, points_json, step_m, description)
                VALUES ($siteId, $num, $name, $pts, $step, $desc)
                """;
            cmd.Parameters.AddWithValue("$siteId", section.SiteId);
            cmd.Parameters.AddWithValue("$num", section.Num);
            cmd.Parameters.AddWithValue("$name", section.Name);
            cmd.Parameters.AddWithValue("$pts", section.PointsJson ?? "[]");
            cmd.Parameters.AddWithValue("$step", section.StepM);
            cmd.Parameters.AddWithValue("$desc", section.Description ?? "");
            cmd.ExecuteNonQuery();
            section.Id = LastInsertId();
            return section.Id;
        }

        public void UpdateGroundSection(GroundSection section)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE ground_sections
                SET site_id = $siteId, num = $num, name = $name, points_json = $pts, step_m = $step, description = $desc
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", section.Id);
            cmd.Parameters.AddWithValue("$siteId", section.SiteId);
            cmd.Parameters.AddWithValue("$num", section.Num);
            cmd.Parameters.AddWithValue("$name", section.Name);
            cmd.Parameters.AddWithValue("$pts", section.PointsJson ?? "[]");
            cmd.Parameters.AddWithValue("$step", section.StepM);
            cmd.Parameters.AddWithValue("$desc", section.Description ?? "");
            cmd.ExecuteNonQuery();
        }

        public void DeleteGroundSection(int sectionId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM ground_sections WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", sectionId);
            cmd.ExecuteNonQuery();
        }

        #endregion

        #region ground_structures and ground_planning_vertices

        /// <summary>Ссылки из вариантов проверяются до удаления, поскольку SQLite может повторно выдать номер.</summary>
        public bool UsedByGeology(int? ige = null, int? pit = null, int? foundation = null, int? structure = null)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT EXISTS (
                    SELECT 1 FROM ground_sites s, json_each(s.geology_variants) v, json_each(v.value,'$.Works') w
                    WHERE json_extract(w.value,'$.MaterialId')=$ige OR json_extract(w.value,'$.TargetId')=$ige
                       OR EXISTS (SELECT 1 FROM json_each(w.value,'$.RequiredIds') r
                           WHERE r.value=$foundation OR r.value IN (SELECT id FROM ground_foundations WHERE structure_id=$structure))
                       OR json_extract(w.value,'$.Group.Defaults.MaterialId')=$ige
                       OR json_extract(w.value,'$.Group.Defaults.TargetId')=$ige
                       OR json_extract(w.value,'$.PitId')=$pit OR json_extract(w.value,'$.FoundationId')=$foundation
                       OR json_extract(w.value,'$.StructureId')=$structure
                       OR json_extract(w.value,'$.PitId') IN (SELECT id FROM ground_pits WHERE structure_id=$structure)
                       OR json_extract(w.value,'$.FoundationId') IN (SELECT id FROM ground_foundations WHERE structure_id=$structure))
                """;
            cmd.Parameters.AddWithValue("$ige", (object?)ige ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$pit", (object?)pit ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$foundation", (object?)foundation ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$structure", (object?)structure ?? DBNull.Value);
            return Convert.ToBoolean(cmd.ExecuteScalar());
        }

        public void SaveBearing(int site, int structure, Guid study, bool run, string payload)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_bearing(site_id,structure_id,study_id,is_run,payload)
                VALUES($site,$structure,$study,$run,$payload)
                """;
            cmd.Parameters.AddWithValue("$site", site);
            cmd.Parameters.AddWithValue("$structure", structure);
            cmd.Parameters.AddWithValue("$study", study.ToString());
            cmd.Parameters.AddWithValue("$run", run);
            cmd.Parameters.AddWithValue("$payload", payload);
            cmd.ExecuteNonQuery();
        }

        public List<string> BearingHistory(int site, int structure)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT payload FROM ground_bearing
                WHERE site_id=$site AND structure_id=$structure ORDER BY id DESC
                """;
            cmd.Parameters.AddWithValue("$site", site);
            cmd.Parameters.AddWithValue("$structure", structure);
            using var reader = cmd.ExecuteReader();
            var history = new List<string>();
            while (reader.Read()) history.Add(reader.GetString(0));
            return history;
        }

        public string? GetDeformationCheck(int siteId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT deformation_check FROM ground_sites WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", siteId);
            return cmd.ExecuteScalar() as string;
        }

        public void SaveDeformationCheck(int siteId, string json)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE ground_sites SET deformation_check=$data WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", siteId);
            cmd.Parameters.AddWithValue("$data", json);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException(nameof(siteId));
        }

        public List<GeologyVariant> GetGeologyVariants(int siteId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT geology_variants FROM ground_sites WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", siteId);
            return JsonSerializer.Deserialize<List<GeologyVariant>>((string?)cmd.ExecuteScalar() ?? "[]")
                ?? throw new JsonException();
        }

        public void SaveGeologyVariants(int siteId, IReadOnlyList<GeologyVariant> variants)
        {
            if (variants.Any(v => v.Id == Guid.Empty || string.IsNullOrWhiteSpace(v.Name)) ||
                variants.Select(v => v.Id).Distinct().Count() != variants.Count ||
                variants.Select(v => v.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != variants.Count)
                throw new ArgumentException(nameof(variants));
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE ground_sites SET geology_variants=$data WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", siteId);
            cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(variants));
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException(nameof(siteId));
        }

        public List<GroundPit> GetGroundPits(int siteId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT p.id, p.structure_id, p.name, p.design, p.bottom, p.margin, p.slope, p.step
                FROM ground_pits p JOIN ground_structures s ON s.id=p.structure_id
                WHERE s.site_id=$site ORDER BY p.name, p.id
                """;
            cmd.Parameters.AddWithValue("$site", siteId);
            using var r = cmd.ExecuteReader();
            var pits = new List<GroundPit>();
            while (r.Read())
                pits.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetBoolean(3),
                    r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7)));
            return pits;
        }

        public int SaveGroundPit(GroundPit pit)
        {
            if (string.IsNullOrWhiteSpace(pit.Name) || !double.IsFinite(pit.Bottom)
                || !double.IsFinite(pit.Margin) || !double.IsFinite(pit.Slope) || !double.IsFinite(pit.Step)
                || pit.Margin < 0 || pit.Slope < 0 || pit.Step <= 0)
                throw new ArgumentException(nameof(pit));
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = pit.Id == 0 ? """
                INSERT INTO ground_pits(structure_id,name,design,bottom,margin,slope,step)
                VALUES ($s,$name,$design,$bottom,$margin,$slope,$step) RETURNING id
                """ : """
                UPDATE ground_pits SET structure_id=$s,name=$name,design=$design,bottom=$bottom,
                    margin=$margin,slope=$slope,step=$step WHERE id=$id RETURNING id
                """;
            if (pit.Id != 0) cmd.Parameters.AddWithValue("$id", pit.Id);
            cmd.Parameters.AddWithValue("$s", pit.StructureId);
            cmd.Parameters.AddWithValue("$name", pit.Name.Trim());
            cmd.Parameters.AddWithValue("$design", pit.Design);
            cmd.Parameters.AddWithValue("$bottom", pit.Bottom);
            cmd.Parameters.AddWithValue("$margin", pit.Margin);
            cmd.Parameters.AddWithValue("$slope", pit.Slope);
            cmd.Parameters.AddWithValue("$step", pit.Step);
            return Convert.ToInt32(cmd.ExecuteScalar() ?? throw new InvalidOperationException(nameof(pit)));
        }

        public void DeleteGroundPit(int id)
        {
            if (UsedByGeology(pit: id)) throw new InvalidOperationException(Loc.S("GeoInUse"));
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM ground_pits WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public List<GroundStructure> GetGroundStructures(int siteId)
        {
            var list = new List<GroundStructure>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, site_id, num, name, description, flex_type, length, height, null_level
                FROM ground_structures WHERE site_id = $siteId ORDER BY num, id
                """;
            cmd.Parameters.AddWithValue("$siteId", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundStructure
                {
                    Id = r.GetInt32(0),
                    SiteId = r.GetInt32(1),
                    Num = r.GetInt32(2),
                    Name = r.GetString(3),
                    Description = r.GetString(4),
                    FlexType = r.GetInt32(5),
                    Length = GetNullableDouble(r, 6),
                    Height = GetNullableDouble(r, 7),
                    NullLevel = GetNullableDouble(r, 8)
                });
            }
            return list;
        }

        public int InsertGroundStructure(GroundStructure st)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_structures (site_id, num, name, description, flex_type, length, height, null_level)
                VALUES ($siteId, $num, $name, $desc, $flex, $len, $h, $nullLvl)
                """;
            cmd.Parameters.AddWithValue("$siteId", st.SiteId);
            cmd.Parameters.AddWithValue("$num", st.Num);
            cmd.Parameters.AddWithValue("$name", st.Name);
            cmd.Parameters.AddWithValue("$desc", st.Description ?? "");
            cmd.Parameters.AddWithValue("$flex", st.FlexType);
            cmd.Parameters.AddWithValue("$len", DbVal(st.Length));
            cmd.Parameters.AddWithValue("$h", DbVal(st.Height));
            cmd.Parameters.AddWithValue("$nullLvl", DbVal(st.NullLevel));
            cmd.ExecuteNonQuery();
            st.Id = LastInsertId();
            return st.Id;
        }

        public void UpdateGroundStructure(GroundStructure st)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE ground_structures
                SET site_id = $siteId, num = $num, name = $name, description = $desc,
                    flex_type = $flex, length = $len, height = $h, null_level = $nullLvl
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", st.Id);
            cmd.Parameters.AddWithValue("$siteId", st.SiteId);
            cmd.Parameters.AddWithValue("$num", st.Num);
            cmd.Parameters.AddWithValue("$name", st.Name);
            cmd.Parameters.AddWithValue("$desc", st.Description ?? "");
            cmd.Parameters.AddWithValue("$flex", st.FlexType);
            cmd.Parameters.AddWithValue("$len", DbVal(st.Length));
            cmd.Parameters.AddWithValue("$h", DbVal(st.Height));
            cmd.Parameters.AddWithValue("$nullLvl", DbVal(st.NullLevel));
            cmd.ExecuteNonQuery();
        }

        public void DeleteGroundStructure(int structureId)
        {
            if (UsedByGeology(structure: structureId)) throw new InvalidOperationException(Loc.S("GeoInUse"));
            using var tx = _connection.BeginTransaction();
            ExecNonQuery("""
                DELETE FROM ground_piles WHERE foundation_id IN (
                    SELECT id FROM ground_foundations WHERE structure_id = $id)
                """, structureId, tx);
            ExecNonQuery("""
                DELETE FROM ground_foundation_loads WHERE foundation_id IN (
                    SELECT id FROM ground_foundations WHERE structure_id = $id)
                """, structureId, tx);
            ExecNonQuery("DELETE FROM ground_foundations WHERE structure_id = $id", structureId, tx);
            ExecNonQuery("DELETE FROM ground_planning_vertices WHERE structure_id = $id", structureId, tx);
            ExecNonQuery("DELETE FROM ground_pits WHERE structure_id = $id", structureId, tx);
            ExecNonQuery("DELETE FROM ground_structures WHERE id = $id", structureId, tx);
            tx.Commit();
        }

        public List<GroundPlanningVertex> GetGroundPlanningVertices(int structureId)
        {
            var list = new List<GroundPlanningVertex>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, structure_id, kind, x, y, z, ring_index
                FROM ground_planning_vertices WHERE structure_id = $sid ORDER BY kind, id
                """;
            cmd.Parameters.AddWithValue("$sid", structureId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundPlanningVertex
                {
                    Id = r.GetInt32(0),
                    StructureId = r.GetInt32(1),
                    RingIndex = r.GetInt32(6),
                    Kind = GroundEnumCodes.ParsePlanningKind(r.GetString(2)),
                    X = r.GetDouble(3),
                    Y = r.GetDouble(4),
                    Z = r.GetDouble(5)
                });
            }
            return list;
        }

        public void ReplaceGroundPlanningVertices(int structureId, IReadOnlyList<GroundPlanningVertex> vertices)
        {
            using var tx = _connection.BeginTransaction();
            ExecNonQuery("DELETE FROM ground_planning_vertices WHERE structure_id = $id", structureId, tx);
            foreach (var v in vertices)
            {
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO ground_planning_vertices (structure_id, kind, x, y, z, ring_index)
                    VALUES ($sid, $kind, $x, $y, $z, $ring)
                    """;
                cmd.Parameters.AddWithValue("$sid", structureId);
                cmd.Parameters.AddWithValue("$ring", v.RingIndex);
                cmd.Parameters.AddWithValue("$kind", v.Kind.ToDbCode());
                cmd.Parameters.AddWithValue("$x", v.X);
                cmd.Parameters.AddWithValue("$y", v.Y);
                cmd.Parameters.AddWithValue("$z", v.Z);
                cmd.ExecuteNonQuery();
                v.StructureId = structureId;
                v.Id = LastInsertId(tx);
            }
            tx.Commit();
        }

        #endregion

        #region ground_foundations, ground_foundation_loads and ground_piles

        static GroundFoundation ReadFoundation(SqliteDataReader r) => new()
        {
            Id = r.GetInt32(0),
            StructureId = r.GetInt32(1),
            Num = r.GetInt32(2),
            Name = r.GetString(3),
            Kind = GroundEnumCodes.ParseFoundationKind(r.GetString(4)),
            Basement = r.GetInt32(5) != 0,
            B = GetNullableDouble(r, 6),
            L = GetNullableDouble(r, 7),
            Db = GetNullableDouble(r, 8),
            D1 = GetNullableDouble(r, 9),
            H = GetNullableDouble(r, 10),
            AlfaDeg = GetNullableDouble(r, 11),
            Hs = GetNullableDouble(r, 12),
            Hcf = GetNullableDouble(r, 13),
            Ycf = GetNullableDouble(r, 14),
            X = GetNullableDouble(r, 15),
            Y = GetNullableDouble(r, 16),
            Fl = GetNullableDouble(r, 17),
            Dl = GetNullableDouble(r, 18),
            Nl = GetNullableDouble(r, 19),
            ContourJson = r.GetString(20),
            ParamsJson = r.GetString(21)
        };

        public List<GroundFoundation> GetGroundFoundations(int structureId)
        {
            var list = new List<GroundFoundation>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, structure_id, num, name, kind, basement, b, l, db, d1, h, alfa_deg,
                       hs, hcf, ycf, x, y, fl, dl, nl, contour_json, params_json
                FROM ground_foundations WHERE structure_id = $sid ORDER BY num, id
                """;
            cmd.Parameters.AddWithValue("$sid", structureId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(ReadFoundation(r));
            return list;
        }

        public List<GroundFoundation> GetGroundFoundationsBySite(int siteId)
        {
            var list = new List<GroundFoundation>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT f.id, f.structure_id, f.num, f.name, f.kind, f.basement, f.b, f.l, f.db, f.d1, f.h, f.alfa_deg,
                       f.hs, f.hcf, f.ycf, f.x, f.y, f.fl, f.dl, f.nl, f.contour_json, f.params_json
                FROM ground_foundations f
                JOIN ground_structures s ON s.id = f.structure_id
                WHERE s.site_id = $siteId
                ORDER BY s.num, f.num, f.id
                """;
            cmd.Parameters.AddWithValue("$siteId", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(ReadFoundation(r));
            return list;
        }

        public int InsertGroundFoundation(GroundFoundation f)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_foundations (structure_id, num, name, kind, basement, b, l, db, d1, h, alfa_deg,
                                                hs, hcf, ycf, x, y, fl, dl, nl, contour_json, params_json)
                VALUES ($sid, $num, $name, $kind, $base, $b, $l, $db, $d1, $h, $alfa,
                        $hs, $hcf, $ycf, $x, $y, $fl, $dl, $nl, $contour, $params)
                """;
            BindFoundationParams(cmd, f);
            cmd.ExecuteNonQuery();
            f.Id = LastInsertId();
            return f.Id;
        }

        public void UpdateGroundFoundation(GroundFoundation f)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE ground_foundations
                SET structure_id = $sid, num = $num, name = $name, kind = $kind, basement = $base,
                    b = $b, l = $l, db = $db, d1 = $d1, h = $h, alfa_deg = $alfa,
                    hs = $hs, hcf = $hcf, ycf = $ycf, x = $x, y = $y, fl = $fl, dl = $dl, nl = $nl,
                    contour_json = $contour, params_json = $params
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", f.Id);
            BindFoundationParams(cmd, f);
            cmd.ExecuteNonQuery();
        }

        static void BindFoundationParams(SqliteCommand cmd, GroundFoundation f)
        {
            cmd.Parameters.AddWithValue("$sid", f.StructureId);
            cmd.Parameters.AddWithValue("$num", f.Num);
            cmd.Parameters.AddWithValue("$name", f.Name);
            cmd.Parameters.AddWithValue("$kind", f.Kind.ToDbCode());
            cmd.Parameters.AddWithValue("$base", f.Basement ? 1 : 0);
            cmd.Parameters.AddWithValue("$b", DbVal(f.B));
            cmd.Parameters.AddWithValue("$l", DbVal(f.L));
            cmd.Parameters.AddWithValue("$db", DbVal(f.Db));
            cmd.Parameters.AddWithValue("$d1", DbVal(f.D1));
            cmd.Parameters.AddWithValue("$h", DbVal(f.H));
            cmd.Parameters.AddWithValue("$alfa", DbVal(f.AlfaDeg));
            cmd.Parameters.AddWithValue("$hs", DbVal(f.Hs));
            cmd.Parameters.AddWithValue("$hcf", DbVal(f.Hcf));
            cmd.Parameters.AddWithValue("$ycf", DbVal(f.Ycf));
            cmd.Parameters.AddWithValue("$x", DbVal(f.X));
            cmd.Parameters.AddWithValue("$y", DbVal(f.Y));
            cmd.Parameters.AddWithValue("$fl", DbVal(f.Fl));
            cmd.Parameters.AddWithValue("$dl", DbVal(f.Dl));
            cmd.Parameters.AddWithValue("$nl", DbVal(f.Nl));
            cmd.Parameters.AddWithValue("$contour", f.ContourJson ?? "[]");
            cmd.Parameters.AddWithValue("$params", f.ParamsJson ?? "{}");
        }

        public void DeleteGroundFoundation(int foundationId)
        {
            if (UsedByGeology(foundation: foundationId)) throw new InvalidOperationException(Loc.S("GeoInUse"));
            using var tx = _connection.BeginTransaction();
            ExecNonQuery("DELETE FROM ground_piles WHERE foundation_id = $id", foundationId, tx);
            ExecNonQuery("DELETE FROM ground_foundation_loads WHERE foundation_id = $id", foundationId, tx);
            ExecNonQuery("DELETE FROM ground_foundations WHERE id = $id", foundationId, tx);
            tx.Commit();
        }

        public List<GroundFoundationLoad> GetGroundFoundationLoads(int foundationId)
        {
            var list = new List<GroundFoundationLoad>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, foundation_id, num, name, n, mx, my, qx, qy, q,
                       nc, mxc, myc, qxc, qyc, in_foot, is_governing, source_meta_json
                FROM ground_foundation_loads WHERE foundation_id = $fid ORDER BY num, id
                """;
            cmd.Parameters.AddWithValue("$fid", foundationId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundFoundationLoad
                {
                    Id = r.GetInt32(0),
                    FoundationId = r.GetInt32(1),
                    Num = r.GetInt32(2),
                    Name = r.GetString(3),
                    N = r.GetDouble(4),
                    Mx = r.GetDouble(5),
                    My = r.GetDouble(6),
                    Qx = r.GetDouble(7),
                    Qy = r.GetDouble(8),
                    Q = r.GetDouble(9),
                    Nc = r.GetDouble(10),
                    Mxc = r.GetDouble(11),
                    Myc = r.GetDouble(12),
                    Qxc = r.GetDouble(13),
                    Qyc = r.GetDouble(14),
                    InFoot = r.GetInt32(15) != 0,
                    IsGoverning = r.GetInt32(16) != 0,
                    SourceMetaJson = r.GetString(17)
                });
            }
            return list;
        }

        public int InsertGroundFoundationLoad(GroundFoundationLoad load)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_foundation_loads (foundation_id, num, name, n, mx, my, qx, qy, q,
                                                     nc, mxc, myc, qxc, qyc, in_foot, is_governing, source_meta_json)
                VALUES ($fid, $num, $name, $n, $mx, $my, $qx, $qy, $q,
                        $nc, $mxc, $myc, $qxc, $qyc, $inFoot, $isGov, $meta)
                """;
            BindLoadParams(cmd, load);
            cmd.ExecuteNonQuery();
            load.Id = LastInsertId();
            return load.Id;
        }

        public void UpdateGroundFoundationLoad(GroundFoundationLoad load)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE ground_foundation_loads
                SET foundation_id = $fid, num = $num, name = $name, n = $n, mx = $mx, my = $my, qx = $qx, qy = $qy, q = $q,
                    nc = $nc, mxc = $mxc, myc = $myc, qxc = $qxc, qyc = $qyc, in_foot = $inFoot, is_governing = $isGov, source_meta_json = $meta
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", load.Id);
            BindLoadParams(cmd, load);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Устанавливает единственное определяющее сочетание нагрузок для указанного фундамента.</summary>
        public void SetGroundGoverningLoad(int foundationId, int? loadId)
        {
            using var tx = _connection.BeginTransaction();
            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE ground_foundation_loads SET is_governing = CASE WHEN id = $id THEN 1 ELSE 0 END WHERE foundation_id = $fid";
                cmd.Parameters.AddWithValue("$fid", foundationId);
                cmd.Parameters.AddWithValue("$id", loadId ?? -1);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        static void BindLoadParams(SqliteCommand cmd, GroundFoundationLoad l)
        {
            cmd.Parameters.AddWithValue("$fid", l.FoundationId);
            cmd.Parameters.AddWithValue("$num", l.Num);
            cmd.Parameters.AddWithValue("$name", l.Name ?? "");
            cmd.Parameters.AddWithValue("$n", l.N);
            cmd.Parameters.AddWithValue("$mx", l.Mx);
            cmd.Parameters.AddWithValue("$my", l.My);
            cmd.Parameters.AddWithValue("$qx", l.Qx);
            cmd.Parameters.AddWithValue("$qy", l.Qy);
            cmd.Parameters.AddWithValue("$q", l.Q);
            cmd.Parameters.AddWithValue("$nc", l.Nc);
            cmd.Parameters.AddWithValue("$mxc", l.Mxc);
            cmd.Parameters.AddWithValue("$myc", l.Myc);
            cmd.Parameters.AddWithValue("$qxc", l.Qxc);
            cmd.Parameters.AddWithValue("$qyc", l.Qyc);
            cmd.Parameters.AddWithValue("$inFoot", l.InFoot ? 1 : 0);
            cmd.Parameters.AddWithValue("$isGov", l.IsGoverning ? 1 : 0);
            cmd.Parameters.AddWithValue("$meta", l.SourceMetaJson ?? "{}");
        }

        public void DeleteGroundFoundationLoad(int loadId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM ground_foundation_loads WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", loadId);
            cmd.ExecuteNonQuery();
        }

        public List<GroundPile> GetGroundPiles(int foundationId)
        {
            var list = new List<GroundPile>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, foundation_id, num, name, x, y, pile_type, section_shape, size_a, size_b,
                       length_m, z_head, z_tip, concrete_grade, working_mode, gamma_c, gamma_cr, gamma_cf, params_json
                FROM ground_piles WHERE foundation_id = $fid ORDER BY num, id
                """;
            cmd.Parameters.AddWithValue("$fid", foundationId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundPile
                {
                    Id = r.GetInt32(0),
                    FoundationId = r.GetInt32(1),
                    Num = r.GetInt32(2),
                    Name = r.GetString(3),
                    X = r.GetDouble(4),
                    Y = r.GetDouble(5),
                    PileType = GroundEnumCodes.ParsePileType(r.GetString(6)),
                    SectionShape = GroundEnumCodes.ParsePileSectionShape(r.GetString(7)),
                    SizeA = r.GetDouble(8),
                    SizeB = r.GetDouble(9),
                    LengthM = r.GetDouble(10),
                    ZHead = GetNullableDouble(r, 11),
                    ZTip = GetNullableDouble(r, 12),
                    ConcreteGrade = r.GetString(13),
                    WorkingMode = GroundEnumCodes.ParsePileWorkingMode(r.GetString(14)),
                    GammaC = r.GetDouble(15),
                    GammaCr = r.GetDouble(16),
                    GammaCf = r.GetDouble(17),
                    ParamsJson = r.GetString(18)
                });
            }
            return list;
        }

        public int InsertGroundPile(GroundPile pile)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_piles (foundation_id, num, name, x, y, pile_type, section_shape, size_a, size_b,
                                          length_m, z_head, z_tip, concrete_grade, working_mode, gamma_c, gamma_cr, gamma_cf, params_json)
                VALUES ($fid, $num, $name, $x, $y, $pt, $ss, $a, $b, $len, $zh, $zt, $cg, $wm, $gc, $gcr, $gcf, $params)
                """;
            BindPileParams(cmd, pile);
            cmd.ExecuteNonQuery();
            pile.Id = LastInsertId();
            return pile.Id;
        }

        public void UpdateGroundPile(GroundPile pile)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE ground_piles
                SET foundation_id = $fid, num = $num, name = $name, x = $x, y = $y, pile_type = $pt,
                    section_shape = $ss, size_a = $a, size_b = $b, length_m = $len, z_head = $zh, z_tip = $zt,
                    concrete_grade = $cg, working_mode = $wm, gamma_c = $gc, gamma_cr = $gcr, gamma_cf = $gcf, params_json = $params
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", pile.Id);
            BindPileParams(cmd, pile);
            cmd.ExecuteNonQuery();
        }

        static void BindPileParams(SqliteCommand cmd, GroundPile p)
        {
            cmd.Parameters.AddWithValue("$fid", p.FoundationId);
            cmd.Parameters.AddWithValue("$num", p.Num);
            cmd.Parameters.AddWithValue("$name", p.Name ?? "");
            cmd.Parameters.AddWithValue("$x", p.X);
            cmd.Parameters.AddWithValue("$y", p.Y);
            cmd.Parameters.AddWithValue("$pt", p.PileType.ToDbCode());
            cmd.Parameters.AddWithValue("$ss", p.SectionShape.ToDbCode());
            cmd.Parameters.AddWithValue("$a", p.SizeA);
            cmd.Parameters.AddWithValue("$b", p.SizeB);
            cmd.Parameters.AddWithValue("$len", p.LengthM);
            cmd.Parameters.AddWithValue("$zh", DbVal(p.ZHead));
            cmd.Parameters.AddWithValue("$zt", DbVal(p.ZTip));
            cmd.Parameters.AddWithValue("$cg", p.ConcreteGrade ?? "");
            cmd.Parameters.AddWithValue("$wm", p.WorkingMode.ToDbCode());
            cmd.Parameters.AddWithValue("$gc", p.GammaC);
            cmd.Parameters.AddWithValue("$gcr", p.GammaCr);
            cmd.Parameters.AddWithValue("$gcf", p.GammaCf);
            cmd.Parameters.AddWithValue("$params", p.ParamsJson ?? "{}");
        }

        public void DeleteGroundPile(int pileId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM ground_piles WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", pileId);
            cmd.ExecuteNonQuery();
        }

        public void ReplaceGroundPiles(int foundationId, IReadOnlyList<GroundPile> piles)
        {
            using var tx = _connection.BeginTransaction();
            ExecNonQuery("DELETE FROM ground_piles WHERE foundation_id = $id", foundationId, tx);
            for (var i = 0; i < piles.Count; i++)
            {
                var p = piles[i];
                p.FoundationId = foundationId;
                p.Num = p.Num > 0 ? p.Num : i + 1;
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO ground_piles (foundation_id, num, name, x, y, pile_type, section_shape, size_a, size_b,
                                              length_m, z_head, z_tip, concrete_grade, working_mode, gamma_c, gamma_cr, gamma_cf, params_json)
                    VALUES ($fid, $num, $name, $x, $y, $pt, $ss, $a, $b, $len, $zh, $zt, $cg, $wm, $gc, $gcr, $gcf, $params)
                    """;
                BindPileParams(cmd, p);
                cmd.ExecuteNonQuery();
                p.Id = LastInsertId(tx);
            }
            tx.Commit();
        }

        #endregion

        #region ground_calc_results

        public List<GroundCalcResult> GetGroundCalcResults(int siteId)
        {
            var list = new List<GroundCalcResult>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, site_id, target_type, target_id, calc_kind, name, created_at, input_snapshot_json, result_json
                FROM ground_calc_results WHERE site_id = $siteId ORDER BY id
                """;
            cmd.Parameters.AddWithValue("$siteId", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundCalcResult
                {
                    Id = r.GetInt32(0),
                    SiteId = r.GetInt32(1),
                    TargetType = GroundEnumCodes.ParseCalcTargetType(r.GetString(2)),
                    TargetId = r.GetInt32(3),
                    CalcKind = GroundEnumCodes.ParseCalcKind(r.GetString(4)),
                    Name = r.GetString(5),
                    CreatedAt = r.GetString(6),
                    InputSnapshotJson = r.GetString(7),
                    ResultJson = r.GetString(8)
                });
            }
            return list;
        }

        public int InsertGroundCalcResult(GroundCalcResult res)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ground_calc_results (site_id, target_type, target_id, calc_kind, name, input_snapshot_json, result_json)
                VALUES ($siteId, $tt, $tid, $kind, $name, $snap, $res)
                """;
            cmd.Parameters.AddWithValue("$siteId", res.SiteId);
            cmd.Parameters.AddWithValue("$tt", res.TargetType.ToDbCode());
            cmd.Parameters.AddWithValue("$tid", res.TargetId);
            cmd.Parameters.AddWithValue("$kind", res.CalcKind.ToDbCode());
            cmd.Parameters.AddWithValue("$name", res.Name ?? "");
            cmd.Parameters.AddWithValue("$snap", res.InputSnapshotJson ?? "{}");
            cmd.Parameters.AddWithValue("$res", res.ResultJson ?? "{}");
            cmd.ExecuteNonQuery();
            res.Id = LastInsertId();
            return res.Id;
        }

        public void DeleteGroundCalcResult(int resultId)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM ground_calc_results WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", resultId);
            cmd.ExecuteNonQuery();
        }

        #endregion

        #region Пакетные операции и лёгкие выборки для дерева

        public List<GroundPlanningVertex> GetGroundPlanningVerticesBySite(int siteId)
        {
            var list = new List<GroundPlanningVertex>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT v.id, v.structure_id, v.kind, v.x, v.y, v.z, v.ring_index
                FROM ground_planning_vertices v
                JOIN ground_structures s ON s.id = v.structure_id
                WHERE s.site_id = $siteId
                ORDER BY v.structure_id, v.kind, v.id
                """;
            cmd.Parameters.AddWithValue("$siteId", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundPlanningVertex
                {
                    Id = r.GetInt32(0),
                    StructureId = r.GetInt32(1),
                    RingIndex = r.GetInt32(6),
                    Kind = GroundEnumCodes.ParsePlanningKind(r.GetString(2)),
                    X = r.GetDouble(3),
                    Y = r.GetDouble(4),
                    Z = r.GetDouble(5)
                });
            }
            return list;
        }

        public List<GroundFoundationLoad> GetGroundFoundationLoadsBySite(int siteId)
        {
            var list = new List<GroundFoundationLoad>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT l.id, l.foundation_id, l.num, l.name, l.n, l.mx, l.my, l.qx, l.qy, l.q,
                       l.nc, l.mxc, l.myc, l.qxc, l.qyc, l.in_foot, l.is_governing, l.source_meta_json
                FROM ground_foundation_loads l
                JOIN ground_foundations f ON f.id = l.foundation_id
                JOIN ground_structures s ON s.id = f.structure_id
                WHERE s.site_id = $siteId
                ORDER BY l.foundation_id, l.num, l.id
                """;
            cmd.Parameters.AddWithValue("$siteId", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundFoundationLoad
                {
                    Id = r.GetInt32(0),
                    FoundationId = r.GetInt32(1),
                    Num = r.GetInt32(2),
                    Name = r.GetString(3),
                    N = r.GetDouble(4),
                    Mx = r.GetDouble(5),
                    My = r.GetDouble(6),
                    Qx = r.GetDouble(7),
                    Qy = r.GetDouble(8),
                    Q = r.GetDouble(9),
                    Nc = r.GetDouble(10),
                    Mxc = r.GetDouble(11),
                    Myc = r.GetDouble(12),
                    Qxc = r.GetDouble(13),
                    Qyc = r.GetDouble(14),
                    InFoot = r.GetInt32(15) != 0,
                    IsGoverning = r.GetInt32(16) != 0,
                    SourceMetaJson = r.GetString(17)
                });
            }
            return list;
        }

        public List<GroundPile> GetGroundPilesBySite(int siteId)
        {
            var list = new List<GroundPile>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT p.id, p.foundation_id, p.num, p.name, p.x, p.y, p.pile_type, p.section_shape, p.size_a, p.size_b,
                       p.length_m, p.z_head, p.z_tip, p.concrete_grade, p.working_mode, p.gamma_c, p.gamma_cr, p.gamma_cf, p.params_json
                FROM ground_piles p
                JOIN ground_foundations f ON f.id = p.foundation_id
                JOIN ground_structures s ON s.id = f.structure_id
                WHERE s.site_id = $siteId
                ORDER BY p.foundation_id, p.num, p.id
                """;
            cmd.Parameters.AddWithValue("$siteId", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new GroundPile
                {
                    Id = r.GetInt32(0),
                    FoundationId = r.GetInt32(1),
                    Num = r.GetInt32(2),
                    Name = r.GetString(3),
                    X = r.GetDouble(4),
                    Y = r.GetDouble(5),
                    PileType = GroundEnumCodes.ParsePileType(r.GetString(6)),
                    SectionShape = GroundEnumCodes.ParsePileSectionShape(r.GetString(7)),
                    SizeA = r.GetDouble(8),
                    SizeB = r.GetDouble(9),
                    LengthM = r.GetDouble(10),
                    ZHead = GetNullableDouble(r, 11),
                    ZTip = GetNullableDouble(r, 12),
                    ConcreteGrade = r.GetString(13),
                    WorkingMode = GroundEnumCodes.ParsePileWorkingMode(r.GetString(14)),
                    GammaC = r.GetDouble(15),
                    GammaCr = r.GetDouble(16),
                    GammaCf = r.GetDouble(17),
                    ParamsJson = r.GetString(18)
                });
            }
            return list;
        }

        Dictionary<int, int> ReadCounts(string sql, string paramName, int paramVal)
        {
            var dict = new Dictionary<int, int>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue(paramName, paramVal);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                dict[r.GetInt32(0)] = r.GetInt32(1);
            return dict;
        }

        public Dictionary<int, int> GetGroundPlanningCountsBySite(int siteId) =>
            ReadCounts("""
                SELECT structure_id, SUM(n)
                FROM (
                    SELECT v.structure_id, MAX(COUNT(*) FILTER (WHERE v.kind = 'red'),
                                               COUNT(*) FILTER (WHERE v.kind = 'black')) AS n
                    FROM ground_planning_vertices v
                    JOIN ground_structures s ON s.id = v.structure_id
                    WHERE s.site_id = $siteId
                    GROUP BY v.structure_id, v.ring_index, v.x, v.y
                )
                GROUP BY structure_id
                """, "$siteId", siteId);

        public Dictionary<int, int> GetGroundFoundationCountsBySite(int siteId) =>
            ReadCounts("""
                SELECT f.structure_id, COUNT(*)
                FROM ground_foundations f
                JOIN ground_structures s ON s.id = f.structure_id
                WHERE s.site_id = $siteId
                GROUP BY f.structure_id
                """, "$siteId", siteId);

        public List<GroundFoundation> GetGroundFoundationsLimited(int structureId, int limit)
        {
            var list = new List<GroundFoundation>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, structure_id, num, name, kind, basement, b, l, db, d1, h, alfa_deg,
                       hs, hcf, ycf, x, y, fl, dl, nl, contour_json, params_json
                FROM ground_foundations WHERE structure_id = $sid ORDER BY num, id LIMIT $limit
                """;
            cmd.Parameters.AddWithValue("$sid", structureId);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(ReadFoundation(r));
            return list;
        }

        public Dictionary<int, int> GetGroundLoadCountsByStructure(int structureId) =>
            ReadCounts("""
                SELECT l.foundation_id, COUNT(*)
                FROM ground_foundation_loads l
                JOIN ground_foundations f ON f.id = l.foundation_id
                WHERE f.structure_id = $sid
                GROUP BY l.foundation_id
                """, "$sid", structureId);

        public Dictionary<int, int> GetGroundPileCountsByStructure(int structureId) =>
            ReadCounts("""
                SELECT p.foundation_id, COUNT(*)
                FROM ground_piles p
                JOIN ground_foundations f ON f.id = p.foundation_id
                WHERE f.structure_id = $sid
                GROUP BY p.foundation_id
                """, "$sid", structureId);

        /// <summary>Пакетно вставляет площадку, импортированную из ЛИРА .sld, в одной SQLite-транзакции с переиспользованием команд.</summary>
        public int InsertGroundSldSiteBulk(SldMappedSite mapped)
        {
            var existingSites = GetGroundSites();
            if (mapped.Site.Num <= 0)
                mapped.Site.Num = existingSites.Count == 0 ? 1 : existingSites.Max(s => s.Num) + 1;

            using var tx = _connection.BeginTransaction();

            using (var siteCmd = _connection.CreateCommand())
            {
                siteCmd.Transaction = tx;
                siteCmd.CommandText = """
                    INSERT INTO ground_sites (num, name, description, interp_strategy, idw_power, s3_dz,
                                              dxf_offset_x, dxf_offset_y, dxf_scale, dxf_rotation, sld_meta_json)
                    VALUES ($num, $name, $desc, $strat, $power, $dz, $ox, $oy, $scale, $rot, $meta)
                    """;
                siteCmd.Parameters.AddWithValue("$num", mapped.Site.Num);
                siteCmd.Parameters.AddWithValue("$name", mapped.Site.Name);
                siteCmd.Parameters.AddWithValue("$desc", mapped.Site.Description);
                siteCmd.Parameters.AddWithValue("$strat", (int)mapped.Site.InterpStrategy);
                siteCmd.Parameters.AddWithValue("$power", mapped.Site.IdwPower);
                siteCmd.Parameters.AddWithValue("$dz", mapped.Site.S3Dz);
                siteCmd.Parameters.AddWithValue("$ox", mapped.Site.DxfOffsetX);
                siteCmd.Parameters.AddWithValue("$oy", mapped.Site.DxfOffsetY);
                siteCmd.Parameters.AddWithValue("$scale", mapped.Site.DxfScale);
                siteCmd.Parameters.AddWithValue("$rot", mapped.Site.DxfRotation);
                siteCmd.Parameters.AddWithValue("$meta", mapped.Site.SldMetaJson ?? "{}");
                siteCmd.ExecuteNonQuery();
                mapped.Site.Id = LastInsertId(tx);
            }

            var siteId = mapped.Site.Id;

            using var lastIdCmd = _connection.CreateCommand();
            lastIdCmd.Transaction = tx;
            lastIdCmd.CommandText = "SELECT last_insert_rowid()";

            // ИГЭ
            var igeIdMap = new Dictionary<int, int>(mapped.Iges.Count);
            using (var igeCmd = _connection.CreateCommand())
            {
                igeCmd.Transaction = tx;
                igeCmd.CommandText = """
                    INSERT INTO ground_iges (site_id, num, code, ground_type, ground_type_idx,
                                             ro_ii, fi_ii, c_ii, e, nu, ys, ke, il, r0,
                                             w_saturation, color, description, sp24_props_json)
                    VALUES ($siteId, $num, $code, $gt, $gti, $ro, $fi, $c, $e, $nu, $ys, $ke, $il, $r0,
                            $ws, $color, $desc, $sp24)
                    """;
                var pSite = igeCmd.Parameters.Add("$siteId", SqliteType.Integer);
                var pNum = igeCmd.Parameters.Add("$num", SqliteType.Integer);
                var pCode = igeCmd.Parameters.Add("$code", SqliteType.Text);
                var pGt = igeCmd.Parameters.Add("$gt", SqliteType.Text);
                var pGti = igeCmd.Parameters.Add("$gti", SqliteType.Integer);
                var pRo = igeCmd.Parameters.Add("$ro", SqliteType.Real);
                var pFi = igeCmd.Parameters.Add("$fi", SqliteType.Real);
                var pC = igeCmd.Parameters.Add("$c", SqliteType.Real);
                var pE = igeCmd.Parameters.Add("$e", SqliteType.Real);
                var pNu = igeCmd.Parameters.Add("$nu", SqliteType.Real);
                var pYs = igeCmd.Parameters.Add("$ys", SqliteType.Real);
                var pKe = igeCmd.Parameters.Add("$ke", SqliteType.Real);
                var pIl = igeCmd.Parameters.Add("$il", SqliteType.Real);
                var pR0 = igeCmd.Parameters.Add("$r0", SqliteType.Real);
                var pWs = igeCmd.Parameters.Add("$ws", SqliteType.Integer);
                var pColor = igeCmd.Parameters.Add("$color", SqliteType.Text);
                var pDesc = igeCmd.Parameters.Add("$desc", SqliteType.Text);
                var pSp24 = igeCmd.Parameters.Add("$sp24", SqliteType.Text);
                igeCmd.Prepare();

                foreach (var ige in mapped.Iges)
                {
                    var oldId = ige.Id;
                    ige.SiteId = siteId;
                    pSite.Value = ige.SiteId;
                    pNum.Value = ige.Num;
                    pCode.Value = ige.Code;
                    pGt.Value = ige.GroundType;
                    pGti.Value = ige.GroundTypeIdx;
                    pRo.Value = DbVal(ige.RoII);
                    pFi.Value = DbVal(ige.FiII);
                    pC.Value = DbVal(ige.CII);
                    pE.Value = DbVal(ige.E);
                    pNu.Value = DbVal(ige.Nu);
                    pYs.Value = DbVal(ige.Ys);
                    pKe.Value = DbVal(ige.Ke);
                    pIl.Value = DbVal(ige.IL);
                    pR0.Value = DbVal(ige.R0);
                    pWs.Value = ige.WSaturation ? 1 : 0;
                    pColor.Value = ige.Color;
                    pDesc.Value = ige.Description;
                    pSp24.Value = ige.Sp24PropsJson ?? "{}";
                    igeCmd.ExecuteNonQuery();
                    ige.Id = (int)Convert.ToInt64(lastIdCmd.ExecuteScalar());
                    igeIdMap[oldId] = ige.Id;
                }
            }

            // Скважины и слои
            using (var boreCmd = _connection.CreateCommand())
            using (var layerCmd = _connection.CreateCommand())
            {
                boreCmd.Transaction = tx;
                boreCmd.CommandText = """
                    INSERT INTO ground_bores (site_id, num, name, x, y, z_top, wl, dz, description)
                    VALUES ($siteId, $num, $name, $x, $y, $zTop, $wl, $dz, $desc)
                    """;
                var bpSite = boreCmd.Parameters.Add("$siteId", SqliteType.Integer);
                var bpNum = boreCmd.Parameters.Add("$num", SqliteType.Integer);
                var bpName = boreCmd.Parameters.Add("$name", SqliteType.Text);
                var bpX = boreCmd.Parameters.Add("$x", SqliteType.Real);
                var bpY = boreCmd.Parameters.Add("$y", SqliteType.Real);
                var bpZ = boreCmd.Parameters.Add("$zTop", SqliteType.Real);
                var bpWl = boreCmd.Parameters.Add("$wl", SqliteType.Real);
                var bpDz = boreCmd.Parameters.Add("$dz", SqliteType.Real);
                var bpDesc = boreCmd.Parameters.Add("$desc", SqliteType.Text);
                boreCmd.Prepare();

                layerCmd.Transaction = tx;
                layerCmd.CommandText = """
                    INSERT INTO ground_bore_layers (bore_id, sort_order, ige_id, depth_from, depth_to, description, props_json)
                    VALUES ($boreId, $order, $igeId, $from, $to, $desc, $props)
                    """;
                var lpBore = layerCmd.Parameters.Add("$boreId", SqliteType.Integer);
                var lpOrder = layerCmd.Parameters.Add("$order", SqliteType.Integer);
                var lpIge = layerCmd.Parameters.Add("$igeId", SqliteType.Integer);
                var lpFrom = layerCmd.Parameters.Add("$from", SqliteType.Real);
                var lpTo = layerCmd.Parameters.Add("$to", SqliteType.Real);
                var lpDesc = layerCmd.Parameters.Add("$desc", SqliteType.Text);
                var lpProps = layerCmd.Parameters.Add("$props", SqliteType.Text);
                layerCmd.Prepare();

                foreach (var bore in mapped.Bores)
                {
                    bore.SiteId = siteId;
                    bpSite.Value = bore.SiteId;
                    bpNum.Value = bore.Num;
                    bpName.Value = bore.Name;
                    bpX.Value = bore.X;
                    bpY.Value = bore.Y;
                    bpZ.Value = bore.ZTop;
                    bpWl.Value = DbVal(bore.Wl);
                    bpDz.Value = bore.Dz;
                    bpDesc.Value = bore.Description;
                    boreCmd.ExecuteNonQuery();
                    bore.Id = (int)Convert.ToInt64(lastIdCmd.ExecuteScalar());

                    for (var i = 0; i < bore.Layers.Count; i++)
                    {
                        var l = bore.Layers[i];
                        l.BoreId = bore.Id;
                        l.SortOrder = i;
                        l.IgeId = igeIdMap.GetValueOrDefault(l.IgeId, l.IgeId);
                        lpBore.Value = bore.Id;
                        lpOrder.Value = i;
                        lpIge.Value = l.IgeId;
                        lpFrom.Value = l.DepthFrom;
                        lpTo.Value = l.DepthTo;
                        lpDesc.Value = l.Description ?? "";
                        lpProps.Value = l.PropsJson ?? "{}";
                        layerCmd.ExecuteNonQuery();
                        l.Id = (int)Convert.ToInt64(lastIdCmd.ExecuteScalar());
                    }
                }
            }

            // Сооружение
            int stId;
            using (var stCmd = _connection.CreateCommand())
            {
                stCmd.Transaction = tx;
                mapped.Structure.SiteId = siteId;
                stCmd.CommandText = """
                    INSERT INTO ground_structures (site_id, num, name, description, flex_type, length, height, null_level)
                    VALUES ($siteId, $num, $name, $desc, $flex, $len, $h, $nullLvl)
                    """;
                stCmd.Parameters.AddWithValue("$siteId", mapped.Structure.SiteId);
                stCmd.Parameters.AddWithValue("$num", mapped.Structure.Num);
                stCmd.Parameters.AddWithValue("$name", mapped.Structure.Name);
                stCmd.Parameters.AddWithValue("$desc", mapped.Structure.Description ?? "");
                stCmd.Parameters.AddWithValue("$flex", mapped.Structure.FlexType);
                stCmd.Parameters.AddWithValue("$len", DbVal(mapped.Structure.Length));
                stCmd.Parameters.AddWithValue("$h", DbVal(mapped.Structure.Height));
                stCmd.Parameters.AddWithValue("$nullLvl", DbVal(mapped.Structure.NullLevel));
                stCmd.ExecuteNonQuery();
                stId = LastInsertId(tx);
                mapped.Structure.Id = stId;
            }

            // Фундаменты (пакетно, переиспользуемая команда)
            var fIdMap = new Dictionary<int, int>(mapped.Foundations.Count);
            using (var fCmd = _connection.CreateCommand())
            {
                fCmd.Transaction = tx;
                fCmd.CommandText = """
                    INSERT INTO ground_foundations (structure_id, num, name, kind, basement, b, l, db, d1, h, alfa_deg,
                                                    hs, hcf, ycf, x, y, fl, dl, nl, contour_json, params_json)
                    VALUES ($sid, $num, $name, $kind, $base, $b, $l, $db, $d1, $h, $alfa,
                            $hs, $hcf, $ycf, $x, $y, $fl, $dl, $nl, $contour, $params)
                    """;
                var fpSid = fCmd.Parameters.Add("$sid", SqliteType.Integer);
                var fpNum = fCmd.Parameters.Add("$num", SqliteType.Integer);
                var fpName = fCmd.Parameters.Add("$name", SqliteType.Text);
                var fpKind = fCmd.Parameters.Add("$kind", SqliteType.Text);
                var fpBase = fCmd.Parameters.Add("$base", SqliteType.Integer);
                var fpB = fCmd.Parameters.Add("$b", SqliteType.Real);
                var fpL = fCmd.Parameters.Add("$l", SqliteType.Real);
                var fpDb = fCmd.Parameters.Add("$db", SqliteType.Real);
                var fpD1 = fCmd.Parameters.Add("$d1", SqliteType.Real);
                var fpH = fCmd.Parameters.Add("$h", SqliteType.Real);
                var fpAlfa = fCmd.Parameters.Add("$alfa", SqliteType.Real);
                var fpHs = fCmd.Parameters.Add("$hs", SqliteType.Real);
                var fpHcf = fCmd.Parameters.Add("$hcf", SqliteType.Real);
                var fpYcf = fCmd.Parameters.Add("$ycf", SqliteType.Real);
                var fpX = fCmd.Parameters.Add("$x", SqliteType.Real);
                var fpY = fCmd.Parameters.Add("$y", SqliteType.Real);
                var fpFl = fCmd.Parameters.Add("$fl", SqliteType.Real);
                var fpDl = fCmd.Parameters.Add("$dl", SqliteType.Real);
                var fpNl = fCmd.Parameters.Add("$nl", SqliteType.Real);
                var fpContour = fCmd.Parameters.Add("$contour", SqliteType.Text);
                var fpParams = fCmd.Parameters.Add("$params", SqliteType.Text);
                fCmd.Prepare();

                foreach (var f in mapped.Foundations)
                {
                    var oldId = f.Id;
                    f.StructureId = stId;
                    fpSid.Value = f.StructureId;
                    fpNum.Value = f.Num;
                    fpName.Value = f.Name;
                    fpKind.Value = f.Kind.ToDbCode();
                    fpBase.Value = f.Basement ? 1 : 0;
                    fpB.Value = DbVal(f.B);
                    fpL.Value = DbVal(f.L);
                    fpDb.Value = DbVal(f.Db);
                    fpD1.Value = DbVal(f.D1);
                    fpH.Value = DbVal(f.H);
                    fpAlfa.Value = DbVal(f.AlfaDeg);
                    fpHs.Value = DbVal(f.Hs);
                    fpHcf.Value = DbVal(f.Hcf);
                    fpYcf.Value = DbVal(f.Ycf);
                    fpX.Value = DbVal(f.X);
                    fpY.Value = DbVal(f.Y);
                    fpFl.Value = DbVal(f.Fl);
                    fpDl.Value = DbVal(f.Dl);
                    fpNl.Value = DbVal(f.Nl);
                    fpContour.Value = f.ContourJson ?? "[]";
                    fpParams.Value = f.ParamsJson ?? "{}";
                    fCmd.ExecuteNonQuery();
                    f.Id = (int)Convert.ToInt64(lastIdCmd.ExecuteScalar());
                    fIdMap[oldId] = f.Id;
                }
            }

            // Нагрузки (пакетно, переиспользуемая команда)
            using (var lCmd = _connection.CreateCommand())
            {
                lCmd.Transaction = tx;
                lCmd.CommandText = """
                    INSERT INTO ground_foundation_loads (foundation_id, num, name, n, mx, my, qx, qy, q,
                                                         nc, mxc, myc, qxc, qyc, in_foot, is_governing, source_meta_json)
                    VALUES ($fid, $num, $name, $n, $mx, $my, $qx, $qy, $q,
                            $nc, $mxc, $myc, $qxc, $qyc, $inFoot, $isGov, $meta)
                    """;
                var lpFid = lCmd.Parameters.Add("$fid", SqliteType.Integer);
                var lpNum = lCmd.Parameters.Add("$num", SqliteType.Integer);
                var lpName = lCmd.Parameters.Add("$name", SqliteType.Text);
                var lpN = lCmd.Parameters.Add("$n", SqliteType.Real);
                var lpMx = lCmd.Parameters.Add("$mx", SqliteType.Real);
                var lpMy = lCmd.Parameters.Add("$my", SqliteType.Real);
                var lpQx = lCmd.Parameters.Add("$qx", SqliteType.Real);
                var lpQy = lCmd.Parameters.Add("$qy", SqliteType.Real);
                var lpQ = lCmd.Parameters.Add("$q", SqliteType.Real);
                var lpNc = lCmd.Parameters.Add("$nc", SqliteType.Real);
                var lpMxc = lCmd.Parameters.Add("$mxc", SqliteType.Real);
                var lpMyc = lCmd.Parameters.Add("$myc", SqliteType.Real);
                var lpQxc = lCmd.Parameters.Add("$qxc", SqliteType.Real);
                var lpQyc = lCmd.Parameters.Add("$qyc", SqliteType.Real);
                var lpInFoot = lCmd.Parameters.Add("$inFoot", SqliteType.Integer);
                var lpIsGov = lCmd.Parameters.Add("$isGov", SqliteType.Integer);
                var lpMeta = lCmd.Parameters.Add("$meta", SqliteType.Text);
                lCmd.Prepare();

                foreach (var l in mapped.Loads)
                {
                    l.FoundationId = fIdMap.GetValueOrDefault(l.FoundationId, l.FoundationId);
                    lpFid.Value = l.FoundationId;
                    lpNum.Value = l.Num;
                    lpName.Value = l.Name ?? "";
                    lpN.Value = l.N;
                    lpMx.Value = l.Mx;
                    lpMy.Value = l.My;
                    lpQx.Value = l.Qx;
                    lpQy.Value = l.Qy;
                    lpQ.Value = l.Q;
                    lpNc.Value = l.Nc;
                    lpMxc.Value = l.Mxc;
                    lpMyc.Value = l.Myc;
                    lpQxc.Value = l.Qxc;
                    lpQyc.Value = l.Qyc;
                    lpInFoot.Value = l.InFoot ? 1 : 0;
                    lpIsGov.Value = l.IsGoverning ? 1 : 0;
                    lpMeta.Value = l.SourceMetaJson ?? "{}";
                    lCmd.ExecuteNonQuery();
                    l.Id = (int)Convert.ToInt64(lastIdCmd.ExecuteScalar());
                }
            }

            // Обновляем отпечаток геометрии под реальные ID SQLite, чтобы экспорт без правок сохранял TrailingData.
            mapped.Meta.GeometryFingerprint = SldSiteMapper.ComputeGeometryFingerprint(mapped);
            mapped.Site.SldMetaJson = JsonSerializer.Serialize(mapped.Meta);
            using (var updCmd = _connection.CreateCommand())
            {
                updCmd.Transaction = tx;
                updCmd.CommandText = "UPDATE ground_sites SET sld_meta_json = $meta WHERE id = $id";
                updCmd.Parameters.AddWithValue("$meta", mapped.Site.SldMetaJson);
                updCmd.Parameters.AddWithValue("$id", siteId);
                updCmd.ExecuteNonQuery();
            }

            tx.Commit();
            GroundSites.Add(mapped.Site);
            return siteId;
        }

        #endregion
    }
}
