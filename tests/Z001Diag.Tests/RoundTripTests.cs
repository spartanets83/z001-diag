using System.Text.Json;
using Z001Diag.Core;
using Z001Diag.Reports;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

internal static class RoundTripTests
{
    internal static async Task Verify(Library library,Guid id,Catalog catalog,CancellationToken token)
    {
        using var source=library.Open(id);
        source.Record([new Sample(DateTime.UtcNow,10,"hv_soc","30.631","%","77A7","Value")]);
        var trace=new TraceFile(library.Trace(id));
        var view=new SessionProjection(source,catalog,true,Disclosure.Full,MediaLogs.Confirmed,trace);
        using var zip=new MemoryStream();
        view.Export(zip,"zip",source,catalog);
        zip.Position=0;
        var imported=SessionImport.Read(zip,library,catalog,token);
        using var copy=library.Open(imported);
        Assert.True(copy.Header().Imported);
        Assert.Equal(source.Samples(),copy.Samples());
        Assert.NotNull(view.Data.Media);
        var saved=new TraceFile(library.Trace(imported));
        var loaded=new SessionProjection(copy,catalog,true,Disclosure.Full,MediaLogs.Confirmed,saved).Data;
        static void Same<T>(T expected,T actual)=>Assert.Equal(JsonSerializer.Serialize(expected),JsonSerializer.Serialize(actual));
        Same(view.Data.Passport,loaded.Passport);
        Same(view.Data.Modules,loaded.Modules);
        Same(view.Data.Checks,loaded.Checks);
        Same(view.Data.Fields,loaded.Fields);
        Same(view.Data.Battery!.Snapshot,loaded.Battery!.Snapshot);
        Same(view.Data.Battery.Assessment,loaded.Battery.Assessment);
        Same(view.Data.Media,loaded.Media);
        Same(view.Data.Integrity,loaded.Integrity);
        var replay=await InspectionReplay.Run(saved,catalog,token:token);
        var p=loaded.Passport!;
        Same(p,replay.Passport with {Date=p.Date});
        Same(loaded.Modules,replay.Modules.OrderBy(m=>m.Address).ToArray());
        Assert.Equal(loaded.Fields.Select(f=>f with {At=default}),replay.Fields.Select(f=>f with {At=default}));
        var check=Assert.Single(loaded.Checks);
        // rc.9: a full check holds the snapshots of every real code; their order after an import does not matter.
        static List<FaultDetails> Sorted(FaultCheck c)=>c.Details.OrderBy(d=>d.Address,StringComparer.Ordinal).ThenBy(d=>d.Code,StringComparer.Ordinal).ToList();
        Same(check with {Details=Sorted(check)},replay.Check with {Id=check.Id,At=check.At,Details=Sorted(replay.Check)});
        Same(loaded.Battery.Assessment,replay.Assessment);
        Assert.Equal(loaded.Battery.Snapshot.Fields.Count,replay.Battery.Fields.Count);
        foreach(var (key,value) in loaded.Battery.Snapshot.Fields)
            Same(value,replay.Battery.Fields[key] with {At=value.At});
        if(Environment.GetEnvironmentVariable("Z001_REPORTS") is string folder)
            File.WriteAllText(Path.Combine(folder,"..","E-24.json"),JsonSerializer.Serialize(new {
                Modules=loaded.Modules.Length,Fields=loaded.Fields.Length,Codes=check.Codes.Count,
                Details=check.Details.Count,Battery=replay.Battery.Fields.Count,Multimedia=loaded.Media?.Values.Length,
                Frames=saved.Records.Count(r=>(string?)r["kind"]=="frame"),ZipBytes=zip.Length,Replay=true}));
    }
}
