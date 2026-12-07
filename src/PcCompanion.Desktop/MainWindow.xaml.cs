using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PcCompanion.Core.Configuration;
using PcCompanion.Core.Hosting;
using PcCompanion.Core.Vdd;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using IOPath = System.IO.Path;
using WpfColor = System.Windows.Media.Color;
using WpfMessageBox = System.Windows.MessageBox;

namespace PcCompanion.Desktop;

public partial class MainWindow : System.Windows.Window
{
    private readonly DispatcherTimer _timer = new();
    private WinForms.NotifyIcon? _tray;
    private WinForms.ToolStripMenuItem? _trayToggleItem;
    private WinForms.ToolStripMenuItem? _trayAutoStartItem;
    private CompanionRuntime? _runtime;
    private bool _busy;
    private bool _exiting;
    private bool _trayBalloonShown;
    private bool _installingVdd;
    private int _statusTicks;
    private string? _lastAdbMessage;
    private string? _lastAdbSource;

    public MainWindow()
    {
        InitializeComponent();
        _timer.Interval = TimeSpan.FromMilliseconds(500);
        _timer.Tick += (_, _) =>
        {
            RefreshStatus();
            if (++_statusTicks % 6 == 0)
            {
                RefreshVddStatus();
            }
        };
        _timer.Start();

        AutoStartToggle.IsChecked = AutoStartManager.IsEnabled;
        OnlineLookupToggle.IsChecked = ConfigStore.Load(ConfigStore.DefaultPath).Config.OnlineLookupEnabled;
        CreateTrayIcon();

        Loaded += async (_, _) => await StartRuntimeWithRetryAsync();
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;

        AppendLog("桌面控制台已就绪，正在启动伴侣服务…");
        RefreshStatus();
        RefreshVddStatus();
    }

    /// <summary>系统关机/注销时允许窗口正常关闭，避免被托盘驻留逻辑拦截。</summary>
    public void AllowExitOnSystemShutdown()
    {
        _exiting = true;
    }

    /// <summary>隐藏到系统托盘；<paramref name="showBalloon"/> 用于首次关闭窗口时提示服务仍在运行。</summary>
    public void HideToTray(bool showBalloon)
    {
        Hide();
        if (showBalloon && !_trayBalloonShown && _tray is not null)
        {
            _trayBalloonShown = true;
            _tray.ShowBalloonTip(
                2500,
                "桌面伴侣",
                "已驻留系统托盘，伴侣服务继续运行。",
                WinForms.ToolTipIcon.Info);
        }

        RefreshStatus();
    }

    private async Task StartRuntimeWithRetryAsync()
    {
        var delays = new[] { TimeSpan.Zero, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6) };
        for (var attempt = 0; attempt < delays.Length; attempt++)
        {
            if (_exiting)
            {
                return;
            }

            if (await StartRuntimeAsync())
            {
                return;
            }

            if (attempt < delays.Length - 1)
            {
                AppendLog($"{delays[attempt + 1].TotalSeconds:0} 秒后自动重试启动…");
                await Task.Delay(delays[attempt + 1]);
            }
        }

