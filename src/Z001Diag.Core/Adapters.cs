using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public enum Link { Cable, Waiting, Manual, Ready, Other }
public sealed record Card(string Id, string Name, bool Wired, bool Up, SelectedAdapter? Adapter)
{
    public Link State(TimeSpan waiting) => !Up ? Link.Cable : Adapter == null
        ? waiting.TotalSeconds >= 60 ? Link.Manual : Link.Waiting
        : Adapter.Address.GetAddressBytes() is [169, 254, _, _] ? Link.Ready : Link.Other;
}

public interface ICards { IEnumerable<Card> Enumerate(); }
public abstract class SystemCards : ICards
{
    protected abstract bool Virtual(NetworkInterface card);
    public IEnumerable<Card> Enumerate()
    {
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
        {
            bool wired = card.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT;
            var addresses = card.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            foreach (var ip in addresses.DefaultIfEmpty())
                yield return new(card.Id, card.Name, wired && !Virtual(card), card.OperationalStatus == OperationalStatus.Up,
                    ip == null ? null : new(ip.Address, ip.IPv4Mask));
        }
    }
    public static Card[] Visible(ICards source, bool all) => source.Enumerate().Where(c => all || c.Wired)
        .OrderByDescending(c => c.Wired).ThenByDescending(c => c.Up).ThenBy(c => c.Name).ToArray();
}
public sealed class WindowsCards : SystemCards
{
    protected override bool Virtual(NetworkInterface card) =>
        new[] { "virtual", "hyper-v", "vpn", "tap-", "vmware", "wintun" }
            .Any(s => (card.Description + card.Name).Contains(s, StringComparison.OrdinalIgnoreCase));
}
public sealed class LinuxCards : SystemCards
{
    protected override bool Virtual(NetworkInterface card) => Directory.Exists("/sys/devices/virtual/net/" + card.Name);
}

public sealed record Safety(decimal Warn, decimal Stop, int Idle)
{
    public static Safety From(Catalog data, int? idle, Action warn)
    {
        var row = data.Get("thresholds", "safe6")["definition"]!;
        decimal stop = (decimal?)row["stop_long_ops_below_v"] ?? 11.8m;
        decimal warning = (decimal?)row["warn_below_v"] ?? 12m;
        int supplied = (int?)row["idle_seconds"] ?? 60;
        int seconds = idle ?? supplied;
        if (stop < 11.8m || warning < 12m || supplied is < 15 or > 600 || seconds is < 15 or > 600) warn();
        return new(Math.Max(12m, Math.Max(stop, warning)), Math.Max(11.8m, stop), seconds is >= 15 and <= 600 ? seconds : 60);
    }
}
