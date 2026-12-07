using System.IO;
using System.Text;
using IOPath = System.IO.Path;

namespace PcCompanion.Desktop;

/// <summary>
/// 未处理异常写入独立崩溃日志，避免与常规运行日志混在一起，并按 1 MiB 滚动。
/// </summary>
internal static class CrashReporter
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();

    public static string LogPath => IOPath.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopCompanion",
        "logs",
        "crash.log");

    public static void Report(string source, Exception exception)
    {
        try
        {
            lock (Gate)
            {
                var directory = IOPath.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (File.Exists(LogPath) && new System.IO.FileInfo(LogPath).Length > MaxBytes)
                {
                    var backup = LogPath + ".old";
                    if (File.Exists(backup))
                    {
                        File.Delete(backup);
                    }

                    File.Move(LogPath, backup);
                }

                File.AppendAllText(
                    LogPath,
                    $"{DateTimeOffset.Now:O} [{source}] {exception}{Environment.NewLine}",
                    new UTF8Encoding(false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 崩溃日志本身失败时不再递归处理。
        }
    }
}
