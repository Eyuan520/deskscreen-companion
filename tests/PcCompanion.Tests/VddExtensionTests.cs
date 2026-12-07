using PcCompanion.Core.Mirror;
using PcCompanion.Core.Vdd;

namespace PcCompanion.Tests;

public sealed class VddExtensionTests
{
    [Fact]
    public void DriverCommands_RecognizeInstallAndUninstallSwitches()
    {
        Assert.True(VddInstallerCommand.IsInstallCommand(new[] { "--vdd-install" }));
        Assert.True(VddInstallerCommand.IsUninstallCommand(new[] { "--vdd-uninstall" }));
        Assert.True(VddInstallerCommand.IsDriverCommand(
            new[] { "--vdd-uninstall", "--vdd-result", "result.json" }));
        Assert.False(VddInstallerCommand.IsDriverCommand(new[] { "--tray" }));
    }

    [Fact]
    public void Handshake_RoundTripsExtendedFlagAndRequestedSize()
    {
        var message = MirrorProtocol.BuildHandshake(
            1920,
            1200,
            MirrorProtocol.HandshakeFlagExtended);

        Assert.True(MirrorProtocol.TryParseHandshake(
            message,
            out var width,
            out var height,
            out var flags));
        Assert.Equal(1920, width);
        Assert.Equal(1200, height);
        Assert.Equal(MirrorProtocol.HandshakeFlagExtended, flags);
    }

    [Fact]
    public void Handshake_RejectsUnknownVersion()
    {
        var message = MirrorProtocol.BuildHandshake(1920, 1200);
        message[4] = 9;

        Assert.False(MirrorProtocol.TryParseHandshake(message, out _, out _));
    }

    [Fact]
    public void ModeSelection_PrefersExactTabletResolution()
    {
        var modes = new[]
        {
            new DisplayModeOption(1920, 1080, 60),
            new DisplayModeOption(1920, 1200, 60),
            new DisplayModeOption(2560, 1600, 60),
        };

        var selected = VirtualDisplayModes.Select(modes, 2880, 1800, maxWidth: 1920);

        Assert.NotNull(selected);
        Assert.Equal(1920, selected!.Width);
        Assert.Equal(1200, selected.Height);
    }

    [Fact]
    public void ModeSelection_FallsBackToClosestAspectRatio()
    {
        var modes = new[]
        {
            new DisplayModeOption(2560, 1080, 60),
            new DisplayModeOption(1920, 1080, 60),
        };

        var selected = VirtualDisplayModes.Select(modes, 1920, 1200, maxWidth: 1920);

        Assert.NotNull(selected);
        Assert.Equal(1920, selected!.Width);
        Assert.Equal(1080, selected.Height);
    }

    [Fact]
    public void ModeNormalization_KeepsSixtyHertzPerResolution()
    {
        var modes = VirtualDisplayModes.Normalize(new[]
        {
            new DisplayModeOption(1920, 1200, 120),
            new DisplayModeOption(1920, 1200, 60),
            new DisplayModeOption(1920, 1200, 90),
        });

        var single = Assert.Single(modes);
        Assert.Equal(60, single.RefreshRate);
    }

    [Fact]
    public void SettingsMerge_AddsTabletModesAndPreservesMonitorCount()
    {
        const string template = """
            <vdd_settings>
              <monitors><count>2</count></monitors>
              <global><g_refresh_rate>60</g_refresh_rate></global>
              <resolutions>
                <resolution><width>1280</width><height>720</height><refresh_rate>60</refresh_rate></resolution>
              </resolutions>
            </vdd_settings>
            """;

        var merged = VddSettingsDocument.Merge(
            template,
            new[] { (1920, 1200), (1280, 720), (2560, 1600) });

        Assert.Contains("<count>2</count>", merged);
        Assert.Contains("<width>1920</width>", merged);
        Assert.Contains("<height>1200</height>", merged);
        Assert.Contains("<width>2560</width>", merged);
        // 原有 1280×720 保留，新增 1920×1200 与 2560×1600。
        Assert.Equal(3, CountOccurrences(merged, "<resolution>"));
        Assert.Equal(1, CountOccurrences(merged, "<g_refresh_rate>60</g_refresh_rate>"));
    }

    [Fact]
    public void EmbeddedSettingsTemplate_MergesIntoValidDriverConfiguration()
    {
        var assembly = typeof(VddSettingsDocument).Assembly;
        using var stream = assembly.GetManifestResourceStream("PcCompanion.Vdd.vdd_settings.xml");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        var template = reader.ReadToEnd();

        var merged = VddSettingsDocument.Merge(template, VddSettingsDocument.DefaultResolutions);
        var document = System.Xml.Linq.XDocument.Parse(merged);

        Assert.Equal("1", document.Root?.Element("monitors")?.Element("count")?.Value);
        Assert.Contains(
            document.Root!.Element("resolutions")!.Elements("resolution"),
            element => element.Element("width")?.Value == "1920" &&
                       element.Element("height")?.Value == "1200");
        Assert.Contains(
            document.Root.Element("global")!.Elements("g_refresh_rate"),
            element => element.Value == "60");
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
