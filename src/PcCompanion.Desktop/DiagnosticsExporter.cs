using System.IO;
using System.Text;
using System.Text.Json;
using PcCompanion.Core.Hosting;
using PcCompanion.Core.Protocol;
using IOPath = System.IO.Path;

namespace PcCompanion.Desktop;

/// <summary>
/// 把运行报告、ADB 来源与系统环境整理为一份可转发的 JSON 诊断文件。
/// </summary>
internal static class DiagnosticsExporter
{
    public static string Export(CompanionRuntime? runtime)
    {
        var directory = IOPath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopCompanion",
            "diagnostics");
        Directory.CreateDirectory(directory);

        var filePath = IOPath.Combine(directory, $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        var payload = new
        {
            generatedAt = DateTimeOffset.Now,
            appVersion = typeof(DiagnosticsExporter).Assembly.GetName().Version?.ToString(),
            os = Environment.OSVersion.VersionString,
            runtimeRunning = runtime?.IsRunning ?? false,
            adbSource = runtime?.AdbSourceLabel,
            adbExecutable = runtime?.AdbExecutable,
            listeningEndpoint = runtime?.ListeningEndpoint,
            mediaCapability = runtime?.MediaCapability,
            report = runtime?.CreateReport()
        };

        var json = JsonSerializer.Serialize(
            payload,
            new JsonSerializerOptions(ProtocolJson.Options) { WriteIndented = true });
        File.WriteAllText(filePath, json, new UTF8Encoding(false));
        return filePath;
    }
}
