using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Z001Diag.Core;
using Z001Diag.Storage;
using System.Text.Json.Nodes;

namespace Z001Diag.App;

public sealed partial class Shell
{
    private string? selected;
    private Guid? deleting;
    private string query="";
    private int direction;
    private Control Operations()
    {
        var row=Row();
        if (vm.Online)
        {
            if (!vm.Working)
            {
                row.Children.Add(Command("scan",vm.ScanCommand,false));
                row.Children.Add(Command(vm.HasFaults?"repeat":"full",vm.ScanCommand,true,true));
            }
            row.Children.Add(Command("disconnect",vm.DisconnectCommand));
        }
        if (Page is 1 or 2)
        {
            var raw=new CheckBox { Content=T("raw"),IsChecked=vm.Raw };
            raw.IsCheckedChanged+=(_,_)=>{vm.Raw=raw.IsChecked==true;RenderPage();};
            row.Children.Add(raw);
        }
        return row;
    }
    private Control Overview()
    {
        var panel=Column(Operations());
        if (!vm.Working && (vm.Online || (vm.Session?.Id??vm.Opened)!=null))
            panel.Children.Add(Row(ActionButton(T("purchaseCheck"),PurchaseCheck,true),Label(T("purchaseHint"),13,Sub)));
        if (!vm.Online && vm.TracePath != null) panel.Children.Add(Label(T("previous"),15,Sub));
        if (vm.Check!=null) panel.Children.Add(Tiles(vm.Check));
        if (AlertsBox() is {} alerts) panel.Children.Add(alerts);
        if (vm.Assessment is {} result)
        {
            var supply=result.Ratings.Single(r=>r.Key=="supply");
            panel.Children.Add(Row(ActionButton(T("battery")+" · "+T(result.Overall.ToString()),()=>Navigate(5)),
                ActionButton(T("section_supply")+" · "+F(supply.Value)+" "+Unit("V")+" · "+T(supply.Level.ToString()),()=>Navigate(7)),
                Label(T("preliminary"),13,Sub)));
        }
        // Trip 3: the battery conclusions appear right after a check, before the passport.
        if (!vm.Working && ConclusionsBox() is {} conclusions) panel.Children.Add(conclusions);
        if (vm.SavedState is "partial" or "interrupted") panel.Children.Add(Label(T(vm.SavedState+"Reason"),14,Sub));
        if (vm.Passport is not { } p)
        {
            panel.Children.Add(Box(Label(T(vm.Online?"full":"empty"),16,Sub)));
            return panel;
        }
        var rules=vm.Data.Get("identity","sea");
        var rows=Column();
        void Item(string key,string? value,string? field=null)
        {
            var reading=field==null ? null : vm.Fields.FirstOrDefault(f=>f.Did==(string?)rules[field] && f.Raw.Length>0 &&
                (field=="groups" || f.Address==(string?)vm.Data.Get("modules","VGM")["address"]));
            var title=Label(key=="VIN"?key:T(key),14,Sub);
            title.Width=190;
            var displayed=Label(value??"—",15,Ink,true); displayed.Width=290;
            var time=Label((reading?.At??p.Date).ToLocalTime().ToString("HH:mm:ss"),13,Sub);
            var line=Row(title,displayed,time,Label("◇",17,Accent,true));
            ToolTip.SetTip(line,reading==null ? T("experimental")+" · "+ProfileName(p.Profile) :
                $"{reading.Address} · {reading.Did} · {T(reading.Confidence)}");
            if (vm.Raw && reading!=null && (key!="VIN" || vm.Reveal))
                line.Children.Add(Label(Short(reading.Raw),12,Sub));
            rows.Children.Add(line);
        }
        Item("VIN",vm.DisplayVin,"vin");
        Item("profile",ProfileName(p.Profile),"vin");
        Item("year",p.Year?.ToString(),"vin");
        Item("battery",p.Capacity==null?null:$"{p.Chemistry}   {p.Capacity} {T("kwh")}   ·   {p.Voltage} {T("volts")}","groups");
        Item("groups",p.Groups?.ToString(),"groups");
        Item("drive",p.Drive);
        Item("software",p.Software,"release");
        Item("odometer",p.Odometer==null?null:p.Odometer+" "+T("km"),"odometer");
        Item("blocks",p.Blocks.ToString());
        Item("errors",vm.Check==null?T("notChecked"):vm.Check.Codes.Count.ToString());
        Item("date",p.Date.ToLocalTime().ToString(vm.Settings.Russian?"dd.MM.yyyy HH:mm":"yyyy-MM-dd HH:mm"));
        panel.Children.Add(Box(Column(Label(p.Model,21,Accent,true),rows)));
        panel.Children.Add(Box(Column(Label($"{T("confidence")}   {p.Confidence}%",16,Ink,true),
            Label(string.Join("  ·  ",p.Reasons.Select(k=>T(k=="manual"?"profile":k))),14,Sub))));
        return panel;
    }

