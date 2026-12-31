using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using CSground.Calculations.Sp22;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class BearingWindow : Window
{
    readonly GroundSiteBundle site;
    readonly HashSet<int> selected;
    readonly DatabaseService db;
    readonly List<BearingGrid> editors = [];
    readonly List<BearingRevision> history = [];
    BearingRevision? revision;
    BearingStudy study = new();
    string baseline = "";
    bool archived;
    int structureIndex = -1;
    int historyIndex = -1;
    bool switching;
    BearingGrid overrides=null!, soils=null!;
    BearingGrid totals=null!;
    BearingGrid results = null!, cases = null!, loads = null!, stages = null!;
    List<MemberRow> group = [];
    sealed class MemberRow
    {
        public bool Included { get; set; }
        public int Member { get; init; }
        public string Name { get; init; } = "";
    }
    sealed record Choice(object Value, string Label);
    sealed record Totals(int Member,int Calculated,int Failures,int Pending,int Missing,double? Worst);
    sealed record Summary(string Stage, int Member, string Case, string Deformation, string Bearing,
        string Sliding, string Verdict, double? Margin, string Reasons, string Triggers, double? H,
        double? Ratio, double? Limit, string Gaps, string Details, double? Fl, int? ContactIge, int? ContactType)
    {
        internal required BearingLine Source { get; init; }
    }

    string L(string key) => (string)FindResource("Br"+key);
    string Label(object? value) => value switch
    {
        null => "",
        Enum e => L(e.ToString()),
        bool b => L(b ? "Yes" : "No"),
        _ => value.ToString() ?? ""
    };

    public BearingWindow(GroundSiteBundle site, HashSet<int> selected, DatabaseService db)
    {
        InitializeComponent();
        Language=XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);
        this.site=site;
        this.selected=selected;
        this.db=db;
        Structure.ItemsSource=site.Structures.Select(s=>$"{s.Id} · {s.Name}").ToList();
        Structure.SelectionChanged+=(_,_)=>Switch(true);
        History.SelectionChanged+=(_,_)=>Switch(false);
        Filter.IsChecked=selected.Count>0;
        Filter.Click+=(_,_)=>Display();
        OnlyGaps.Click+=(_,_)=>Display();
        Tabs.SelectionChanged+=(_,_)=>Draw();
        Closing+=(_,e)=>e.Cancel=!CanLeave();
        Structure.SelectedIndex=Math.Max(0,site.Structures.FindIndex(s=>site.AllFoundations.Any(f=>
            f.StructureId==s.Id && selected.Contains(f.Id))));
    }

    internal sealed class BearingGrid : DataGrid
    {
        bool rejected;

        protected override void OnCellEditEnding(DataGridCellEditEndingEventArgs e)
        {
            base.OnCellEditEnding(e);
            // Команда может прийти уже после отказа в завершении ввода, при смене фокуса.
            rejected=e.Cancel;
        }

        internal bool FinishEdit()
        {
            if (!CommitEdit(DataGridEditingUnit.Cell,true) || rejected ||
                !CommitEdit(DataGridEditingUnit.Row,true) || rejected)
                return false;

            // После смены выделения у представления может остаться транзакция без активной ячейки.
            // Refresh внутри неё запрещён даже после успешного CommitEdit у DataGrid.
            var view=(System.ComponentModel.IEditableCollectionView)Items;
            if (view.IsAddingNew) view.CommitNew();
            if (view.IsEditingItem) view.CommitEdit();
            return true;
        }
    }

    bool Commit()
    {
        foreach (var grid in editors)
            if (!grid.FinishEdit())
            {
                MessageBox.Show(this,L("Invalid"));
                return false;
            }
        study.Members=group.Where(x=>x.Included).Select(x=>x.Member).ToList();
        return true;
    }

    bool CanLeave() => structureIndex<0 || Commit() && (JsonSerializer.Serialize(study)==baseline ||
        MessageBox.Show(this,L("Discard"),Title,MessageBoxButton.YesNo)==MessageBoxResult.Yes);

    void Switch(bool structure)
    {
        if (switching) return;
        switching=true;
        try
        {
            if (!CanLeave())
            {
                Structure.SelectedIndex=structureIndex;
                History.SelectedIndex=historyIndex;
                return;
            }
            if (structure)
            {
                structureIndex=Structure.SelectedIndex;
                int id=site.Structures[structureIndex].Id;
                history.Clear();
                foreach (string json in db.BearingHistory(site.Site.Id,id))
                    history.Add(JsonSerializer.Deserialize<BearingRevision>(json) ?? throw new JsonException());
                SetHistory();
            }
            historyIndex=History.SelectedIndex;
            revision=historyIndex<0 ? null : history[historyIndex];
            int owner=site.Structures[structureIndex].Id;
            var feet=site.AllFoundations.Where(f=>f.StructureId==owner).ToList();
            study=revision?.Restore() ?? new BearingStudy { Structure=owner,
                Members=feet.Where(f=>selected.Count==0 || selected.Contains(f.Id)).Select(f=>f.Id).ToList(),
                Stages=[new() { Stage="1" }] };
            group=study.Members.Union(feet.Select(f=>f.Id)).Select(id=>new MemberRow
            {
                Member=id, Included=study.Members.Contains(id),
                Name=feet.Find(f=>f.Id==id)?.Name ?? L("Deleted")
            }).ToList();
            archived=revision!=null && (revision.Method!=GroundBearing.Method ||
                revision.SiteData!=GroundBearing.Snapshot(site,study));
            if (archived) Reset();
            baseline=JsonSerializer.Serialize(study);
            Build();
            Display();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message,Title);
            structureIndex=-1;
            Dispatcher.InvokeAsync(Close);
        }
        finally { switching=false; }
    }

    void SetHistory()
    {
        History.ItemsSource=history.Select(h=>$"{h.Saved.LocalDateTime:G} · {L(h.Lines==null ? "Draft" : "Run")}").ToList();
        History.SelectedIndex=history.Count==0 ? -1 : 0;
    }

    void Build()
    {
        Tabs.Items.Clear();
        editors.Clear();
        GridFor("Group",group,false);
        GridFor("Task",new List<BearingStudy>{study},false);
        stages=GridFor("Stages",study.Stages,true);
        overrides=GridFor("Overrides",study.Overrides,true);
        soils=GridFor("Soils",study.Soils,true);
        cases=GridFor("Cases",study.Cases,true);
        loads=GridFor("Loads",study.Loads,true);
        totals=GridFor("Totals",new List<Totals>(),false);
        totals.IsReadOnly=true;
        editors.Remove(totals);
        results=GridFor("Results",new List<Summary>(),false);
        results.IsReadOnly=true;
        results.SelectionChanged+=(_,_)=>Draw();

        results.MouseDoubleClick+=(_,_) =>
        {
            if (results.SelectedItem is Summary line) Navigate(line.Source,null);
        };
        editors.Remove(results);
    }

    void Navigate(BearingLine line,string? issue)
    {
        if (!Commit()) return;
        var stage=study.Stages.FirstOrDefault(x=>x.Stage==line.Stage);
        var local=study.Overrides.FirstOrDefault(x=>x.Stage==line.Stage && x.Member==line.Member);
        var expected=study.Cases.FirstOrDefault(x=>x.Stage==line.Stage && x.Case==line.Case);
        var load=line.LoadRow is int i ? study.Loads.ElementAtOrDefault(i) :
            study.Loads.FirstOrDefault(x=>x.Stage==line.Stage && x.Member==line.Member && x.Case==line.Case);
        void Open(BearingGrid grid,object? row,string? field)
        {
            Tabs.SelectedIndex=editors.IndexOf(grid);
            grid.SelectedItem=row;
            if (row==null) return;
            var col=grid.Columns.FirstOrDefault(c=>c.SortMemberPath==field)??grid.Columns[0];
            grid.CurrentCell=new DataGridCellInfo(row,col);
            grid.ScrollIntoView(row,col);
            grid.Focus();
        }
        switch (issue)
        {
            case "Members": case "Shape":
                Open(editors[0],group.Find(g=>g.Member==line.Member),"Member"); return;
            case "Category": case "Edition": case "Proof":
                Open(editors[1],study,issue); return;
            case "PhiConflict" when load!=null:
                Open(loads,load,string.IsNullOrWhiteSpace(load.PhiSource) ? "PhiSource" : "PhiReason"); return;
            case "Conflict" when line.SoilRows?.ContainsKey("Conflict")==true:
            case "SlowConflict":
            case "Layer": case "LayerRange": case "LayerConflict": case "SoilData": case "Consolidation": case "Pore":
                var soil=line.SoilRows?.TryGetValue(issue,out int j)==true ? study.Soils.ElementAtOrDefault(j) :
                    study.Soils.FirstOrDefault(x=>x.Stage==line.Stage && (x.Member==null || x.Member==line.Member));
                Open(soils,soil,issue switch { "LayerConflict"=>"Kind","LayerRange"=>"Top",
                    "SlowConflict"=>"Slow","Conflict" or "Consolidation"=>"Sr","Pore"=>"U",_=>"Layer" }); return;
            case "Orphan":
                bool Unknown(string code,int? member)=>!study.Stages.Any(x=>x.Stage==code) ||
                    member.HasValue && !study.Members.Contains(member.Value);
                if (study.Overrides.Find(x=>Unknown(x.Stage,x.Member)) is { } o) Open(overrides,o,"Stage");
                else if (study.Soils.Find(x=>Unknown(x.Stage,x.Member)) is { } t) Open(soils,t,"Stage");
                else if (study.Cases.Find(x=>Unknown(x.Stage,null)) is { } c) Open(cases,c,"Stage");
                else Open(loads,study.Loads.Find(x=>Unknown(x.Stage,x.Member)),"Stage");
                return;
            case "Conflict" when load?.Horizontal!=Answer.No:
                Open(stages,stage,"Stage"); return;
            case "Construction":
                Open(stages,study.Stages.Find(x=>x.Kind==StageKind.OpenPit)??stage,"BeforeFill"); return;
            case "Override":
                Open(overrides,local,"Source"); return;
            case "SectionMixed": Open(stages,stage,"Variant"); return;
            case "SectionAmbiguous":
            case "MaterialConflict": case "SectionConflict": case "SectionUnknown": case "SectionError":
                Open(stages,stage,issue=="SectionError" ? "Variant" : "Material"); return;
            case "Undeclared" when expected==null && load!=null:
                Open(loads,load,"Case"); return;
            case "Basic": case "SpecialCase": case "Undeclared": case "CaseData": case "Composition":
            case "Separate": case "Passive": case "Scheme": case "Missing":
                Open(cases,expected,issue switch { "Scheme"=>"StaticScheme","Composition"=>"Composition",
                    "Passive"=>"Passive",_=>"Case" }); return;
        }
        if (issue=="Conflict") issue="Horizontal";
        if (issue!=null && stages.Columns.Any(c=>c.SortMemberPath==issue))
            Open(stages,stage,issue);
        else if (load!=null)
            Open(loads,load,issue switch { "Side"=>"Direction","WaterData"=>"WaterPressure","Twist"=>"Mz",
                "Compression"=>"N","LoadData"=>load.N==null ? "N" : "Complete",_=>issue });
        else if (expected!=null) Open(cases,expected,"Case");
        else Open(stages,stage,"Stage");
    }

    BearingGrid GridFor<T>(string key, List<T> rows, bool add)
    {
        var grid=new BearingGrid { AutoGenerateColumns=false, CanUserAddRows=add, CanUserDeleteRows=add,
            ItemsSource=rows, FrozenColumnCount=0, MinColumnWidth=84, MaxColumnWidth=370, RowHeight=30 };
        foreach (var p in typeof(T).GetProperties().Where(p=>!p.PropertyType.IsGenericType ||
            Nullable.GetUnderlyingType(p.PropertyType)!=null).OrderBy(p=>p.Name switch
            {
                "Stage"=>0, "Member"=>1, "Case"=>2, _=>3
            }))
        {
            if (typeof(T)==typeof(BearingStudy) && p.Name is "Id" or "Structure") continue;
            if (typeof(T)==typeof(Summary) && p.Name=="Details") continue;
            var binding=new Binding(p.Name) { ValidatesOnExceptions=true,
                Mode=p.CanWrite && typeof(T)!=typeof(Summary) ? BindingMode.TwoWay : BindingMode.OneWay };
            DataGridColumn column;
            if (p.PropertyType.IsEnum || p.Name=="Variant")
            {
                var options=p.Name=="Variant"
                    ? site.Variants.Select(v=>new Choice(v.Id,v.Name)).ToList()
                    : Enum.GetValues(p.PropertyType).Cast<object>().Select(e=>new Choice(e,Label(e))).ToList();
                if (p.Name=="Variant")
                {
                    foreach (var id in study.Stages.Select(s=>s.Variant).OfType<Guid>().Distinct())
                        if (!options.Any(x=>x.Value.Equals(id))) options.Add(new(id,L("Deleted")+" "+id));
                    options.Insert(0,new(null!,L("Unknown")));
                }
                column=new DataGridComboBoxColumn { ItemsSource=options, SelectedValuePath="Value",
                    DisplayMemberPath="Label", SelectedValueBinding=binding };
            }
            else if (p.PropertyType==typeof(bool)) column=new DataGridCheckBoxColumn { Binding=binding };
            else column=new DataGridTextColumn { Binding=binding };
            if (typeof(T)==typeof(MemberRow) && p.Name!="Included") column.IsReadOnly=true;
            var header=new TextBlock { ToolTip=L(p.Name) };
            header.SetResourceReference(TextBlock.TextProperty,"Br"+p.Name);
            column.Header=header;
            column.SortMemberPath=p.Name;
            grid.Columns.Add(column);
        }
        grid.FrozenColumnCount=typeof(T)==typeof(BearingLoad) || typeof(T)==typeof(Summary) ? 3 : 1;
        grid.BeginningEdit+=(_,_)=>Invalidate();
        grid.CellEditEnding+=(_,e)=>
        {
            if (e.EditAction==DataGridEditAction.Commit && e.EditingElement is TextBox box &&
                typeof(T).GetProperty(e.Column.SortMemberPath)?.PropertyType==typeof(double?) &&
                !string.IsNullOrWhiteSpace(box.Text))
            {
                if (!double.TryParse(box.Text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,
                    out double value) || !double.IsFinite(value))
                {
                    e.Cancel=true;
                    Status.Text=L("Invalid")+" "+(e.Row.GetIndex()+1);
                    return;
                }
                box.Text=value.ToString("R",CultureInfo.CurrentCulture);
            }
            if (e.EditAction==DataGridEditAction.Commit && e.Column.SortMemberPath!="Complete")
            {
                if (e.Row.Item is BearingLoad load) load.Complete=Answer.Unknown;
                else if (e.Column.SortMemberPath is not ("UseException" or "AllPressures" or "Basis" or "Proof"))
                    Reset();
            }
        };
        grid.PreviewKeyDown+=(_,e)=>
        {
            if (add && e.Key==System.Windows.Input.Key.Delete && e.OriginalSource is not TextBox)
            {
                if (typeof(T)!=typeof(BearingLoad) && typeof(T)!=typeof(Summary)) Reset();
                Invalidate();
            }
        };
        var panel=new DockPanel();
        var hint=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6,8,6,10) };
        hint.SetResourceReference(TextBlock.TextProperty,"Br"+key+"Help");
        DockPanel.SetDock(hint,Dock.Top);
        panel.Children.Add(hint);
        if (key=="Cases")
        {
            var extra=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6,0,6,6) };
            extra.SetResourceReference(TextBlock.TextProperty,"BrTsv");
            DockPanel.SetDock(extra,Dock.Top);
            panel.Children.Add(extra);
        }
        panel.Children.Add(grid);
        var tab=new TabItem { Content=panel };
        tab.SetResourceReference(HeaderedContentControl.HeaderProperty,"Br"+key);
        Tabs.Items.Add(tab);
        editors.Add(grid);
        return grid;
    }

    void Reset()
    {
        foreach (var load in study.Loads) load.Complete=Answer.Unknown;
        study.UseException=Answer.Unknown;
    }

    void Confirm_Click(object sender,RoutedEventArgs e)
    {
        if (!Commit()) return;
        var rows=loads.SelectedItems.OfType<BearingLoad>().ToList();
        if (Tabs.SelectedIndex!=editors.IndexOf(loads) || rows.Count==0 ||
            rows.Any(l=>new[]{l.N,l.Qx,l.Qy,l.Mx,l.My,l.Mz}.Any(v=>v==null) ||
                l.Stage!=rows[0].Stage || l.Case!=rows[0].Case))
        {
            MessageBox.Show(this,L("SelectBatch"));
            return;
        }
        var first=rows[0];
        if (rows.Any(r=>string.IsNullOrWhiteSpace(r.Source) && string.IsNullOrWhiteSpace(first.Source) ||
            r.Horizontal==Answer.Unknown && first.Horizontal==Answer.Unknown))
        {
            MessageBox.Show(this,L("BatchData"));
            return;
        }
        if (MessageBox.Show(this,string.Format(L("BatchPrompt"),rows.Count,first.Stage,first.Case,
            first.Source,first.Phi,Label(first.Horizontal)),Title,MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Source)) row.Source=first.Source;
            row.Phi??=first.Phi;
            if (row.Horizontal==Answer.Unknown) row.Horizontal=first.Horizontal;
            row.Complete=Answer.Yes;
        }
        Refresh(loads);
    }

    void Invalidate()
    {
        totals.ItemsSource=null;
        results.ItemsSource=null;
        Status.Text=L("Changed");
    }

    static IEnumerable<Totals> Aggregate(IEnumerable<BearingLine> lines) =>
        lines.GroupBy(r=>r.Member).Select(g=>new Totals(g.Key,g.Count(r=>r.Check!=null),
            g.Count(r=>r.Check?.Passed==false),g.Count(r=>r.Gaps.Length>0 || r.Sliding==Need.Open),
            g.Count(r=>r.Gaps.Contains("Missing")),g.Min(r=>r.Check?.Margin)));

    Summary ShowLine(BearingLine r)
    {
        var f=r.Check;
        string verdict=f==null ? L("NotRun") : L(f.Passed ? "Pass" :
            f.Passive==0 ? "FailBare" : "Fail");
        var details=new StringBuilder();
        if (r.Foot?.Issue is { } issue)
        {
            details.AppendLine(string.Format(L("ContactIssue"),issue.Point.X,issue.Point.Y,
                TryFindResource(issue.Key) ?? L("SectionError")));
            if (issue.Gap is double gap)
                details.AppendLine(string.Format((string)FindResource("GeoGapMm"),1000*gap));
        }
        if (r.Foot?.Fallback is { } sample)
            details.AppendLine(string.Format(L("SectionPoint"),sample.X,sample.Y,sample.Ige,sample.Type));
        if (r.Foot?.Difference is { } d)
            details.AppendLine(string.Format(L("SectionPoint"),d.X,d.Y,d.Ige,d.Type));
        if (r.Statics is { } stat)
            details.AppendLine(string.Format(L("StaticResult"),stat.Vertical,stat.HorizontalX,stat.HorizontalY,
                stat.MomentX,stat.MomentY,stat.Ex,stat.Ey,stat.EffectiveB,stat.EffectiveL,stat.Minimum,stat.Maximum));
        if (r.H>0 && r.Ratio!=null && r.Limit!=null)
            details.AppendLine($"(5.35)  H/V = {r.Ratio:R}  {(r.Triggers.Contains("(5.35)") ? "≥" : "<")}  sin φI = {r.Limit:R}");
        if (f!=null)
        {
            details.AppendLine(string.Format(L("ContactResult"),f.B,f.L,f.Rotation,f.X,f.Y,f.Vertical,f.UpliftForce,
                f.MomentX,f.MomentY,f.FinalX,f.FinalY,f.Minimum,f.MinimumPassive,f.AlongX,f.AlongY));
            details.Append(string.Format(L("Equation"),f.Demand,f.Passed ? "≤" : ">",f.GammaC,
                f.Friction,f.Passive,f.GammaN,f.Capacity,f.Margin,f.Utilization,f.RequiredPassive));
        }
        return new(r.Stage,r.Member,r.Case,Label(r.Deformation),Label(r.Bearing),Label(r.Sliding),
            verdict,f?.Margin,string.Join(", ",r.Reasons.Select(x=>x=="OtherRule" ? L(x) : x)),
            string.Join(", ",r.Triggers),r.H,r.Ratio,r.Limit,string.Join(" · ",r.Gaps.Select(L)),details.ToString(),
            r.Foot?.Fl,r.Foot?.ContactIge,r.Foot?.ContactType) { Source=r };
    }

    void Draw()
    {
        if (results==null) return;
        DetailPanel.Visibility=Tabs.SelectedIndex==Tabs.Items.Count-1 && results.SelectedItem is Summary
            ? Visibility.Visible : Visibility.Collapsed;
        if (results.SelectedItem is not Summary line) return;
        Detail.Text=line.Details;
        IssueLinks.Children.Clear();
        foreach (string gap in line.Source.Gaps)
        {
            var link=new Button { Margin=new Thickness(3), Padding=new Thickness(5,2,5,2) };
            link.SetResourceReference(ContentControl.ContentProperty,"Br"+gap);
            link.Click+=(_,_)=>Navigate(line.Source,gap);
            IssueLinks.Children.Add(link);
        }
        Diagram.Children.Clear();
        Diagram.Visibility=Visibility.Collapsed;
        var result=line.Source;
        if (result.Check is not SlidingCheck f) return;
        var load=study.Loads.First(r=>r.Stage==line.Stage && r.Member==line.Member && r.Case==line.Case);
        Diagram.Visibility=Visibility.Visible;
        DrawScheme(f,load);
    }

    // Слева план в местных осях, справа проекция вдоль движения. Длины стрелок условные.
    void DrawScheme(SlidingCheck f,BearingLoad row)
    {
        void Place(UIElement item,double x,double y)
        {
            Canvas.SetLeft(item,x);
            Canvas.SetTop(item,y);
            Diagram.Children.Add(item);
        }
        void Box(double x,double y,double width,double height) =>
            Place(new System.Windows.Shapes.Rectangle { Width=width,Height=height,
                Stroke=Brushes.SlateGray,Fill=Brushes.AliceBlue },x,y);
        void Arrow(double x,double y,double dx,double dy,string text,Brush color)
        {
            var unit=new Vector(dx,dy);
            unit.Normalize();
            var end=new Point(x+dx,y+dy);
            var basePoint=end-7*unit;
            var cross=new Vector(-unit.Y,unit.X)*4;
            Diagram.Children.Add(new System.Windows.Shapes.Polyline { Stroke=color,StrokeThickness=2,
                Points=[new Point(x,y),end,basePoint+cross,end,basePoint-cross] });
            Place(new TextBlock { Text=text, Foreground=color,FontWeight=FontWeights.Bold },x-5,y-19);
        }
        double scale=75/Math.Max(f.B,f.L);
        Box(52-f.B*scale/2,58-f.L*scale/2,f.B*scale,f.L*scale);
        Arrow(52,58,43*f.AlongX,-43*f.AlongY,"t",Brushes.DarkSlateBlue);
        Box(155,24,90,64);
        double height=54/Math.Max(.01,Math.Max(row.ActiveHeight??0,row.PassiveHeight??0));
        if (row.ActiveForce>0) Arrow(117,88-height*row.ActiveHeight!.Value,38,0,"A",Brushes.Firebrick);
        if (f.Passive>0) Arrow(283,88-height*row.PassiveHeight!.Value,-38,0,"P",Brushes.Teal);
        if (f.UpliftForce>0) Arrow(200,111,0,-23,"U",Brushes.RoyalBlue);
        Arrow(200,22,0,45,"N",Brushes.DarkSlateBlue);
    }

    void Display()
    {
        if (!Commit()) return;
        if (JsonSerializer.Serialize(study)!=baseline) { Invalidate(); return; }
        var lines=revision?.Lines ?? [];
        var visible=lines.Where(r=>Filter.IsChecked!=true || selected.Contains(r.Member)).ToList();
        totals.ItemsSource=Aggregate(visible).ToList();
        var shown=visible.Where(r=>OnlyGaps.IsChecked!=true || r.Gaps.Length>0 || r.Check?.Passed==false)
            .Select(ShowLine).ToList();
        results.ItemsSource=shown;
        if (shown.Count>0) results.SelectedIndex=0;
        Draw();
        Status.Text=string.Format(L("Coverage"),study.Members.Count,site.AllFoundations.Count(f=>f.StructureId==study.Structure),shown.Count,lines.Length,
            lines.Count(r=>r.Gaps.Length>0),archived ? L("Stale") : revision?.Lines==null ? L("Draft") :
            revision.Current(site,study) ? L("Current") : L("Stale"),
            study.Members.Count*study.Cases.Count,study.Loads.Count);
        if (lines.Length>0) Status.Text+=" "+string.Format(L("Overall"),lines.Count(r=>r.Check!=null),
            lines.Count(r=>r.Check?.Passed==false),lines.Count(r=>r.Gaps.Contains("Missing")));
    }

    void Save(bool run)
    {
        if (!Commit()) return;
        try
        {
            var next=GroundBearing.Capture(site,study,run);
            db.SaveBearing(site.Site.Id,study.Structure,study.Id,run,JsonSerializer.Serialize(next));
            baseline=next.Input;
            revision=next;
            archived=false;
            history.Insert(0,next);
            switching=true;
            SetHistory();
            historyIndex=0;
            switching=false;
            Display();
            if (run) Tabs.SelectedIndex=Tabs.Items.Count-1;
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message); }
    }

    void Run_Click(object sender,RoutedEventArgs e) => Save(true);
    void Draft_Click(object sender,RoutedEventArgs e) => Save(false);

    void Fill_Click(object sender,RoutedEventArgs e)
    {
        if (!Commit()) return;
        var keys=study.Loads.Select(r=>(r.Stage,r.Member,r.Case)).ToHashSet();
        foreach (var c in study.Cases)
        foreach (int id in study.Members)
            if (keys.Add((c.Stage,id,c.Case))) study.Loads.Add(new() { Stage=c.Stage,Member=id,Case=c.Case });
        Refresh(loads);
    }

    void Refresh(BearingGrid grid)
    {
        grid.Items.Refresh();
        Tabs.SelectedIndex=editors.IndexOf(grid);
        Invalidate();
    }

    void OpenPit_Click(object sender,RoutedEventArgs e)
    {
        if (!Commit()) return;
        int n=1;
        while (study.Stages.Any(s=>s.Stage==n.ToString())) n++;
        study.Stages.Add(new() { Stage=n.ToString(),Kind=StageKind.OpenPit,BeforeFill=Answer.Yes });
        Reset();
        Refresh(stages);
    }

    void Paste_Click(object sender,RoutedEventArgs e)
    {
        if (!Commit()) return;
        if (cases.SelectedItem is not BearingCase c || string.IsNullOrWhiteSpace(c.Case) ||
            study.Stages.Count(s=>s.Stage==c.Stage)!=1 || study.Cases.Count(k=>k.Case==c.Case && k.Stage==c.Stage)!=1) { MessageBox.Show(this,L("CasesHelp")); return; }
        try
        {
            var rows=GroundBearing.Parse(Clipboard.GetText(),c.Stage,c.Case);
            var first=rows[0];
            if (MessageBox.Show(this,string.Format(L("Preview"),rows.Count,c.Stage,c.Case,c.Axes,c.Point,
                first.Member,first.N,first.Qx,first.Qy,first.Mx,first.My,first.Mz)+Environment.NewLine+
                string.Format(L("ExtraPreview"),Label(c.Frame),first.ActiveForce,first.ActiveHeight,first.PassiveForce,
                    first.PassiveHeight,first.WaterPressure,Label(first.Direction),first.Phi),Title,
                MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
            GroundBearing.Merge(study,rows);
            Refresh(loads);
        }
        catch (InvalidOperationException ex) { MessageBox.Show(this,L("Collision")+" "+ex.Message); }
        catch (FormatException ex) { MessageBox.Show(this,L("Invalid")+" "+ex.Message); }
        catch (System.Runtime.InteropServices.COMException ex) { MessageBox.Show(this,ex.Message); }
    }

    void Csv_Click(object sender,RoutedEventArgs e)
    {
        if (!Commit()) return;
        if (revision?.Lines==null || baseline!=JsonSerializer.Serialize(study))
        {
            MessageBox.Show(this,L("Changed"));
            return;
        }
        var dialog=new Microsoft.Win32.SaveFileDialog { DefaultExt=".csv",FileName="SP22-I.csv" };
        if (dialog.ShowDialog(this)!=true) return;
        try { File.WriteAllText(dialog.FileName,Export(),new UTF8Encoding(true)); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message); }
    }

    internal string Export()
    {
        var csv=new StringBuilder();
        void Line(params object?[] values) => csv.AppendLine(string.Join(";",values.Select(v=>
            "\"" + Label(v).Replace("\"","\"\"") + "\"")));
        var saved=revision!;
        var study=saved.Restore();
        Line(L("Title"),study.Id,L("Structure"),study.Structure,L("Method"),saved.Method,saved.Saved,
            saved.Current(site,study) ? L("Current") : L("Stale"));
        Line(L("Scope"));
        Line(L("SoilsHelp"));
        Line(L("LoadsHelp"));
        Line(L("CasesHelp"));
        void Table<T>(string key,IEnumerable<T> rows)
        {
            var fields=typeof(T).GetProperties().Where(p=>!p.PropertyType.IsGenericType ||
                Nullable.GetUnderlyingType(p.PropertyType)!=null).ToArray();
            Line(L(key));
            Line(fields.Select(p=>(object)L(p.Name)).ToArray());
            foreach (var row in rows) Line(fields.Select(p=>p.GetValue(row)).ToArray());
        }
        Table("Totals",Aggregate(saved.Lines!));
        Table("Results",saved.Lines!.Select(ShowLine));
        Table("Statics",saved.Lines!.Where(r=>r.Statics!=null).Select(r=>
        {
            var f=r.Statics!;
            return new { r.Stage,r.Member,r.Case,r.EffectivePhi,f.Vertical,f.UpliftForce,f.HorizontalX,f.HorizontalY,
                f.MomentX,f.MomentY,f.Ex,f.Ey,f.EffectiveB,f.EffectiveL,f.Minimum,f.Maximum };
        }));
        Table("Forces",saved.Lines!.Where(r=>r.Check!=null).Select(r=>
        {
            var f=r.Check!;
            return new { r.Stage,r.Member,r.Case,f.B,f.L,f.Rotation,f.X,f.Y,f.AlongX,f.AlongY,
                f.Vertical,f.UpliftForce,f.MomentX,f.MomentY,f.FinalX,f.FinalY,f.Minimum,f.MinimumPassive,
                f.GammaC,f.GammaN,f.Friction,PassiveForce=f.Passive,f.Demand,f.Capacity,f.Margin,f.Utilization,f.RequiredPassive };
        }));
        Table("Task",new[]{study});
        Table("Group",study.Members.Select(id=>new MemberRow { Member=id,Included=true }));
        Table("Stages",study.Stages);
        Table("Overrides",study.Overrides);
        Table("Soils",study.Soils);
        Table("Cases",study.Cases);
        Table("Loads",study.Loads);
        return csv.ToString();
    }
}
