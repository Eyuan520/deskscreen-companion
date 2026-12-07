using PcCompanion.Core.Configuration;

namespace PcCompanion.Cli;

public sealed class CliOptions
{
    public bool Demo { get; set; }
    public string? AdbPath { get; set; }
    public int? Port { get; set; }
    public string? ConfigPath { get; set; }
    public string? Serial { get; set; }
    public bool NoConsole { get; set; }
    public bool Help { get; set; }
}

public sealed class CliParseException : Exception
{
    public CliParseException(string message) : base(message)
    {
    }
}

public static class CliArgumentParser
{
    public static CliOptions Parse(string[] args)
    {
        var options = new CliOptions();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            switch (argument)
            {
                case "--demo":
                    options.Demo = true;
                    break;
                case "--no-console":
                    options.NoConsole = true;
                    break;
                case "--help":
                case "-h":
                    options.Help = true;
                    break;
                case "--adb-path":
                    options.AdbPath = ReadValue(args, ref index, argument);
                    break;
                case "--port":
                    var value = ReadValue(args, ref index, argument);
                    if (!int.TryParse(value, out var port) || port is < 1 or > 65535)
                    {
                        throw new CliParseException("--port must be an integer between 1 and 65535.");
                    }

                    options.Port = port;
                    break;
                case "--config":
                    options.ConfigPath = ReadValue(args, ref index, argument);
                    break;
                case "--serial":
                    options.Serial = ReadValue(args, ref index, argument);
                    break;
                default:
                    throw new CliParseException($"Unknown argument '{argument}'.");
            }
        }

        return options;
    }

    private static string ReadValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new CliParseException($"{option} requires a value.");
        }

        return args[++index];
    }
}