    private static string Short(string text) => text.Length>34 ? text[..32]+"…" : text;
    private string Describe(Field field)
    {
        if (field.Probe!=null) return T("groupUnsupported");
        if (field.Missing) return T("no-response");
        if (field.Nack is byte nack)
            return $"NACK 0x{nack:X2} "+vm.Data.Rows("nacks").FirstOrDefault(n=>(string?)n["id"]==nack.ToString("X2"))?[vm.Settings.Russian?"ru":"en"];
        if (field.Nrc is byte n)
        {
            int index=n switch {0x11=>0,0x12=>1,0x13=>2,0x22=>3,0x31=>4,0x33=>5,0x78=>6,0x7e or 0x7f=>7,_=>8};
            return $"NRC 0x{n:X2}  "+T("nrc").Split(';')[index];
        }
        if (!vm.Reveal && field.Did==(string?)vm.Data.Get("identity","sea")["vin"]) return AppLog.Mask(field.Value);
        return field.Value+(string.IsNullOrWhiteSpace(field.Unit)?"":" "+Unit(field.Unit));
    }
    private Control ModuleView()
    {
        var panel=Column(Operations());
        if (onlySilent) panel.Children.Add(ActionButton(T("resetFilter"),()=>{onlySilent=false;RenderPage();}));
        if (vm.Modules.Count==0) { panel.Children.Add(Box(Label(T(vm.Online?"scan":"empty"),16,Sub)));return panel; }
        var visible=vm.Modules.Where(m=>!onlySilent || m.Status=="no-response").ToList();
        if (visible.Count==0) return panel;
        panel.Children.Add(StateCopy());
        var module=visible.FirstOrDefault(m=>m.Address==selected)??visible[0];
        var list=Column();
        list.Spacing=3;
        foreach (var m in visible)
        {
            var item=ActionButton("",()=>{ selected=m.Address;RenderPage(); });
            item.HorizontalAlignment=HorizontalAlignment.Stretch;
            item.Content=Column(Label(m.Address+"    "+ModuleNames.Title(vm.Data,m.Name,m.Address,vm.Settings.Russian),15,Ink,true),
                Label(T(m.Foreign?"foreign":m.Physical&&!m.Functional?"physical":m.Status),13,m.Foreign?Accent:Sub));
            if (m==module) item.BorderBrush=Accent;
            list.Children.Add(item);
        }
        var details=Column(Label(ModuleNames.Title(vm.Data,module.Name,module.Address,vm.Settings.Russian)+"   "+module.Address,18,Accent,true));
        foreach (var field in vm.Fields.Where(f=>f.Address==module.Address))
        {
            var caption=Label("◇ "+field.Did,14,Accent,true);
            caption.Width=78;
            var content=Column(Label(Describe(field),14,Ink));
            if (field.AmbiguousNrc is byte code) content.Children.Add(Label(T("suspect")+$" NRC 0x{code:X2}",12,Sub));
            content.Width=275;
            if(vm.Raw && field.Probe is {} probe)
            {
                content.Children.Add(Label(probe.Request,12,Sub));
                if(vm.Reveal || !probe.Response.StartsWith("62"+vm.Data.Get("identity","sea")["vin"],StringComparison.Ordinal))
                    content.Children.Add(Label(probe.Response,12,Sub));
            }
            else if (vm.Raw && (vm.Reveal || field.Did!=(string?)vm.Data.Get("identity","sea")["vin"]))
                content.Children.Add(Label(field.Raw,12,Sub));
            var line=Row(caption,content,Label(field.At.ToLocalTime().ToString("HH:mm:ss"),12,Sub));
            ToolTip.SetTip(line,field.Address+" · "+field.Did+" · "+T(field.Confidence));
            details.Children.Add(line);
        }
        if (details.Children.Count==1) details.Children.Add(Label(T("tip"),14,Sub));
        panel.Children.Add(Row(Box(new ScrollViewer {Width=290,Height=Bounds.Height-300,Content=list}),
            Box(new ScrollViewer {Width=505,Height=Bounds.Height-300,Content=details})));
        return panel;
    }