        AppendLog("伴侣服务启动失败，请检查日志后点击“启动伴侣服务”重试。");
    }

    private async Task<bool> StartRuntimeAsync()
    {
        if (_busy || _exiting)
        {
            return false;
        }

        if (_runtime is { IsRunning: true })
        {
            return true;
        }

        _busy = true;
        ToggleButton.IsEnabled = false;
        try
        {
            var runtime = new CompanionRuntime(
                log: AppendLog,
                adbStatus: status => _lastAdbMessage = status.Message);
            try
            {
                await runtime.StartAsync();
            }
            catch
            {
                await runtime.DisposeAsync();
                throw;
            }

            _runtime = runtime;
            _lastAdbSource = runtime.AdbSourceLabel;
            AppendLog($"监听地址：{runtime.ListeningEndpoint ?? "未知"}");
            AppendLog($"媒体能力：{runtime.MediaCapability ?? "未启用（仅连接骨架）"}");
            AppendLog($"ADB 来源：{runtime.AdbSourceLabel}");
            return true;
        }
        catch (Exception ex)
        {
            _lastAdbMessage = ex.Message;
            AppendLog($"启动失败：{ex.Message}");
            CrashReporter.Report("ServiceStart", ex);
            return false;
        }
        finally
        {
            _busy = false;
            ToggleButton.IsEnabled = true;
            RefreshStatus();
        }
    }

    private async Task StopRuntimeAsync()
    {
        var runtime = _runtime;
        if (runtime is null)
        {
            return;
        }

        _runtime = null;
        _lastAdbMessage = null;
        _lastAdbSource = null;
        AppendLog("正在停止伴侣服务…");
        try
        {
            await runtime.StopAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        await runtime.DisposeAsync();
        AppendLog("伴侣服务已停止。");
        RefreshStatus();
    }

    private async void ToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (_runtime is { IsRunning: true })
        {
            await StopRuntimeAsync();
        }
        else
        {
            await StartRuntimeAsync();
        }
    }

    private async void Exit_Click(object sender, RoutedEventArgs e)
    {
        await ExitAsync();
    }

    private async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        while (_busy)
        {
            await Task.Delay(100);
        }

        await StopRuntimeAsync();
        Close();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_exiting)
        {
            return;
        }

        e.Cancel = true;
        HideToTray(showBalloon: true);
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _timer.Stop();
        DisposeTrayIcon();
    }

    private void CreateTrayIcon()
    {
        Drawing.Icon icon;
        try
        {
            var processPath = Environment.ProcessPath;
            icon = (processPath is null ? null : Drawing.Icon.ExtractAssociatedIcon(processPath))
                ?? Drawing.SystemIcons.Application;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            icon = Drawing.SystemIcons.Application;
        }

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(new WinForms.ToolStripMenuItem("显示控制台", null, (_, _) => ShowFromTray()));
        _trayToggleItem = new WinForms.ToolStripMenuItem(
            "停止伴侣服务",
            null,
            async (_, _) => await ToggleFromTrayAsync());
        menu.Items.Add(_trayToggleItem);
        _trayAutoStartItem = new WinForms.ToolStripMenuItem("开机自启", null, (_, _) => ToggleAutoStartFromTray())
        {
            Checked = AutoStartManager.IsEnabled
        };
        menu.Items.Add(_trayAutoStartItem);
        menu.Items.Add(new WinForms.ToolStripMenuItem("打开日志目录", null, (_, _) => OpenLogDirectory()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("导出诊断", null, (_, _) => ExportDiagnostics()));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(new WinForms.ToolStripMenuItem("退出", null, async (_, _) => await ExitAsync()));

        _tray = new WinForms.NotifyIcon
        {
            Icon = icon,
            Visible = true,
            Text = "桌面伴侣",
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    private void DisposeTrayIcon()
    {
        if (_tray is null)
        {
            return;
        }

        _tray.Visible = false;
        _tray.Dispose();
        _tray = null;
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        RefreshStatus();
    }

    private async Task ToggleFromTrayAsync()
    {
        if (_busy)
        {
            return;
        }

        if (_runtime is { IsRunning: true })
        {
            await StopRuntimeAsync();
        }
        else
        {
            await StartRuntimeAsync();
        }
    }

    private void AutoStartToggle_Click(object sender, RoutedEventArgs e)
    {
        ApplyAutoStart(AutoStartToggle.IsChecked == true);
    }

    private void ToggleAutoStartFromTray()
    {
        ApplyAutoStart(!AutoStartManager.IsEnabled);
    }

    private void ApplyAutoStart(bool enabled)
    {
        try
        {
            AutoStartManager.SetEnabled(enabled);
            AppendLog(enabled ? "已开启开机自启（启动后驻留托盘）。" : "已关闭开机自启。");
        }
        catch (Exception ex)
        {
            AppendLog($"设置开机自启失败：{ex.Message}");
            ShowWarning(ex.Message);
        }

        var actual = AutoStartManager.IsEnabled;
        AutoStartToggle.IsChecked = actual;
        if (_trayAutoStartItem is not null)
        {
            _trayAutoStartItem.Checked = actual;
        }
    }

    private async void OnlineLookupToggle_Click(object sender, RoutedEventArgs e)
    {
        var enabled = OnlineLookupToggle.IsChecked == true;
        try
        {
            SaveConfig(config => config.OnlineLookupEnabled = enabled);
        }
        catch (Exception ex)
        {
            OnlineLookupToggle.IsChecked = !enabled;
            AppendLog($"保存设置失败：{ex.Message}");
            return;
        }

        AppendLog(enabled
            ? "已开启在线歌词与封面查询。"
            : "已关闭在线歌词与封面查询，PC 不再发起外联请求。");
        if (_runtime is { IsRunning: true })
        {
            await StopRuntimeAsync();
            await StartRuntimeAsync();
        }
    }

    private static void SaveConfig(Action<PcCompanionConfig> mutate)
    {
        var loaded = ConfigStore.Load(ConfigStore.DefaultPath);
        mutate(loaded.Config);
        ConfigStore.Save(ConfigStore.DefaultPath, loaded.Config);
    }

    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        ExportDiagnostics();
    }

    private void ExportDiagnostics()
    {
        try
        {
            var path = DiagnosticsExporter.Export(_runtime);
            AppendLog($"诊断报告已导出：{path}");
            var directory = IOPath.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            AppendLog($"导出诊断失败：{ex.Message}");
            ShowWarning(ex.Message);
        }
    }

    private void ShowWarning(string message)
    {
        if (IsVisible)
        {
            WpfMessageBox.Show(this, message, "桌面伴侣", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            WpfMessageBox.Show(message, "桌面伴侣", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        OpenLogDirectory();
    }

    private void OpenLogDirectory()
    {
        var path = _runtime is null
            ? IOPath.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DesktopCompanion",
                "logs")
            : IOPath.GetDirectoryName(_runtime.LogFilePath) ?? string.Empty;
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void RefreshStatus()
    {
        var running = _runtime is { IsRunning: true };
        StatusDot.Fill = new SolidColorBrush(running
            ? WpfColor.FromRgb(0x7B, 0xD8, 0x8F)
            : WpfColor.FromRgb(0x66, 0x70, 0x85));
        StatusText.Text = _busy ? "正在切换状态" : running ? "运行中" : "已停止";
        DetailText.Text = running
            ? $"监听 {_runtime!.ListeningEndpoint ?? "未知"}"
            : _busy ? "正在准备伴侣服务…" : "伴侣服务未运行";
        AdbText.Text = running && _lastAdbMessage is not null
            ? $"ADB：{_lastAdbSource ?? "检测中"} · {_lastAdbMessage}"
            : string.Empty;
        ToggleButton.Content = running ? "停止伴侣服务" : "启动伴侣服务";
        if (_trayToggleItem is not null)
        {
            _trayToggleItem.Text = running ? "停止伴侣服务" : "启动伴侣服务";
        }
    }

    private void RefreshVddStatus()
    {
        var status = VddDriverInstaller.Detect();
        VddDetailText.Text = status.State switch
        {
            VddDriverState.Installed => $"{status.Message} · {VddDriverInstaller.DriverSourceNote}",
            VddDriverState.MissingDisplay => status.Message,
            VddDriverState.Error => status.Message,
            _ => "未安装扩展屏驱动；平板切换到“扩展”时需要先安装。",
        };

        InstallVddButton.Content = status.State switch
        {
            VddDriverState.Installed => "已安装",
            VddDriverState.MissingDisplay => "修复驱动",
            _ => "安装扩展屏驱动",
        };
        InstallVddButton.IsEnabled = status.State != VddDriverState.Installed && !_installingVdd;
        UninstallVddButton.IsEnabled = status.Installed && !_installingVdd;
    }

    private async void InstallVddButton_Click(object sender, RoutedEventArgs e)
    {
        if (_installingVdd)
        {
            return;
        }

        var confirm = WpfMessageBox.Show(
            this,
            $"将安装内置的 {VddDriverInstaller.DriverSourceNote}，用于把平板作为电脑扩展屏。\n\n" +
            "安装需要管理员权限，接下来会弹出 UAC 授权窗口。是否继续？",
            "安装扩展屏驱动",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK)
        {
            return;
        }

        _installingVdd = true;
        RefreshVddStatus();
        AppendLog("正在请求管理员权限安装扩展屏驱动…");
        try
        {
            var result = await VddInstallerCommand.InstallElevatedAsync();
            AppendLog(result.Message);
            RefreshVddStatus();
            if (!result.Ok)
            {
                ShowWarning(result.Message);
            }
        }
        finally
        {
            _installingVdd = false;
            RefreshVddStatus();
        }
    }

    private async void UninstallVddButton_Click(object sender, RoutedEventArgs e)
    {
        if (_installingVdd)
        {
            return;
        }

        var confirm = WpfMessageBox.Show(
            this,
            "将删除扩展屏驱动与虚拟显示器设备，平板将无法再使用“扩展”模式（镜像模式不受影响）。\n\n" +
            "请先在平板退出副屏页面。删除需要管理员权限，接下来会弹出 UAC 授权窗口。是否继续？",
            "删除扩展屏驱动",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK)
        {
            return;
        }

        _installingVdd = true;
        RefreshVddStatus();
        AppendLog("正在请求管理员权限删除扩展屏驱动…");
        try
        {
            var result = await VddInstallerCommand.UninstallElevatedAsync();
            AppendLog(result.Message);
            RefreshVddStatus();
            if (!result.Ok)
            {
                ShowWarning(result.Message);
            }
        }
        finally
        {
            _installingVdd = false;
            RefreshVddStatus();
        }
    }

    private void AppendLog(string message)
    {
        try
        {
            Dispatcher.Invoke(() =>
            {
                LogText.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
                if (LogText.LineCount > 400)
                {
                    LogText.Clear();
                }

                LogText.ScrollToEnd();
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
        {
            // 窗口已关闭时忽略尾部日志。
        }
    }
}
