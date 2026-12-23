using System.Diagnostics;
using System.Text;

namespace Z001Diag.Adb;

public enum Outcome { Ok,Missing,Failed,Timeout,Limit,Cancelled,Denied }
public sealed record Device(string Serial,string State,bool IsDhu=false);
public sealed record DiscoveryResult(Outcome Status,IReadOnlyList<Device> Devices);
public sealed record Output(Outcome Status,string Text="",string Error="",int Exit=-1)
{
    public bool Truncated=>Status is Outcome.Timeout or Outcome.Limit;
}

public sealed partial class AdbClient(string? executable=null)
{
    private readonly SemaphoreSlim gate=new(1,1);
    private string? Executable=>executable;
    private HashSet<string> available=[];
    private string? selected;
    public static string? Resolve(string? path)
    {
        if(!string.IsNullOrEmpty(path))
            return Path.IsPathFullyQualified(path) && File.Exists(path)?Path.GetFullPath(path):null;
        foreach(var folder in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator))
        {
            if(!Path.IsPathFullyQualified(folder) || Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)
                .Equals(Environment.CurrentDirectory,StringComparison.OrdinalIgnoreCase))continue;
            string file=Path.Combine(folder,OperatingSystem.IsWindows()?"adb.exe":"adb");
            if(File.Exists(file))return Path.GetFullPath(file);
        }
        return null;
    }

    public async Task<DiscoveryResult> DiscoverAsync(CancellationToken token=default)
    {
        await gate.WaitAsync(token);
        try
        {
            selected=null;
            available.Clear();
            var result=await Execute(["devices","-l"],false,token);
            List<Device> devices=[];
            if(result.Status==Outcome.Ok)
            {
                foreach(var line in result.Text.Split('\n'))
                {
                    var parts=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                    if(parts.Length>=2 && AdbPolicy.Serial(parts[0]) && parts[1] is "device" or "unauthorized" or "offline")
                        devices.Add(new(parts[0],parts[1],parts.Skip(2).Any(p=>p.StartsWith("model:DHU",StringComparison.OrdinalIgnoreCase))));
                }
                available=devices.GroupBy(d=>d.Serial).Where(g=>g.Count()==1 && g.First().State=="device").Select(g=>g.Key).ToHashSet();
            }
            return new(result.Status,devices);
        }
        finally {gate.Release();}
    }

    public bool Select(string serial)
    {
        if(!gate.Wait(0))return false;
        try {selected=available.Contains(serial)?serial:null;return selected!=null;}
        finally {gate.Release();}
    }
    internal async Task<Output> Read(Request query,CancellationToken token=default)
    {
        await gate.WaitAsync(token);
        try
        {
            if(selected==null)return new(Outcome.Denied);
            var serial=selected;
            var args=query.Build(serial);
            var output=await Execute(args,query.Kind is Query.Log or Query.Dropbox or Query.CarDump or Query.Packages,token);
            if(output.Status==Outcome.Failed && Lost(output.Error))selected=null;
            string Clean(string s)=>Privacy.Mask(s.Replace(serial,"***",StringComparison.OrdinalIgnoreCase));
            return output with {Text=Clean(output.Text),Error=Clean(output.Error)};
        }
        finally {gate.Release();}
    }

    // Messages of adb itself. A shell on the device also says "not found" (no su there), and that is not a lost device.
    private static bool Lost(string error)=>error.Contains("offline",StringComparison.OrdinalIgnoreCase) ||
        error.Contains("unauthorized",StringComparison.OrdinalIgnoreCase) ||
        error.Split('\n').Any(l=>l.Contains("device",StringComparison.OrdinalIgnoreCase) && l.Contains("not found",StringComparison.OrdinalIgnoreCase));

    private async Task<Output> Execute(string[] args,bool large,CancellationToken token)
    {
        if(!AdbPolicy.Allowed(args,selected))return new(Outcome.Denied);
        string? file=Resolve(executable);
        if(file==null)return new(Outcome.Missing);
        var start=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=true};
        foreach(string key in start.Environment.Keys.ToArray())
            if(key.StartsWith("ADB_",StringComparison.OrdinalIgnoreCase) || key.StartsWith("ANDROID_",StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        foreach(var arg in args) start.ArgumentList.Add(arg);
        using var client=new Process{StartInfo=start};
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(large?15:5));
        int remaining=large?2097152:262144;
        using var stdout=new MemoryStream();
        using var stderr=new MemoryStream();
        async Task Pump(Stream source,MemoryStream target)
        {
            byte[] block=new byte[4096];
            while(true)
            {
                int count=await source.ReadAsync(block,budget.Token);
                if(count==0)return;
                int left=Interlocked.Add(ref remaining,-count);
                target.Write(block,0,Math.Max(0,count+Math.Min(0,left)));
                if(left<0){budget.Cancel();return;}
            }
        }
        bool started=false;
        try
        {
            token.ThrowIfCancellationRequested();
            if(!client.Start())return new(Outcome.Failed);
            started=true;
            client.StandardInput.Close();
            using var abort=budget.Token.Register(()=>{
                try {if(!client.HasExited)client.Kill();}
                catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){ }
            });
            await Task.WhenAll(Pump(client.StandardOutput.BaseStream,stdout),Pump(client.StandardError.BaseStream,stderr),
                client.WaitForExitAsync(budget.Token));
            budget.Token.ThrowIfCancellationRequested();
            return new(client.ExitCode==0?Outcome.Ok:Outcome.Failed,Encoding.UTF8.GetString(stdout.ToArray()),
                Encoding.UTF8.GetString(stderr.ToArray()),client.ExitCode);
        }
        catch(OperationCanceledException)
        {
            if(token.IsCancellationRequested)return new(Outcome.Cancelled);
            static string Complete(MemoryStream stream)
            {
                var bytes=stream.ToArray();
                return Encoding.UTF8.GetString(bytes,0,Array.LastIndexOf(bytes,(byte)10)+1);
            }
            return new(remaining<0?Outcome.Limit:Outcome.Timeout,Complete(stdout),Complete(stderr));
        }
        catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {return new(Outcome.Failed);}
        finally
        {
            if(started && Audited!=null)
            {
                if(args[0]=="-s")args[1]="***";
                using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                hash.AppendData(stdout.GetBuffer(),0,(int)stdout.Length);
                hash.AppendData(stderr.GetBuffer(),0,(int)stderr.Length);
                Audited(new(string.Join(" ",args),client.HasExited?client.ExitCode:-1,(int)(stdout.Length+stderr.Length),
                    Convert.ToHexString(hash.GetHashAndReset())));
            }
        }
    }
}
