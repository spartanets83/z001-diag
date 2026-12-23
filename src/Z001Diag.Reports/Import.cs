using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Json.Schema;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Reports;

public static class SessionImport
{
    private const long MiB=1024*1024;
    private static readonly Dictionary<string,long> Files=new(StringComparer.Ordinal)
    {
        ["manifest.json"]=64*1024,["session.json"]=32*MiB,["records.sqlite"]=512*MiB,
        ["charge.jsonl"]=128*MiB,["trace.jsonl"]=512*MiB,["adb/media.json"]=16*MiB,["notes.md"]=2*MiB
    };
    private static readonly JsonSerializerOptions Options=SessionProjection.Json;
    private static readonly UTF8Encoding Utf8=new(false,true);

    public static Guid Read(Stream input,Library library,Catalog catalog,CancellationToken token=default)
    {
        var root=Path.GetDirectoryName(library.Folder(Guid.Empty))!;
        Directory.CreateDirectory(root);
        string staging=Path.Combine(root,".import-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            string At(string file)=>Path.Combine(staging,file);
            string archivePath=At("input.zip");
            using(var file=File.Create(archivePath))Copy(input,file,1024*MiB,token);
            CheckDirectory(archivePath);
            using(var archive=ZipFile.OpenRead(archivePath))Extract(archive,staging,token);
            using var json=Parse(File.ReadAllBytes(At("session.json")));
            using var schema=typeof(Catalog).Assembly.GetManifestResourceStream("schema/session.json")!;
            using var reader=new StreamReader(schema);
            if(!JsonSchema.FromText(reader.ReadToEnd()).Evaluate(json.RootElement).IsValid)
                throw new InvalidDataException("session.json");
            var document=json.RootElement.Deserialize<ExchangeDocument>(Options)??throw new InvalidDataException();
            var data=document.Session;
            Validate(data,catalog);
            if(data.Media!=null || File.Exists(At("adb/media.json")))
            {
                using var media=Parse(File.ReadAllBytes(At("adb/media.json")));
                if(data.Media==null || !JsonElement.DeepEquals(media.RootElement,JsonSerializer.SerializeToElement(data.Media,Options)))
                    throw new InvalidDataException("media");
            }
            var trace=At("trace.jsonl");
            if(File.Exists(trace))
            {
                CheckLines(trace,token);
                var frames=new TraceFile(trace);
                if(frames.Header["profile"]?.ToString()!=data.Header.Profile && frames.Header["profile"]?.ToString()!="sea")
                    throw new InvalidDataException("profile");
                if(frames.Audit(catalog.Hazards,catalog.DriveSafe).Count>0)throw new InvalidDataException("trace");
            }
            var staged=new Library(At("new"));
            Guid id;
            using(var db=staged.Create(data.Header.Profile,data.Header.Demo))
            {
                id=db.Id;
                db.Identify(data.Header.Vin,data.Header.Profile);
                db.MarkImported(data.Header.Started,data.Level.ToString(),File.Exists(At("notes.md"))?Utf8.GetString(File.ReadAllBytes(At("notes.md"))):null);
                if(data.Passport!=null)db.Passport(data.Passport);
                foreach(var module in data.Modules)db.Module(module.Address,module);
                int index=0;
                HashSet<(string,string)> seen=[];
                int operation=1;
                foreach(var field in data.Fields)
                {
                    token.ThrowIfCancellationRequested();
                    if(!seen.Add((field.Address,field.Did))){operation++;seen.Clear();seen.Add((field.Address,field.Did));}
                    db.Reading(operation,++index,field.Address,field.Did,Convert.FromHexString(field.Raw),field);
                }
                foreach(var c in data.Checks.Reverse())
                {
                    int key=db.BeginCheck(c.Vin,c.Profile);
                    db.SaveCheck(key,c with {Id=key},c.State);
                    var times=data.Integrity.Sources.Where(s=>s.CheckId==c.Id && s.Code!=null)
                        .ToLookup(s=>(s.Address,s.Code));
                    foreach(var detail in c.Details)
                        db.SaveDetails(key,detail.Address,detail.Code,detail with {
                            SnapshotReadAt=times[(detail.Address,detail.Code)].FirstOrDefault()?.ReadAt});
                    foreach(var r in data.Integrity.Srs.Responses.Where(r=>r.CheckId==c.Id))
                        db.SaveResponse(key,data.Integrity.Srs.Address,r.Request,r.At,r.Raw,null,null,r.Issue);
                }
                if(data.Media!=null)db.SaveMultimedia(data.Media);
                foreach(var shot in data.States??[])db.SaveState(shot);
                if(data.Battery is {} energy)
                {
                    var recording=Guid.NewGuid();
                    db.SaveEnergy(energy with {Recording=recording});
                    var charge=At("charge.jsonl");
                    if(File.Exists(charge))
                        foreach(var line in Lines(charge,token))
                        {
                            using var point=Parse(line);
                            db.AppendCharge(recording,point.RootElement.Deserialize<ChargePoint>(Options)??throw new InvalidDataException());
                        }
                }
                else if(File.Exists(At("charge.jsonl")))throw new InvalidDataException("charge");
                foreach(var batch in PortableRecords.Read(At("records.sqlite")).Chunk(2048))
                {
                    token.ThrowIfCancellationRequested();
                    db.Record(batch);
                }
                if(File.Exists(trace))File.Move(trace,staged.Trace(id));
                db.Finish(data.Header.State);
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(staged.Folder(id),library.Folder(id));
            return id;
        }
        finally {Directory.Delete(staging,true);}
    }

    // Bounded single-volume ZIP without comments or ZIP64. Check before allocating ZipArchive.Entries.
    private static void CheckDirectory(string path)
    {
        using var file=File.OpenRead(path);
        using var reader=new BinaryReader(file);
        if(file.Length<22)throw new InvalidDataException("zip");
        file.Position=file.Length-22;
        if(reader.ReadUInt32()!=0x06054b50 || reader.ReadUInt32()!=0)throw new InvalidDataException("zip");
        int count=reader.ReadUInt16();
        if(count is <3 or >256 || reader.ReadUInt16()!=count)throw new InvalidDataException("count");
        long size=reader.ReadUInt32(),start=reader.ReadUInt32();
        if(size>1024*1024 || start+size!=file.Length-22 || reader.ReadUInt16()!=0)
            throw new InvalidDataException("directory");
        file.Position=start;
        for(int i=0;i<count;i++)
        {
            if(reader.ReadUInt32()!=0x02014b50)throw new InvalidDataException("entry");
            file.Position+=24;
            int name=reader.ReadUInt16(),extra=reader.ReadUInt16(),comment=reader.ReadUInt16();
            file.Position+=12+name+extra+comment;
        }
        if(file.Position!=start+size)throw new InvalidDataException("directory");
    }

    private static void Extract(ZipArchive archive,string folder,CancellationToken token)
    {
        if(archive.Entries.Count is <3 or >256)throw new InvalidDataException("entries");
        HashSet<string> names=new(StringComparer.OrdinalIgnoreCase);
        long size=0;
        foreach(var entry in archive.Entries)
        {
            int flags=entry.ExternalAttributes;
            if(!Files.TryGetValue(entry.FullName,out long limit) || !names.Add(entry.FullName) ||
                (flags & 0x410)!=0 || (flags>>16 & 0xf000) is not (0 or 0x8000) ||
                entry.Length<0 || entry.Length>limit || (size+=entry.Length)>1024*MiB)
                throw new InvalidDataException("entry");
        }
        foreach(string required in new[]{"manifest.json","session.json","records.sqlite"})
            if(!names.Contains(required))throw new InvalidDataException(required);
        using var manifest=new MemoryStream();
        using(var source=archive.GetEntry("manifest.json")!.Open())Copy(source,manifest,Files["manifest.json"],token);
        using var doc=Parse(manifest.ToArray());
        var index=doc.RootElement.Deserialize<Manifest>(Options);
        if(index is not {Format:1,Sha256:not null} || index.Sha256.Count!=names.Count-1)throw new InvalidDataException("manifest");
        Directory.CreateDirectory(Path.Combine(folder,"adb"));
        foreach(var entry in archive.Entries.Where(e=>e.FullName!="manifest.json"))
        {
            if(!index.Sha256.TryGetValue(entry.FullName,out var hash))throw new InvalidDataException("manifest");
            using var output=File.Open(Path.Combine(folder,entry.FullName),FileMode.CreateNew);
            using var source=entry.Open();
            Copy(source,output,entry.Length,token);
            output.Position=0;
            if(output.Length!=entry.Length || Convert.ToHexString(SHA256.HashData(output))!=hash)
                throw new InvalidDataException("hash");
        }
    }

    private static void Copy(Stream source,Stream target,long limit,CancellationToken token)
    {
        var buffer=new byte[65536];
        int read;
        while((read=source.Read(buffer))>0)
        {
            token.ThrowIfCancellationRequested();
            if((limit-=read)<0)throw new InvalidDataException("size");
            target.Write(buffer,0,read);
        }
    }

    private static IEnumerable<byte[]> Lines(string path,CancellationToken token)
    {
        using var file=File.OpenRead(path);
        using var line=new MemoryStream();
        int count=0;
        while(true)
        {
            int b=file.ReadByte();
            if(b is -1 or 10)
            {
                token.ThrowIfCancellationRequested();
                if(++count>2000000)throw new InvalidDataException("count");
                if(line.Length>0)yield return line.ToArray();
                if(b==-1)yield break;
                line.SetLength(0);
            }
            else
            {
                if(line.Length>=5*MiB)throw new InvalidDataException("line");
                line.WriteByte((byte)b);
            }
        }
    }

    private static void CheckLines(string path,CancellationToken token)
    {
        foreach(var bytes in Lines(path,token))
        {
            using var row=Parse(bytes);
            if(row.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("trace");
        }
    }

    private static JsonDocument Parse(byte[] bytes)
    {
        var parsed=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=48,AllowDuplicateProperties=false});
        void Check(JsonElement value)
        {
            switch(value.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach(var property in value.EnumerateObject())
                    {
                        if(property.Name.Length>256)throw new InvalidDataException("key");
                        Check(property.Value);
                    }
                    break;
                case JsonValueKind.Array:
                    if(value.GetArrayLength()>100000)throw new InvalidDataException("array");
                    foreach(var item in value.EnumerateArray())Check(item);
                    break;
                case JsonValueKind.String:
                    if(value.GetString()!.Length>3*MiB)throw new InvalidDataException("text");
                    break;
            }
        }
        try {Check(parsed.RootElement);return parsed;}
        catch {parsed.Dispose();throw;}
    }

