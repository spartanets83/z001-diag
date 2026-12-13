using Decoder = Z001Diag.Core.Decoder;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Storage;

namespace Z001Diag.Cli;

public static class Commands
{
    private static readonly string[] Names = ["info", "discover", "identify", "dtc", "read", "audit", "replay", "export", "sim"];
    public static async Task<int> Run(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        try
        {
            if (args.Length == 0 || !Names.Contains(args[0])) throw new ArgumentException(string.Join(" | ", Names));
            string command = args[0];
            if (command == "sim") return await Simulator(args[1..], token);
            var (options, json) = Options(args[1..]);
            string? Opt(string key) => options.GetValueOrDefault(key);
            string Need(string key) => Opt(key) ?? throw new ArgumentException($"Missing {key}");
            ushort Hex(string s) => Convert.ToUInt16(s, 16);
            var catalog = new Catalog(Opt("--data"), error.WriteLine);
            object result;
            if (command == "info") result = new { program = "Z001 Diag", version = "0.1.0-rc.1", signals = catalog.Rows("signals").Count() };
            else if (command is "audit" or "replay" or "export")
            {
                var trace = new TraceFile(Opt("--file") ?? Need("--trace"));
                if (command == "export")
                {
                    using var file = new FileStream(Need("--output"), FileMode.CreateNew);
                    PcapExport.Write(trace, file); result = new { file = file.Name };
                }
                else if (command == "audit")
                {
                    var issues = trace.Audit(catalog.Hazards);
                    Print(output, new { violations = issues.Count, issues }, json);
                    return issues.Count == 0 ? 0 : 1;
                }
                else
                {
                    var replay = new ReplayChannel(trace);
                    List<object> operations = [];
                    foreach (var row in trace.Records.Where(r => (string?)r["dir"] == "tx" && (string?)r["doip"] == "0x8001"))
                    {
                        var frame = DoipFrame.Decode(Convert.FromHexString((string)row["wire"]!));
                        var request = ReadRequest.FromTrace(frame.Uds);
                        var replies = await replay.ReadAsync(frame.Target, request, token);
                        operations.Add(new { target = $"0x{frame.Target:X4}", replies = replies.Select(r => Convert.ToHexString(r.Bytes)) });
                    }
                    result = operations;
                }
            }
            else
            {
                string profile = Opt("--profile") ?? "zeekr001-2024";
                var settings = catalog.Get("vehicles", profile)["doip"]!;
                var adapter = SelectedAdapter.Find(IPAddress.Parse(Opt("--adapter") ?? "127.0.0.1"));
                IPAddress local = adapter.Address;
                var gateways = IPAddress.IsLoopback(local) ? new List<IPAddress>() :
                    settings["gateway_ips"]!.AsArray().Select(n => IPAddress.Parse((string)n!["ip"]!)).ToList();
                IPAddress explicitIp = IPAddress.Parse(Opt("--ip") ?? (gateways.Count > 0 ? gateways[0].ToString() : local.ToString()));
                gateways.Add(explicitIp);
                ushort tester = Hex(Opt("--tester") ?? (string)settings["tester_address"]!["value"]!);
                int port = Opt("--port") is string p ? int.Parse(p) : (int)settings["port"]!;
                string path = Opt("--trace") ?? Path.Combine("sessions", Guid.NewGuid().ToString("N"), "trace.jsonl");
                using var trace = new TraceWriter(path, local, gateways[0], tester, profile);
                var guard = new ReadOnlyGuard(catalog.Hazards, trace.Reject);
                var discovery = new Discovery(adapter, guard, tester, port);
                var announcement = await discovery.IdentifyUdpAsync(explicitIp, (tx, f, e) => trace.Frame(tx, f, e, true), token);
                if (announcement != null) gateways.Insert(0, announcement.Address);
                Task<DiagnosticChannel> Open() => DiagnosticChannel.OpenAsync(discovery, gateways, tester, guard, trace, new(true), token);
                var channel = await Open();
                try
                {
                    ushort vinDid = Hex((string)catalog.Rows("dids").Single(r => (string?)r["name_en"] == "VIN")["did"]!);
                    if (command == "discover")
                    {
                        var replies = await channel.ReadAsync(channel.Gateway, ReadRequest.Identifiers(vinDid), token);
                        var bytes = replies.FirstOrDefault()?.Bytes;
                        result = new
                        {
                            ip = channel.Address.ToString(),
                            gateway = $"0x{channel.Gateway:X4}",
                            vin = bytes is { Length: 20 } ? Encoding.ASCII.GetString(bytes, 3, 17) : announcement?.Vin,
                            eid = announcement?.Eid,
                            gid = announcement?.Gid,
                            trace = path
                        };
                    }
                    else if (command == "identify")
                    {
                        var functional = await channel.ReadAsync(ReadOnlyGuard.Functional, ReadRequest.TesterPresent(), token);
                        var found = functional.Select(r => r.Source).ToHashSet();
                        var rows = new List<object>();
                        var known = new HashSet<ushort>();
                        foreach (var mod in catalog.Rows("modules"))
                        {
                            string name = (string)mod["id"]!;
                            if (!mod["years"]!.AsArray().Any(y => (int)y! == (int)catalog.Get("vehicles", profile)["years"]![0]!)) { rows.Add(new { name, status = "not-equipped" }); continue; }
                            if (mod["address"] == null) { rows.Add(new { name, status = "unknown-address" }); continue; }
                            ushort ecu = Hex((string)mod["address"]!);
                            known.Add(ecu);
                            var replies = await channel.ReadAsync(ecu, ReadRequest.TesterPresent(), token);
                            bool physical = replies.Any(r => r.Bytes is [0x7e, 0]);
                            Dictionary<string, string> identity = [];
                            if (physical)
                            {
                                foreach (var field in catalog.Get("vehicles", profile)["identification_dids"]!.AsArray())
                                {
                                    var identityReplies = await channel.ReadAsync(ecu, ReadRequest.Identifiers(Hex((string)field!)), RequestPriority.ModuleScan, token);
                                    if (identityReplies.FirstOrDefault()?.Bytes is [0x62, _, _, ..] raw)
                                        identity[(string)field!] = Encoding.ASCII.GetString(raw, 3, raw.Length - 3);
                                }
                            }
                            rows.Add(new { name, ecu = $"0x{ecu:X4}", identity, status = physical || found.Contains(ecu) ? "responded" : "no-response", physical, functional = found.Contains(ecu) });
                        }
                        foreach (var ecu in found.Except(known)) rows.Add(new { ecu = $"0x{ecu:X4}", status = "unknown" });
                        var id = await channel.ReadAsync(channel.Gateway, ReadRequest.Identifiers(vinDid), token);
                        result = new { modules = rows, vin = id.FirstOrDefault()?.Bytes is { Length: 20 } vin ? Encoding.ASCII.GetString(vin, 3, 17) : null, trace = path };
                    }
                    else
                    {
                        string ecuText = Need("--ecu");
                        ushort ecu = catalog.Rows("modules").FirstOrDefault(m => (string?)m["id"] == ecuText) is JsonObject m
                            ? Hex((string)m["address"]!) : Hex(ecuText);
                        ushort did = command == "read" ? Hex(Need("--did")) : (ushort)0;
                        var replies = await channel.ReadAsync(ecu, command == "read" ? ReadRequest.Identifiers(did) : ReadRequest.DtcList(), token);
                        var reply = replies.FirstOrDefault();
                        var bytes = reply?.Bytes;
                        if (reply?.Nack is byte nack) throw new IOException($"DoIP NACK 0x{nack:X2} {catalog.Rows("nacks").FirstOrDefault(n => (string?)n["id"] == nack.ToString("X2"))?[System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? "ru" : "en"]}");
                        if (command == "dtc")
                        {
                            if (bytes is not [0x59, 2, _, ..] || (bytes.Length - 3) % 4 != 0)
                                throw new IOException(bytes is [0x7f, _, var n] ? Decoder.DescribeNrc(n) : "No valid DTC list.");
                            result = new
                            {
                                ecu = $"0x{ecu:X4}",
                                statusMask = bytes[2],
                                codes = Enumerable.Range(0, (bytes.Length - 3) / 4)
                                .Select(i => new { code = Convert.ToHexString(bytes, 3 + i * 4, 3), status = bytes[6 + i * 4] }),
                                trace = path
                            };
                        }
                        else
                        {
                            var signals = catalog.Rows("signals").Where(s => Hex((string)s["did"]!) == did &&
                                s["modules"]!.AsArray().Any(n => Hex((string)n!) == ecu)).ToList();
                            if (signals.Count == 0) signals.Add(new JsonObject());
                            result = signals.Select(s => new
                            {
                                id = (string?)s["id"],
                                reading = Decoder.Decode(s.Count == 0 ? null : s,
                                bytes is [0x62, _, _, ..] ? bytes[3..] : null, bytes is [0x7f, _, var n] ? n : null),
                                trace = path
                            }).ToArray();
                        }
                    }
                }
                finally { await channel.DisposeAsync(); }
            }
            Print(output, result, json);
            return 0;
        }
        catch (Exception e) { error.WriteLine(e.Message); return 1; }
    }

