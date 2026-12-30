using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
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
    readonly List<DataGrid> editors = [];
    readonly List<BearingRevision> history = [];
    BearingRevision? revision;
    BearingStudy study = new();
    string baseline = "";
    int structureIndex = -1;
    int historyIndex = -1;
    bool switching;
    DataGrid results = null!, cases = null!, loads = null!, stages = null!;
    List<MemberRow> group = [];
    sealed class MemberRow
    {
        public bool Included { get; set; }
        public int Member { get; init; }
        public string Name { get; init; } = "";
    }
    sealed record Choice(object Value, string Label);
    sealed record Summary(string Stage, int Member, string Case, string Deformation, string Bearing,
        string Reasons, string Sliding, string Triggers, double? H, double? Ratio, double? Limit, string Gaps);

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
        Closing+=(_,e)=>e.Cancel=!CanLeave();
        Structure.SelectedIndex=Math.Max(0,site.Structures.FindIndex(s=>site.AllFoundations.Any(f=>
            f.StructureId==s.Id && selected.Contains(f.Id))));
    }

    bool Commit()
    {
        foreach (var grid in editors)
            if (!grid.CommitEdit(DataGridEditingUnit.Cell,true) || !grid.CommitEdit(DataGridEditingUnit.Row,true))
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
        GridFor("Overrides",study.Overrides,true);
        GridFor("Soils",study.Soils,true);
        cases=GridFor("Cases",study.Cases,true);
        loads=GridFor("Loads",study.Loads,true);
        results=GridFor("Results",new List<Summary>(),false);
        results.IsReadOnly=true;
        results.MouseDoubleClick+=(_,_) =>
        {
            if (results.SelectedItem is not Summary line || !Commit()) return;
            var load=study.Loads.FirstOrDefault(x=>x.Member==line.Member && x.Stage==line.Stage && x.Case==line.Case);
            var expected=study.Cases.FirstOrDefault(x=>x.Stage==line.Stage && x.Case==line.Case);
            var grid=load!=null ? loads : expected!=null ? cases : stages;
            Tabs.SelectedIndex=editors.IndexOf(grid);
            grid.SelectedItem=(object?)load ?? (object?)expected ?? study.Stages.FirstOrDefault(x=>x.Stage==line.Stage);
            if (grid.SelectedItem!=null) grid.ScrollIntoView(grid.SelectedItem);
        };
        editors.Remove(results);
    }

    DataGrid GridFor<T>(string key, List<T> rows, bool add)
    {
        var grid=new DataGrid { AutoGenerateColumns=false, CanUserAddRows=add, CanUserDeleteRows=add,
            ItemsSource=rows, FrozenColumnCount=0, MinColumnWidth=84, RowHeight=30 };
        foreach (var p in typeof(T).GetProperties().Where(p=>!p.PropertyType.IsGenericType ||
            Nullable.GetUnderlyingType(p.PropertyType)!=null).OrderBy(p=>p.Name switch
            {
                "Stage"=>0, "Member"=>1, "Case"=>2, _=>3
            }))
        {
            if (typeof(T)==typeof(BearingStudy) && p.Name is "Id" or "Structure") continue;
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
        };
        grid.PreviewKeyDown+=(_,e)=>{ if (e.Key==System.Windows.Input.Key.Delete) Invalidate(); };
        var panel=new DockPanel();
        var hint=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6,8,6,10) };
        hint.SetResourceReference(TextBlock.TextProperty,"Br"+key+"Help");
        DockPanel.SetDock(hint,Dock.Top);
        panel.Children.Add(hint);
        panel.Children.Add(grid);
        var tab=new TabItem { Content=panel };
        tab.SetResourceReference(HeaderedContentControl.HeaderProperty,"Br"+key);
        Tabs.Items.Add(tab);
        editors.Add(grid);
        return grid;
    }

    void Invalidate()
    {
        results.ItemsSource=null;
        Status.Text=L("Changed");
    }

    Summary ShowLine(BearingLine r) => new(r.Stage,r.Member,r.Case,Label(r.Deformation),Label(r.Bearing),
        string.Join(", ",r.Reasons.Select(x=>x=="OtherRule" ? L(x) : x)),Label(r.Sliding),
        string.Join(", ",r.Triggers),r.H,r.Ratio,r.Limit,string.Join(" · ",r.Gaps.Select(L)));

    void Display()
    {
        if (!Commit()) return;
        var lines=revision?.Lines ?? [];
        var shown=lines.Where(r=>(Filter.IsChecked!=true || selected.Contains(r.Member)) &&
            (OnlyGaps.IsChecked!=true || r.Gaps.Length>0)).Select(ShowLine).ToList();
        results.ItemsSource=shown;
        Status.Text=string.Format(L("Coverage"),study.Members.Count,site.AllFoundations.Count(f=>f.StructureId==study.Structure),shown.Count,lines.Length,
            lines.Count(r=>r.Gaps.Length>0),revision?.Lines==null ? L("Draft") :
            revision.Current(site,study) ? L("Current") : L("Stale"),
            study.Members.Count*study.Cases.Count,study.Loads.Count);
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

    void Refresh(DataGrid grid)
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
        Refresh(stages);
    }

    void Paste_Click(object sender,RoutedEventArgs e)
    {
        if (!Commit()) return;
        if (cases.SelectedItem is not BearingCase c) { MessageBox.Show(this,L("CasesHelp")); return; }
        try
        {
            var rows=GroundBearing.Parse(Clipboard.GetText(),c.Stage,c.Case);
            var first=rows[0];
            if (MessageBox.Show(this,string.Format(L("Preview"),rows.Count,c.Stage,c.Case,c.Axes,c.Point,
                first.Member,first.N,first.Qx,first.Qy,first.Mx,first.My,first.Mz),Title,
                MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
            study.Loads.AddRange(rows);
            Refresh(loads);
        }
        catch (FormatException ex) { MessageBox.Show(this,L("Invalid")+" "+ex.Message); }
        catch (System.Runtime.InteropServices.COMException ex) { MessageBox.Show(this,ex.Message); }
    }

    void Csv_Click(object sender,RoutedEventArgs e)
    {
        if (!Commit()) return;
        if (revision?.Lines==null || revision.Input!=JsonSerializer.Serialize(study))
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
        Line(L("Title"),study.Id,L("Structure"),study.Structure,L("Method"),saved.Method,saved.Saved,
            saved.Current(site,study) ? L("Current") : L("Stale"));
        Line(L("Scope"));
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
        Table("Results",saved.Lines!.Select(ShowLine));
        Table("Task",new[]{study});
        Table("Group",group.Where(x=>x.Included));
        Table("Stages",study.Stages);
        Table("Overrides",study.Overrides);
        Table("Soils",study.Soils);
        Table("Cases",study.Cases);
        Table("Loads",study.Loads);
        return csv.ToString();
    }
}
