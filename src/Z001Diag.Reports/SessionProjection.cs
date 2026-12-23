using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Storage;

namespace Z001Diag.Reports;

public record MediaEntry(string Key,string Source,DateTime At,string? Value,string? Reason);
public record MediaReport(DateTime At,MediaEntry[] Fields,MediaEntry[] Events,bool Partial);
public record MediaFragment(string Source,string Detail,string Text,bool Cut);
public record MediaValue(string Key,int Area,string Unit,decimal? Value,DateTime At,string Source,string? Reason,
    decimal[]? Elements,MediaFragment[]? Diagnostics,bool Cached);
public record MediaData(MediaReport Report,MediaValue[] Values);

public record SessionData(Disclosure Level,Summary Header,Passport? Passport,Module[] Modules,Field[] Fields,
    FaultCheck[] Checks,EnergyRecord? Battery,MediaData? Media,Integrity Integrity,Wear[] History)
{
    /// <summary>rc.11: the battery module in several states of the car; absent in archives without such readings.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StateShot[]? States {get;init;}
}

public sealed partial class SessionProjection
{
    private readonly Identifiers ids;
    private readonly Disclosure mode;
    private readonly DateTime origin;
    private readonly TraceFile? trace;
    public SessionData Data {get;}
    private bool Anonymous=>mode==Disclosure.Anonymous;
    private DateTime Time(DateTime time)=>Anonymous?
        new DateTime(Math.Clamp(DateTime.UnixEpoch.Ticks+time.Ticks-origin.Ticks,0,DateTime.MaxValue.Ticks),DateTimeKind.Utc):time;

    public SessionProjection(Session session,Catalog catalog,bool russian,Disclosure level=Disclosure.Masked,
        MediaLogs logs=MediaLogs.Exclude,TraceFile? source=null,IEnumerable<Wear>? history=null)
    {
        if(!Enum.IsDefined(level) || !Enum.IsDefined(logs))throw new ArgumentOutOfRangeException();
        if(logs==MediaLogs.Cancel)throw new OperationCanceledException();
        mode=level;
        ids=new(catalog,mode);
        trace=source;
        var header=session.Header();
        origin=header.Started;
        var passport=session.Passport<Passport>();
        var fields=session.Readings<Field>();
        var checks=session.Checks<FaultCheck>().Select(c=>c.DropMirroredPermanent()).ToList();
        ids.Learn(header.Vin,true);
        if(passport!=null)ids.Learn(passport.Vin,true);
        foreach(var check in checks)ids.Learn(check.Vin,true);
        foreach(var f in fields.Where(f=>ids.Personal(f.Did) && !f.Missing && f.Nrc==null && f.Nack==null))
            ids.Learn(f.Did,Convert.FromHexString(f.Raw));
        foreach(var check in checks)
        {
            check.Details.AddRange(session.Details<FaultDetails>(check.Id));
            foreach(var part in check.Details.SelectMany(d=>d.Snapshots.Concat(d.Extended)))
                if(part.Did!=null && ids.Personal(part.Did))ids.Learn(part.Did,Convert.FromHexString(part.Raw));
        }
        LearnTrace(ids,trace,mode);

        var energy=session.LatestEnergy<EnergyRecord>();
        if(energy!=null)
            foreach(var pack in energy.Snapshot.Fields.Values.Where(p=>ids.Personal(p.Did)))
                ids.Learn(pack.Did,Convert.FromHexString(pack.Raw));
        var integrity=Integrity.Read(session,catalog,russian);
        var srs=integrity.Srs;
        DistanceSource Distance(DistanceSource d)=>d with {ReadAt=Time(d.ReadAt),EventAt=d.EventAt is {} at?Time(at):null};
        integrity=integrity with {
            Sources=integrity.Sources.Select(Distance).ToList(),
            Gaps=integrity.Gaps.Select(g=>g with {Left=Distance(g.Left),Right=Distance(g.Right)}).ToList(),
            Srs=srs with {
                Fields=srs.Fields.Select(f=>f with {Field=Project(f.Field)}).ToList(),
                Responses=srs.Responses.Select(r=>r with {At=Time(r.At),Raw=Bytes(r.Raw)}).ToList()
            }};
        Data=new(mode,header with {Id=mode==Disclosure.Full?header.Id:Guid.Empty,Vin=ids.Vin(header.Vin),Started=Time(origin)},
            passport==null?null:passport with {Vin=ids.Vin(passport.Vin),Date=Time(passport.Date),
                Software=passport.Software==null?null:ids.Clean(passport.Software)},
            session.Modules<Module>().ToArray(),fields.Select(Project).ToArray(),
            checks.Select(Project).ToArray(),Project(energy),
            Project(session.LatestMultimedia<MediaData>(),logs),integrity,
            (history??(energy==null?[]:[energy.ToWear()])).Select(w=>w with {At=Time(w.At),
                Odometer=w.Odometer==null?null:ids.Clean(w.Odometer)}).ToArray())
            {States=session.States<StateShot>() is {Count:>0} shots?shots.Select(Project).ToArray():null};
    }

