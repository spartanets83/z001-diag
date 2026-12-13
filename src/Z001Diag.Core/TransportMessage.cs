using System.Text.Json;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public static class TransportMessage
{
    private static readonly Dictionary<string,string[]> Messages = Load();

    private static Dictionary<string,string[]> Load()
    {
        using var stream = typeof(TransportMessage).Assembly.GetManifestResourceStream("Z001Diag.Core.Transport.json");
        return JsonSerializer.Deserialize<Dictionary<string,string[]>>(stream!)!;
    }

    public static FrameFault? Cause(Exception? error)
    {
        for (; error != null; error = error.InnerException)
            if (error.Data[typeof(FrameFault)] is FrameFault fault) return fault;
        return null;
    }

    public static string? Text(string key, bool russian) => Messages.GetValueOrDefault(key)?[russian ? 0 : 1];
}
