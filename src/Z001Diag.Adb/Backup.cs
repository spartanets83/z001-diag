using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Z001Diag.Adb;

public sealed record BackupProgress(string Stage,int Done,int Total,long Bytes,string? Current);
public sealed record BackupItem(string Path,long Size,string Sha256,string Command,string? Error);
public sealed record BackupSkip(string Path,string Reason);
public sealed record BackupImage(string Name,string Device,long? Size);
public sealed record BackupResult(string Folder,DateTime Started,DateTime Finished,List<BackupItem> Items,bool Partial,bool Storage,
    Access Access,List<BackupSkip> Skipped,List<BackupImage> Images)
{
    public long Bytes=>Items.Sum(i=>i.Size);
    public int Errors=>Items.Count(i=>i.Error!=null);
    public bool Root=>Access!=Access.Shell;
}

// Stage 7: a full backup of the head unit (DHU) over ADB, read only. Without root it copies what the shell user may read:
// every installed APK (system and user, with split APKs), system properties, settings, features, all dumpsys output,
// car property configuration, all logs, the system folders and, when asked, the user storage as a tar stream.
// When the device already gives root (adbd runs as root, or su is installed), it also takes the private data of the apps and
// the partition images. The program never turns root on; nothing on the device is written or changed. Files are stored
// as they come from the device (not masked): the backup is the owner's copy and is never put into exports or reports.
public sealed partial class AdbClient
{
    public const long FreeSpaceReserve=1L<<30;
    private const long ProgressStep=16L<<20;
    private static Regex Lines(string pattern)=>new(pattern,RegexOptions.CultureInvariant|RegexOptions.Multiline,TimeSpan.FromSeconds(2));
    private static readonly Regex PackageLine=Lines(@"^package:(?<path>/\S+?\.apk)=(?<name>[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+)(?:\s|$)");
    private static readonly Regex PathLine=Lines(@"^package:(?<path>/\S+?\.apk)\s*$");
    private static readonly Regex RootLine=Lines(@"^uid=0(?:\(|\s|$)");
    private static readonly Regex LinkLine=Lines(@"\s(?<name>\S+) -> (?<target>/dev/block/\S+?)\s*$");
    private static readonly Regex SizeLine=Lines(@"^\s*[0-9]+\s+[0-9]+\s+(?<blocks>[0-9]{1,15})\s+(?<name>\S+)\s*$");
    private static readonly Regex DataLine=Lines(@"^(?<device>/dev/block/\S+)\s+/data\s");

