using System.Text.Json;
using PcCompanion.Cli;
using PcCompanion.Core.Hosting;
using PcCompanion.Core.Media;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.Vdd;

if (args.Contains("--help") || args.Contains("-h"))
{
    PrintHelp();
    return 0;
}

// UAC：由桌面控制台或自身以管理员身份执行扩展屏驱动安装或删除。
if (VddInstallerCommand.IsDriverCommand(args))
{
    return VddInstallerCommand.Execute(args);
}

CliOptions options;
try
{
    options = CliArgumentParser.Parse(args);
}
catch (CliParseException ex)
{
    Console.Error.WriteLine(ex.Message);
    PrintHelp();
    return 2;
}

CompanionRuntime runtime;
try
{
    runtime = new CompanionRuntime(
        options.ConfigPath,
        config =>
        {
            if (options.Port is not null)
            {
                config.Port = options.Port.Value;
            }

            if (options.AdbPath is not null)
            {
                config.AdbPath = options.AdbPath;
            }

            if (options.Serial is not null)
            {
                config.Serial = options.Serial;
            }

            config.Demo = options.Demo;
        },
        log: message => Console.WriteLine(message));
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

await using (runtime)
{
    using var shutdown = new CancellationTokenSource();
    ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        shutdown.Cancel();
    };
    Console.CancelKeyPress += cancelHandler;

    try
    {
        await runtime.StartAsync(shutdown.Token);
        Console.WriteLine("Commands: play, pause, stop, next, previous, status, diagnose, quit");

        try
        {
            if (options.NoConsole)
            {
                Console.WriteLine("Console commands disabled (--no-console). Press Ctrl+C to stop.");
                await Task.Delay(Timeout.Infinite, shutdown.Token);
            }
            else
            {
                while (!shutdown.IsCancellationRequested)
                {
                    var input = Console.In.ReadLineAsync().WaitAsync(shutdown.Token);
                    var command = (await input.ConfigureAwait(false))?.Trim();
                    if (command is null)
                    {
                        break;
                    }
                    if (command.Length == 0)
                    {
                        continue;
                    }

                    switch (command.ToLowerInvariant())
                    {
                        case "play":
                        case "pause":
                        case "stop":
                        case "next":
                        case "previous":
                            if (!runtime.IsMediaAvailable)
                            {
                                Console.Error.WriteLine("No media source is active.");
                                break;
                            }

                            if (!TryParseMediaCommand(command, out var action))
                            {
                                Console.Error.WriteLine($"Unknown media command '{command}'.");
                                break;
                            }

                            var result = await runtime.ExecuteCommandAsync(action, shutdown.Token);
                            if (!result.Ok)
                            {
                                Console.Error.WriteLine($"Media command '{command}' failed: {result.ErrorCode ?? "unknown error"}.");
                            }

                            PrintStatus(runtime);
                            break;
                        case "status":
                            PrintStatus(runtime);
                            break;
                        case "diagnose":
                            Console.WriteLine(JsonSerializer.Serialize(
                                runtime.CreateReport(),
                                CreateIndentedJsonOptions()));
                            break;
                        case "quit":
                            shutdown.Cancel();
                            break;
                        case "help":
                            Console.WriteLine("Commands: play, pause, stop, next, previous, status, diagnose, quit");
                            break;
                        default:
                            Console.Error.WriteLine($"Unknown command '{command}'.");
                            break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }

        return 0;
    }
    finally
    {
        Console.CancelKeyPress -= cancelHandler;
        await runtime.StopAsync();
    }
}

static void PrintHelp()
{
    Console.WriteLine("DesktopCompanion PC companion (Stage 3)");
    Console.WriteLine("Usage: PcCompanion.Cli [--demo] [--no-console] [--adb-path <path>] [--port <port>] [--config <path>] [--serial <serial>]");
    Console.WriteLine("SMTC is used by default; --demo enables the simulated media and agent sources.");
}

static bool TryParseMediaCommand(string value, out MediaCommandAction action)
{
    switch (value.ToLowerInvariant())
    {
        case "play":
            action = MediaCommandAction.Play;
            return true;
        case "pause":
            action = MediaCommandAction.Pause;
            return true;
        case "stop":
            action = MediaCommandAction.Stop;
            return true;
        case "next":
            action = MediaCommandAction.Next;
            return true;
        case "previous":
            action = MediaCommandAction.Previous;
            return true;
        default:
            action = default;
            return false;
    }
}

static void PrintStatus(CompanionRuntime runtime)
{
    var report = runtime.CreateReport();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        serverTimeUtc = report.ServerTimeUtc,
        listening = runtime.ListeningEndpoint,
        demoMode = report.DemoMode,
        mediaCapability = runtime.MediaCapability,
        resourceBaseUrl = runtime.ResourceBaseUrl,
        snapshot = report.Snapshot,
        session = report.Session,
        adb = report.Adb,
        diagnostics = report.Diagnostics
    }, CreateIndentedJsonOptions()));
}

static JsonSerializerOptions CreateIndentedJsonOptions() => new(ProtocolJson.Options)
{
    WriteIndented = true
};
