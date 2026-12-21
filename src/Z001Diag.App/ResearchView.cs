using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Z001Diag.Core;

namespace Z001Diag.App;

public sealed partial class Workspace
{
    internal Survey? Plan;
    internal bool Consent;
    internal bool ResearchExtended;
    internal List<Survey> Surveys=[];
    internal string? FindingsFile;
    internal bool SavedFinding;
    internal void SaveFinding(Finding finding,bool share)
    {
        if (share)
        {
            var path=Path.Combine(Paths.Config,Guid.NewGuid()+".zip");
            finding.Export(path,Fields.Select(x=>x.Value).Append(Vin));
            FindingsFile=path;
        }
        else
        {
            finding.Save(Path.Combine(Paths.Config,"data"));
            SavedFinding=true;
        }
        Changed?.Invoke();
    }
    internal string? CorrelationResult;
    public async Task Correlate(string first,string second)
    {
        if (Working || (Session==null && Opened==null) || first==second) return;
        var id=Session?.Id??Opened!.Value;
        try
        {
            var coefficient=await Task.Run(() =>
            {
                using var db=Library.Open(id);
                Dictionary<long,double> a=[],b=[];
                foreach(var row in db.Samples())
                {
                    if (row.Status!="Value" || (row.Parameter!=first && row.Parameter!=second) ||
                        !double.TryParse(row.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double value)) continue;
                    // Align simultaneous channels by UTC second, retaining the latest reading in each bin.
                    var dest=row.Parameter==first?a:b;
                    dest[row.At.Ticks/TimeSpan.TicksPerSecond]=value;
                }
                return Formula.Correlation(a,b);
            });
            CorrelationResult=coefficient.HasValue?$"{first} · {second}    r = {coefficient:F4}":Text("noMatches");
            Changed?.Invoke();
        }
        catch(Exception ex){Error(ex);}
    }
    private string ResearchFile => Path.Combine(Paths.Config,"survey.json");
    internal void ResumePlan()
    {
        if (!File.Exists(ResearchFile)) throw new InvalidDataException();
        var checkpoint=JsonSerializer.Deserialize<Checkpoint>(File.ReadAllText(ResearchFile))!;
        if (!FaultCheck.SameVehicle(Vin,checkpoint.Vin) || checkpoint.Model!=Profile || checkpoint.Demo!=Demo)
            throw new InvalidOperationException();
        Plan=checkpoint.Plan;
    }
    private sealed record Checkpoint(string Vin,string? Model,bool Demo,Survey Plan);

    [RelayCommand(IncludeCancelCommand=true)]
    private async Task ResearchAsync(CancellationToken token)
    {
        if (Working || Plan==null) return;
        if (!Online || !Consent || Link!.Moving)
        {
            Warning=!Online?"researchLink":!Consent?"researchConsent":"researchMoving";
            Changed?.Invoke();
            return;
        }
        var link=Link;
        var plan=Plan;
        Working=true;
        Warning="";
        Operation="research";
        Changed?.Invoke();
        FaultCheck? before=null;
        void SavePlan()
        {
            Directory.CreateDirectory(Paths.Config);
            File.WriteAllText(ResearchFile+".tmp",JsonSerializer.Serialize(new Checkpoint(Vin,Profile,Demo,plan)));
            File.Move(ResearchFile+".tmp",ResearchFile,true);
        }
        try
        {
            await link.CheckResearch(Consent,token);
            before=await Snapshot(token);
            if (!plan.Addresses && ResearchExtended) await link.BeginExtended(plan.Target,true,true,token);
            var timer=System.Diagnostics.Stopwatch.StartNew();
            await link.Investigate(plan,Consent,Path.Combine(Paths.Config,"data"),item=>
            {
                if (timer.ElapsedMilliseconds>=1000 || item.State=="unsafe")
                {
                    SavePlan();
                    timer.Restart();
                    Changed?.Invoke();
                }
            },token);
            Surveys.Add(plan);
            if (Surveys.Count>3) Surveys.RemoveAt(0);
        }
        catch(OperationCanceledException) { Warning=token.IsCancellationRequested?"cancelled":"researchTimeout"; }
        catch(Exception ex)
        {
            Error(ex);
            Warning=ex.Message switch
            {
                "researchLink" or "researchVoltage" or "researchConsent" or "researchPark" or "researchTarget" or "researchMoving" => ex.Message,
                "Moving" => "researchMoving",
                "Stopped" => "researchVoltage",
                _ => Warning=="failed"?"researchLink":Warning
            };
        }
        finally
        {
            var reason=Warning;
            try { await link.EndExtended(); SavePlan(); await After(before); }
            catch(Exception ex) { Error(ex); }
            if (reason.StartsWith("research",StringComparison.Ordinal)) Warning=reason;
            Consent=ResearchExtended=false;
            Finish();
        }
    }
}