    // The anonymous level keeps which identifiers answered, not what they answered.
    private StateShot Project(StateShot shot)=>shot with {At=Time(shot.At),
        Values=shot.Values.Select(v=>v with {Raw=v.Raw.Select(raw=>ids.Raw(raw,v.Did)).ToArray()}).ToArray()};

    private Field Project(Field field)=>ids.Project(field) with {At=Time(field.At)};
    private byte[] Bytes(byte[] raw)
    {
        if(Anonymous)return [];
        var result=raw.ToArray();
        ids.Scrub(result);
        return result;
    }

    private FaultCheck Project(FaultCheck check)
    {
        DtcPart Part(DtcPart p)=>mode==Disclosure.Full?p:p with {Raw=ids.Raw(p.Raw,p.Did),Value=p.Value==null?null:
            p.Did!=null && ids.Personal(p.Did)?null:Anonymous && p.Name==null?null:ids.Clean(p.Value)};
        var details=check.Details.AsEnumerable().Reverse().DistinctBy(d=>(d.Address,d.Code));
        return check with {Vin=ids.Vin(check.Vin),At=Time(check.At),
            Clears=check.Clears?.Select(c=>c with {At=Time(c.At)}).ToList(),Details=details.Select(d=>d with {
            SnapshotReadAt=null,Snapshots=d.Snapshots.Select(Part).ToList(),Extended=d.Extended.Select(Part).ToList()}).ToList()};
    }

    private EnergyRecord? Project(EnergyRecord? record)
    {
        if(record==null || mode==Disclosure.Full)return record;
        var shot=record.Snapshot;
        PackValue Pack(PackValue p)=>p with {Raw=ids.Raw(p.Raw,p.Did),At=Time(p.At),
            Text=p.Text==null || ids.Personal(p.Did)?null:ids.Clean(p.Text)};
        return record with {Recording=Guid.Empty,Snapshot=new(Time(shot.At),shot.Fields.ToDictionary(p=>p.Key,p=>Pack(p.Value))),
            Charge=record.Charge is {} c?c with {Pauses=c.Pauses.Select(p=>p with {At=Time(p.At)}).ToArray()}:null};
    }

    private MediaData? Project(MediaData? media,MediaLogs logs)
    {
        if(media==null)return null;
        string Clean(string input)=>PersonalText.Mask(ids.Clean(input));
        MediaEntry Entry(MediaEntry e)=>e with {At=Time(e.At),Source=Clean(e.Source),Value=e.Value==null?null:Clean(e.Value)};
        bool include=!Anonymous && logs==MediaLogs.Confirmed;
        var report=media.Report;
        return new(new(Time(report.At),Anonymous?[]:report.Fields.Select(Entry).ToArray(),
            include?report.Events.Select(Entry).ToArray():[],report.Partial),
            media.Values.Select(v=>v with {At=Time(v.At),Source=Clean(v.Source),
                Diagnostics=include?v.Diagnostics?.Select(d=>d with {Text=Clean(d.Text),Source=Clean(d.Source)}).ToArray():null}).ToArray());
    }

    public Sample Project(Sample sample)=>mode==Disclosure.Full?sample:sample with {At=Time(sample.At),
        Raw=ids.Raw(sample.Raw),Value=sample.Parameter=="@" && Anonymous?"":ids.Clean(sample.Value)};

    private static JsonObject Copy(JsonObject source,string keys)
    {
        var copy=new JsonObject();
        foreach(var key in keys.Split(' '))
            if(source.TryGetPropertyValue(key,out var node))copy[key]=node?.DeepClone();
        return copy;
    }

