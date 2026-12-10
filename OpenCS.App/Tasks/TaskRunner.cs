using System.Collections.Generic;
using CScore;
using CScore.ParametricRc;
using OpenCS.Utilites;

namespace OpenCS.Tasks
{
   /// <summary>
   /// Диспетчер расчётных задач: выбирает обработчик по Kind и запускает расчёт.
   /// </summary>
   public static class TaskRunner
   {
      static readonly Dictionary<string, ITaskHandler> Handlers = new()
      {
         ["strain_state"]         = new StrainStateHandler(),
         ["fire_r_check"]         = new FireRCheckHandler(),
         ["fire_r_check_batch"]   = new FireRCheckBatchHandler(),
         ["fire_r_time"]          = new FireRTimeHandler(),
         ["fire_thermal_curvature"] = new FireThermalCurvatureHandler(),
         ["strain_state_batch"]   = new StrainStateBatchHandler(),
         ["load_history"]         = new LoadHistoryHandler(),
         ["limit_force"]          = new LimitForceHandler(),
         ["limit_moment"]         = new LimitMomentHandler(),
         ["limit_axial"]          = new LimitAxialHandler(),
         ["limit_force_batch"]    = new LimitForceBatchHandler(),
         ["limit_moment_batch"]   = new LimitMomentBatchHandler(),
         ["limit_axial_batch"]    = new LimitAxialBatchHandler(),
          ["strength_ndm_batch"]   = new StrengthNDMBatchHandler(),
          ["rebar_design"]         = new RebarDesignHandler(),
          ["rebar_design_batch"]   = new RebarDesignBatchHandler(),
          ["rc_check"]             = new RcCheckHandler(),
          ["shell_simpl_wa_sls"]    = new ShellSimplWaSlsHandler(),
          ["shell_simpl_wa_uls"]    = new ShellSimplWaUlsHandler(),
          ["shell_simpl_capri_sls"] = new ShellSimplCapriSlsHandler(),
          ["shell_simpl_capri_uls"] = new ShellSimplCapriUlsHandler(),
          ["shell_simpl_wa_sls_batch"]    = new ShellSimplWaSlsBatchHandler(),
          ["shell_simpl_wa_uls_batch"]    = new ShellSimplWaUlsBatchHandler(),
          ["shell_simpl_capri_sls_batch"] = new ShellSimplCapriSlsBatchHandler(),
          ["shell_simpl_capri_uls_batch"] = new ShellSimplCapriUlsBatchHandler(),
          ["shell_simpl_capri_design_uls"]       = new CapraMauryDesignUlsHandler(),
          ["shell_simpl_capri_design_uls_batch"] = new CapraMauryDesignUlsBatchHandler(),
          ["shell_simpl_capri_design_sls"]       = new CapraMauryDesignSlsHandler(),
          ["shell_simpl_capri_design_sls_batch"] = new CapraMauryDesignSlsBatchHandler(),
          ["shell_strain_state"]          = new ShellStrainHandler(),
          ["shell_strain_state_batch"]    = new ShellStrainBatchHandler(),
          ["shell_layered_uls"]          = new ShellLayeredUlsHandler(),
          ["shell_layered_uls_batch"]    = new ShellLayeredUlsBatchHandler(),
          ["shell_layered_sls"]          = new ShellLayeredSlsHandler(),
          ["shell_layered_sls_batch"]    = new ShellLayeredSlsBatchHandler(),
          ["prestress_loss"]              = new PrestressLossHandler(),
          ["steel_check"]                 = new SteelCheckHandler(),
          ["steel_central_compression"]   = new SteelCentralCompressionHandler(),
          ["steel_central_tension"]       = new SteelCentralTensionHandler(),
          ["steel_bending"]               = new SteelBendingHandler(),
          ["steel_compression_bending"]   = new SteelCompressionBendingHandler(),
          ["steel_tension_bending"]       = new SteelTensionBendingHandler(),
          ["steel_shear"]                 = new SteelShearHandler(),
          ["steel_constructive"]          = new SteelConstructiveHandler(),
          [SteelCheckBatchHandler.KindCode] = new SteelCheckBatchHandler(),
          ["torsion_bem"]                 = new TorsionBemHandler(),
          ["torsion_fem"]                 = new TorsionFemHandler(),
          ["cracking"]             = new CrackingHandler(),
          ["crack_width"]          = new CrackWidthHandler(),
         ["cracking_batch"]       = new CrackingBatchHandler(),
         ["crack_width_batch"]    = new CrackWidthBatchHandler(),
         ["total_curvature"]      = new TotalCurvatureHandler(),
         ["total_curvature_batch"] = new TotalCurvatureBatchHandler(),
         ["moment_curvature_biaxial"] = new MomentCurvatureBiaxialHandler(),
         ["opensees_section_moment_curvature"] = new OpenSeesSectionMomentCurvatureHandler(),
         ["opensees_section_interaction_nm"] = new OpenSeesSectionInteractionHandler(),
         ["opensees_section_interaction_n_mx_my"] = new OpenSeesSpatialInteractionHandler(),
         ["shear_inclined"]       = new ShearInclinedHandler(),
         ["shear_inclined_batch"] = new ShearInclinedBatchHandler(),
         ["punching"]             = new PunchingHandler(),
         ["punching_batch"]       = new PunchingBatchHandler(),
         ["sp63_normal"]           = new Sp63NormalHandler(),
         ["sp63_crack_width"]      = new Sp63CrackWidthHandler(),
         ["sp63_deflection"]       = new Sp63DeflectionHandler(),
         ["limit_surface"]         = new StrainSurfaceHandler(),
         ["crack_surface"]         = new StrainSurfaceHandler(),
         ["acrc_surface"]          = new StrainSurfaceHandler(),
       };