    private static void Validate(SessionData data,Catalog catalog)
    {
        static bool Hex(string text,int length)=>text.Length==length && text.All(Uri.IsHexDigit);
        static bool Address(string address)=>address.StartsWith("0x",StringComparison.Ordinal) && Hex(address[2..],4);
        static bool Raw(string value)=>value.Length%2==0 && value.All(Uri.IsHexDigit);
        var h=data.Header;
        if(h.Vin.Length>0 && (data.Level switch {
                Disclosure.Full=>h.Vin.Length!=17 || !h.Vin.All(char.IsAsciiLetterOrDigit),
                Disclosure.Masked=>h.Vin.Length!=17 || !h.Vin[..11].All(char.IsAsciiLetterOrDigit) || h.Vin[11..]!="******",
                _=>true}))throw new InvalidDataException("VIN");
        bool ValidProbe(Field f)
        {
            if(f.Probe is not {} p)return true;
            if(f.Nrc!=0x31 || f.Raw.Length!=0 || p.Request is not {Length:>=10 and <=34} ||
                p.Request.Length%4!=2 || !Raw(p.Request) || !p.Request.StartsWith("22",StringComparison.Ordinal) ||
                p.Response is not {Length:>=6 and <=1024} || !Raw(p.Response))return false;
            var ids=Enumerable.Range(0,p.Request.Length/4).Select(i=>p.Request.Substring(2+4*i,4)).ToArray();
            if(!ids.Contains(f.Did) || ids.Distinct().Count()!=ids.Length ||
                ids.Any(id=>catalog.Hazards.Any(x=>x.Target==Connection.Hex(f.Address) && x.Did==Connection.Hex(id))))return false;
            return p.Response=="7F2231" || (ids[^1]!=f.Did && p.Response.StartsWith("62"+ids[^1],StringComparison.Ordinal)
                && catalog.Find("dids",ids[^1])?["len"] is {} len &&
                p.Response.Length==(data.Level==Disclosure.Anonymous?6:6+2*(int)len));
        }
        if(catalog.Find("vehicles",h.Profile)==null || h.Started.Kind!=DateTimeKind.Utc ||
            data.Passport is {} p && (p.Vin!=h.Vin || p.Profile!=h.Profile || p.Reasons==null) ||
            data.Modules.Any(m=>!Address(m.Address) || m.Name==null || m.Status is not ("unknown" or "responded" or "not-equipped" or "no-response")) ||
            data.Modules.DistinctBy(m=>m.Address).Count()!=data.Modules.Length ||
            data.Fields.Any(f=>!Address(f.Address) || !Hex(f.Did,4) || !Raw(f.Raw) || !ValidProbe(f) || f.Value==null ||
                catalog.Hazards.Any(x=>x.Target==Connection.Hex(f.Address) && x.Did==Connection.Hex(f.Did))) ||
            data.Checks.DistinctBy(c=>c.Id).Count()!=data.Checks.Length)
            throw new InvalidDataException("session");
        foreach(var check in data.Checks)
        {
            if(check.Vin!=h.Vin || check.Profile!=h.Profile || check.Modules.Any(m=>!Address(m.Address)) ||
                check.Codes.Any(f=>!Address(f.Address) || !Hex(f.Code,6) || f.Categories==null) ||
                check.Codes.DistinctBy(f=>f.Key).Count()!=check.Codes.Count ||
                check.Details.Any(d=>!check.Codes.Any(f=>f.Address==d.Address && f.Code==d.Code) ||
                    d.Snapshots.Concat(d.Extended).Any(part=>!Raw(part.Raw))) ||
                check.Clears?.Any(c=>!Address(c.Address) || c.Module==null || c.State is not ("cleared" or "returned" or "refused" or
                    "unknown" or "unread" or "empty" or "changed" or "unreadable") || c.Before==null ||
                    c.Before.Concat(c.After??[]).Any(code=>!Hex(code,6)))==true)
                throw new InvalidDataException("check");
        }
        if(data.States?.Any(s=>s.At.Kind!=DateTimeKind.Utc || !Address(s.Address) || !StateReader.Labels.Contains(s.Label) ||
                s.Values.DistinctBy(v=>v.Did).Count()!=s.Values.Length ||
                s.Values.Any(v=>!Hex(v.Did,4) || v.Raw.Length>StateReader.Passes || v.Raw.Any(raw=>!Raw(raw)) ||
                    catalog.Hazards.Any(x=>x.Target==Connection.Hex(s.Address) && x.Did==Connection.Hex(v.Did))))==true)
            throw new InvalidDataException("states");
        if(data.Media is {} media && (media.Report.Fields.Length>1024 || media.Report.Events.Length>10000 ||
            media.Values.Length>128 || media.Values.Any(v=>v.Key==null || v.Source==null || v.Unit==null ||
                v.Diagnostics?.Any(d=>d.Source==null || d.Text==null || d.Detail==null)==true)))
            throw new InvalidDataException("media");
        if(data.Integrity.Srs.Address!=catalog.Get("modules","SRS")["address"]!.ToString() ||
            data.Integrity.Srs.Responses.Any(r=>!data.Checks.Any(c=>c.Id==r.CheckId) || !r.Request.StartsWith("19",StringComparison.Ordinal) || !Raw(r.Request)) ||
            data.Battery is {} energy && (energy.Assessment.Ratings.Count(r=>r.Key=="supply")!=1 ||
                energy.Snapshot.Fields.Any(k=>k.Key!=k.Value.Id || k.Value.Array is {Length:0 or >1024} || !Raw(k.Value.Raw))))
            throw new InvalidDataException("measurements");
    }
}
