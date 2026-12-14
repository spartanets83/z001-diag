using System.Text.Json.Nodes;
using Z001Diag.Core;

namespace Z001Diag.Simulator;

public sealed class Timeline
{
    private readonly JsonObject[] frames;
    private readonly TimeProvider time;
    private readonly long start;
    private readonly Dictionary<(ushort,string),string> defaults = [];
    public Timeline(Catalog catalog,string name,TimeProvider? clock=null)
    {
        time=clock??TimeProvider.System;
        start=time.GetTimestamp();
        frames = catalog.Get("timelines",name)["frames"]!.AsArray().Select(n=>n!.AsObject())
            .OrderBy(x=>(int)x["second"]!).ToArray();
        if ((int)frames[0]["second"]! != 0) throw new InvalidDataException(name);
        foreach (var parameter in Parameter.List(catalog,true))
            if (parameter.Row["examples"]!.AsArray().FirstOrDefault()?["raw"] is {} example)
                defaults.TryAdd((parameter.Target,parameter.Did.ToString("X4")),example.ToString());
    }

    public string? Get(ushort address,string did)
    {
        double seconds=time.GetElapsedTime(start).TotalSeconds;
        string key=$"{address:X4}-{did}";
        return frames.LastOrDefault(x=>(int)x["second"]!<=seconds && x["values"]![key]!=null)?["values"]?[key]?.ToString()
            ?? defaults.GetValueOrDefault((address,did));
    }
}