      /// <summary>Выполняет задачу. Никогда не бросает — ошибки в CalcResult.Status.</summary>
      public static CalcResult Run(CalcTask task, CrossSection section, LoadItem item,
                                   CalcSettings? settings = null, TaskRunContext? ctx = null)
      {
         settings ??= CalcSettings.Default;
         if (task.Kind == "steel_torsion")
             return new CalcResult
             {
                 TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
                 Created = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Status = "error",
                 DataJson = System.Text.Json.JsonSerializer.Serialize(new { error = OpenCS.Utilites.Loc.S("Sp16TorsionRemoved") })
             };
         var parametricRebarError = section is not null &&
            ParametricRebarApplicability.HasIdealizedLayer(section) &&
            !ParametricRebarApplicability.IsSupportedTaskKind(task.Kind)
            ? "idealized_rebar_task_not_supported" : null;
         if (parametricRebarError is not null)
         {
            return new CalcResult
            {
               TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
               Created = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
               Status = "not_applicable", DataJson = $"{{\"reason_code\":\"{parametricRebarError}\"}}"
            };
         }
         // Область ссылается на удалённый материал: без диаграмм она молча выпадает из
         // интегралов, и задача «успешно» считает сечение без неё (Кисп сотни и тысячи).
         var orphan = section?.Areas.FirstOrDefault(a =>
            CScore.MaterialArea.IsCalcActive(a) && a.Material == null && a.MaterialId > 0);
         if (orphan is not null)
         {
            return new CalcResult
            {
               TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
               Created = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Status = "error",
               DataJson = System.Text.Json.JsonSerializer.Serialize(new
               {
                  error = string.Format(OpenCS.Utilites.Loc.S("TaskAreaMaterialMissing"),
                     string.IsNullOrWhiteSpace(orphan.Tag) ? $"#{orphan.Id}" : orphan.Tag, orphan.MaterialId)
               })
            };
         }
         if (!Handlers.TryGetValue(task.Kind, out var handler))
         {
            return new CalcResult
            {
               TaskId   = task.Id,
               TaskKind = task.Kind,
               TaskTag  = task.Tag,
               Created  = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
               Status   = "error",
               DataJson = System.Text.Json.JsonSerializer.Serialize(new
               {
                  error = string.Format(OpenCS.Utilites.Loc.S("CalcTaskErrKind"), task.Kind),
                  reason_code = "unknown_kind"
               })
            };
         }
         return handler.Run(task, section!, item, settings, ctx);
      }

      /// <summary>Список зарегистрированных видов задач.</summary>
      public static IReadOnlyCollection<string> KindList => Handlers.Keys;
   }
}
