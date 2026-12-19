using System.Net;
using System.Text.Json;
using Z001Diag.Core;
using Z001Diag.Simulator;

try
{
    var options = new Dictionary<string, string>();
    for (int i = 0; i < args.Length; i += 2)
    {
        if (i + 1 == args.Length || args[i] is not ("--ip" or "--port" or "--model" or "--groups" or "--scenario" or "--trace" or "--timeline" or "--truth" or "--replay"))
            throw new ArgumentException("Expected --ip, --port, --model, --groups --trace, --timeline, --truth, --replay or --scenario with a value.");
        options.Add(args[i], args[i + 1]);
    }
    Catalog catalog = new();
    Vehicle Make(string id)
    {
        var car=new Vehicle(catalog,id,options.TryGetValue("--groups",out var count)?int.Parse(count):null);
        if (options.TryGetValue("--timeline",out var name))
        {
            if (catalog.Find("charging",name)!=null) car.Charge=new Charging(catalog,name,car.Groups);
            else car.Timeline=new Timeline(catalog,name);
        }
        return car;
    }
    Scenario Settings(string path) => JsonSerializer.Deserialize<Scenario>(File.ReadAllText(path)) ?? throw new InvalidDataException(path);
    var endpoint = new IPEndPoint(IPAddress.Parse(options.GetValueOrDefault("--ip", "127.0.0.1")), int.Parse(options.GetValueOrDefault("--port", "13400")));
    var server = new Server(endpoint, Make(options.GetValueOrDefault("--model", "zeekr001-2024")),
        options.TryGetValue("--scenario", out var scenario) ? Settings(scenario) : new()) { Recording = options.TryGetValue("--trace", out var input) ? new RecordedReplies(input) : null,
          Replay = options.TryGetValue("--replay", out var car) ? new CarReplay(car) : null };
    using var truth = options.TryGetValue("--truth", out var pathOut) ?
        new StreamWriter(File.Open(pathOut,FileMode.CreateNew,FileAccess.Write,FileShare.Read)) {AutoFlush=true} : null;
    if (truth!=null && options.TryGetValue("--timeline",out var selected) && catalog.Find("charging",selected) is {} truthRow)
        truth.WriteLine(truthRow.ToJsonString());
    if (truth!=null) server.Truth = (address,request,reply) => truth.WriteLine(JsonSerializer.Serialize(new {
        utc=DateTime.UtcNow,address=address.ToString("X4"),request=Convert.ToHexString(request),reply=Convert.ToHexString(reply) }));
    using var lifetime = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; lifetime.Cancel(); };
    var running = server.RunAsync(lifetime.Token);
    if (running.IsCompleted) await running;
    Console.WriteLine($"READY {endpoint}");
    var commands = Task.Run(async () =>
    {
        while (await Console.In.ReadLineAsync(lifetime.Token) is string line)
        {
            var words = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            try
            {
                switch (words)
                {
                    case ["model", var id]: server.Load(Make(id)); break;
                    case ["scenario", var path]: server.Configure(Settings(path)); break;
                    case ["fault", var nrc]: server.Configure(new(Nrc: Convert.ToByte(nrc, 16))); break;
                    case ["disconnect"]: server.Disconnect(); break;
                    case ["quit"]: lifetime.Cancel(); return;
                    default: throw new ArgumentException("Expected model, scenario, fault, disconnect or quit.");
                }
                Console.WriteLine("OK");
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); }
        }
    });
    await running;
    return 0;
}
catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
