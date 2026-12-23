using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.App;

public sealed partial class Shell : Window
{
    private readonly Workspace vm;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly ICards cards;
    private readonly DateTime started = DateTime.UtcNow;
    private bool showAll, closing, closed;
    public int Page { get; private set; }
    private string T(string key) => vm.Text(key);
    private string[] Sections => T("nav").Split(';');
    private bool Dark => ActualThemeVariant == ThemeVariant.Dark;
    private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));
    private IBrush Ink => Brush(Dark ? "#EFF5FA" : "#142738");
    private IBrush Sub => Brush(Dark ? "#B2C4D4" : "#4B6175");
    private IBrush Surface => Brush(Dark ? "#1D2D3C" : "#FFFFFF");
    private IBrush Accent => Brush(Dark ? "#69DFCD" : "#006C61");
    private static TextBlock Label(string text, double size = 14, IBrush? color = null, bool bold = false)
    {
        var label = new TextBlock { Text=text, FontSize=size, TextWrapping=TextWrapping.Wrap,
            FontWeight=bold ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment=VerticalAlignment.Center };
        if (color != null) label.Foreground = color;
        return label;
    }
    private static StackPanel Stack(bool horizontal, params Control[] children)
    {
        var panel = new StackPanel { Orientation=horizontal ? Orientation.Horizontal : Orientation.Vertical, Spacing=12 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }
    private static StackPanel Row(params Control[] c) => Stack(true,c);
    private static StackPanel Column(params Control[] c) => Stack(false,c);
    private Border Box(Control child) => new() { Background=Surface, Padding=new Thickness(22),
        CornerRadius=new CornerRadius(12), Child=child };
    private Button ActionButton(string text, Action action, bool primary=false)
    {
        var button = new Button { Content=text, Padding=new Thickness(15,10), CornerRadius=new CornerRadius(7),
            VerticalAlignment=VerticalAlignment.Center, Command=new RelayCommand(action) };
        if (primary) { button.Background=Brush("#006C61"); button.Foreground=Brush("#FFFFFF"); }
        return button;
    }
    private Button Command(string key, System.Windows.Input.ICommand command, object? parameter=null, bool primary=false)
    {
        var button = ActionButton(T(key),()=>{},primary);
        button.CommandParameter = parameter;
        button.Command = command;
        return button;
    }
    private static ComboBox Select(string[] items, int index, Action<int> change, double width=270)
    {
        var select = new ComboBox { ItemsSource=items, SelectedIndex=index, Width=width };
        select.SelectionChanged += (_,_) => { if (select.SelectedIndex >= 0) change(select.SelectedIndex); };
        return select;
    }
    private Control Language() => Select(T("languages").Split(';'),vm.Settings.Russian?0:1,i => { vm.Settings.Russian=i==0; vm.Save(); },155);
    public Shell(Workspace model, ICards? adapters=null, bool automatic=true)
    {
        vm=model;
        FontFeatures = [FontFeature.Parse("-calt")];
        cards=adapters ?? (OperatingSystem.IsWindows() ? new WindowsCards() : new LinuxCards());
        DataContext=vm;
        Title=T("brand");
        Width=1280; Height=720; MinWidth=1280; MinHeight=720;
        FontFamily=new FontFamily("avares://Avalonia.Fonts.Inter/Assets#Inter");
        vm.Changed += RenderPage;
        timer.Tick += async (_,_) =>
        {
            await vm.Tick();
            if (Page == 0 && !vm.Online && !vm.Working && vm.Settings.Accepted && vm.Card?.Adapter == null && FocusManager?.GetFocusedElement() is not TextBox) RenderPage();
        };
        if (automatic) timer.Start();
        Closing += async (_,e) =>
        {
            if (closed) return;
            e.Cancel=true;
            if (closing) return;
            closing=true;
            timer.Stop();
            vm.Changed -= RenderPage;
            await vm.DisposeAsync();
            closed=true;
            Dispatcher.UIThread.Post(Close);
        };
        RenderPage();
    }

    public void Navigate(int page) { Page=page; vm.Link?.Touch(); RenderPage(); }
    public void Failure(Exception error)
    {
        vm.Error(error);
        var popup = new Window { Width=550,Height=245, Title=T("brand"),WindowStartupLocation=WindowStartupLocation.CenterOwner };
        popup.Height=275;
        popup.Content = new Border { Padding=new Thickness(24),Child=Column(Label(T("failed")),Label(AppLog.Summary(error),13,Sub),Label(vm.Log.Folder),
            ActionButton(T("bundle"),()=> { popup.Close();SupportBundle(); },true)) };
        popup.Show(this);
    }

    public void RenderPage()
    {
        RequestedThemeVariant=vm.Settings.Theme switch { 1=>ThemeVariant.Light,2=>ThemeVariant.Dark,_=>ThemeVariant.Default };
        Background=Brush(Dark ? "#101D29" : "#F2F6F9");
        Foreground=Ink;
        if (!vm.Settings.Accepted)
        {
            var notice = Box(Column(Row(Label(T("brand"),18,Accent,true),Language()),Label(T("intro"),30,Ink,true),
                Label(T("warning"),17,Sub),Command("accept",vm.AcceptCommand,primary:true)));
            notice.Width=640; notice.VerticalAlignment=VerticalAlignment.Center;
            Content=notice;
            return;
        }
        var rail = Column(Label(T("brand"),23,Brush("#FFFFFF"),true),Label(T("tag"),11,Brush("#7DE6CD"),true));
        rail.Spacing=5;
        rail.Children.Add(new Border {Height=14});
        for (int i=0;i<Sections.Length;i++)
        {
            int index=i;
            var button=ActionButton(Sections[i],()=>Navigate(index));
            button.Content=Row(Label((i+1).ToString("00"),12,Brush("#A6D8D6")),Label(Sections[i],14,Brush("#F3FAFF"),i==Page));
            button.Height=38; button.Padding=new Thickness(10,4);
            button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.Background=i==Page?Brush("#14655F"):Brush("#122B3B");
            rail.Children.Add(button);
        }
        var menu = new Border { Background=Brush("#122B3B"),Width=235,Padding=new Thickness(16,24),Child=rail };
        DockPanel.SetDock(menu,Dock.Left);
        var status = StatusBar();
        DockPanel.SetDock(status,Dock.Top);
        var body = Column(Label(Sections[Page],27,Ink,true));
        body.Margin=new Thickness(30,22);
        if(vm.WaitingForPark) body.Children.Add(ActionButton(T("continueParked"),vm.ContinueParked,true));
        if (vm.Warning.Length>0) body.Children.Add(Label(T(vm.Warning),15,Brush(Dark?"#FFCF82":"#924400"),true));
        if (vm.Progress != null || vm.Operation is "scan" or "full")
        {
            var progress = vm.Progress ?? new(0,1,0);
            body.Children.Add(Row(new ProgressBar { Width=350, Maximum=progress.Total,Value=progress.Done },
                Label($"{progress.Done} / {progress.Total}"),Label(string.Format(T("remaining"),progress.Seconds)),
                Command("cancel",vm.ClearCommand.IsRunning?vm.ClearCancelCommand:vm.ScanCancelCommand)));
        }
        if (vm.Operation=="details") body.Children.Add(Command("cancel",vm.DetailCancelCommand));
        var section = Section();
        Control content;
        if (Page == 3 && section is DockPanel || Page == 4)
        {
            DockPanel.SetDock(body, Dock.Top);
            body.Margin = new Thickness(0,0,0,12);
            content = new DockPanel { Margin = new Thickness(30,22), Children = { body, section } };
        }
        else
        {
            body.Children.Add(section);
            content = new ScrollViewer { Content = body };
        }
        Content=new DockPanel { Children={menu,status,content} };
    }

    private Control StatusBar()
    {
        var state=vm.Link?.Status;
        string mode=vm.Link?.Moving==true?"moving":state?.Speed switch { >0=>"moving",0=>"parked",_=>"" };
        var line = Row(Label(vm.Online && vm.Demo?T("demo"):T("tag"),12,Accent,true),
            Label(vm.Online?T("connected"):T("disconnected"),14,Ink,true),
            Label(vm.Online ? vm.Passport?.Model??(vm.Demo?ProfileName(vm.Model):"") : "",13,Sub),
            ActionButton(vm.Online?vm.DisplayVin:"—",()=> {vm.Reveal=!vm.Reveal; RenderPage();}),
            Label(F(state?.Volts)+" "+T("volts"),14,Ink,true),
            Label(mode==""?"—":T(mode)),Label(F(state?.Speed)+" "+T("speed")),
            Label(state?.Park switch {true=>"P",false=>"≠ P",_=>"P —"}),
            Label(T("power")+" · "+(state?.Power switch { "parked"=>T("parked"),"awake"=>T("awake"),null=>"—",_=>T("on")})),Label(T(vm.Operation),13,Accent,true));
        ToolTip.SetTip(line.Children[3],T(vm.Reveal?"hideVin":"showVin"));
        return new Border {Background=Surface,Padding=new Thickness(24,12),Child=line};
    }

    private Control Section()
    {
        if (Page==0) return ConnectView();
        if (Page==1) return Overview();
        if (Page==2) return ModuleView();
        if (Page==3) return FaultView();
        if (Page==4) return LiveView();
        if (Page==5) return PackView(false);
        if (Page==6) return HealthView();
        if (Page==7) return PackView(true);
        if (Page==8) return Multimedia();
        if (Page==9) return ResearchView();
        if (Page==10) return Sessions();
        if (Page==11) return Frames();
        if (Page==12)
        {
            var idle=new NumericUpDown { Minimum=15,Maximum=600,Value=vm.Safety.Idle,Width=150,HorizontalAlignment=HorizontalAlignment.Left };
            var tester=new TextBox {Text=vm.Settings.Tester ?? (string)vm.Data.Get("vehicles","sea")["doip"]!["tester_address"]!["value"]!,
                Width=150,HorizontalAlignment=HorizontalAlignment.Left,IsEnabled=vm.Link==null};
            var folder=new TextBox {Text=vm.Paths.Sessions,IsEnabled=!vm.Paths.Portable && vm.Link==null};
            return Box(Column(Label(T("language")),Language(),Label(T("theme")),
                Select(T("themes").Split(';'),vm.Settings.Theme,i=>{vm.Settings.Theme=i;vm.Save();}),
                Row(Column(Label(T("idle")),idle),Column(Label(T("tester")),tester)),Label(T("sessions")),folder,
                ActionButton(T("save"),()=> { vm.Settings.Tester=tester.Text;vm.Settings.Idle=(int?)idle.Value;vm.Settings.Folder=folder.Text;vm.Save(); },true)));
        }
        if (Page==13)
        {
            var guide=Column(Label(T("brand")+"  1.0.0-rc.10",20,Accent,true),
                Label(T("warning"),16,Sub),Label(T("readOnly")),Label(vm.Log.Folder));
            string locale=vm.Settings.Russian?"ru":"en";
            using var stream=typeof(Desktop).Assembly.GetManifestResourceStream($"Guide.GUIDE.{locale}.md")!;
            using var reader=new StreamReader(stream);
            while(reader.ReadLine() is {} line)
            {
                if(string.IsNullOrWhiteSpace(line))continue;
                bool heading=line.StartsWith('#');
                guide.Children.Add(Label(line.TrimStart('#',' '),heading?18:15,heading?Accent:Ink,heading));
            }
            return Box(guide);
        }
        int stage=Page switch {3=>2,4 or 8=>3,5 or 6=>4,7=>5,_=>1};
        return Box(Label(string.Format(T("future"),stage),18,Sub));
    }

    private string ProfileName(string id)
    {
        var row = vm.Data.Rows("vehicles").FirstOrDefault(r => (string?)r["id"] == id);
        if (row == null) return id;
        var pack = vm.Data.Rows("packs").FirstOrDefault(p => (string?)p["id"] == (string?)row["battery"]);
        var years = row["years"]!.AsArray();
        string name = (string)row["model"]!;
        if (id != "sea" && years.Count > 0) name += " · " + (years.Count == 1 ? years[0] : $"{years[0]}–{years[^1]}");
        if ((int?)pack?["voltage_class"] is int volts) name += $" · {volts} {T("volts")}";
        return name;
    }

    private Control ConnectView()
    {
        var main=Column();
        if (vm.Link==null && !vm.Working)
        {
            var list=SystemCards.Visible(cards,showAll);
            vm.Card=list.FirstOrDefault(c=>c==vm.Card)??list.FirstOrDefault();
            var manual=new TextBox { PlaceholderText=T("manual"),Text=vm.Manual,Width=240 };
            manual.TextChanged+=(_,_)=>vm.Manual=manual.Text??"";
            var all=new CheckBox { Content=T("showAll"),IsChecked=showAll };
            all.IsCheckedChanged+=(_,_)=>{showAll=all.IsChecked==true;RenderPage();};
            var connect=Command("connect",vm.ConnectCommand,false,true);
            connect.IsEnabled=vm.Card is {Up:true,Adapter:not null};
            var selection=Column(Label(T("adapter"),18,Ink,true),all);
            if (list.Length==0) selection.Children.Add(Label(T("none"),14,Sub));
            else selection.Children.Add(Select(list.Select(c=>$"{c.Name}   {c.Adapter?.Address}   ·   {T(c.State(DateTime.UtcNow-started).ToString())}").ToArray(),
                Array.IndexOf(list,vm.Card),i=>{vm.Card=list[i]; RenderPage();},650));
            selection.Children.Add(Row(manual,connect));
            string[] profiles=[T("choose"),..vm.Data.Rows("vehicles").Select(m=>(string)m["id"]!)];
            selection.Children.Add(Row(Label(T("profile")),Select(profiles.Select(ProfileName).ToArray(),Math.Max(0,Array.IndexOf(profiles,vm.Profile)),i=>vm.Profile=i==0?null:profiles[i])));
            main.Children.Add(Box(selection));
            string[] names=vm.Data.Rows("models").Select(m=>(string)m["id"]!).ToArray();
            if (Workspace.AllowDemo)
                main.Children.Add(Box(Column(Label(T("demo"),16,Accent,true),Label(T("demoHelp"),15,Sub),
                    Row(Select(names.Select(ProfileName).ToArray(),Array.IndexOf(names,vm.Model),i=>vm.Model=names[i]),
                        Select([T("parked"),"AC","DC"],Array.IndexOf(new[]{"rest","ac","dc"},vm.Simulation),i=>vm.Simulation=new[]{"rest","ac","dc"}[i],140),
                        Command("connectDemo",vm.ConnectCommand,true,true)))));
        }
        else if (vm.Link is {Connected:true} link)
        {
            var a=link.Announcement;
            main.Children.Add(Box(Column(Label(vm.Demo?ProfileName(vm.Model):vm.DisplayVin,19,Accent,true),
                Label($"{T("gateway")}   {link.Address}    ·    0x{link.Gateway:X4}    ·    EID {a?.Eid??"—"}    ·    GID {a?.Gid??"—"}",14,Sub),Operations())));
        }
        if (vm.Refusal is byte code)
            main.Children.Add(Label($"0x{code:X2}  {T("routing").Split(';')[Math.Min(8,(int)code)]}",15,Sub,true));
        if (vm.History.Count>0) main.Children.Add(Box(Column([Label(T("log"),18,Ink,true),..vm.History.TakeLast(8).Select(s=>Label(T(s),14,Sub))])));
        return main;
    }
}
