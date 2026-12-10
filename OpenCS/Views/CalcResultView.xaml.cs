using CScore;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Controls;

namespace OpenCS.Views
{
    public partial class CalcResultView : UserControl
    {
        SectionCutWindowService? _cutWindow;

    /// <summary>Показываемый результат (нужен общим панелям вложенных окон, например фильтру пакета).</summary>
    public CalcResult Result { get; }

    public CalcResultView(CalcResult result, AppViewModel app)
    {
        Result = result;
        var task = app.CalcTasks.FirstOrDefault(t => t.Id == result.TaskId);

        if (task?.Kind is "rebar_design" or "rebar_design_batch")
        {
            Content = new RebarDesignResultView(result, app, task);
            return;
        }

        if (task?.Kind == "opensees_section_moment_curvature")
        {
            Content = new OpenSeesSectionMomentCurvatureResultView(result);
            return;
        }

        if (task?.Kind == "opensees_section_interaction_n_mx_my")
        {
            Content = new OpenSeesSpatialInteractionResultView(result);
            return;
        }

        if (task?.Kind is "limit_surface" or "crack_surface" or "acrc_surface")
        {
            Content = new LimitSurfaceResultView(result, app, task);
            return;
        }

        if (task?.Kind == "punching")
        {
            Content = new PunchingResultView(result, app, task);
            return;
        }

        if (task?.Kind == "punching_batch")
        {
            Content = new PunchingBatchResultView(result, app, task);
            return;
        }

        if (task?.Kind == "prestress_loss")
        {
            Content = new PrestressLossResultView(result, app);
            return;
        }

        if (task?.Kind is "steel_check" or
            "steel_central_compression" or "steel_central_tension" or
            "steel_bending" or "steel_compression_bending" or
            "steel_tension_bending" or "steel_shear" or
            "steel_constructive" or
            // Удалённый вид: сохранённые ранее результаты (схема v1) остаются доступны для просмотра.
            "steel_torsion")
        {
            Content = new SteelCheckResultView(result.DataJson);
            return;
        }

        if (task?.Kind is "torsion_bem" or "torsion_fem")
        {
            Content = new TorsionResultView(result, app, task);
            return;
        }

        if (task?.Kind == "shear_inclined")
        {
            Content = new ShearInclinedResultView(result.DataJson);
            return;
        }

        if (task?.Kind == "steel_check_batch")
        {
            Content = new SteelCheckBatchResultView(result, app, task);
            return;
        }

        if (task?.Kind == "shear_inclined_batch")
        {
            Content = new ShearInclinedBatchResultView(result, app, task);
            return;
        }

        if (task?.Kind == "sp63_normal")
        {
            Content = new Sp63NormalResultView(result, task, app);
            return;
        }

        if (task?.Kind == "sp63_crack_width")
        {
            Content = new Sp63CrackWidthResultView(result, task, app);
            return;
        }

        if (task?.Kind == "sp63_deflection")
        {
            Content = new Sp63DeflectionResultView(result, task, app);
            return;
        }

        if (task?.Kind is "shell_simpl_capri_design_uls" or "shell_simpl_capri_design_sls")
        {
            Content = new CapraMauryDesignResultView(result, task);
            return;
        }

        if (task?.Kind is "shell_simpl_capri_design_uls_batch" or "shell_simpl_capri_design_sls_batch")
        {
            Content = new CapraMauryDesignBatchResultView(result, task, app);
            return;
        }

        if (task?.Kind is "fire_r_check" or "fire_r_check_batch" or "fire_r_time" or "fire_thermal_curvature"
            or "strain_state_batch"
            or "shell_simpl_wa_sls_batch" or "shell_simpl_wa_uls_batch"
            or "shell_simpl_capri_sls_batch" or "shell_simpl_capri_uls_batch"
            or "limit_force_batch" or "limit_moment_batch" or "limit_axial_batch"
            or "shell_strain_state_batch"
            or "shell_layered_uls_batch"
            or "shell_layered_sls_batch"
            or "strength_ndm_batch"
            or "cracking_batch" or "crack_width_batch" or "total_curvature_batch")
        {
            Content = task.Kind switch
            {
                "fire_r_check_batch"   => new FireRCheckBatchResultView(result, app, task),
                "fire_r_time"          => new FireRTimeResultView(result, app, task),
                "fire_thermal_curvature" => new FireThermalCurvatureResultView(result, app, task),
                "strain_state_batch"   => new StrainStateBatchResultView(result, app, task),
                "limit_force_batch" or "limit_moment_batch" or "limit_axial_batch"
                                       => new LimitForceBatchResultView(result, app, task),
                "strength_ndm_batch"   => new StrengthNDMBatchResultView(result, app, task),
                "shell_strain_state_batch" => new ShellStrainBatchResultView(result, app, task),
                "shell_layered_uls_batch"  => new ShellStrainBatchResultView(result, app, task),
                "shell_layered_sls_batch"  => new ShellLayeredSlsBatchResultView(result, app, task),
                "cracking_batch"       => new CrackingBatchResultView(result, app, task),
                "crack_width_batch"    => new CrackWidthBatchResultView(result, app, task),
                "total_curvature_batch" => new TotalCurvatureBatchResultView(result, app, task),
                _ when task.Kind.StartsWith("shell_simpl_") && task.Kind.EndsWith("_batch")
                                       => new ShellSimplBatchResultView(result, task, app),
                _                      => new FireRCheckResultView(result, app, task)
            };
            return;
        }

        if (task?.Kind is "cracking" or "crack_width" or "total_curvature" or "moment_curvature_biaxial")
        {
            Content = task.Kind switch
            {
                "cracking" => new CrackingResultView(result, app, task),
                "crack_width" => new CrackWidthResultView(result, app, task),
                "moment_curvature_biaxial" => new MomentCurvatureBiaxialResultView(result, app, task),
                _ => new TotalCurvatureResultView(result, app, task)
            };
            return;
        }

        if (task?.Kind is "limit_force" or "limit_moment" or "limit_axial")
        {
            Content = new LimitForceResultView(result, app, task);
            return;
        }

        // Поиск плоскости деформаций пластины (одиночный) и слоистая прочность
        if (task != null && (task.Kind == "shell_strain_state" || task.Kind == "shell_layered_uls"))
        {
            Content = new ShellStrainResultView(result, app, task);
            return;
        }

        if (task?.Kind == "shell_layered_sls")
        {
            Content = new ShellLayeredSlsResultView(result, app, task);
            return;
        }

        // Упрощённый расчёт пластин
        if (task != null && task.Kind.StartsWith("shell_simpl_"))
        {
            Content = new ShellSimplResultView(result, task, app.PlateSections.FirstOrDefault(s => s.Id == task.SectionId));
            return;
        }

        if (task?.Kind == "load_history")
        {
            var staged = app.CrossSections.FirstOrDefault(s => s.Id == task.SectionId) as StagedSection;
            staged?.ResolveAndBuildDiagramms(app.CalcSettings.Sp63DescEtaMin, pool: app.Diagrams,
                rebarDifferentialDiagram: app.CalcSettings.RebarDifferentialDiagram, ekbEtaMin: app.CalcSettings.EkbDescEtaMin);
            Content = new LoadHistoryResultView(result, staged, task.CalcType, app.CalcSettings, app.FileDialogService);
            return;
        }

        InitializeComponent();

        var section = task != null
            ? app.CrossSections.FirstOrDefault(s => s.Id == task.SectionId)
            : null;

        if (section == null || task == null)
        {
            // Fallback: только сводка без графиков
            SummaryView.DataContext = new FallbackSummaryVM(result);
            Tabs.Items.RemoveAt(2);
            Tabs.Items.RemoveAt(1);
            return;
        }

        // Подготовить сечение: диаграммы + SetEps по плоскости из результата
        section.ResolveAndBuildDiagramms(app.CalcSettings.Sp63DescEtaMin,
            pool: app.Diagrams,
            rebarDifferentialDiagram: app.CalcSettings.RebarDifferentialDiagram, ekbEtaMin: app.CalcSettings.EkbDescEtaMin);

        var k = ParseKurvature(result.DataJson);
        var settings = app.CalcSettings;
        bool ten = settings.ResolveConcreteTension(task.CalcType);
        section.SetEps(k, task.CalcType, ten);

        SummaryView.DataContext = new StrainSummaryVM(result, section, task.CalcType, settings, ten);
        var stressVm = new SectionPlotVM(section, k, task.CalcType, SectionPlotMode.Stress, settings, ten);
        var strainVm = new SectionPlotVM(section, k, task.CalcType, SectionPlotMode.Strain, settings, ten);

        var cutVm = new SectionCutVM(section, k, task.CalcType, app.FileDialogService, ten)
        {
            WindowTitleSuffix = $"{task.Tag} — {section.Tag}"
        };
        stressVm.CutVM = cutVm;
        strainVm.CutVM = cutVm;

        StressView.DataContext = stressVm;
        StrainView.DataContext = strainVm;

        _cutWindow = new SectionCutWindowService(settings);
        _cutWindow.Bind(cutVm, SectionPlotMode.Stress);
        Tabs.SelectionChanged += OnTabSelectionChanged;
        Unloaded += (_, _) => _cutWindow?.Dispose();
    }