    public static string BackupName(DateTime at)=>"Z001-DHU-backup-"+at.ToLocalTime().ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture);

    public async Task<BackupResult> BackupAsync(string folder,bool storage,IProgress<BackupProgress>? progress=null,CancellationToken token=default)
    {
        Directory.CreateDirectory(folder);
        var started=DateTime.UtcNow;
        List<BackupItem> items=[];
        List<BackupSkip> skipped=[];
        List<BackupImage> images=[];
        var access=Access.Shell;
        bool partial=false;
        int packageCount=0;
        long bytes=0;
        var state=new BackupProgress("backupRoot",0,1,0,null);
        void Stage(string stage,int done,int total,string? current)=>progress?.Report(state=new(stage,done,total,bytes,current));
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
            ("info/mounts.txt",new(Query.Mounts),1),
            ("info/meminfo.txt",new(Query.File,"/proc/meminfo"),1),
            ("info/cpuinfo.txt",new(Query.File,"/proc/cpuinfo"),1),
            ("info/version.txt",new(Query.File,"/proc/version"),1),
            ("info/uptime.txt",new(Query.Uptime),1)
        ];
        string At(string name)=>Path.Combine(folder,name.Replace('/',Path.DirectorySeparatorChar));
        async Task Save(string name,Request request,TimeSpan timeout,long limit,long? expected=null)
        {
            token.ThrowIfCancellationRequested();
            string path=At(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string command=string.Join(" ",request.Build("SERIAL").Skip(2));
            BackupItem item;
            long room=Free(folder) is long free?free-FreeSpaceReserve:long.MaxValue;
            if(room<=0 || expected>room)
                item=new(name,0,"",command,"diskFull");
            else
            {
                Streamed result;
                try
                {
                    await using var file=new FileStream(path+".part",FileMode.Create,FileAccess.Write,FileShare.None,1<<16,true);
                    result=await Execute(request,file,timeout,Math.Min(limit,room),token,
                        count=>progress?.Report(state with {Bytes=bytes+count}));
                }
                catch(OperationCanceledException){File.Delete(path+".part");throw;}
                string? error=result.Status switch
                {
                    Outcome.Ok=>Verify(path+".part",request.Kind,expected),
                    Outcome.Limit when room<limit=>"diskFull",
                    _=>(result.Status+" "+result.Error.Trim()).Trim()
                };
                if(error=="noAccess")
                {
                    File.Delete(path+".part");
                    skipped.Add(new(name,error));
                    return;
                }
                File.Move(path+".part",path,true);
                item=new(name,result.Bytes,result.Hash,command,error);
            }
            if(item.Error!=null)partial=true;
            items.Add(item);
            bytes+=item.Size;
        }
        async Task Trees(string stage,IReadOnlyList<(string Name,string Path)> trees)
        {
            for(int i=0;i<trees.Count;i++)
            {
                Stage(stage,i,trees.Count,trees[i].Path);
                if(AdbPolicy.Tree(trees[i].Path))
                    await Save(trees[i].Name+".tar",new(Query.Tree,trees[i].Path,As:access),TimeSpan.FromHours(4),256L<<30);
                else skipped.Add(new(trees[i].Path,"name"));
            }
        }
        // Folder names of one listed folder; links (ls -p marks only real folders) and files are left out.
        async Task<string[]> Folders(string path)=>(await Text(new(Query.Folders,path,As:access),token)).Split('\n')
            .Select(l=>l.TrimEnd('\r')).Where(l=>l.Length>1 && l[^1]=='/').Select(l=>l[..^1]).Distinct().ToArray();
        BackupResult Result()=>new(folder,started,DateTime.UtcNow,items,partial,storage,access,skipped,images);
        async Task Describe(bool cancelled)
        {
            var result=Result();
            await File.WriteAllTextAsync(At("manifest.json"),JsonSerializer.Serialize(new
            {
                Program="Z001 Diag",Version=typeof(AdbClient).Assembly.GetCustomAttributes(false)
                    .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0],
                result.Started,result.Finished,Cancelled=cancelled,Partial=result.Partial || cancelled,result.Storage,
                Root=access switch{Access.Shell=>"none",Access.Adbd=>"adbd",_=>"su"},Packages=packageCount,Bytes=result.Bytes,
                result.Items,result.Skipped,result.Images
            },new JsonSerializerOptions{WriteIndented=true}),CancellationToken.None);
            await File.WriteAllTextAsync(At("README.txt"),Readme,new UTF8Encoding(false),CancellationToken.None);
        }
        try
        {
            Stage("backupRoot",0,1,null);
            access=await FindRoot(token);
            for(int i=0;i<info.Length;i++)
            {
                Stage("backupInfo",i,info.Length,info[i].Name);
                await Save(info[i].Name,info[i].Query,TimeSpan.FromMinutes(info[i].Minutes),256L<<20);
            }

            // Every installed package with all of its APK files (split APKs included).
            string list=Load(At("info/packages.txt"));
            var packages=PackageLine.Matches(list).Select(m=>(Name:m.Groups["name"].Value,Path:m.Groups["path"].Value))
                .Where(p=>AdbPolicy.Apk(p.Path)).DistinctBy(p=>p.Name).OrderBy(p=>p.Name,StringComparer.Ordinal).ToList();
            packageCount=packages.Count;
            for(int i=0;i<packages.Count;i++)
            {
                var (name,fallback)=packages[i];
                Stage("backupApk",i,packages.Count,name);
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

            // System folders: every real folder of the root except the virtual ones, user data and storage.
            var top=await Folders("/");
            if(top.Length==0)top=["system","system_ext","product","vendor","odm"];
            await Trees("backupSystem",top.Where(n=>n is not ("data" or "sdcard" or "storage" or "mnt" or "lost+found") && !AdbPolicy.Virtual(n))
                .Append("mnt/vendor").Select(n=>("system/"+n.Replace('/','-'),$"/{n}/")).ToList());

            bool media=false;
            if(access!=Access.Shell)
            {
                // Private data of the apps and system services. /data/data is user 0; the other users are under /data/user.
                // The user storage /data/media is taken with the storage files, when they are asked for.
                var owned=await Folders("/data/");
                media=owned.Contains("media");
                var users=owned.Contains("user")?(await Folders("/data/user/")).Where(n=>n!="0").ToArray():[];
                await Trees("backupData",owned.Where(n=>n is not ("media" or "user" or "lost+found")).Select(n=>("data/"+n,$"/data/{n}/"))
                    .Concat(users.Select(n=>("data/user-"+n,$"/data/user/{n}/"))).ToList());
                if(owned.Length==0)skipped.Add(new("/data/","noAccess"));

                await Save("info/partitions.txt",new(Query.Partitions,As:access),TimeSpan.FromMinutes(1),1<<20);
                var (found,left)=Images(await Text(new(Query.BlockNames,AdbPolicy.BlockNames,As:access),token),
                    await Text(new(Query.BlockNames,AdbPolicy.BootNames,As:access),token),
                    Load(At("info/partitions.txt")),Load(At("info/mounts.txt")));
                images.AddRange(found);
                skipped.AddRange(left);
                for(int i=0;i<images.Count;i++)
                {
                    var image=images[i];
                    Stage("backupImages",i,images.Count,image.Name);
                    await Save($"images/{image.Name}.img",new(Query.Block,image.Device,As:access),
                        image.Size is long size?TimeSpan.FromMinutes(10+size/(60L<<20)):TimeSpan.FromHours(4),256L<<30,image.Size);
                }
            }
            else skipped.AddRange([new("data/","noRoot"),new("images/","noRoot")]);

            if(storage)
            {
                Stage("backupStorage",0,1,media?"/data/media/":"/sdcard/");
                if(media)await Save("storage/media.tar",new(Query.Tree,"/data/media/",As:access),TimeSpan.FromHours(4),256L<<30);
                else await Save("storage/sdcard.tar",new(Query.Storage),TimeSpan.FromHours(4),256L<<30);
            }
        }
        catch(OperationCanceledException)
        {
            // Hours of copying stay useful: the finished files keep their list and checksums.
            await Describe(true);
            throw;
        }
        await Describe(false);
        Stage("backupDone",items.Count,items.Count,null);
        return Result();
    }

    // Asks who answers: adbd itself, then an installed su. "adb root" is never sent: it restarts adbd on the device.
    private async Task<Access> FindRoot(CancellationToken token)
    {
        foreach(var access in new[]{Access.Adbd,Access.Su,Access.SuCommand})
            if(RootLine.IsMatch(await Text(new(Query.Identity,As:access),token)))return access;
        return Access.Shell;
    }

    // Partitions to copy: by name when the device has names, otherwise by kernel device. Left out: userdata (encrypted, its files
    // are taken instead), RPMB (not readable), and whole disks, which only repeat their partitions.
    internal static (List<BackupImage> Images,List<BackupSkip> Skipped) Images(string names,string bootNames,string sizes,string mounts)
    {
        var size=SizeLine.Matches(sizes).DistinctBy(m=>m.Groups["name"].Value)
            .ToDictionary(m=>m.Groups["name"].Value,m=>long.Parse(m.Groups["blocks"].Value,CultureInfo.InvariantCulture)*1024);
        List<(string Name,string Device,string Kernel)> all=[];
        foreach(var (text,root) in new[]{(names,AdbPolicy.BlockNames),(bootNames,AdbPolicy.BootNames)})
            if(all.Count==0)
                all.AddRange(LinkLine.Matches(text).Select(m=>(m.Groups["name"].Value,root+m.Groups["name"].Value,m.Groups["target"].Value.Split('/')[^1])));
        if(all.Count==0)
            all.AddRange(size.Keys.Where(n=>!Regex.IsMatch(n,@"\A(?:loop|ram|zram|dm-)[0-9]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
                .Select(n=>(n,"/dev/block/"+n,n)));
        var kernel=all.Select(a=>a.Kernel).Concat(size.Keys).ToHashSet(StringComparer.Ordinal);
        var data=DataLine.Match(mounts) is {Success:true} mount?mount.Groups["device"].Value.Split('/')[^1]:null;
        List<BackupImage> images=[];
        List<BackupSkip> skipped=[];
        foreach(var (name,device,node) in all.DistinctBy(a=>a.Kernel))
        {
            string? reason=name=="userdata" || node==data || name==data?"filesInstead":
                name.Contains("rpmb",StringComparison.OrdinalIgnoreCase) || node.Contains("rpmb",StringComparison.OrdinalIgnoreCase)?"notReadable":
                kernel.Any(k=>PartOf(k,node))?"wholeDisk":AdbPolicy.Block(device)?null:"name";
            if(reason==null)images.Add(new(name,device,size.TryGetValue(node,out long known)?known:null));
            else skipped.Add(new("images/"+name,reason));
        }
        return (images,skipped);
    }
    // sda1 is a part of sda; mmcblk0p1 is a part of mmcblk0; sda12 is not a part of sda1.
    private static bool PartOf(string part,string disk)
    {
        if(part.Length<=disk.Length || disk.Length==0 || !part.StartsWith(disk,StringComparison.Ordinal))return false;
        var tail=part.AsSpan(disk.Length);
        if(char.IsAsciiDigit(disk[^1])){if(tail[0]!='p')return false;tail=tail[1..];}
        return tail.Length>0 && !tail.ContainsAnyExceptInRange('0','9');
    }

    // exec-out hides the exit code of the device command, so the copy itself is checked: tar must be closed by empty blocks,
    // an APK is a ZIP, an image is as long as its partition.
    private static string? Verify(string path,Query kind,long? expected)
    {
        if(kind is not (Query.Tree or Query.Storage or Query.Apk or Query.Block))return null;
        using var file=File.OpenRead(path);
        if(file.Length==0)return "empty";
        if(kind==Query.Block)return expected is long size && Math.Abs(file.Length-size)>=1024?"incomplete":null;
        if(kind==Query.Apk)return file.ReadByte()=='P' && file.ReadByte()=='K'?null:"incomplete";
        if(file.Length%512!=0 || file.Length<1024)return "incomplete";
        if(file.ReadByte()==0)return "noAccess";
        byte[] end=new byte[1024];
        file.Seek(-end.Length,SeekOrigin.End);
        file.ReadExactly(end);
        return end.AsSpan().ContainsAnyExcept((byte)0)?"incomplete":null;
    }

    private static string Load(string path)=>File.Exists(path)?File.ReadAllText(path):"";

    private async Task<string> Text(Request request,CancellationToken token)
    {
        using var buffer=new MemoryStream();
        var result=await Execute(request,buffer,TimeSpan.FromSeconds(30),1<<20,token);
        // ls ends with an error when it may not look at one of the names; the names it did print are still good.
        return result.Status==Outcome.Ok || result.Status==Outcome.Failed && request.Kind is Query.Folders or Query.BlockNames?
            Encoding.UTF8.GetString(buffer.ToArray()):"";
    }

    private static long? Free(string folder)
    {
        try {return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;}
        catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException){return null;}
    }

    private sealed record Streamed(Outcome Status,long Bytes,string Hash,string Error,int Exit);

    // Copies the standard output of one allowed adb command into target, with its SHA-256; stderr is kept short.
    private async Task<Streamed> Execute(Request request,Stream target,TimeSpan timeout,long limit,CancellationToken token,Action<long>? tick=null)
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
            long written=0,shown=0;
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
                        if(tick!=null && written-shown>=ProgressStep){shown=written;tick(written);}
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
                if(client.ExitCode!=0 && Lost(error))selected=null;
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
          диск, точки монтирования, память, процессор, ядро;
        - system/*.tar — системные папки (system, vendor, product и другие); без root в них только то, что можно прочитать без него;
        - data/*.tar — личные данные приложений и системных служб (только если на DHU есть root);
        - images/*.img — образы разделов (только если на DHU есть root); раздел userdata не копируется образом:
          он зашифрован, вместо него в data/ и storage/ взяты файлы;
        - storage/ — файлы внутренней памяти (если было выбрано);
        - manifest.json — был ли root (Root), список файлов с размерами, SHA-256 и командами, ошибки по каждому файлу (Items),
          что пропущено и почему (Skipped), список разделов (Images).

        Причины в manifest.json
        noRoot — нет root; noAccess — папка пуста, её нет или она закрыта; filesInstead — взяты файлы вместо образа;
        wholeDisk — диск целиком повторяет свои разделы; notReadable — раздел не читается; name — необычное имя;
        empty, incomplete — копия пустая или оборвана; diskFull — не хватило места на компьютере.

        Root программа не включает и не обходит защиту: она только проверяет, есть ли он. На DHU ничего не записано и не изменено.

        Важно
        В копии есть личные данные, а с root — ещё пароли, ключи и маркеры входа приложений.
        Не публикуйте её и не отправляйте посторонним.
        Архивы .tar и большинство образов .img открывает 7-Zip. Восстановление программа не выполняет.
        Пользовательское приложение можно вернуть командой adb install-multiple apk/<пакет>/*.apk;
        записывать образы разделов обратно без официального сервиса нельзя: DHU может не запуститься.

        Z001 Diag — full backup of the head unit (DHU), read only
        ==========================================================

        apk/ — every installed APK with its splits; info/ — properties, settings, packages, features, car property
        configuration, full dumpsys, logs, disk, mounts, memory, CPU, kernel; system/ — system folders (without root only
        what is readable without it); data/ — private data of apps and services, images/ — partition images (both only when
        the DHU has root; userdata is encrypted, so its files are taken instead); storage/ — user storage (when chosen);
        manifest.json — root state, files with sizes, SHA-256, commands and errors, skipped parts with reasons, partitions.
        The program never turns root on: it only checks whether it is there. Nothing on the DHU was written or changed.
        The backup holds personal data and, with root, passwords, keys and login tokens of apps: do not publish it.
        7-Zip opens the .tar files and most .img files. The program does not restore; a user app can be reinstalled with
        adb install-multiple apk/<package>/*.apk. Do not write partition images back yourself: the DHU may not start.
        """;
}
