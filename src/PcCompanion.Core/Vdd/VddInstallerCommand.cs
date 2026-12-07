using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace PcCompanion.Core.Vdd;

/// <summary>
/// <c>--vdd-install</c> / <c>--vdd-uninstall</c> 命令入口。桌面控制台通过 UAC 启动当前 exe 的该模式
/// 执行驱动安装或删除，结果写入临时 JSON 文件供父进程读取。
/// </summary>
public static class VddInstallerCommand
{
    public const string InstallSwitch = "--vdd-install";
    public const string UninstallSwitch = "--vdd-uninstall";
    public const string ResultSwitch = "--vdd-result";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static bool IsInstallCommand(IReadOnlyList<string> args) => HasSwitch(args, InstallSwitch);

    public static bool IsUninstallCommand(IReadOnlyList<string> args) => HasSwitch(args, UninstallSwitch);

    /// <summary>是否为驱动管理命令（安装或删除），用于在启动界面之前直接执行。</summary>
    public static bool IsDriverCommand(IReadOnlyList<string> args) =>
        IsInstallCommand(args) || IsUninstallCommand(args);

    /// <summary>在已提权的进程中执行安装或删除，返回进程退出码。</summary>
    public static int Execute(IReadOnlyList<string> args)
    {
        var uninstall = IsUninstallCommand(args);
        var resultPath = GetOptionValue(args, ResultSwitch);
        VddInstallResult result;
        try
        {
            result = uninstall ? VddDriverInstaller.Uninstall() : VddDriverInstaller.Install();
        }
        catch (Exception ex)
        {
            result = new VddInstallResult(false, $"{(uninstall ? "删除" : "安装")}扩展屏驱动失败：{ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(resultPath))
        {
            try
            {
                File.WriteAllText(resultPath, JsonSerializer.Serialize(result, JsonOptions));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"写入操作结果失败：{ex.Message}");
            }
        }

        Console.WriteLine(result.Message);
        return result.Ok ? 0 : 1;
    }

    /// <summary>从非提权进程发起 UAC 安装，等待提权进程完成后返回结果。</summary>
    public static Task<VddInstallResult> InstallElevatedAsync(CancellationToken cancellationToken = default) =>
        RunElevatedAsync(InstallSwitch, uninstall: false, cancellationToken);

    /// <summary>从非提权进程发起 UAC 删除，等待提权进程完成后返回结果。</summary>
    public static Task<VddInstallResult> UninstallElevatedAsync(CancellationToken cancellationToken = default) =>
        RunElevatedAsync(UninstallSwitch, uninstall: true, cancellationToken);

    private static async Task<VddInstallResult> RunElevatedAsync(
        string commandSwitch,
        bool uninstall,
        CancellationToken cancellationToken)
    {
        var action = uninstall ? "删除" : "安装";
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            return new VddInstallResult(false, "无法定位当前程序路径，请重启桌面伴侣后重试。");
        }

        var resultPath = Path.Combine(
            Path.GetTempPath(),
            $"deskcompanion-vdd-{Guid.NewGuid():N}.json");

        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            startInfo.ArgumentList.Add(commandSwitch);
            startInfo.ArgumentList.Add(ResultSwitch);
            startInfo.ArgumentList.Add(resultPath);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return new VddInstallResult(false, $"未能启动管理员{action}进程。");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);

            var result = TryReadResult(resultPath);
            if (result is not null)
            {
                return result;
            }

            return process.ExitCode == 0
                ? new VddInstallResult(true, $"扩展屏驱动{action}完成。")
                : new VddInstallResult(false, $"扩展屏驱动{action}失败，请查看 Windows 设备管理器或日志。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new VddInstallResult(false, "已取消管理员授权。");
        }
        catch (OperationCanceledException)
        {
            return new VddInstallResult(false, $"驱动{action}超时，请重试。");
        }
        catch (Exception ex)
        {
            return new VddInstallResult(false, $"启动驱动{action}失败：{ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(resultPath))
                {
                    File.Delete(resultPath);
                }
            }
            catch (IOException)
            {
            }
        }
    }

    private static VddInstallResult? TryReadResult(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return JsonSerializer.Deserialize<VddInstallResult>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool HasSwitch(IReadOnlyList<string> args, string option) =>
        args.Any(argument => string.Equals(argument, option, StringComparison.OrdinalIgnoreCase));

    private static string? GetOptionValue(IReadOnlyList<string> args, string option)
    {
        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], option, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }
}