    private static (Dictionary<string, string>, bool) Options(string[] args)
    {
        Dictionary<string, string> values = []; bool json = false;
        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (key == "--json") { json = true; continue; }
            if (key is not ("--ip" or "--adapter" or "--port" or "--tester" or "--ecu" or "--did" or "--file" or "--output" or "--data" or "--profile" or "--trace") ||
                ++i == args.Length) throw new ArgumentException($"Invalid argument {key}");
            values.Add(key, args[i]);
        }
        return (values, json);
    }
    private static void Print(TextWriter writer, object result, bool json)
    {
        var settings = new JsonSerializerOptions { WriteIndented = !json, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var node = JsonSerializer.SerializeToNode(result, settings);
        if (json) { writer.WriteLine(node!.ToJsonString()); return; }
        void Text(JsonNode? value, string indent)
        {
            if (value is JsonArray list) foreach (var item in list) Text(item, indent);
            else if (value is JsonObject fields)
            {
                foreach (var (name, field) in fields)
                {
                    if (field is JsonArray or JsonObject) { writer.WriteLine(indent + name); Text(field, indent + "  "); }
                    else writer.WriteLine($"{indent}{name} = {field?.ToString() ?? "—"}");
                }
            }
            else writer.WriteLine(indent + value?.ToString());
        }
        Text(node, "");
    }

    private static async Task<int> Simulator(string[] args, CancellationToken token)
    {
        string binary = OperatingSystem.IsWindows() ? "Z001Diag.Simulator.exe" : "Z001Diag.Simulator";
        string sibling = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Simulator", binary));
        if (!File.Exists(sibling)) sibling = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../..", "Z001Diag.Simulator", "bin",
            new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net10.0", binary));
        var start = new ProcessStartInfo(sibling) { UseShellExecute = false };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var sim = Process.Start(start) ?? throw new IOException("Cannot start simulator.");
        try { await sim.WaitForExitAsync(token); }
        finally { if (!sim.HasExited) sim.Kill(); }
        return sim.ExitCode;
    }
}
