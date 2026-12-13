using Z001Diag.Cli;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
return await Commands.Run(args, Console.Out, Console.Error, stop.Token);
