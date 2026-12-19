using System.IO.Compression;
using System.Net;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class ResearchTests
{
    private sealed class Cards:ICards
    {
        public IEnumerable<Card> Enumerate()=>[new("sim","ENET",true,true,SelectedAdapter.Find(IPAddress.Loopback))];
    }

    [Fact]
    public void E15MeaningAndPrivacy()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var ids=Survey.Parse("AB01-AB03,AB02;FFFF");
            Assert.Equal(new ushort[]{0xab01,0xab02,0xab03,65535},ids);
            Assert.Throws<FormatException>(()=>Survey.Parse("F-0"));
            Assert.Contains((ushort)0x4801,Survey.From(new Catalog(),0x1635));
            Assert.Equal(4095,Survey.AddressList().Items.Length);
            Assert.Equal(new[]{0}, Formula.Changes([1,2],[2,1],[1,1]));
            Assert.Equal(1d,Formula.Correlation(new Dictionary<long,double>{{1,1},{2,2}},
                new Dictionary<long,double>{{1,2},{2,4}}));
            Assert.Contains(new Formula(0,2,true,0.1m,-273.15m),Formula.Find([0x73,0x0b],19.95m));
            Assert.Contains(new Formula(0,4,false,1,0),Formula.Find([1,0,0,0],16777216));
            const string vin="XXX001AW0RS000001";
            var found=new Finding(0x1001,0xab01,$"SOC {vin} 123456789012345 SN-567812 55.12345 37.54321","%",
                new(0,2,false,0.1m,0),[0,10],"02");
            found.Save(root.FullName);
            var data=new Catalog(root.FullName);
            var row=data.Get("signals","user-1001-AB01");
            Assert.Equal("experimental",row["status"]!.ToString());
            Assert.Equal(1m,Decoder.Decode(row,[0,10]).Value);
            string zip=Path.Combine(root.FullName,"found.zip");
            found.Export(zip,[vin,"SN-567812"]);
            using var archive=ZipFile.OpenRead(zip);
            using var reader=new StreamReader(Assert.Single(archive.Entries).Open());
            string json=reader.ReadToEnd();
            Assert.Equal("02",System.Text.Json.Nodes.JsonNode.Parse(json)![0]!["scaling"]!.ToString());
            Assert.Throws<InvalidDataException>(()=>(found with {Scaling="ABC"}).Document());
            Assert.Throws<InvalidDataException>(()=>(found with {Scaling="SN-567812"}).Document());
            foreach(string secret in new[]{vin,"123456789012345","SN-567812","55.12345","37.54321"})
                Assert.DoesNotContain(secret,json);
        }
        finally {root.Delete(true);}
    }

    [AvaloniaFact]
    public async Task E15ResearchWindow()
    {
        var root=Directory.CreateTempSubdirectory();
        var paths=new Locations(root.FullName,Path.Combine(root.FullName,"sessions"),true);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var vm=new Workspace(paths,39194);
        var data=vm.Data;
        var car=new Vehicle(data,"zeekr001-2024");
        var server=new Server(new(IPAddress.Loopback,39194),car,new(Announce:true,DelayMin:0,DelayMax:0));
        var running=server.RunAsync(lifetime.Token);
        vm.SimulatorPort=server.Port;
        var window=new Shell(vm,new Cards(),automatic:false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.True(vm.Online);
            window.Navigate(9);
            var plan=new Survey {Target=car.Gateway,Items=[0xf190,0xab01,0xab02,0xab04]};
            vm.Plan=plan;
            await vm.ResearchCommand.ExecuteAsync(null);
            Assert.Empty(plan.Results);
            Assert.Equal("researchConsent",vm.Warning);
            vm.Consent=true;
            vm.CheckFaults=false; // Research still requires DTC-09.
            vm.ResearchExtended=true;
            await vm.ResearchCommand.ExecuteAsync(null);
            Assert.Equal(4,plan.Results.Count);
            Assert.Equal("skipped",plan.Results[0].State);
            Assert.Equal("02",plan.Results[1].Scaling);
            Assert.Equal("62AB020014",plan.Results[2].Raw);
            Assert.Equal("NRC 31",plan.Results[3].State);
            Assert.NotNull(vm.Difference);
            vm.ResumePlan();
            Assert.Equal(plan.Results,vm.Plan!.Results);
            if (Environment.GetEnvironmentVariable("Z001_SCREENSHOTS") is string folder)
            {
                Directory.CreateDirectory(folder);
                foreach(bool ru in new[]{true,false})
                foreach(int theme in new[]{1,2})
                foreach(int width in new[]{1280,1920})
                {
                    vm.Settings.Russian=ru;
                    vm.Settings.Theme=theme;
                    window.Width=width;
                    window.Height=width==1280?720:1080;
                    vm.Save();
                    window.UpdateLayout();
                    using var frame=window.CaptureRenderedFrame();
                    frame!.Save(Path.Combine(folder,$"research-{(ru?"ru":"en")}-{theme}-{width}.png"),
                        Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
            var link=vm.Link!;
            var token=lifetime.Token;
            var addresses=new Survey{Addresses=true,Items=[0x1001,0x1002]};
            string additions=Path.Combine(paths.Config,"data");
            await link.Investigate(addresses,true,additions,_=>{},token);
            Assert.Equal("responded",addresses.Results[0].State);
            var crash=new Survey {Target=car.Gateway,Items=[0xab03,0xab01]};
            await link.Investigate(crash,true,additions,_=>{},token);
            var stopped=Assert.Single(crash.Results);
            Assert.Equal("unsafe",stopped.State);
            Assert.NotNull(stopped.Recovery);
            var proof=new Catalog(additions).Get("hazards",$"local-{car.Gateway:X4}-AB03");
            Assert.Equal("observation",proof["source"]!.ToString());
            Assert.Contains("TX=22AB03 RX=no-response",proof["evidence"]!.ToString());
            Assert.Contains(new Catalog(additions).Hazards,h=>h.Target==car.Gateway && h.Did==0xab03);
            await Assert.ThrowsAsync<GuardViolation>(()=>link.ReadAsync(car.Gateway,ReadRequest.Identifiers(0xab03),token));
            if (Environment.GetEnvironmentVariable("Z001_SCREENSHOTS") is string screenshots)
            {
                async Task Capture(string page)
                {
                    foreach(bool ru in new[]{true,false})
                    foreach(int theme in new[]{1,2})
                    foreach(int width in new[]{1280,1920})
                    {
                        vm.Settings.Russian=ru;
                        vm.Settings.Theme=theme;
                        window.Width=width;
                        window.Height=width==1280?720:1080;
                        vm.Save();
                        window.UpdateLayout();
                        await Task.Delay(page=="driving"?1800:120,token);
                        using var frame=window.CaptureRenderedFrame();
                        frame!.Save(Path.Combine(screenshots,$"{page}-{(ru?"ru":"en")}-{theme}-{width}.png"),
                            Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    }
                }
                vm.Plan=crash;
                await Capture("unsafe");
                vm.Plan=plan;
                var finding=new Finding(car.Gateway,0xab01,"SOC","%",new(0,2,false,0.1m,0),[0,10],plan.Results[1].Scaling);
                vm.SaveFinding(finding,false);
                await Capture("finding");
                vm.SaveFinding(finding,true);
                Assert.True(File.Exists(vm.FindingsFile));
                await Capture("export");
                vm.Selection.UnionWith(["hv_soc","pack_voltage","pack_current","vddm_speed","low_volt_rail"]);
                vm.Drive=true;
                var observe=vm.ObserveCommand.ExecuteAsync(null);
                window.Navigate(4);
                await Task.Delay(1800,token);
                Assert.False(observe.IsCompleted);
                await Capture("driving");
                vm.ObserveCommand.Cancel();
                await observe;
            }
            Assert.Empty(new TraceFile(vm.TracePath!).Audit(data.Hazards,data.DriveSafe));
            if (Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string traces)
                File.Copy(vm.TracePath!,Path.Combine(traces,"research.jsonl"));
        }
        finally {window.Close(); lifetime.Cancel();await running;root.Delete(true);}
    }
}
