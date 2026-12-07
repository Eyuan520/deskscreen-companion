using System.Windows;
using System.Windows.Threading;
using PcCompanion.Core.Vdd;

namespace PcCompanion.Desktop;

public partial class App : System.Windows.Application
{
    private const string InstanceMutexName = @"Local\DesktopCompanion";
    private Mutex? _instanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // UAC 提权实例：只执行驱动安装或删除，不创建窗口、不参与单实例检查。
        if (VddInstallerCommand.IsDriverCommand(e.Args))
        {
            var exitCode = VddInstallerCommand.Execute(e.Args);
            Shutdown(exitCode);
            return;
        }

        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            _instanceMutex.Dispose();
            _instanceMutex = null;
            System.Windows.MessageBox.Show(
                "桌面伴侣已在运行，请查看系统托盘。",
                "桌面伴侣",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                CrashReporter.Report("AppDomain", exception);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashReporter.Report("Task", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);

        try
        {
            AutoStartManager.RefreshPathIfEnabled();
        }
        catch (Exception ex)
        {
            CrashReporter.Report("AutoStart", ex);
        }

        var startInTray = e.Args.Any(argument =>
            string.Equals(argument, "--tray", StringComparison.OrdinalIgnoreCase));
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (startInTray)
        {
            window.HideToTray(showBalloon: false);
        }

        SessionEnding += (_, _) => window.AllowExitOnSystemShutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashReporter.Report("UI", e.Exception);
        System.Windows.MessageBox.Show(
            $"界面发生异常，伴侣服务会继续运行。\n\n{e.Exception.Message}\n\n崩溃日志：{CrashReporter.LogPath}",
            "桌面伴侣",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }
}
