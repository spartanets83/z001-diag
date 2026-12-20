using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

public sealed record BackupProgress(string Stage,int Done,int Total,long Bytes,string? Current);
public sealed record BackupItem(string Path,long Size,string Sha256,string Command,string? Error);
public sealed record BackupResult(string Folder,DateTime Started,DateTime Finished,List<BackupItem> Items,bool Partial,bool Storage)
{
    public long Bytes=>Items.Sum(i=>i.Size);
    public int Errors=>Items.Count(i=>i.Error!=null);
}

// Stage 7: a full backup of the head unit (DHU) over ADB, read only. It copies what the shell user may read:
// every installed APK (system and user, with split APKs), system properties, settings, features, all dumpsys output,
// car property configuration, all logs and, when asked, the user storage /sdcard as a tar stream. App private data
// and partition images need root and are not taken; nothing on the device is written or changed. Files are stored
// as they come from the device (not masked): the backup is the owner's copy and is never put into exports or reports.
public sealed partial class AdbClient
{
    public const long FreeSpaceReserve=1L<<30;
    private static readonly Regex PackageLine=new(@"^package:(?<path>/\S+?\.apk)=(?<name>[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+)(?:\s|$)",
        RegexOptions.CultureInvariant|RegexOptions.Multiline,TimeSpan.FromSeconds(2));
    private static readonly Regex PathLine=new(@"^package:(?<path>/\S+?\.apk)\s*$",RegexOptions.CultureInvariant|RegexOptions.Multiline,TimeSpan.FromSeconds(2));