    void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedIndex == 1) _cutWindow?.UpdatePlotMode(SectionPlotMode.Stress);
        else if (Tabs.SelectedIndex == 2) _cutWindow?.UpdatePlotMode(SectionPlotMode.Strain);
    }

    internal static Kurvature ParseKurvature(string dataJson)
    {
        try
        {
            if (string.IsNullOrEmpty(dataJson)) return new Kurvature();
            var doc  = JsonDocument.Parse(dataJson);
            var root = doc.RootElement;
            return new Kurvature
            {
                e0 = root.TryGetProperty("e0", out var v) ? v.GetDouble() : 0,
                ky = root.TryGetProperty("ky", out v)     ? v.GetDouble() : 0,
                kz = root.TryGetProperty("kz", out v)     ? v.GetDouble() : 0,
            };
        }
        catch { return new Kurvature(); } // защита от повреждённого JSON
    }
}

/// <summary>Минимальный VM для случая когда сечение не найдено.</summary>
class FallbackSummaryVM
{
    public string TaskTag     { get; }
    public string CreatedText { get; }
    public string StatusText  { get; }
    public System.Windows.Media.Brush StatusBrush { get; }
    public string Eps0Text  => "—";
    public string KyText    => "—";
    public string KzText    => "—";
    public string NText     => "—";
    public string MxText    => "—";
    public string MyText    => "—";
    public bool   EtaEnabled => false;
    public string EtaModeText     => "—";
    public string MxOriginalText  => "—";
    public string MyOriginalText  => "—";
    public string L0xText => "—"; public string HxText => "—";
    public string SlendernessXText => "—"; public string DxText => "—"; public string NcrXText => "—";
    public string EtaXText  => "—";
    public string L0yText => "—"; public string HyText => "—";
    public string SlendernessYText => "—"; public string DyText => "—"; public string NcrYText => "—";
    public string EtaYText  => "—";
    public bool   EtaUnstable => false;
    public bool   EtaExtrapolationFailed => false;
    public bool   ShowEtaTrajectory => false;
    public string EtaXTrajectoryText => "—";
    public string EtaYTrajectoryText => "—";
    public bool   HasExtremes    => false;
    public string EpsMinText     => "—";
    public string EpsMaxText     => "—";
    public bool   HasStiffness   => false;
    public string XcText  => "—"; public string YcText  => "—";
    public string EAText  => "—"; public string EIy0Text => "—";
    public string EIz0Text => "—"; public string EIycText => "—";
    public string EIzcText => "—";
    public string EAelText => "—"; public string EIyelText => "—";
    public string EIzelText => "—";
    public string PhiEAText => "—"; public string PhiEIyText => "—";
    public string PhiEIzText => "—";
    public bool   HasRebar => false;
    public System.Collections.ObjectModel.ObservableCollection<StrainSummaryVM.RebarRow>
        RebarRows { get; } = [];
    public string IterationsText => "—";
    public string ResidualText   => "—";

    public FallbackSummaryVM(CalcResult r)
    {
        TaskTag     = r.TaskTag;
        CreatedText = r.Created;
        StatusText  = r.Status;
        StatusBrush = System.Windows.Media.Brushes.Gray;
    }
}
}
