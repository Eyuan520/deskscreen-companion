using PcCompanion.Core.Configuration;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Logging;

namespace PcCompanion.Tests;

public sealed class ConfigLoggingTests
{
    [Fact]
    public void ConfigStore_UsesDefaults_WhenFileDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "config.json");

        var result = ConfigStore.Load(path);

        Assert.Null(result.Error);
        Assert.Equal(17860, result.Config.Port);
        Assert.False(result.Config.Demo);
    }

    [Fact]
    public void ConfigStore_RoundTripsConfiguration()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PcCompanion.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "config.json");
        try
        {
            var config = new PcCompanionConfig
            {
                Port = 19000,
                AdbPath = @"C:\platform-tools\adb.exe",
                Serial = "SERIAL-1",
                Demo = true
            };

            ConfigStore.Save(path, config);
            var loaded = ConfigStore.Load(path);

            Assert.Null(loaded.Error);
            Assert.Equal(config.Port, loaded.Config.Port);
            Assert.Equal(config.AdbPath, loaded.Config.AdbPath);
            Assert.Equal(config.Serial, loaded.Config.Serial);
            Assert.False(loaded.Config.Demo);
            Assert.DoesNotContain("\"demo\"", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void DiagnosticsStore_ReplacesStaleAdbDiagnostic_WhenHealthy()
    {
        var diagnostics = new DiagnosticsStore();
        diagnostics.SetAdbStatus(new AdbStatus(AdbMonitorState.AdbNotFound, null, "missing", DateTime.UtcNow));
        Assert.Contains(diagnostics.Entries, entry => entry.Category == "ADB");

        diagnostics.SetAdbStatus(new AdbStatus(AdbMonitorState.Ready, "SERIAL-1", "ready", DateTime.UtcNow));

        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Category == "ADB");
    }

    [Fact]
    public void RollingLogger_RotatesNearFiveMiB()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PcCompanion.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "pc-companion.log");
        try
        {
            using (var logger = new RollingFileLogger(path))
            {
                var payload = new string('x', 1024 * 1024);
                for (var index = 0; index < 6; index++)
                {
                    logger.Log(LogLevel.Information, payload);
                }
            }

            Assert.True(File.Exists(path));
            Assert.True(File.Exists(path + ".old"));
            Assert.True(new FileInfo(path).Length <= RollingFileLogger.MaxFileBytes);
            Assert.True(new FileInfo(path + ".old").Length <= RollingFileLogger.MaxFileBytes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
