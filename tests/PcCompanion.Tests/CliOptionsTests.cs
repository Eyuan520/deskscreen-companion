using PcCompanion.Cli;

namespace PcCompanion.Tests;

public sealed class CliOptionsTests
{
    [Fact]
    public void Parse_NoConsole_EnablesBackgroundMode()
    {
        var options = CliArgumentParser.Parse(new[] { "--demo", "--no-console", "--port", "17860" });

        Assert.True(options.Demo);
        Assert.True(options.NoConsole);
        Assert.Equal(17860, options.Port);
    }

    [Fact]
    public void Parse_WithoutNoConsole_KeepsInteractiveMode()
    {
        var options = CliArgumentParser.Parse(Array.Empty<string>());

        Assert.False(options.NoConsole);
    }
}