    private string vinFilter="";
    private DateTime? fromDate,toDate;
    internal static IEnumerable<Summary> FilterSessions(IEnumerable<Summary> entries,string vin,DateTime? from,DateTime? to)=>
        entries.Where(s=>s.Vin.Contains(vin.Trim(),StringComparison.OrdinalIgnoreCase) &&
            (from==null || s.Started.ToLocalTime().Date>=from.Value.Date) &&
            (to==null || s.Started.ToLocalTime().Date<=to.Value.Date))
            .OrderBy(s=>s.Demo).ThenBy(s=>s.Vin,StringComparer.Ordinal).ThenByDescending(s=>s.Started);

    private Control Sessions()
    {
        var panel=Column();
        var tools=Row(ActionButton(T("bundle"),SupportBundle));
        if(vm.Link==null && !vm.Working)tools.Children.Add(ActionButton(T("sessionImport"),ImportSession));
        panel.Children.Add(tools);
        var vin=new TextBox{Width=180,MaxLength=17,PlaceholderText=T("sessionVin"),Text=vinFilter};
        var from=new CalendarDatePicker{Width=145,PlaceholderText=T("dateFrom"),SelectedDate=fromDate};
        var to=new CalendarDatePicker{Width=145,PlaceholderText=T("dateTo"),SelectedDate=toDate};
        panel.Children.Add(Row(vin,from,to,ActionButton(T("sessionApply"),()=>{
            vinFilter=vin.Text??"";fromDate=from.SelectedDate;toDate=to.SelectedDate;RenderPage();
        }),ActionButton(T("sessionReset"),()=>{vinFilter="";fromDate=toDate=null;RenderPage();})));
        var entries=FilterSessions(vm.Library.List(_=>panel.Children.Add(Label(T("invalid")))),vinFilter,fromDate,toDate).ToList();
        if(vm.BatteryDifference is {} battery)
        {
            string SummaryLine(Wear w)=>$"{w.At.ToLocalTime().ToString("g",Locale)}   SOH {F(w.Health)} %   ·   {F(w.Estimate)} %   ·   {F(w.CapacityAh)} {Unit("Ah")}   ·   {F(w.SpreadMv)} {Unit("mV")}   ·   {F(w.SupplyV)} {Unit("V")}";
            panel.Children.Add(Box(Column(Label(T("batteryCompare"),16,Accent,true),
                Label(SummaryLine(battery.Before)),Label(SummaryLine(battery.After)))));
        }
        if(vm.Trend.Count>0)panel.Children.Add(WearPanel());
        if (entries.Count==0) panel.Children.Add(Box(Label(T("noSession"),16,Sub)));
        if (vm.Check!=null && vm.Difference!=null) panel.Children.Add(Tiles(vm.Check));
        if (vm.Changes!=null)
        {
            var changes=Column(Label(T(vm.Changes.Count==0?"same":"compare"),16,Accent,true));
            foreach (var change in vm.Changes)
                changes.Children.Add(Label($"{change.Address}   {T(change.Kind)}   {change.Did}   {change.Before} → {change.After}"));
            panel.Children.Add(Box(changes));
        }
        Summary? previous=null;
        foreach (var entry in entries)
        {
            bool identified=FaultCheck.SameVehicle(entry.Vin,entry.Vin);
            if(previous==null || previous.Demo!=entry.Demo || !FaultCheck.SameVehicle(previous.Vin,entry.Vin))
                panel.Children.Add(Label((entry.Demo?T("demo")+"   ":"")+(identified?AppLog.Mask(entry.Vin):T("vinUnknown")),17,Accent,true));
            previous=entry;
            var actions=Row(Label(entry.Started.ToLocalTime().ToString("g",Locale),15,Accent,true),Label(ProfileName(entry.Profile)));
            if (vm.Link==null) actions.Children.Add(ActionButton(T("open"),()=>{vm.Open(entry.Id,false);Navigate(1);}));
            if ((vm.Session?.Id??vm.Opened) is {} current && current!=entry.Id)
                actions.Children.Add(ActionButton(T("compare"),()=>{vm.Open(entry.Id,true);RenderPage();}));
            if(entry.Id!=vm.Session?.Id)actions.Children.Add(ActionButton(T("report"),()=>ReportDialog(entry.Id)));
            if (entry.Id!=vm.Session?.Id) actions.Children.Add(ActionButton(T(deleting==entry.Id?"confirm":"delete"),()=>
            {
                if (deleting==entry.Id) { vm.RemoveSession(entry.Id);deleting=null; }
                else deleting=entry.Id;
                RenderPage();
            }));
            panel.Children.Add(Box(Column(actions,Label((entry.Imported?T("imported")+" · ":"")+T(entry.Id==vm.Session?.Id?"checking":entry.State),13,Sub))));
        }
        return panel;
    }

