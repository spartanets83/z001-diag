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
        if (!Online || Working || !Consent || Plan==null || Link!.Moving) return;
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
            await link.Refresh(token);
            if (link.Status.Speed is not 0 || link.Status.Park==false || link.Stop) throw new InvalidOperationException();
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
        catch(OperationCanceledException) { Warning="cancelled"; }
        catch(Exception ex) { Error(ex); }
        finally
        {
            try { await link.EndExtended(); SavePlan(); await After(before); }
            catch(Exception ex) { Error(ex); }
            Consent=ResearchExtended=false;
            Finish();
        }
    }
}

public sealed partial class Shell
{
    private string address="",ranges="",neighbor="",expected="",description="",unit="";
    private bool cautious=true;
    private Probe? candidate;
    private Control ResearchView()
    {
        var plan=vm.Plan;
        var pane=Column(Label(T("researchAdvice"),15,Sub,true));
        if (vm.Link?.Moving==true) return Box(Label(T("driveWarning")));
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
            var agree=Flag("parkAgree",false,v=>vm.Consent=v);
            void Start(int mode)
            {
                try
                {
                    if (!vm.Online || agree.IsChecked!=true) {vm.Warning="parkAgree";RenderPage();return;}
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
            pane.Children.Add(Label(T("timeEstimate"),13,Sub));
            if (candidate is { Did:ushort did } found && found.State=="responded")
            {
                var bytes=Convert.FromHexString(found.Raw[6..]);
                var possible=Column();
                void Find()
                {
                    possible.Children.Clear();
                    if (!decimal.TryParse(expected.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var number)) return;
                    foreach(var f in Formula.Find(bytes,number).Take(20))
                    {
                        void Save(bool share)
                        {
                            try
                            {
                                var finding=new Finding(found.Address,did,description,unit,f,bytes,found.Scaling);
                                if (share)
                                {
                                    var path=Path.Combine(vm.Paths.Config,Guid.NewGuid()+".zip");
                                    finding.Export(path,vm.Fields.Select(x=>x.Value).Append(vm.Vin));
                                    vm.FindingsFile=path;
                                }
                                else finding.Save(Path.Combine(vm.Paths.Config,"data"));
                            }
                            catch(Exception ex){vm.Error(ex);}
                            RenderPage();
                        }
                        possible.Children.Add(Row(Label($"+{f.Offset}  u{f.Width*8} {(f.Little?"LE":"BE")} × {f.Factor} + {f.Add}"),
                            ActionButton(T("save"),()=>Save(false)),ActionButton("ZIP",()=>Save(true))));
                    }
                }
                pane.Children.Add(Row(Label($"{did:X4} · {found.Raw}"),Input("expected",expected,v=>expected=v,150),
                    Input("description",description,v=>description=v,220),Input("unit",unit,v=>unit=v,100),ActionButton(T("findValue"),Find)));
                pane.Children.Add(possible);
                if (vm.FindingsFile!=null) pane.Children.Add(Label(vm.FindingsFile));
            }
        }
        else if (vm.Operation=="research") pane.Children.Add(Command("cancel",vm.ResearchCancelCommand));
        if (plan!=null)
        {
            pane.Children.Add(Label($"{plan.Results.Count} / {plan.Items.Length}",18,Accent,true));
            var rows=Column();
            foreach(var item in plan.Results.TakeLast(100).Reverse())
            {
                string state=item.State.StartsWith("NRC",StringComparison.Ordinal)?item.State:T(item.State);
                rows.Children.Add(ActionButton($"{item.Address:X4}  {item.Did:X4}   {state}   {item.Raw}   {item.Scaling}",()=>{
                    candidate=item; RenderPage();
                }));
            }
            pane.Children.Add(new ScrollViewer {Content=rows,Height=245});
        }
        if(vm.Difference is {} diff)
            foreach(var code in diff.Appeared) pane.Children.Add(Label($"+ {code.Module} {code.Sae}",15,Accent,true));
        return Box(pane);
    }
}
