using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using ScottPlot.Avalonia;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.App;

public sealed partial class Shell
{
    private readonly DispatcherTimer plotTimer=new(){Interval=TimeSpan.FromMilliseconds(70)};
    internal int Draws;
    private readonly Dictionary<string,Statistics> totals=[];
    private string search="";
    private int preset;
    private Control LiveView()
    {
        var culture=Locale;
        var seconds=T("secondUnit");
        string Format(object? value,Parameter signal)
        {
            if (value is not decimal n) return value?.ToString()??"—";
            var scale=(decimal?)signal.Row["scale"]??1;
            return Scaled(n,scale,culture);
        }
        var parameters=Parameter.List(vm.Data,vm.Demo);
        if (vm.Selection.Count==0 && !vm.Working && vm.Opened==null)
            vm.Selection.UnionWith(vm.Data.Get("live","demo")["battery"]!.AsArray().Select(id=>id!.ToString()));
        var selected=parameters.Where(p=>vm.Selection.Contains(p.Id)).ToList();
        var count=Label($"{selected.Count} / 40",14,Accent,true);
        var catalog=Column();
        var filter=new TextBox { Text=search,PlaceholderText=T("lookup"),Width=290 };
        void Filter()
        {
            catalog.Children.Clear();
            string? section=null;
            foreach (var p in parameters.OrderBy(x=>x.Section).ThenBy(x=>x.Target))
            {
                string description=$"{p.Name(vm.Settings.Russian)} · {Unit(p.Unit)}\n{p.Target:X4} / {p.Did:X4} · {T(p.Row["status"]!.ToString())} · "+
                    (p.Extended?T("extended"):T("defaultSession"))+(p.DriveSafe?" · "+T("driveSafe"):"");
                if (!description.Contains(search,StringComparison.OrdinalIgnoreCase)) continue;
                if (section!=p.Section)
                {
                    catalog.Children.Add(Label(T("section_"+p.Section),14,Accent,true));
                    section=p.Section;
                }
                var box = new CheckBox { Content=Label(description,12),IsChecked=vm.Selection.Contains(p.Id),
                    IsEnabled=vm.Monitor==null, MaxWidth=300 };
                box.IsCheckedChanged+=(_,_)=>{
                    if (box.IsChecked==true && vm.Selection.Count<40) vm.Selection.Add(p.Id);
                    else {vm.Selection.Remove(p.Id);box.IsChecked=false;}
                    count.Text=$"{vm.Selection.Count} / 40";
                };
                catalog.Children.Add(box);
            }
        }
        filter.TextChanged+=(_,_)=>{search=filter.Text??"";Filter();};
        Filter();
        var presets=Select(T("sets").Split(';'),preset,i=>{
            preset=i;
            vm.Choose(i==vm.Presets.Length?"custom":vm.Presets[i]);
        },215);
        presets.IsEnabled=vm.Monitor==null;
        var confirm=new CheckBox { Content=T("confirmLive"),IsChecked=vm.ExtendedConsent,IsEnabled=!vm.Working };
        confirm.IsCheckedChanged+=(_,_)=>vm.ExtendedConsent=vm.ConfirmPark=confirm.IsChecked==true;
        var checks=new CheckBox{Content=T("checkFaults"),IsChecked=vm.CheckFaults,IsEnabled=!vm.Working};
        checks.IsCheckedChanged+=(_,_)=>vm.CheckFaults=checks.IsChecked==true;
        var record=new CheckBox{Content=T("recordLive"),IsChecked=vm.RecordLive,IsEnabled=!vm.Working};
        record.IsCheckedChanged+=(_,_)=>checks.IsChecked=vm.RecordLive=record.IsChecked==true;
        var left=Column(Row(presets,count),Label(vm.Joint?T("accelHint"):"",12,Sub),filter,new ScrollViewer {Height=198,Content=catalog},record,checks,confirm,
            ActionButton(T("saveSet"),()=>{vm.Settings.Custom=vm.Selection.ToArray();vm.Save();}));
        left.Width=310;
        var plot=new AvaPlot {Height=244,Name="LiveChart"};
        plot.Plot.Axes.Bottom.Label.Text=T("seconds");
        string Tick(double x)=>x.ToString("0.###",culture);
        plot.Plot.Axes.Bottom.TickGenerator=new ScottPlot.TickGenerators.NumericAutomatic{LabelFormatter=Tick};
        plot.Plot.Legend.IsVisible=false;
        var legend=new CheckBox{Content=T("legend")};
        legend.IsCheckedChanged+=(_,_)=>{plot.Plot.Legend.IsVisible=legend.IsChecked==true;plot.Refresh();};
        plot.Plot.RenderManager.RenderFinished += (_,_) => Interlocked.Increment(ref Draws);
        var table=Column();
        var cursor=Label("—",12,Sub);
        var rows=new Dictionary<string,TextBlock>();
        var lines=new Dictionary<string,ScottPlot.Plottables.DataLogger>();
        var units=new Dictionary<string,ScottPlot.IYAxis>();
        var names=new List<string>();
        var axisA=new ComboBox { Width=92 };
        var axisB=new ComboBox { Width=92 };
        void Axes()
        {
            foreach (var (unit,axis) in units)
                axis.IsVisible = names.IndexOf(unit)==axisA.SelectedIndex || names.IndexOf(unit)==axisB.SelectedIndex;
            foreach (var line in lines.Values) line.IsVisible=line.Axes.YAxis.IsVisible;
        }

        axisA.SelectionChanged+=(_,_)=>Axes();
        axisB.SelectionChanged+=(_,_)=>Axes();
        var pending=new List<Sample>();
        DateTime? origin=null;
        var status=Label("",13,Sub);
        if (vm.Monitor==null && !vm.Working) pending.AddRange(vm.Playback(vm.PageOffset));
        var recoverSpeed=ActionButton(T("confirmStopped"),()=>vm.Link?.ConfirmStopped());
        recoverSpeed.IsVisible=false;
        void Draw()
        {
            if (vm.Monitor!=null)
                while (vm.Updates.TryDequeue(out var item)) pending.Add(item);
            foreach (var s in pending)
            {
                origin??=s.At;
                double x=vm.Monitor==null?(s.At-origin.Value).TotalSeconds:s.Milliseconds/1000d;
                if (s.Status=="event") {plot.Plot.Add.VerticalLine(x);continue;}
                var parameter=parameters.FirstOrDefault(x=>x.Id==s.Parameter);
                if (parameter==null) continue;
                if (!rows.ContainsKey(s.Parameter))
                {
                    var row=Label("",13);
                    table.Children.Add(row);
                    rows[s.Parameter]=row;
                    totals[s.Parameter]=new();
                }
                if (!Enum.TryParse<ReadingStatus>(s.Status,out var kind)) continue;
                var numeric=decimal.TryParse(s.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var number);
                totals[s.Parameter].Add(new(s.At,s.Milliseconds,parameter,new(kind,s.Raw,numeric?number:s.Value)));
                if (!numeric || kind!=ReadingStatus.Value) continue;
                if (!lines.TryGetValue(s.Parameter,out var line))
                {
                    if (!units.TryGetValue(s.Unit,out var axis))
                    {
                        axis=units.Count==0?plot.Plot.Axes.Left:plot.Plot.Axes.AddRightAxis();
                        axis.Label.Text=Unit(s.Unit);
                        axis.TickGenerator=new ScottPlot.TickGenerators.NumericAutomatic{LabelFormatter=Tick};
                        units[s.Unit]=axis;
                        names.Add(s.Unit);
                        axisA.Items.Add(Unit(s.Unit));
                        axisB.Items.Add(Unit(s.Unit));
                        if (names.Count==1) axisA.SelectedIndex=0;
                        if (names.Count==2) axisB.SelectedIndex=1;
                    }
                    line=plot.Plot.Add.DataLogger();
                    line.LegendText=parameter.Name(vm.Settings.Russian);
                    plot.Plot.Legend.IsVisible=legend.IsChecked==true;
                    line.Axes.YAxis=axis;
                    line.ManageAxisLimits=false;
                    lines[s.Parameter]=line;
                    Axes();
                }
                if (line.Data.Coordinates.Count>=4096) line.Data.Coordinates.RemoveRange(0,512);
                line.Add(x,(double)number);
            }
            if (pending.Count>0 && !manualZoom) plot.Plot.Axes.AutoScale();
            pending.Clear();
            recoverSpeed.IsVisible=vm.Link?.SpeedLost==true;
            if (vm.Monitor!=null)
                foreach(var p in selected.Where(p=>!rows.ContainsKey(p.Id)))
                {
                    rows[p.Id]=Label("",13);
                    totals[p.Id]=new();
                    table.Children.Add(rows[p.Id]);
                }
            foreach(var (id,row) in rows)
            {
                var stats=totals[id];
                var last=stats.Last;
                var age=last==null?0:(DateTime.UtcNow-last.At).TotalSeconds;
                row.Foreground=vm.Monitor!=null && stats.Stale(DateTime.UtcNow,vm.Monitor.Period)?Sub:Ink;
                row.FontSize=vm.Link?.Moving==true?22:13;
                if (vm.Link is {Moving:true} link && parameters.First(x=>x.Id==id) is {} p && !link.CanDrive(link.Resolve(p.Target),p.Did))
                {
                    row.Text=p.Name(vm.Settings.Russian)+" — "+T(p.DriveSafe?"notPrimed":"driveWarning");
                    continue;
                }
                row.Text=last==null?parameters.First(x=>x.Id==id).Name(vm.Settings.Russian)+" —":$"{last.Signal.Name(vm.Settings.Russian)}   {Format(last.Reading.Value,last.Signal)} {Unit(last.Signal.Unit)}   "+
                    $"{Format(stats.Minimum,last.Signal)} / {Format(stats.Maximum,last.Signal)} / {Format(stats.Mean,last.Signal)}   {last.At.ToLocalTime():HH:mm:ss}   {age.ToString("F1",culture)} {seconds}";
            }
            status.Text=recoverSpeed.IsVisible?T("speedLost"):vm.Link?.Moving==true?T("driveWarning"):vm.Exported==null?"":System.IO.Path.GetFileName(vm.Exported);
            plot.Refresh();
        }
        plot.PointerWheelChanged+=(_,_)=>manualZoom=true;
        plot.PointerMoved+=(_,e)=>{
            var point=e.GetPosition(plot);
            var position=plot.Plot.GetCoordinates(new ScottPlot.Pixel((float)point.X,(float)point.Y));
            cursor.Text=$"{position.X.ToString("0.##",culture)} {seconds} · {position.Y.ToString("0.###",culture)}";
        };
        var drive=new CheckBox {Content=T("driving"),IsChecked=vm.Drive};
        drive.IsCheckedChanged+=async (_,_)=>{
            vm.Drive=drive.IsChecked==true;
            if(vm.Link!=null) await vm.Link.Driving(vm.Drive);
        };
        var actions=vm.Monitor==null ? Row(Command("observe",vm.ObserveCommand,primary:true),drive,
            ActionButton("CSV",()=>{if((vm.Session?.Id??vm.Opened) is {} id)ReportDialog(id,"csv");}),
            ActionButton("‹",()=>{vm.PageOffset=Math.Max(0,vm.PageOffset-500);RenderPage();}),
            ActionButton("›",()=>{vm.PageOffset+=500;RenderPage();}))
            :Row(Command("stopLive",vm.ObserveCancelCommand),ActionButton(T("pauseLive"),()=>{
                if(vm.Monitor!=null) vm.Monitor.Paused=!vm.Monitor.Paused;
            }),ActionButton(T("mark"),()=>Interlocked.Increment(ref vm.Marks)),drive);
        if (vm.Difference is {} delta && delta.Appeared.Count>0)
            actions.Children.Add(Label("+ "+string.Join(" ",delta.Appeared.Take(2).Select(c=>c.Sae)),13,Accent,true));
        var header=Column(actions,status,recoverSpeed,plot,Row(axisA,axisB,legend,cursor,ActionButton(T("fit"),()=>{manualZoom=false;plot.Plot.Axes.AutoScale();plot.Refresh();})),
            Label(T("metrics"),12,Accent,true));
        DockPanel.SetDock(header,Dock.Top);
        var right=new DockPanel{Children={header,new ScrollViewer{Content=table}}};
        var grid=new Grid {ColumnDefinitions=new("320,16,*")};
        Grid.SetColumn(right,2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        void Update(object? sender,EventArgs args)=>Draw();
        grid.AttachedToVisualTree+=(_,_)=>{
            plotTimer.Tick+=Update;
            if(vm.Monitor!=null) plotTimer.Start();
            else Draw();
        };
        grid.DetachedFromVisualTree+=(_,_)=>{plotTimer.Stop();plotTimer.Tick-=Update;};
        return grid;
    }
    private bool manualZoom;
}