    private Control Frames()
    {
        if (vm.TracePath==null || !File.Exists(vm.TracePath)) return Box(Label(T("empty"),16,Sub));
        TraceFile trace;
        try { trace=new(vm.TracePath); }
        catch (Exception) { return Box(Label(T("invalid"))); }
        var search=new TextBox {Text=query,PlaceholderText=T("search"),Width=300};
        var lines=new ListBox { Height=Math.Max(230,Bounds.Height-320) };
        Avalonia.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(lines,Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        string Format(JsonObject row)
        {
            string note=(string?)row["note"]??"unknown";
            string bytes=(string?)row["uds"]??(string)row["wire"]!;
            string vinDid=(string)vm.Data.Get("identity","sea")["vin"]!;
            if (!vm.Reveal && bytes.StartsWith("62"+vinDid,StringComparison.Ordinal)) bytes="62"+vinDid+"***";
            if (!vm.Reveal && vm.Vin.Length>0)
                bytes=bytes.Replace(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(vm.Vin)),"***",StringComparison.Ordinal);
            string service=(string?)row["uds"] is {Length:>=2} uds ? "0x"+uds[..2] : (string)row["doip"]!;
            return $"{((DateTime)row["t"]!).ToLocalTime():HH:mm:ss.fff}   {row["dir"]}    {row["sa"]} → {row["ta"]}   {service}   {T(note)}   {bytes}";
        }
        void Filter() => lines.ItemsSource=trace.Records.Where(r=>(string?)r["kind"]=="frame" &&
            (direction==0 || (string?)r["dir"]==(direction==1?"tx":"rx"))).Reverse().Select(Format)
            .Where(s=>s.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        search.TextChanged+=(_,_)=>{query=search.Text??"";Filter();};
        try { Filter(); }
        catch (Exception) { return Box(Label(T("invalid"))); }
        void Export(bool pcap)
        {
            if((vm.Session?.Id??vm.Opened) is {} id)ReportDialog(id,pcap?"pcapng":"jsonl");
        }
        return Box(Column(Row(search,Select(T("directions").Split(';'),direction,i=>{direction=i;Filter();},185),
            ActionButton("JSONL",()=>Export(false)),ActionButton("pcapng",()=>Export(true)),ActionButton(T("refresh"),RenderPage)),
            Label(T("trace"),13,Sub,true),lines));
    }
}
