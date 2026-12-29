using System.Windows;
using System.Windows.Controls;
using CSgeometry;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Interpolation;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using OpenCS.Views.Ground.Controls;

namespace OpenCS.Views.Ground;

public partial class WorkSurveyWindow : Window
{
    readonly DesignGeology model;
    readonly GroundFoundation? selected;
    readonly GroundFoundation[] group;
    readonly bool groupAvailable;
    readonly IReadOnlyList<InterpolationBorehole> bores;
    readonly InterpolationSettings settings;
    readonly CancellationTokenSource lifetime = new();

    sealed record Entry(string Text, GroundFoundation? Base = null, InterpolationSettings? Settings = null,
        ResidualSurvey? Scan = null, string[]? Quantities = null)
    {
        public override string ToString() => Text;
    }

    sealed record Finding(ResidualPoint Sample)
    {
        public override string ToString()
        {
            var p = Sample.Point;
            var layers = Sample.Layers.Select(l => $"{l.Top:F4} → {l.Bottom:F4} ({1000*l.Thickness:F2})");
            return $"X={p.X:F5}  Y={p.Y:F5}    {string.Join("   ",layers)}  " +
                (Sample.Zero ? Loc.S("GeoSurveyZero")+"  " : "") +
                (Sample.Error == null ? "" : Loc.S(Sample.Error));
        }
    }

    internal WorkSurveyWindow(GroundSiteBundle bundle, GeologyVariant variant, GroundFoundation? f, int[] ids)
    {
        InitializeComponent();
        model = bundle.Design(variant);
        selected = f;
        group = bundle.AllFoundations.Where(b => ids.Contains(b.Id)).OrderBy(b => b.Id).ToArray();
        (bores,settings) = bundle.Geology();
        Scope.Text = string.Format(Loc.S("GeoSurveyScope"),variant.Name,f?.Name ?? "—",group.Length);
        Soil.ItemsSource = bundle.Iges.Select((s,i) => new ComboBoxItem { Content=IgeNaming.TreeTitle(s,i+1),Tag=s.Id });
        Soil.SelectedIndex = 0;
        Single.IsEnabled = selected != null;
        Group.IsEnabled = groupAvailable = ids.Length > 0 && group.Length == ids.Distinct().Count();
        Soil.SelectionChanged += Clear;
        foreach (var box in new[] { Start,End,Step }) box.TextChanged += Clear;
    }

    protected override void OnClosed(EventArgs e)
    {
        lifetime.Cancel();
        base.OnClosed(e);
    }

    void Clear(object sender, RoutedEventArgs e)
    {
        Summary.Items.Clear();
        Details.ItemsSource = null;
        Message.Text = "";
    }