public sealed partial class Shell
{
    private string address="",ranges="",neighbor="",expected="",description="",unit="";
    private bool cautious=true;
    internal const string BatteryRanges="4800-49FF, DA00-DAFF, EE00-EEFF, F400-F4FF";
    private Probe? candidate;
    private int resultOffset;
    private int firstSeries,secondSeries=1;
    private string offsetInput="";
    private Control ResearchView()
    {
        var plan=vm.Plan;
        if (plan!=null && resultOffset>=plan.Results.Count) resultOffset=0;
        var pane=Column(Label(T("researchAdvice"),15,Sub,true));
        if (vm.Link?.Moving==true) return Box(Label(T("researchMoving")));
        if (!vm.Working)
        {
            TextBox Input(string label,string current,Action<string> update,double width)
            {
                var field=new TextBox {Text=current,PlaceholderText=T(label),Width=width};
                field.TextChanged+=(_,_)=>update(field.Text??"");
                return field;
            }
            CheckBox Flag(string label,bool value,Action<bool> update)
            {
                var flag=new CheckBox { Content=T(label),IsChecked=value };
                flag.IsCheckedChanged+=(_,_)=>update(flag.IsChecked==true);
                return flag;
            }
            if (vm.SavedFinding) pane.Children.Add(Label(T("savedFinding"),15,Accent,true));
            if (vm.FindingsFile!=null) pane.Children.Add(Label(vm.FindingsFile));
            var agree=Flag("parkAgree",false,v=>vm.Consent=v);
            void Start(int mode)
            {
                try
                {
                    if (!vm.Online || agree.IsChecked!=true) {vm.Warning=vm.Online?"researchConsent":"researchLink";RenderPage();return;}
                    if (mode==2) vm.ResumePlan();
                    else vm.Plan=mode==1?Survey.AddressList():new Survey {
                        Target=Connection.Hex(address),Cautious=cautious,
                        Items=neighbor.Length==0?Survey.Parse(ranges):Survey.From(vm.Data,Connection.Hex(neighbor)) };
                    vm.ResearchCommand.Execute(null);
                }
                catch(Exception ex){ vm.Error(ex);RenderPage(); }
            }
            pane.Children.Add(Row(Input("ecuAddress",address,v=>address=v,140),Input("ranges",ranges,v=>ranges=v,300),
                Input("neighbor",neighbor,v=>neighbor=v,200),Flag("cautious",cautious,v=>cautious=v)));
            pane.Children.Add(Row(agree,Flag("extended",vm.ResearchExtended,v=>vm.ResearchExtended=v)));
            pane.Children.Add(Row(ActionButton(T("readDids"),()=>Start(0),true),
                ActionButton(T("addresses"),()=>Start(1)),ActionButton(T("continueScan"),()=>Start(2))));
            // Stage 7 note 2: on a 2024 001 the battery answers at BMU 0x1695; its DIDs are not known yet.
            pane.Children.Add(Row(ActionButton(T("batteryKnown"),()=>{address="1695";neighbor="1635";ranges="";RenderPage();}),
                ActionButton(T("batteryScan"),()=>{address="1695";neighbor="";ranges=BatteryRanges;RenderPage();}),
                ActionButton(T("supplyScan"),()=>{address="1B61";neighbor="";ranges=SupplyRanges;RenderPage();}),
                ActionButton(T("supplyCemScan"),()=>{address="1A01";neighbor="";ranges=CemRanges();RenderPage();})));
            // rc.9: searches for trip 4 — tyres at the chassis computer, airbag circuits, the chargers 0x1692/0x1693.
            pane.Children.Add(Row(ActionButton(T("tyreScan"),()=>{address="1601";neighbor="";ranges=P4Ranges("0x1601");RenderPage();}),
                ActionButton(T("srsScan"),()=>{address="1C01";neighbor="";ranges=P4Ranges("0x1C01");RenderPage();}),
                ActionButton(T("chargerScan"),()=>{address="1692";neighbor="";ranges=P4Ranges("0x1650","0x1656")+", EE00-EEFF";RenderPage();}),
                ActionButton(T("chargerScan2"),()=>{address="1693";neighbor="";ranges=P4Ranges("0x1650","0x1656")+", EE00-EEFF";RenderPage();})));
            pane.Children.Add(Label(T("batteryHint"),13,Sub));
            pane.Children.Add(Label(T("trip4Hint"),13,Sub));
            pane.Children.Add(ValueSearchBox());
            pane.Children.Add(Label(T("timeEstimate"),13,Sub));
            if (candidate is { Did:ushort did } found && found.State=="responded")
            {
                var bytes=Convert.FromHexString(found.Raw[6..]);
                var history=vm.Surveys.Select(s=>s.Results.FirstOrDefault(r=>r.Address==found.Address && r.Did==found.Did))
                    .Where(r=>r is {State:"responded"}).Select(r=>Convert.FromHexString(r!.Raw[6..])).ToList();
                if (history.Count>=2)
                {
                    var changed=Formula.Changes(history[^2],history[^1]);
                    pane.Children.Add(Label(T("changedBytes")+" "+string.Join(", ",changed)));
                    if (history.Count==3)
                        pane.Children.Add(Label(T("blinking")+" "+string.Join(", ",Formula.Changes(history[0],history[1],history[2]))));
                }
                var possible=Column();
                void Find()
                {
                    possible.Children.Clear();
                    if (!decimal.TryParse(expected.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var number)) return;
                    decimal.TryParse(offsetInput.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var offset);
                    foreach(var f in Formula.Find(bytes,number,offset).Take(20))
                    {
                        void Save(bool share)
                        {
                            try
                            {
                                var finding=new Finding(found.Address,did,description,unit,f,bytes,found.Scaling);
                                vm.SaveFinding(finding,share);
                            }
                            catch(Exception ex){vm.Error(ex);}
                            RenderPage();
                        }
                        possible.Children.Add(Row(Label($"+{f.Offset}  u{f.Width*8} {(f.Little?"LE":"BE")} × {f.Factor} + {f.Add}"),
                            ActionButton(T("save"),()=>Save(false)),ActionButton("ZIP",()=>Save(true))));
                    }
                }
                pane.Children.Add(Row(Label($"{did:X4} · {found.Raw}"),Input("expected",expected,v=>expected=v,150),
                    Input("offset",offsetInput,v=>offsetInput=v,115),Input("description",description,v=>description=v,180),Input("unit",unit,v=>unit=v,100),ActionButton(T("findValue"),Find)));
                pane.Children.Add(possible);

            }
        }
        else if (vm.Operation=="research") pane.Children.Add(Command("cancel",vm.ResearchCancelCommand));
        if (plan!=null)
        {
            pane.Children.Add(Label($"{plan.Results.Count} / {plan.Items.Length}",18,Accent,true));
            var rows=Column();
            if (plan.Results.Count>100)
                pane.Children.Add(Row(ActionButton("‹",()=>{resultOffset=Math.Max(0,resultOffset-100);RenderPage();}),
                    Label($"{resultOffset+1}–{Math.Min(resultOffset+100,plan.Results.Count)}"),
                    ActionButton("›",()=>{if(resultOffset+100<plan.Results.Count) resultOffset+=100;RenderPage();})));
            if (plan.Addresses)
            {
                var known=vm.Modules.Where(m=>m.Responded).Select(m=>Connection.Hex(m.Address)).ToHashSet();
                var changes=plan.Results.Where(r=>known.Contains(r.Address)!=(r.State=="responded"));
                pane.Children.Add(Label(string.Join("  ",changes.Select(r=>(r.State=="responded"?"+":"−")+r.Address.ToString("X4"))),14,Accent,true));
            }
            foreach(var item in plan.Results.AsEnumerable().Reverse().Skip(resultOffset).Take(100))
            {
                string state=item.State.StartsWith("NRC",StringComparison.Ordinal)?item.State:T(item.State);
                string recovery=item.Recovery is double seconds ? $" · {T("recovered")} {seconds:F1} s" : "";
                int length=Math.Max(0,item.Raw.Length/2-3);
                rows.Children.Add(ActionButton($"{item.Address:X4}  {item.Did:X4}   {state}   {length} B   {item.Raw}   {item.Scaling}{recovery}",()=>{
                    candidate=item; RenderPage();
                }));
            }
            pane.Children.Add(new ScrollViewer {Content=rows,Height=245});
        }
        if (!vm.Working && (vm.Session!=null || vm.Opened!=null))
        {
            var series=Parameter.List(vm.Data,vm.Demo);
            var names=series.Select(p=>p.Name(vm.Settings.Russian)).ToArray();
            pane.Children.Add(Row(Select(names,firstSeries,i=>firstSeries=i,265),
                Select(names,secondSeries,i=>secondSeries=i,265),
                ActionButton(T("correlate"),async ()=>await vm.Correlate(series[firstSeries].Id,series[secondSeries].Id))));
            if(vm.CorrelationResult!=null) pane.Children.Add(Label(vm.CorrelationResult));
        }
        if(vm.Difference is {} diff)
            foreach(var code in diff.Appeared) pane.Children.Add(Label($"+ {code.Module} {code.Sae}",15,Accent,true));
        return Box(pane);
    }
}
