using Microsoft.Win32;

namespace PcCompanion.Desktop;

/// <summary>
/// 通过当前用户 Run 注册表项管理开机自启，无需安装程序和管理员权限。
/// </summary>
internal static class AutoStartManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DesktopCompanion";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath)
            ?? throw new InvalidOperationException("无法打开开机自启注册表项。");

        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法获取当前程序路径。");
        key.SetValue(ValueName, $"\"{executable}\" --tray");
    }

    /// <summary>程序被移动后，让已开启的自启项指向当前 exe。</summary>
    public static void RefreshPathIfEnabled()
    {
        if (IsEnabled)
        {
            SetEnabled(true);
        }
    }
}