    async void Run(object sender, RoutedEventArgs e)
    {
        Clear(sender,e);
        var token = lifetime.Token;
        try
        {
            double step = GeologyWindow.Number(Step.Text);
            Inputs.IsEnabled = Single.IsEnabled = Group.IsEnabled = Volumes.IsEnabled = false;
            Message.SetResourceReference(TextBlock.TextProperty,"GeoChecking");
            void Publish(Entry row)
            {
                token.ThrowIfCancellationRequested();
                Summary.Items.Add(row);
                if (Summary.SelectedIndex < 0) Summary.SelectedIndex = 0;
            }
            var natural = settings.Prepare(bores);
            if (sender == Volumes)
            {
                VolumeSurvey? baseline = null;
                foreach (double h in new[] {step,step/2})
                {
                    var v = await Task.Run(() => model.WorkVolumes(natural,h,token),token);
                    var lines = v.Rows.Select(r =>
                    {
                        double before = baseline?.Rows.FirstOrDefault(b => (b with { Volume=0 }) == (r with { Volume=0 }))?.Volume ?? 0;
                        return string.Format(Loc.S("GeoSurveyRow"),Loc.S("Geo"+r.Kind),r.Material,r.Stages,
                            r.Owners.Length==0 ? "—" : r.Owners,r.Volume,baseline==null ? "—" : $"{r.Volume-before:+0.0000;-0.0000;0}");
                    }).ToList();
                    var totals = v.Rows.Concat(baseline?.Rows ?? []).Select(r => (r.Kind,r.Material)).Distinct();
                    foreach (var (kind,material) in totals)
                    {
                        double Sum(VolumeSurvey survey) => survey.Rows
                            .Where(r => r.Kind==kind && r.Material==material).Sum(r => r.Volume);
                        var delta = baseline == null ? "—" : $"{Sum(v)-Sum(baseline):+0.0000;-0.0000;0}";
                        lines.Add(string.Format(Loc.S("GeoSurveyTotal"),Loc.S("Geo"+kind),material,Sum(v),delta));
                    }
                    foreach (var error in v.Errors.GroupBy(x => x.Key))
                    {
                        var p = error.First().Point;
                        lines.Add(string.Format(Loc.S("GeoSurveyProblem"),Loc.S(error.Key),error.Sum(x => x.Area),p.X,p.Y));
                    }
                    double unknown = v.Errors.Sum(x => x.Area);
                    Publish(new(string.Format(Loc.S("GeoSurveyArea"),h,v.Area,v.Area-unknown,unknown),Quantities:lines.ToArray()));
                    baseline = v;
                }
            }
            else
            {
                if (Soil.SelectedItem is not ComboBoxItem { Tag:int id }) throw new GroundInputException("GeoInvalid");
                double from = GeologyWindow.Number(Start.Text), to = GeologyWindow.Number(End.Text);
                bool s3 = settings.Strategy is GroundInterpStrategy.S3 or GroundInterpStrategy.S3Boundary;
                var runs = new List<(double Step,InterpolationSettings Options)> { (step,settings) };
                if (s3 && settings.S3Dz > .01)
                    runs.Add((step,settings with { S3Dz=Math.Max(.01,settings.S3Dz/2) }));
                runs.Add((step/2,settings));
                foreach (var f in sender == Single ? new[] { selected! } : group)
                {
                    ResidualSurvey? first = null;
                    foreach (var (h,options) in runs)
                    {
                        try
                        {
                            var scan = await Task.Run(() => model.Residuals(f,options.Prepare(bores),id,from,to,h,token),token);
                            var label = string.Format(Loc.S("GeoSurveyResult"),f.Name,f.Id,h,
                                s3 ? Math.Max(.01,options.S3Dz).ToString("G") : "—",scan.Maximum*1000,
                                scan.FoundArea,scan.UnknownArea,scan.ZeroArea,scan.Points.Count(p => p.Error!=null));
                            if (first?.Changed(scan)==true) label = Loc.S("GeoSurveyChanged")+"  "+label;
                            Publish(new(label,f,options,scan));
                            first ??= scan;
                        }
                        catch (GroundInputException ex)
                        {
                            Publish(new($"{f.Name} · h={h:G} · {GroundCalculationService.FormatError(ex)}"));
                            if (first==null) break;
                        }
                    }
                }
            }
            Message.Text = sender == Volumes ? Loc.S("GeoSurveyVolumeHint") : Loc.S("GeoSurveyLayers");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (GroundInputException ex) { Message.Text = GroundCalculationService.FormatError(ex); }
        catch (Exception ex) { Message.Text = ex.Message; }
        finally
        {
            Inputs.IsEnabled = Volumes.IsEnabled = true;
            Single.IsEnabled = selected!=null;
            Group.IsEnabled = groupAvailable;
        }
    }

    void Choose(object sender, SelectionChangedEventArgs e)
    {
        var row = Summary.SelectedItem as Entry;
        Details.ItemsSource = row?.Scan is { } scan ? scan.Points
            .OrderByDescending(p => p.Layers.Select(l => l.Thickness).DefaultIfEmpty().Max())
            .ThenByDescending(p => p.Error!=null).ThenByDescending(p => p.Zero)
            .Select(p => new Finding(p)).ToArray() : row?.Quantities;
        Details.SelectedIndex = Details.Items.Count>0 ? 0 : -1;
    }

    void SelectPoint(object sender, SelectionChangedEventArgs e) =>
        Section.IsEnabled = Details.SelectedItem is Finding;

    void OpenSection(object sender, RoutedEventArgs e)
    {
        if (Summary.SelectedItem is Entry { Base: { } f, Settings: { } options } &&
            Details.SelectedItem is Finding finding)
            ShowSection(this,model,bores,options,f,finding.Sample.Point,finding.Sample.Layers);
    }

    internal static void ShowSection(Window owner, DesignGeology model, IReadOnlyList<InterpolationBorehole> bores,
        InterpolationSettings settings, GroundFoundation f, Vec2d p, ResidualLayer[]? layers = null)
    {
        var window = new Window { Owner=owner,Width=980,Height=640,Title=Loc.S("GeoSurveySection"),
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var panel = new DockPanel { Margin=new(12) };
        window.Content = panel;
        var tools = new WrapPanel();
        DockPanel.SetDock(tools,Dock.Top);
        panel.Children.Add(tools);
        var axis = new ComboBox { ItemsSource=new[] {"X′","Y′"},SelectedIndex=0,Width=80 };
        var stage = new ComboBox { ItemsSource=new[] {Loc.S("GeoNatural"),Loc.S("GeoCut"),Loc.S("GeoFinal")},
            SelectedIndex=2,MinWidth=160 };
        var info = new TextBlock { Margin=new(8),TextWrapping=TextWrapping.Wrap };
        tools.Children.Add(axis);
        tools.Children.Add(stage);
        DockPanel.SetDock(info,Dock.Top);
        panel.Children.Add(info);
        var view = new GroundSectionView();
        panel.Children.Add(view);
        void Draw()
        {
            view.SetProfile(null);
            try
            {
                var line = model.SurveyLine(f,p,axis.SelectedIndex==1);
                double Distance(int i) => new Vec2d(line[i].X-p.X,line[i].Y-p.Y).Length;
                info.Text = string.Format(Loc.S("GeoSurveyStation"),f.Name,p.X,p.Y,Distance(0),f.Fl,model.Contact(f).Level);
                var profile = SectionBuilder.BuildPolyline(bores,line,Math.Max(.1,(Distance(0)+Distance(2))/250),
                    settings,design:stage.SelectedIndex==0 ? null : model,excavated:stage.SelectedIndex==1);
                if (settings.Terrain?.Natural != null && profile.Stations.Any(s => s.Borehole.Surface.Natural == null))
                    info.Text += "   "+Loc.S("GeoSurveyTerrain");
                view.SetProfile(profile,survey:(Distance(0),model.Contact(f).Level,
                    stage.SelectedIndex==2 ? layers ?? [] : []));
            }
            catch (GroundInputException ex) { info.Text += "   "+GroundCalculationService.FormatError(ex); }
        }
        axis.SelectionChanged += (_,_) => Draw();
        stage.SelectionChanged += (_,_) => Draw();
        Draw();
        window.ShowDialog();
    }
}