    public static string BackupName(DateTime at)=>"Z001-DHU-backup-"+at.ToLocalTime().ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture);

    public async Task<BackupResult> BackupAsync(string folder,bool storage,IProgress<BackupProgress>? progress=null,CancellationToken token=default)
    {
        Directory.CreateDirectory(folder);
        var started=DateTime.UtcNow;
        List<BackupItem> items=[];
        bool partial=false;
        long bytes=0;
        (string Name,Request Query,int Minutes)[] info=
        [
            ("info/getprop.txt",new(Query.AllProperties),1),
            ("info/packages.txt",new(Query.AllPackages),2),
            ("info/features.txt",new(Query.Features),1),
            ("info/settings-system.txt",new(Query.Settings,"system"),1),
            ("info/settings-secure.txt",new(Query.Settings,"secure"),1),
            ("info/settings-global.txt",new(Query.Settings,"global"),1),
            ("info/car-property-config.txt",new(Query.CarConfigs),2),
            ("info/car-service.txt",new(Query.CarDump),3),
            ("info/dumpsys.txt",new(Query.AllDumps),15),
            ("info/logcat.txt",new(Query.AllLogs),3),
            ("info/dropbox.txt",new(Query.Dropbox),3),
            ("info/df.txt",new(Query.Disk),1),
            ("info/meminfo.txt",new(Query.File,"/proc/meminfo"),1),
            ("info/cpuinfo.txt",new(Query.File,"/proc/cpuinfo"),1),
            ("info/version.txt",new(Query.File,"/proc/version"),1),
            ("info/uptime.txt",new(Query.Uptime),1)
        ];
        async Task<BackupItem> Save(string name,Request request,TimeSpan timeout,long limit)
        {
            token.ThrowIfCancellationRequested();
            string path=Path.Combine(folder,name.Replace('/',Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string command=string.Join(" ",request.Build("SERIAL").Skip(2));
            BackupItem item;
            if(Free(folder) is long free && free<FreeSpaceReserve)
                item=new(name,0,"",command,"diskFull");
            else
            {
                Streamed result;
                try
                {
                    await using(var file=new FileStream(path+".part",FileMode.Create,FileAccess.Write,FileShare.None,1<<16,true))
                        result=await Execute(request,file,timeout,limit,token);
                }
                catch(OperationCanceledException){File.Delete(path+".part");throw;}
                File.Move(path+".part",path,true);
                item=new(name,result.Bytes,result.Hash,command,result.Status==Outcome.Ok?null:
                    (result.Status+" "+result.Error.Trim()).Trim());
            }
            if(item.Error!=null)partial=true;
            items.Add(item);
            bytes+=item.Size;
            return item;
        }
        for(int i=0;i<info.Length;i++)
        {
            progress?.Report(new("backupInfo",i,info.Length,bytes,info[i].Name));
            await Save(info[i].Name,info[i].Query,TimeSpan.FromMinutes(info[i].Minutes),256L<<20);
        }

        // Every installed package with all of its APK files (split APKs included).
        string list=Load(Path.Combine(folder,"info","packages.txt"));
        var packages=PackageLine.Matches(list).Select(m=>(Name:m.Groups["name"].Value,Path:m.Groups["path"].Value))
            .Where(p=>AdbPolicy.Apk(p.Path)).DistinctBy(p=>p.Name).OrderBy(p=>p.Name,StringComparer.Ordinal).ToList();
        for(int i=0;i<packages.Count;i++)
        {
            var (name,fallback)=packages[i];
            progress?.Report(new("backupApk",i,packages.Count,bytes,name));
            var paths=await Text(new(Query.PackagePath,name),token);
            var files=PathLine.Matches(paths).Select(m=>m.Groups["path"].Value).Where(AdbPolicy.Apk).Distinct().ToList();
            if(files.Count==0)files.Add(fallback);
            foreach(var apk in files)
            {
                string file=Path.GetFileName(apk);
                if(!Regex.IsMatch(file,@"\A[A-Za-z0-9._+=~@-]{1,200}\.apk\z",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))file="base.apk";
                await Save($"apk/{name}/{file}",new(Query.Apk,apk),TimeSpan.FromMinutes(10),8L<<30);
            }
        }

        if(storage)
        {
            progress?.Report(new("backupStorage",0,1,bytes,"/sdcard/"));
            await Save("storage/sdcard.tar",new(Query.Storage),TimeSpan.FromHours(4),256L<<30);
        }
        var result=new BackupResult(folder,started,DateTime.UtcNow,items,partial,storage);
        await File.WriteAllTextAsync(Path.Combine(folder,"manifest.json"),JsonSerializer.Serialize(new
        {
            Program="Z001 Diag",Version=typeof(AdbClient).Assembly.GetCustomAttributes(false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0],
            result.Started,result.Finished,result.Partial,result.Storage,Packages=packages.Count,Bytes=result.Bytes,result.Items
        },new JsonSerializerOptions{WriteIndented=true}),token);
        await File.WriteAllTextAsync(Path.Combine(folder,"README.txt"),Readme,new UTF8Encoding(false),token);
        progress?.Report(new("backupDone",items.Count,items.Count,bytes,null));
        return result;
    }

    private static string Load(string path)=>File.Exists(path)?File.ReadAllText(path):"";

    private async Task<string> Text(Request request,CancellationToken token)
    {
        using var buffer=new MemoryStream();
        var result=await Execute(request,buffer,TimeSpan.FromSeconds(30),1<<20,token);
        return result.Status==Outcome.Ok?Encoding.UTF8.GetString(buffer.ToArray()):"";
    }

    private static long? Free(string folder)
    {
        try {return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;}
        catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException){return null;}
    }

    private sealed record Streamed(Outcome Status,long Bytes,string Hash,string Error,int Exit);

    // Copies the standard output of one allowed adb command into target, with its SHA-256; stderr is kept short.
    private async Task<Streamed> Execute(Request request,Stream target,TimeSpan timeout,long limit,CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if(selected==null)return new(Outcome.Denied,0,"","",-1);
            var args=request.Build(selected);
            if(!AdbPolicy.Allowed(args,selected))return new(Outcome.Denied,0,"","",-1);
            string? file=Resolve(Executable);
            if(file==null)return new(Outcome.Missing,0,"","",-1);
            var start=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
                RedirectStandardError=true,RedirectStandardInput=true};
            foreach(string key in start.Environment.Keys.ToArray())
                if(key.StartsWith("ADB_",StringComparison.OrdinalIgnoreCase) || key.StartsWith("ANDROID_",StringComparison.OrdinalIgnoreCase))
                    start.Environment.Remove(key);
            foreach(var arg in args)start.ArgumentList.Add(arg);
            using var client=new Process{StartInfo=start};
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(timeout);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var stderr=new MemoryStream();
            long written=0;
            bool over=false,started=false;
            try
            {
                if(!client.Start())return new(Outcome.Failed,0,"","",-1);
                started=true;
                client.StandardInput.Close();
                using var abort=budget.Token.Register(()=>{
                    try {if(!client.HasExited)client.Kill();}
                    catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){ }
                });
                async Task Output()
                {
                    byte[] block=new byte[1<<16];
                    var source=client.StandardOutput.BaseStream;
                    while(true)
                    {
                        int count=await source.ReadAsync(block,budget.Token);
                        if(count==0)return;
                        if(written+count>limit){over=true;budget.Cancel();return;}
                        hash.AppendData(block,0,count);
                        await target.WriteAsync(block.AsMemory(0,count),budget.Token);
                        written+=count;
                    }
                }
                async Task Errors()
                {
                    byte[] block=new byte[4096];
                    var source=client.StandardError.BaseStream;
                    while(true)
                    {
                        int count=await source.ReadAsync(block,budget.Token);
                        if(count==0)return;
                        if(stderr.Length<65536)stderr.Write(block,0,Math.Min(count,65536-(int)stderr.Length));
                    }
                }
                await Task.WhenAll(Output(),Errors(),client.WaitForExitAsync(budget.Token));
                budget.Token.ThrowIfCancellationRequested();
                string error=Encoding.UTF8.GetString(stderr.ToArray());
                if(client.ExitCode!=0 && (error.Contains("offline",StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("not found",StringComparison.OrdinalIgnoreCase) || error.Contains("unauthorized",StringComparison.OrdinalIgnoreCase)))
                    selected=null;
                return new(client.ExitCode==0?Outcome.Ok:Outcome.Failed,written,Convert.ToHexString(hash.GetCurrentHash()),
                    Privacy.Mask(error.Replace(args[1],"***",StringComparison.OrdinalIgnoreCase)),client.ExitCode);
            }
            catch(OperationCanceledException)
            {
                if(token.IsCancellationRequested)throw;
                return new(over?Outcome.Limit:Outcome.Timeout,written,Convert.ToHexString(hash.GetCurrentHash()),"",-1);
            }
            catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {return new(Outcome.Failed,written,"",ex.GetType().Name,-1);}
            finally
            {
                if(started && Audited!=null)
                    Audited(new(string.Join(" ",args.Select((a,i)=>i==1?"***":a)),client.HasExited?client.ExitCode:-1,
                        (int)Math.Min(int.MaxValue,written+stderr.Length),Convert.ToHexString(hash.GetCurrentHash())));
            }
        }
        finally {gate.Release();}
    }

    private const string Readme="""
        Z001 Diag — полная резервная копия головного устройства (DHU), только чтение
        ==========================================================================

        Что внутри
        - apk/<пакет>/ — установочные файлы всех приложений, системных и установленных, с частями (split APK);
        - info/ — свойства системы (getprop), настройки (system, secure, global), список пакетов с версиями,
          возможности, конфигурация свойств машины (car_service), полный dumpsys, журналы (logcat, dropbox),
          диск, память, процессор, ядро;
        - storage/sdcard.tar — файлы внутренней памяти /sdcard (если было выбрано);
        - manifest.json — список файлов с размерами, SHA-256 и командами, ошибки по каждому файлу.

        Чего нет
        Личных данных приложений (/data/data) и образов разделов системы: для них нужен root, программа его не использует.
        Копия снята только чтением: на DHU ничего не записано и не изменено.

        Важно
        В копии есть личные данные (аккаунты, сети, журналы, файлы). Не публикуйте её и не отправляйте посторонним.
        Восстановление программа не выполняет. Пользовательское приложение можно вернуть командой
        adb install-multiple apk/<пакет>/*.apk; системные приложения возвращает только прошивка.

        Z001 Diag — full backup of the head unit (DHU), read only
        ==========================================================

        apk/ — every installed APK with its splits; info/ — properties, settings, packages, features, car property
        configuration, full dumpsys, logs, disk, memory, CPU, kernel; storage/sdcard.tar — user storage (when chosen);
        manifest.json — files with sizes, SHA-256, commands and errors.
        Not included: app private data and partition images (they need root). Nothing on the DHU was written or changed.
        The backup holds personal data: do not publish it. The program does not restore; a user app can be
        reinstalled with adb install-multiple apk/<package>/*.apk.
        """;
}
