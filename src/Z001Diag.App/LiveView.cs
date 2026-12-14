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
        var parameters=Parameter.List(vm.Data,vm.Demo);
        var selected=parameters.Where(p=>vm.Selection.Contains(p.Id)).ToList();
        var count=Label($"{selected.Count} / 40",14,Accent,true);
        var catalog=Column();
        var filter=new TextBox { Text=search,PlaceholderText=T("lookup"),Width=290 };
        void Filter()
        {
            catalog.Children.Clear();
            foreach (var p in parameters)
            {
                string description=$"{p.Name(vm.Settings.Russian)} · {p.Unit}\n{p.Target:X4} / {p.Did:X4} · {T(p.Row["status"]!.ToString())} · "+
                    (p.Extended?T("extended"):T("defaultSession"))+(p.DriveSafe?" · "+T("driveSafe"):"");
                if (!description.Contains(search,StringComparison.OrdinalIgnoreCase)) continue;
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
            vm.Choose(i==6?"custom":vm.Presets[i]);
        },215);
        presets.IsEnabled=vm.Monitor==null;
        var left=Column(Row(presets,count),filter,new ScrollViewer {Height=302,Content=catalog},
            ActionButton(T("saveSet"),()=>{vm.Settings.Custom=vm.Selection.ToArray();vm.Save();}));
        left.Width=310;
        var plot=new AvaPlot {Height=244,Name="LiveChart"};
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
                axis.IsVisible = unit == axisA.SelectedItem as string || unit == axisB.SelectedItem as string;
            foreach (var line in lines.Values) line.IsVisible=line.Axes.YAxis.IsVisible;
        }

        axisA.SelectionChanged+=(_,_)=>Axes();
        axisB.SelectionChanged+=(_,_)=>Axes();
        var pending=new List<Sample>();
        var status=Label("",13,Sub);
        if (vm.Monitor==null && !vm.Working) pending.AddRange(vm.Playback(vm.PageOffset));
        void Draw()
        {
            while (vm.Updates.TryDequeue(out var item)) pending.Add(item);
            foreach (var s in pending)
            {
                if (s.Status=="event") {plot.Plot.Add.VerticalLine(s.Milliseconds/1000d);continue;}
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
                        axis.Label.Text=s.Unit;
                        units[s.Unit]=axis;
                        names.Add(s.Unit);
                        axisA.Items.Add(s.Unit);
                        axisB.Items.Add(s.Unit);
                        if (names.Count==1) axisA.SelectedIndex=0;
                        if (names.Count==2) axisB.SelectedIndex=1;
                    }
                    line=plot.Plot.Add.DataLogger();
                    line.Axes.YAxis=axis;
                    line.ManageAxisLimits=false;
                    lines[s.Parameter]=line;
                    Axes();
                }
                line.Add(s.Milliseconds/1000d,(double)number);
            }
            if (pending.Count>0 && !manualZoom) plot.Plot.Axes.AutoScale();
            pending.Clear();
            foreach(var (id,row) in rows)
            {
                var stats=totals[id];
                var last=stats.Last;
                var age=last==null?0:(DateTime.UtcNow-last.At).TotalSeconds;
                row.Foreground=vm.Monitor!=null && stats.Stale(DateTime.UtcNow,vm.Monitor.Period)?Sub:Ink;
                row.FontSize=vm.Link?.Moving==true?22:13;
                row.Text=last==null?id+" —":$"{last.Signal.Name(vm.Settings.Russian)}   {last.Reading.Value} {last.Signal.Unit}   "+
                    $"{stats.Minimum:0.##} / {stats.Maximum:0.##} / {stats.Mean:0.##}   {last.At.ToLocalTime():HH:mm:ss}   {age:0.0} s";
            }
            status.Text=vm.Link?.Moving==true?T("driveWarning"):vm.Exported==null?"":System.IO.Path.GetFileName(vm.Exported);
            plot.Refresh();
        }
        plot.PointerWheelChanged+=(_,_)=>manualZoom=true;
        plot.PointerMoved+=(_,e)=>{
            var point=e.GetPosition(plot);
            var position=plot.Plot.GetCoordinates(new ScottPlot.Pixel((float)point.X,(float)point.Y));
            cursor.Text=$"{position.X:F2} s · {position.Y:F3}";
        };
        var drive=new CheckBox {Content=T("driving"),IsChecked=vm.Drive};
        drive.IsCheckedChanged+=async (_,_)=>{
            vm.Drive=drive.IsChecked==true;
            if(vm.Link!=null) await vm.Link.Driving(vm.Drive);
        };
        var actions=vm.Monitor==null ? Row(Command("observe",vm.ObserveCommand,primary:true),drive,
            ActionButton("CSV",async ()=>await vm.Export()),
            ActionButton("‹",()=>{vm.PageOffset=Math.Max(0,vm.PageOffset-500);RenderPage();}),
            ActionButton("›",()=>{vm.PageOffset+=500;RenderPage();}))
            :Row(Command("stopLive",vm.ObserveCancelCommand),ActionButton(T("pauseLive"),()=>{
                if(vm.Monitor!=null) vm.Monitor.Paused=!vm.Monitor.Paused;
            }),ActionButton(T("mark"),()=>Interlocked.Increment(ref vm.Marks)),drive);
        var right=Column(actions,status,plot,Row(axisA,axisB,cursor,ActionButton(T("fit"),()=>{manualZoom=false;plot.Plot.Axes.AutoScale();plot.Refresh();})),
            Label(T("metrics"),12,Accent,true),new ScrollViewer{Height=150,Content=table});
        var grid=new Grid {ColumnDefinitions=new("320,16,*")};
        Grid.SetColumn(right,2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        void Update(object? sender,EventArgs args)=>Draw();
        grid.AttachedToVisualTree+=(_,_)=>{plotTimer.Tick+=Update;plotTimer.Start();};
        grid.DetachedFromVisualTree+=(_,_)=>{plotTimer.Stop();plotTimer.Tick-=Update;};
        return grid;
    }
    private bool manualZoom;
}
