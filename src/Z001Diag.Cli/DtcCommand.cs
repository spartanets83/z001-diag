using System.Net;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Storage;

namespace Z001Diag.Cli;

public static partial class Commands
{
    private static async Task<bool> AskPark(CancellationToken token)
    {
        Console.Error.WriteLine("SpeedLost. Confirm stationary in Park to continue [P]");
        return !Console.IsInputRedirected && await Console.In.ReadLineAsync(token)=="P";
    }

    private static async Task<object> DtcCommand(Dictionary<string,string> options,Catalog data,CancellationToken token)
    {
        string? Opt(string key)=>options.GetValueOrDefault(key);
        if (options.Keys.Except(["--compare","--second","--sessions","--data","--all","--ecu","--details",
            "--ip","--adapter","--tester","--profile","--port","--trace"]).Any()) throw new ArgumentException("dtc");
        var library=new Library(Opt("--sessions")??Locations.Resolve().Sessions);
        if (Opt("--compare") is string first)
        {
            if (options.Keys.Except(["--compare","--second","--sessions","--data"]).Any()) throw new ArgumentException("--compare");
            FaultCheck Load(string input)
            {
                var folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
                var lib=Guid.TryParse(input,out var id)?library:new Library(Path.GetDirectoryName(folder)!);
                if (id==Guid.Empty) id=Guid.Parse(Path.GetFileName(folder));
                using var db=lib.Open(id);
                return CheckStorage.Load(db).FirstOrDefault()??throw new InvalidDataException("No checks");
            }
            return FaultCheck.Compare(Load(first),Load(options["--second"]));
        }
        bool all=options.ContainsKey("--all");
        if (all==(Opt("--ecu")!=null) || all && Opt("--details")!=null) throw new ArgumentException("--all | --ecu X [--details CODE]");
        string? code=Opt("--details") is string input ? DtcBook.Hex(input) : null;
        string profile=Opt("--profile")??"zeekr001-2024";
        var settings=data.Get("vehicles",profile)["doip"]!;
        var adapter=SelectedAdapter.Find(IPAddress.Parse(Opt("--adapter")??"127.0.0.1"));
        IPAddress? ip=Opt("--ip") is string target?IPAddress.Parse(target):null;
        ushort tester=Connection.Hex(Opt("--tester")??(string)settings["tester_address"]!["value"]!);
        int port=Opt("--port") is {} p?int.Parse(p):(int)settings["port"]!;
        string? ecu=Opt("--ecu");
        if (ecu!=null)
        {
            string address=$"0x{Connection.Hex((string?)data.Find("modules",ecu)?["address"]??ecu):X4}";
            ecu=(string?)data.Rows("modules").FirstOrDefault(m=>(string?)m["address"]==address)?["id"]
                ??throw new ArgumentException("--ecu");
            if ((bool?)data.Get("modules",ecu)["dtc"]!=true) throw new ArgumentException("--ecu");
        }
        bool demo=IPAddress.IsLoopback(adapter.Address);
        using var db=library.Create(profile,demo);
        var path=Opt("--trace")??library.Trace(db.Id);
        using var trace=new TraceWriter(path,adapter.Address,ip??(IPAddress.IsLoopback(adapter.Address)?adapter.Address:
            IPAddress.Parse((string)settings["gateway_ips"]![0]!["ip"]!)),tester,profile,demo);
        await using var connection=new Connection(data,profile,adapter,ip,trace,trace.Reject,Safety.From(data,null,()=>{}),port,tester);
        FaultCheck? check=null;
        try
        {
            connection.RequestParkConfirmation=AskPark;
            await connection.Connect(token);
            db.Identify(connection.Vin,profile);
            List<Module> modules;
            if (all)
            {
                var search=new Inspection(data,connection,connection.Vin,connection.Gateway,Opt("--profile"))
                    { SaveModule=m=>db.Module(m.Address,m) };
                var passport=await search.Run(false,token);
                db.Passport(passport);
                profile=passport.Profile;
                db.Identify(connection.Vin,profile);
                modules=search.Modules;
            }
            else
            {
                var module=new Module(ecu!,(string)data.Get("modules",ecu!)["address"]!,"responded",true,false);
                modules=[module];
                db.Module(module.Address,module);
            }
            check=new(db.BeginCheck(connection.Vin,profile),connection.Vin,profile,DateTime.UtcNow);
            var reader=new FaultReader(data,connection,demo);
            CheckStorage.Attach(db,reader,check.Id,()=>check);
            List<FaultResponse> responses=[];
            reader.Response+=responses.Add;
            await reader.Scan(check,modules,token);
            if (code!=null)
            {
                var detail=await reader.Details(modules[0].Address,code,token);
                check.Details.Add(detail);
                db.SaveDetails(check.Id,detail.Address,code,detail);
            }
            var book=new DtcBook(data);
            bool ru=System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="ru";
            return new { session=db.Id,trace=path,state=check.State,ecu=all?null:modules[0].Address,
                statusMask=all?null:check.Modules[0].Available,modules=check.Modules, codes=check.Codes.Select(c=>
                new {code=c.Code,c.Sae,c.Address,c.Module,status=c.Status,c.Available,c.Bits,c.Categories,c.Permanent,
                    c.PermanentStatus,c.PermanentMask,description=book.Describe(c.Code,ru,c.Module,profile)}), details=check.Details,
                responses=responses.Select(r=>new {r.Address,r.Request,r.At,raw=Convert.ToHexString(r.Raw),r.Nrc,r.Nack,r.Issue}) };
        }
        catch { if (check!=null) check.State="partial"; throw; }
        finally
        {
            if (check!=null) db.SaveCheck(check.Id,check,check.State);
            db.Finish(check?.State??"partial");
        }
    }
}
