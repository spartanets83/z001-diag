using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Z001Diag.App;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class StartupTests
{
    private sealed class Offline:ICards
    {
        public IEnumerable<Card> Enumerate()=>[];
    }

    [AvaloniaFact]
    public void FirstFrame()
    {
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            var window=new Shell(new Workspace(new(folder.FullName,folder.FullName,true)),new Offline(),false);
            window.Show();
            window.UpdateLayout();
            using var frame=window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.True(frame.PixelSize.Width>0);
            if(Environment.GetEnvironmentVariable("Z001_START") is string output)
                File.WriteAllText(output,JsonSerializer.Serialize(new {
                    elapsedMs=Stopwatch.GetElapsedTime(long.Parse(Environment.GetEnvironmentVariable("Z001_TICK")!,
                        System.Globalization.CultureInfo.InvariantCulture)).TotalMilliseconds,
                    width=frame.PixelSize.Width,height=frame.PixelSize.Height}));
            window.Close();
        }
        finally {folder.Delete(true);}
    }

    [Fact]
    public async Task E25Startup()
    {
        if(Environment.GetEnvironmentVariable("Z001_PERF_DIR") is not string folder)return;
        Directory.CreateDirectory(folder);
        var file=Path.Combine(folder,"PERF-05.json");
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false};
        info.ArgumentList.Add(typeof(StartupTests).Assembly.Location);
        info.ArgumentList.Add("-method");
        info.ArgumentList.Add(typeof(StartupTests).FullName+".FirstFrame");
        info.Environment["Z001_START"]=file;
        info.Environment["Z001_TICK"]=Stopwatch.GetTimestamp().ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var child=Process.Start(info)!;
        await child.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0,child.ExitCode);
        using var result=JsonDocument.Parse(File.ReadAllText(file));
        Assert.InRange(result.RootElement.GetProperty("elapsedMs").GetDouble(),1,2000);
    }

    [Fact]
    public async Task E03Silent()
    {
        var data=new Catalog();
        var ip=IPAddress.Loopback;
        var server=new Server(new(ip,39167),new(data,"zeekr001-2024"),new(DelayMin:50,DelayMax:50));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var task=server.RunAsync(stop.Token);
        var path=Path.Combine(Environment.GetEnvironmentVariable("Z001_TRACE_DIR")??Path.GetTempPath(),Guid.NewGuid()+".jsonl");
        try
        {
            using var trace=new TraceWriter(path,ip,ip,0xe80,"sea");
            await using var link=new Connection(data,"sea",SelectedAdapter.Find(ip),ip,trace,trace.Reject,
                new(12,11.8m,60),server.Port);
            var watch=Stopwatch.StartNew();
            await link.Connect(stop.Token);
            watch.Stop();
            Assert.Equal(1,server.Activations);
            Assert.True(link.Connected);
            if(Environment.GetEnvironmentVariable("Z001_PERF_DIR") is string folder)
                File.WriteAllText(Path.Combine(folder,"PERF-01.json"),JsonSerializer.Serialize(new {silentUdp=true,ms=watch.Elapsed.TotalMilliseconds}));
            Assert.InRange(watch.Elapsed.TotalMilliseconds,1,5000);
        }
        finally {stop.Cancel();await task;}
    }
}