    private static void LearnTrace(Identifiers ids,TraceFile? trace,Disclosure mode)
    {
        if(trace!=null && mode!=Disclosure.Full)
            foreach(var row in trace.Records.Where(r=>(string?)r["kind"]=="frame" && (string?)r["dir"]=="rx"))
            {
                var frame=DoipFrame.Decode(Convert.FromHexString((string)row["wire"]!));
                if(frame.Type==4 && frame.Payload.Length>=17)ids.Learn(Encoding.ASCII.GetString(frame.Payload[..17]),true);
                if(frame.Type==0x8001 && frame.Payload.Length>7 && frame.Uds[0]==0x62)
                    ids.Learn(Convert.ToHexString(frame.Uds[1..3]),frame.Uds[3..]);
            }

    }

    public static void WriteTrace(TraceFile source,Catalog data,TextWriter output,Disclosure level=Disclosure.Masked)
    {
        if(!Enum.IsDefined(level))throw new ArgumentOutOfRangeException(nameof(level));
        var ids=new Identifiers(data,level);
        LearnTrace(ids,source,level);
        WriteTrace(output,source,level,ids,source.Header["t"]!.GetValue<DateTime>());
    }

    public void WriteTrace(TextWriter output)=>WriteTrace(output,trace,mode,ids,origin);

    private static void WriteTrace(TextWriter output,TraceFile? trace,Disclosure mode,Identifiers ids,DateTime origin)
    {
        bool anonymous=mode==Disclosure.Anonymous;
        DateTime Time(DateTime value)=>anonymous?DateTime.UnixEpoch+(value-origin):value;
        if(trace==null)throw new InvalidOperationException();
        if(mode==Disclosure.Full)
        {
            output.WriteLine(trace.Header.ToJsonString());
            foreach(var row in trace.Records)output.WriteLine(row.ToJsonString());
            return;
        }
        var header=Copy(trace.Header,"v kind version data_version profile demo adapter gateway tester t");
        header["disclosure"]=mode.ToString();
        header["t"]=Time(header["t"]!.GetValue<DateTime>());
        if(anonymous){header["adapter"]="127.0.0.1";header["gateway"]="127.0.0.2";}
        output.WriteLine(header.ToJsonString());
        foreach(var original in trace.Records)
        {
            var row=Copy(original,"v kind t mono_us op dir ch doip peer port sa ta uds ack wire state target dids nrc");
            row["t"]=Time(row["t"]!.GetValue<DateTime>());
            switch((string?)row["kind"])
            {
                case "adb":continue;
                case "rejected":row["note"]="rejected";break;
                case "begin":row["state"]=JsonSerializer.SerializeToNode(row["state"]!.Deserialize<OperationContext>());break;
                case "unsupported":case "ambiguous":case "end":break;
                case "frame":
                    if((string?)original["note"]=="late response")row["note"]="late response";
                    if(anonymous)row["peer"]="127.0.0.2";
                    var bytes=Convert.FromHexString((string)row["wire"]!);
                    var frame=DoipFrame.Decode(bytes);
                    var payload=bytes.AsSpan(DoipFrame.HeaderSize);
                    if(frame.Type==4 && payload.Length<31)throw new InvalidDataException();
                    if(frame.Type==4)
                    {
                        payload[(anonymous?0:11)..17].Fill(0x2a);
                        payload.Slice(19,12).Clear();
                    }
                    else if(frame.Type==0x8001 && payload.Length>4)
                    {
                        var uds=payload[4..];
                        if((string?)row["dir"]=="rx")
                        {
                            int start=uds[0]==0x62?3:uds[0]==0x59?2:1;
                            if(uds.Length>=start)
                            {
                                if(anonymous)uds[start..].Clear();
                                else if(uds[0]==0x62 && ids.Personal(Convert.ToHexString(uds[1..3])))
                                    Convert.FromHexString(ids.Raw(Convert.ToHexString(uds[3..]),Convert.ToHexString(uds[1..3]))).CopyTo(uds[3..]);
                                else ids.Scrub(uds[start..]);
                            }
                        }
                        row["uds"]=Convert.ToHexString(uds);
                    }
                    else if(frame.Type is 0x8002 or 0x8003 && payload.Length>5)
                    {
                        if(anonymous)payload[5..].Clear();
                        else ids.Scrub(payload[5..]);
                    }
                    else if(frame.Type is 2 or 3)payload.Clear();
                    row["wire"]=Convert.ToHexString(bytes);
                    break;
                default:throw new InvalidDataException();
            }
            output.WriteLine(row.ToJsonString());
        }
    }
}
