using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Reports;

public record ExchangeDocument(int Format,string Program,int DataVersion,SessionData Session);
public record Manifest(int Format,Dictionary<string,string> Sha256);

public sealed partial class SessionProjection
{
    internal static readonly JsonSerializerOptions Json=new(){
        Converters={new JsonStringEnumConverter<Disclosure>(allowIntegerValues:false)},
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=48};
    internal static string Version=>typeof(Report).Assembly.GetCustomAttributes(false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];
    public void WriteJson(Stream target,Catalog catalog)=>JsonSerializer.Serialize(target,
        new ExchangeDocument(1,Version,(int)catalog.Get("identity","sea")["version"]!,Data),Json);

    public static void Pcap(TraceFile trace,Catalog catalog,Stream target,Disclosure level=Disclosure.Masked)=>
        Capture(target,writer=>WriteTrace(trace,catalog,writer,level));

    private static void Capture(Stream target,Action<TextWriter> write)
    {
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            var file=Path.Combine(folder.FullName,"trace.jsonl");
            using(var writer=File.CreateText(file))write(writer);
            PcapExport.Write(new TraceFile(file),target);
        }
        finally {folder.Delete(true);}
    }

    public void Export(Stream target,string format,Session session,Catalog catalog,DtcNotes? notes=null)
    {
        switch(format)
        {
            case "json":WriteJson(target,catalog);break;
            case "csv":
                using(var csv=new StreamWriter(target,Encoding.UTF8,leaveOpen:true))session.ExportCsv(csv,Project);
                break;
            case "jsonl":
                using(var writer=new StreamWriter(target,new UTF8Encoding(false),leaveOpen:true))WriteTrace(writer);
                break;
            case "pcapng":Capture(target,WriteTrace);break;
            case "zip":Archive(target,session,catalog,notes);break;
            default:throw new ArgumentException(nameof(format));
        }
    }

    private void Archive(Stream target,Session session,Catalog catalog,DtcNotes? notes)
    {
        var temp=Directory.CreateTempSubdirectory();
        try
        {
            string FileAt(string name)=>Path.Combine(temp.FullName,name);
            using(var output=File.Create(FileAt("session.json")))WriteJson(output,catalog);
            PortableRecords.Write(FileAt("records.sqlite"),session.Samples().Select(Project));
            if(trace!=null)
            {
                var file=File.CreateText(FileAt("trace.jsonl"));
                using TextWriter writer=trace.Streaming?new TraceBlocks(file):file;
                WriteTrace(writer);
            }
            if(Data.Media!=null)
            {
                Directory.CreateDirectory(FileAt("adb"));
                using var output=File.Create(FileAt("adb/media.json"));
                JsonSerializer.Serialize(output,Data.Media,Json);
            }
            var battery=session.LatestEnergy<EnergyRecord>();
            if(battery!=null && battery.Recording!=Guid.Empty)
            {
                using var writer=File.CreateText(FileAt("charge.jsonl"));
                foreach(var point in session.ChargePoints<ChargePoint>(battery.Recording))
                    writer.WriteLine(JsonSerializer.Serialize(point with {At=Time(point.At)},Json));
            }
            if(mode!=Disclosure.Anonymous && session.ImportedNotes() is {Length:>0} imported)
                File.WriteAllText(FileAt("notes.md"),mode==Disclosure.Full?imported:PersonalText.Mask(ids.Clean(imported)));
            else if(mode!=Disclosure.Anonymous && notes!=null && !Data.Header.Imported)
            {
                var lines=new List<string>();
                foreach(var fault in Data.Checks.SelectMany(c=>c.Codes).DistinctBy(c=>c.Key))
                {
                    var note=notes.Get(fault.Code,address:fault.NoteAddress);
                    if(!string.IsNullOrEmpty(note))
                        lines.Add(fault.Key+"   "+(mode==Disclosure.Full?note:PersonalText.Mask(ids.Clean(note))));
                }
                if(lines.Count>0)File.WriteAllLines(FileAt("notes.md"),lines);
            }
            using var archive=new ZipArchive(target,ZipArchiveMode.Create,true);
            var manifest=new Manifest(1,[]);
            foreach(var path in Directory.EnumerateFiles(temp.FullName,"*",SearchOption.AllDirectories).Order())
            {
                string name=Path.GetRelativePath(temp.FullName,path).Replace('\\','/');
                using var input=File.OpenRead(path);
                manifest.Sha256.Add(name,Convert.ToHexString(SHA256.HashData(input)));
                input.Position=0;
                using var output=archive.CreateEntry(name).Open();
                input.CopyTo(output);
            }
            using var body=archive.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(body,manifest,Json);
        }
        finally {temp.Delete(true);}
    }

    public static void Support(Stream target,Catalog catalog,ICards cards,AppLog log,SessionProjection? projection=null)
    {
        if(projection!=null && projection.mode!=Disclosure.Masked)throw new ArgumentException(nameof(projection));
        using var archive=new ZipArchive(target,ZipArchiveMode.Create,true);
        string Clean(string value)=>PersonalText.Mask(projection?.ids.Clean(value)??value);
        var adapters=new List<object>();
        try
        {
            foreach(var card in cards.Enumerate())
                adapters.Add(new {Name=Clean(card.Name),card.Wired,card.Up,State=card.State(TimeSpan.Zero).ToString(),
                    Address=card.Adapter?.Address.GetAddressBytes() is [169,254,_,_]?card.Adapter.Address.ToString():null});
        }
        catch(Exception ex) when(ex is System.Net.NetworkInformation.NetworkInformationException or IOException or UnauthorizedAccessException)
        {adapters.Add(new {Error=ex.GetType().Name});}
        using(var output=archive.CreateEntry("system.json").Open())
            JsonSerializer.Serialize(output,new {Program=Version,OS=RuntimeInformation.OSDescription,
                Architecture=RuntimeInformation.OSArchitecture.ToString(),Adapters=adapters,
                Data=catalog.Get("identity","sea")["version"],Trace=projection?.trace!=null});
        log.AddLogs(archive);
        if(projection?.trace!=null)
        {
            using var output=new StreamWriter(archive.CreateEntry("trace.jsonl").Open());
            projection.WriteTrace(output);
        }
    }
}
