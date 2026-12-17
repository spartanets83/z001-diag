using Z001Diag.Protocols;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public sealed class LiveTests
{
    private sealed class Cards:ICards
    {
        public IEnumerable<Card> Enumerate()=>[new("sim","ENET",true,true,SelectedAdapter.Find(IPAddress.Loopback))];
    }

    [AvaloniaFact]
    public async Task E13Recording()
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token=lifetime.Token;
        var root=Directory.CreateTempSubdirectory();
        var paths=new Locations(root.FullName,Path.Combine(root.FullName,"sessions"),true);
        int port=Environment.GetEnvironmentVariable("Z001_E13")==null?39195:39192;
        var vm=new Workspace(paths,port);
        var car=new Vehicle(vm.Data,"zeekr001-2024") { Timeline=new Timeline(vm.Data,"parked") };
        var server=new Server(new(IPAddress.Loopback,port),car,new(Announce:true,DelayMin:0,DelayMax:0));
        ConcurrentQueue<(double Seconds,string Uds)> requests=[];
        var timer=Stopwatch.StartNew();
        var truth=new ConcurrentDictionary<string,ConcurrentBag<string>>();
        server.Received=(_,b)=>requests.Enqueue((timer.Elapsed.TotalSeconds,Convert.ToHexString(b)));
        server.Truth=(target,req,reply)=>{
            if (req is [0x22,_,_] && reply is [0x62,_,_,..])
                truth.GetOrAdd($"{target:X4}-{Convert.ToHexString(req[1..])}",_=>[]).Add(Convert.ToHexString(reply[3..]));
        };
        var running=server.RunAsync(token);
        vm.SimulatorPort=server.Port;
        var window=new Shell(vm,new Cards(),automatic:false);
        try
        {
            window.Show();
            vm.AcceptCommand.Execute(null);
            await vm.ConnectCommand.ExecuteAsync(false);
            Assert.True(vm.Online);
            var parameters=Parameter.List(vm.Data,true).Where(p=>p.Row["type"]!=null &&
                car.Respond(p.Target,[0x22,(byte)(p.Did>>8),(byte)p.Did]).FirstOrDefault()?.Bytes is [0x62,_,_,..])
                .Take(40).ToDictionary(p=>p.Id);
            Assert.Equal(40,parameters.Count);
            vm.Selection.UnionWith(parameters.Keys);
            window.Navigate(4);
            Assert.True(vm.RecordLive && vm.CheckFaults);
            vm.RecordLive=vm.CheckFaults=false;
            requests.Clear();
            var preview=vm.ObserveCommand.ExecuteAsync(null);
            while (!preview.IsCompleted && requests.Count<10) await Task.Delay(25,token);
            vm.ObserveCommand.Cancel();
            await preview;
            Assert.True(requests.Count>=10);
            Assert.DoesNotContain(requests,r=>r.Uds.StartsWith("19",StringComparison.Ordinal));
            Assert.Empty(vm.Session!.Samples());
            vm.RecordLive=vm.CheckFaults=true;
            truth.Clear(); // Ignore drive-safe reads made at connection time.
            var work=vm.ObserveCommand.ExecuteAsync(null);
            var report=Environment.GetEnvironmentVariable("Z001_E13");
            var duration=report==null?60:600;
            while (!work.IsCompleted && vm.Updates.IsEmpty && !truth.Keys.Any(k=>k.EndsWith("-4802",StringComparison.Ordinal)))
                await Task.Delay(25,token);
            Assert.False(work.IsCompleted,vm.Warning);
            var sampleTime=Stopwatch.StartNew();
            int first=window.Draws;
            double worst=0;
            while (sampleTime.Elapsed.TotalSeconds<duration)
            {
                double prior=sampleTime.Elapsed.TotalMilliseconds;
                await Task.Delay(25,token);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                worst=Math.Max(worst,sampleTime.Elapsed.TotalMilliseconds-prior);
                Assert.False(work.IsCompleted,vm.Warning);
            }
            double fps=(window.Draws-first)/sampleTime.Elapsed.TotalSeconds;
            vm.ObserveCommand.Cancel();
            await work;
            var samples=vm.Session!.Samples().ToArray();
            Assert.Equal(40,samples.Select(s=>s.Parameter).Distinct().Count());
            foreach (var s in samples.Where(s=>s.Raw.Length>0))
            {
                var p=parameters[s.Parameter];
                Assert.Contains(s.Raw,truth[$"{p.Target:X4}-{p.Did:X4}"]);
                var decoded=Decoder.Decode(p.Row,Convert.FromHexString(s.Raw));
                Assert.Equal(Convert.ToString(decoded.Value,CultureInfo.InvariantCulture),s.Value);
            }
            await vm.Export();
            var csv=File.ReadAllLines(vm.Exported!);
            Assert.Equal(samples.Length+1,csv.Length);
            for(int i=0;i<samples.Length;i++)
            {
                var s=samples[i];
                Assert.Equal($"{s.At:O},{s.Milliseconds},\"{s.Parameter}\",\"{s.Value}\",\"{s.Unit}\",\"{s.Raw}\",\"{s.Status}\"",csv[i+1]);
            }
            var newest=samples.Max(x=>x.At);
            foreach(var group in samples.GroupBy(x=>x.Parameter))
            {
                Assert.True(group.Count()>10);
                var period=(group.Last().At-group.First().At)/(group.Count()-1);
                Assert.True(newest-group.Last().At < 3*period);
            }
            var times=requests.Select(x=>x.Seconds).ToArray();
            for(int i=30;i<times.Length;i++) Assert.True(times[i]-times[i-30]>=1,$"31 requests in {times[i]-times[i-30]}s at {i}");
            Assert.True(fps>=10,$"{fps} fps");
            Assert.True(worst<=200,$"{worst} ms");
            Assert.True(vm.Playback(0).Length>0);
            Assert.NotNull(vm.Difference);
            Assert.True(requests.Count(x=>x.Uds.StartsWith("1902",StringComparison.Ordinal))>=2);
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
                    await Task.Delay(180,token);
                    using var frame=window.CaptureRenderedFrame();
                    frame!.Save(Path.Combine(folder,$"live-{(ru?"ru":"en")}-{theme}-{width}.png"),
                        Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
            var trace=new TraceFile(vm.TracePath!);
            Assert.Empty(trace.Audit(vm.Data.Hazards,vm.Data.DriveSafe));
            if (Environment.GetEnvironmentVariable("Z001_TRACE_DIR") is string traces)
                File.Copy(vm.TracePath!,Path.Combine(traces,"live.jsonl"));
            if (report!=null) File.WriteAllText(report,$"{duration}s · {samples.Length} samples · {fps:F2} fps · {worst:F1} ms");
        }
        finally
        {
            window.Close();
            lifetime.Cancel();
            await running;
            root.Delete(true);
        }
    }
}
