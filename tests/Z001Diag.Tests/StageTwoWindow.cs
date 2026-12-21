using System.Diagnostics;
using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class StageTwoWindow
{
    private sealed class Cards:ICards
    {
        public IEnumerable<Card> Enumerate()=>[new("sim","ENET",true,true,SelectedAdapter.Find(IPAddress.Loopback))];
    }

    [AvaloniaFact]
    public async Task E11FullCheck()
    {
        var root=Directory.CreateTempSubdirectory();
        var paths=new Locations(root.FullName,Path.Combine(root.FullName,"sessions"),true);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var vm=new Workspace(paths,39157);
        var data=vm.Data;
        bool perf=Environment.GetEnvironmentVariable("Z001_PERF")!=null;
        int delay=perf?50:0;
        data.Get("models","zeekr001-2024")["by_module"]!["CEM"]=new System.Text.Json.Nodes.JsonObject {["DD01"]="004A38"};
        System.Collections.Concurrent.ConcurrentQueue<(ushort Target,byte[] Request)> journal=[];
        var server=new Server(new(IPAddress.Loopback,39157),new(data,"zeekr001-2024"),
            new(Announce:true,DelayMin:delay,DelayMax:delay,Stress:perf));
        server.Received=(target,bytes)=>journal.Enqueue((target,bytes));
        var running=server.RunAsync(lifetime.Token);
        vm.SimulatorPort=server.Port;
        var window=new Shell(vm,new Cards(),automatic:false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.True(vm.Online,vm.Warning);
            using var fake=new FakeDevice();
            vm.ConfigureAdb(true,fake.Exe);
            await vm.FindDevices();
            vm.ChooseDevice(1);
            window.Navigate(1);
            var timer=Stopwatch.StartNew();
            if (!perf)
            {
                var vddm=data.Get("models","zeekr001-2024")["by_module"]!["VDDM"]!.AsObject();
                vddm.Remove("E36E");
                await vm.Link!.Refresh(lifetime.Token);
                Assert.True(vm.Link.SpeedLost);
                vddm["E36E"]="0000";
            }
            int speedReads=0, start=journal.Count;
            if(!perf) server.DelayOnce=bytes=>Convert.ToHexString(bytes)=="22E36E" && ++speedReads==2;
            var scan=vm.ScanCommand.ExecuteAsync(true);
            if(!perf)
            {
                Assert.True(vm.WaitingForPark,vm.Warning);
                Assert.False(scan.IsCompleted);
                Assert.Equal("SpeedLost",vm.Warning);
                window.UpdateLayout();
                var button=window.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,vm.Text("continueParked")));
                button.Command!.Execute(null);
            }
            await scan;
            if(!perf)
            {
                Assert.True(speedReads>=3);
                var sent=journal.Select(x=>Convert.ToHexString(x.Request)).ToArray();
                int delayed=Array.IndexOf(sent,"22E36E",Array.IndexOf(sent,"22E36E",start)+1);
                Assert.Equal("22E36E",sent[delayed+1]);
                Assert.False(vm.Link!.SpeedLost);
                Assert.Single(vm.History,x=>x=="SpeedLost");
                Assert.DoesNotContain("Stopped",vm.History);
            }
            timer.Stop();
            Assert.NotNull(vm.Media);
            Assert.Contains(vm.Media.Values,v=>v.Key=="SOC_DHU");
            Assert.NotNull(vm.Battery);
            Assert.NotNull(vm.Check);
            Assert.Equal("complete",vm.Check.State);
            Assert.Equal(perf?324:124,vm.Check.Codes.Count);
            var trace=new TraceFile(vm.TracePath!);
            Assert.Empty(trace.Audit(data.Hazards,data.DriveSafe));
            // rc.9: after the lists, the full check reads the snapshot and counters of the real codes only (19 03/04/06/14).
            Assert.DoesNotContain(trace.Records,r=>(string?)r["dir"]=="tx" && ((string?)r["uds"])?[..2]=="19"
                && (string?)r["uds"] is not ("1902FF" or "190A" or "1915" or "1903" or "1914")
                && ((string?)r["uds"])![..4] is not ("1904" or "1906"));
            var real=vm.Check.Codes.Where(c=>c.IsFault || c.IsHistory).Select(c=>c.Code).ToHashSet();
            Assert.All(trace.Records.Where(r=>(string?)r["dir"]=="tx" && ((string?)r["uds"])?[..4] is "1904" or "1906"),
                r=>Assert.Contains(((string)r["uds"]!)[4..10],real));
            if (Environment.GetEnvironmentVariable("Z001_PERF") is string report)
            {
                var counts=vm.Check.Codes.GroupBy(c=>c.Module).Where(g=>g.Count()>=20).Select(g=>$"{g.Key} {g.Count()}").ToArray();
                Assert.Equal(5,counts.Length);
                File.WriteAllText(report,$"zeekr001-2024, 50 ms, {string.Join(", ",counts)}, {vm.Fields.Count} DID, {vm.Check.Codes.Count} DTC, {timer.Elapsed.TotalSeconds:F2} s");
            }
            var fault=vm.Check.Codes.Single(c=>c.Sae=="P0AA6-1C");
            Assert.True(fault.Permanent);
            window.Navigate(3);
            // rc.9: the full check already read the snapshot of every real code; "details" reads this one again.
            Assert.Equal(vm.Check.Codes.Count(c=>c.IsFault || c.IsHistory),vm.Check.Details.Count);
            await vm.DetailCommand.ExecuteAsync(fault);
            Assert.Equal("16980",vm.Check.Details.Single(d=>d.Address==fault.Address && d.Code==fault.Code).Snapshots[0].Value);
            var count=journal.Count;
            var integrity=Z001Diag.Reports.Integrity.Read(vm.Session!,data,true);
            Assert.Equal(count,journal.Count);
            Assert.Contains(integrity.Sources,s=>s.Record!=null && s.Km==16980);
            Assert.Contains(integrity.Gaps,g=>g.Left.Km==19000 || g.Right.Km==19000);
            Assert.NotEmpty(integrity.Srs.Responses);
            Assert.DoesNotContain(journal,r=>r.Target==0x1301 && r.Request is [0x22,..] &&
                Enumerable.Range(0,r.Request.Length/2).Any(i=>r.Request[2*i+1]==0xEE && r.Request[2*i+2] is 0x13 or 0x14));
            var folder=Directory.CreateDirectory(Environment.GetEnvironmentVariable("Z001_SCREENSHOTS")??root.FullName);
            foreach (bool russian in new[]{true,false})
            foreach (int theme in new[]{1,2})
            foreach (int width in new[]{1280,1920})
            {
                vm.Settings.Russian=russian;
                vm.Settings.Theme=theme;
                window.Width=width;
                window.Height=width==1280?720:1080;
                vm.Save();
                window.Navigate(1);
                window.UpdateLayout();
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t=>t.Text==vm.Text("activeTile"));
                using (var overview = window.CaptureRenderedFrame())
                {
                    var name=$"dtc-overview-{(russian?"ru":"en")}-{(theme==1?"light":"dark")}-{width}.png";
                    overview!.Save(Path.Combine(folder.FullName,name),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
                window.Navigate(3);
                foreach (string view in new[]{"codes","network"})
                {
                    window.UpdateLayout();
                    var button=window.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==vm.Text(view));
                    button.Command!.Execute(null);
                    window.UpdateLayout();
                    var labels=window.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text).ToList();
                    Assert.Contains(labels,t=>t!=null && t.Contains(view=="codes"?"P0AA6-1C":"WAM"));
                    Assert.Contains(vm.Text("readOnly"),labels);
                    if (view == "codes")
                    {
                        var details = window.GetVisualDescendants().OfType<ScrollViewer>().Single(c=>c.Name=="FaultDetail");
                        Assert.True(details.Bounds.Height > window.Height * 0.45);
                        Assert.True(details.Extent.Width <= details.Viewport.Width + 1);
                    }
                    using var frame=window.CaptureRenderedFrame();
                    Assert.Equal(width,frame!.PixelSize.Width);
                    Assert.Equal((int)window.Height,frame.PixelSize.Height);
                    var name=$"dtc-{view}-{(russian?"ru":"en")}-{(theme==1?"light":"dark")}-{width}.png";
                    frame.Save(Path.Combine(folder.FullName,name),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
            window.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==vm.Text("codes")).Command!.Execute(null);
            window.UpdateLayout();
            var select=window.GetVisualDescendants().OfType<ComboBox>().ToList();
            select[0].SelectedItem="BECM";
            window.UpdateLayout();
            Assert.Equal(2,window.GetVisualDescendants().OfType<ListBox>().Single(c=>c.Name=="FaultList").ItemCount);
            window.GetVisualDescendants().OfType<ComboBox>().Last().SelectedIndex=7;
            window.UpdateLayout();
            Assert.Equal(1,window.GetVisualDescendants().OfType<ListBox>().Single(c=>c.Name=="FaultList").ItemCount);
            window.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="RawFaults").IsChecked=true;
            window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),b=>b.Text=="0AA61C");
            var text=window.GetVisualDescendants().OfType<TextBox>().Single(c=>c.Name=="UserNote");
            text.Text="test note";
            window.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==vm.Text("save")).Command!.Execute(null);
            Assert.Equal("test note",vm.Notes.Get("0AA61C"));
            if (Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string traces)
                File.Copy(vm.TracePath!,Path.Combine(traces,"full.jsonl"));
            var id=vm.Session!.Id;
            await vm.DisconnectCommand.ExecuteAsync(null);
            await RoundTripTests.Verify(vm.Library,id,data,lifetime.Token);
            vm.Open(id,false);
            Assert.NotNull(vm.Battery);
            Assert.NotNull(vm.Check);
            Assert.Equal("7",vm.Check.Details.Single(d=>d.Code==DtcBook.Hex("P0AA6-1C")).Extended[0].Value);
            foreach(bool russian in new[]{true,false})
            foreach(int theme in new[]{1,2})
            {
                vm.Settings.Russian=russian;
                vm.Settings.Theme=theme;
                vm.Save();
                window.Navigate(10);
                var popup=window.ReportDialog(id);
                Assert.Equal(window.ActualThemeVariant,popup.RequestedThemeVariant);
                popup.UpdateLayout();
                var boxes=popup.GetVisualDescendants().OfType<ComboBox>().ToList();
                Assert.Equal(2,boxes.Count); // stage 7: report kind (full / pre-purchase), then privacy level
                Assert.Equal(0,boxes[0].SelectedIndex);
                var choice=boxes[1];
                var logs=popup.GetVisualDescendants().OfType<CheckBox>().Single();
                Assert.Equal(0,choice.SelectedIndex);
                Assert.False(logs.IsChecked);
                using var image=popup.CaptureRenderedFrame();
                image!.Save(Path.Combine(folder.FullName,$"report-{(russian?"ru":"en")}-{theme}.png"),
                    Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                logs.IsChecked=true;
                choice.SelectedIndex=2;
                Assert.False(logs.IsEnabled);
                Assert.False(logs.IsChecked);
                popup.Close();
            }
        }
        finally {window.Close(); lifetime.Cancel();await running;root.Delete(true);}
    }
    [AvaloniaFact]
    public async Task E12WindowHistory()
    {
        var root=Directory.CreateTempSubdirectory();
        var paths=new Locations(root.FullName,Path.Combine(root.FullName,"sessions"),true);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var vm=new Workspace(paths,39159);
        var config=new Scenario(Announce:true,DelayMin:0,DelayMax:0);
        var server=new Server(new(IPAddress.Loopback,39159),new(vm.Data,"zeekr001-2024"),config);
        var running=server.RunAsync(lifetime.Token);
        vm.SimulatorPort=server.Port;
        var window=new Shell(vm,new Cards(),automatic:false);
        async Task<Guid> Read()
        {
            using var output=new StringWriter();
            using var error=new StringWriter();
            var trace=Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR")??root.FullName,Guid.NewGuid()+".jsonl");
            var exit=await Cli.Commands.Run(["dtc","--all","--json","--sessions",paths.Sessions,
                "--port",server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),"--trace",trace],output,error,lifetime.Token);
            Assert.True(exit==0,error.ToString());
            return System.Text.Json.Nodes.JsonNode.Parse(output.ToString())!["session"]!.GetValue<Guid>();
        }
        try
        {
            Guid a=await Read();
            server.Configure(config with { Changed=true });
            Guid b=await Read();
            lifetime.Cancel();
            await running;
            window.Show();
            vm.AcceptCommand.Execute(null);
            vm.Open(b,false);
            window.Navigate(1);
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<Button>().Single(x=>x.Content as string==vm.Text("compareLast"))
                .Command!.Execute(null);
            Assert.NotNull(vm.Difference);
            Assert.Equal("0A001C",Assert.Single(vm.Difference.Appeared).Code);
            Assert.Equal("C10187",Assert.Single(vm.Difference.Disappeared).Code);
            var expected=vm.Difference.Remaining.Count;
            vm.Open(a,true);
            Assert.Equal(expected,vm.Difference!.Remaining.Count);
            var fault=Assert.Single(vm.Check!.Codes,x=>x.Permanent);
            Assert.Equal(2,FaultCheck.History(vm.Checks,vm.Check.Vin,fault).Count);
            vm.Notes.Save(fault.Code,"E12",fault.NoteAddress);
            window.Navigate(3);
            window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                b=>b.Text?.Contains(vm.Text("checks")+"   2")==true);
            Assert.Equal("E12",window.GetVisualDescendants().OfType<TextBox>().Single(x=>x.Name=="UserNote").Text);
            Assert.Equal(2,server.Activations);
        }
        finally {window.Close(); lifetime.Cancel();await running;root.Delete(true);}
    }
}
