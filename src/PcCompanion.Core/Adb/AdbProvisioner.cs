namespace PcCompanion.Core.Adb;

public enum AdbSource
{
    /// <summary>用户通过配置文件或命令行显式指定。</summary>
    Configured,

    /// <summary>便携目录中与 exe 同级的 adb\adb.exe。</summary>
    BesideExecutable,

    /// <summary>程序内置的 platform-tools，已解压到本地数据目录。</summary>
    Bundled,

    /// <summary>系统 PATH 中的 adb。</summary>
    SystemPath
}

public sealed record AdbResolution(string Executable, AdbSource Source, string? InstallDirectory)
{
    public string SourceLabel => Source switch
    {
        AdbSource.Configured => "配置指定",
        AdbSource.BesideExecutable => "程序目录",
        AdbSource.Bundled => "内置 platform-tools",
        _ => "系统 PATH"
    };
}

/// <summary>
/// 保证换一台未安装 Android SDK 的电脑也能直接使用内置 ADB：
/// 优先用户配置，其次 exe 同级目录，再解压内置 platform-tools，最后回退系统 PATH。
/// </summary>
public static class AdbProvisioner
{
    private static readonly string[] RequiredFiles = { "adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll" };
    private const string ResourcePrefix = "PcCompanion.Adb.platform-tools.";

    public static string InstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopCompanion",
        "platform-tools");

    public static AdbResolution Resolve(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var normalized = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
            if (Directory.Exists(normalized))
            {
                normalized = Path.Combine(normalized, "adb.exe");
            }

            if (File.Exists(normalized))
            {
                return new AdbResolution(normalized, AdbSource.Configured, null);
            }
        }

        var besideExecutable = Path.Combine(AppContext.BaseDirectory, "adb", "adb.exe");
        if (File.Exists(besideExecutable))
        {
            return new AdbResolution(besideExecutable, AdbSource.BesideExecutable, Path.GetDirectoryName(besideExecutable));
        }

        try
        {
            if (TryProvisionBundledAdb(out var bundled))
            {
                return bundled;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 解压失败时回退到系统 PATH，由 ADB 诊断给出可操作提示。
        }

        return new AdbResolution("adb", AdbSource.SystemPath, null);
    }

    private static bool TryProvisionBundledAdb(out AdbResolution resolution)
    {
        resolution = null!;
        var assembly = typeof(AdbProvisioner).Assembly;
        var adbTarget = Path.Combine(InstallDirectory, "adb.exe");
        var adbSize = ReadResourceLength(assembly, "adb.exe");
        if (adbSize is null)
        {
            return false;
        }

        var current = File.Exists(adbTarget)
            && new FileInfo(adbTarget).Length == adbSize.Value
            && RequiredFiles.All(file => File.Exists(Path.Combine(InstallDirectory, file)));
        if (!current)
        {
            Directory.CreateDirectory(InstallDirectory);
            foreach (var file in RequiredFiles)
            {
                var length = ReadResourceLength(assembly, file);
                if (length is null)
                {
                    return false;
                }

                var targetPath = Path.Combine(InstallDirectory, file);
                if (File.Exists(targetPath) && new FileInfo(targetPath).Length == length.Value)
                {
                    continue;
                }

                var temporaryPath = targetPath + ".tmp";
                using (var resource = assembly.GetManifestResourceStream(ResourcePrefix + file)!)
                using (var output = File.Create(temporaryPath))
                {
                    resource.CopyTo(output);
                }

                File.Move(temporaryPath, targetPath, true);
            }
        }

        resolution = new AdbResolution(adbTarget, AdbSource.Bundled, InstallDirectory);
        return true;
    }

    private static long? ReadResourceLength(System.Reflection.Assembly assembly, string file)
    {
        using var stream = assembly.GetManifestResourceStream(ResourcePrefix + file);
        return stream?.Length;
    }
}
