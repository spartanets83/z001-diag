using System.Net.NetworkInformation;

namespace Z001Diag.Tests;

internal static class TestPorts
{
    // VSTest itself can hold a local ephemeral TCP port inside the simulator range.
    private static readonly Dictionary<int,int> Assigned = new();

    internal static int Get(int preferred)
    {
        lock (Assigned)
        {
            if (Assigned.TryGetValue(preferred, out var port)) return port;
            var ip = IPGlobalProperties.GetIPGlobalProperties();
            var busy = ip.GetActiveTcpConnections().Select(c => c.LocalEndPoint.Port)
                .Concat(ip.GetActiveTcpListeners().Select(e => e.Port))
                .Concat(ip.GetActiveUdpListeners().Select(e => e.Port))
                .Concat(Assigned.Values).ToHashSet();
            port = busy.Contains(preferred) ? Enumerable.Range(39100,50).First(p => !busy.Contains(p)) : preferred;
            Assigned.Add(preferred,port);
            return port;
        }
    }
}
