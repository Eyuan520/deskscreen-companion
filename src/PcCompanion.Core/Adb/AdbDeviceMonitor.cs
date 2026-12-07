using System.ComponentModel;
using PcCompanion.Core.Diagnostics;

namespace PcCompanion.Core.Adb;

public sealed record AdbDevice(string Serial, string State);

public sealed class AdbDeviceMonitor
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);
    private readonly IAdbCommandRunner _runner;
    private readonly DiagnosticsStore _diagnostics;
    private readonly string _executable;
    private readonly string? _selectedSerial;
    private readonly int _port;
    private readonly int? _resourcePort;
    private readonly int? _videoPort;
    private readonly TimeSpan _pollInterval;
    private readonly Action<AdbStatus>? _onStatus;
    private readonly object _gate = new();
    private readonly HashSet<string> _reversedSerials = new(StringComparer.Ordinal);
    private Task? _pollTask;

    public AdbDeviceMonitor(
        IAdbCommandRunner runner,
        DiagnosticsStore diagnostics,
        string? adbPath,
        string? selectedSerial,
        int port,
        TimeSpan? pollInterval = null,
        Action<AdbStatus>? onStatus = null,
        int? resourcePort = null,
        int? videoPort = null)
    {
        _runner = runner;
        _diagnostics = diagnostics;
        _executable = string.IsNullOrWhiteSpace(adbPath) ? "adb" : adbPath;
        _selectedSerial = string.IsNullOrWhiteSpace(selectedSerial) ? null : selectedSerial.Trim();
        _port = port;
        _resourcePort = resourcePort is > 0 and < 65536 && resourcePort != port ? resourcePort : null;
        _videoPort = videoPort is > 0 and < 65536 && videoPort != port && videoPort != resourcePort
            ? videoPort
            : null;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _onStatus = onStatus;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _pollTask = RunAsync(cancellationToken);
        return _pollTask;
    }

    public async Task StopAsync()
    {
        if (_pollTask is not null)
        {
            await _pollTask;
        }
    }

    public async Task<AdbStatus> PollOnceAsync(CancellationToken cancellationToken = default)
    {
        AdbStatus status;
        try
        {
            status = await PollCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            lock (_gate)
            {
                _reversedSerials.Clear();
            }

            status = new AdbStatus(
                AdbMonitorState.AdbNotFound,
                _selectedSerial,
                $"未找到 ADB 可执行文件：{_executable}。请确认程序未被安全软件拦截，或在 config.json 中设置 adbPath。",
                DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or Win32Exception)
        {
            status = new AdbStatus(
                AdbMonitorState.Error,
                _selectedSerial,
                $"ADB 命令执行失败：{ex.Message}",
                DateTime.UtcNow);
        }

        _diagnostics.SetAdbStatus(status);
        _onStatus?.Invoke(status);
        return status;
    }

    private async Task<AdbStatus> PollCoreAsync(CancellationToken cancellationToken)
    {
        var devicesResult = await _runner.RunAsync(_executable, new[] { "devices" }, cancellationToken).ConfigureAwait(false);
        if (devicesResult.ExitCode != 0)
        {
            lock (_gate)
            {
                _reversedSerials.Clear();
            }

            return new AdbStatus(
                AdbMonitorState.AdbCommandFailed,
                _selectedSerial,
                "adb devices 执行失败：" + DescribeError(devicesResult.StandardError),
                DateTime.UtcNow);
        }

        var devices = ParseDevices(devicesResult.StandardOutput);
        var authorized = devices.Where(device => device.State == "device").ToArray();
        lock (_gate)
        {
            _reversedSerials.RemoveWhere(serial => authorized.All(device => device.Serial != serial));
        }

        if (_selectedSerial is not null)
        {
            var selected = devices.FirstOrDefault(device => device.Serial == _selectedSerial);
            if (selected is null)
            {
                return new AdbStatus(
                    AdbMonitorState.DeviceNotFound,
                    _selectedSerial,
                    $"未找到配置的 ADB 设备 '{_selectedSerial}'。",
                    DateTime.UtcNow);
            }

            if (selected.State != "device")
            {
                var unauthorized = selected.State == "unauthorized";
                return new AdbStatus(
                    unauthorized ? AdbMonitorState.Unauthorized : AdbMonitorState.DeviceNotFound,
                    _selectedSerial,
                    unauthorized
                        ? $"ADB 设备 '{_selectedSerial}' 未授权，请解锁平板并在弹窗中选择“允许”。"
                        : $"ADB 设备 '{_selectedSerial}' 未就绪（状态：{selected.State}）。",
                    DateTime.UtcNow);
            }

            return await EnsureReverseAsync(selected.Serial, cancellationToken).ConfigureAwait(false);
        }

        if (authorized.Length == 0)
        {
            var unauthorized = devices.Where(device => device.State == "unauthorized").ToArray();
            return unauthorized.Length > 0
                ? new AdbStatus(
                    AdbMonitorState.Unauthorized,
                    null,
                    "ADB 设备未授权：" + string.Join(", ", unauthorized.Select(device => device.Serial)) +
                    "。请解锁平板并在弹窗中选择“允许”。",
                    DateTime.UtcNow)
                : new AdbStatus(
                    AdbMonitorState.NoAuthorizedDevices,
                    null,
                    "未发现已授权的 ADB 设备。请用 USB 连接平板，开启 USB 调试并允许本机授权。",
                    DateTime.UtcNow);
        }

        if (authorized.Length > 1)
        {
            return new AdbStatus(
                AdbMonitorState.MultipleDevices,
                null,
                "发现多个已授权的 ADB 设备：" +
                string.Join(", ", authorized.Select(device => device.Serial)) +
                "。请在 config.json 中设置 serial。",
                DateTime.UtcNow);
        }

        return await EnsureReverseAsync(authorized[0].Serial, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AdbStatus> EnsureReverseAsync(string serial, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_reversedSerials.Contains(serial))
            {
                return Ready(serial, DateTime.UtcNow);
            }
        }

        foreach (var port in ReversePorts)
        {
            var arguments = new[]
            {
                "-s", serial, "reverse", $"tcp:{port}", $"tcp:{port}"
            };
            var result = await _runner.RunAsync(_executable, arguments, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                return new AdbStatus(
                    AdbMonitorState.ReverseFailed,
                    serial,
                    $"ADB 反向转发失败（{serial}）：{DescribeError(result.StandardError)}",
                    DateTime.UtcNow);
            }
        }

        lock (_gate)
        {
            _reversedSerials.Add(serial);
        }

        return Ready(serial, DateTime.UtcNow);
    }

    private IReadOnlyList<int> ReversePorts
    {
        get
        {
            var ports = new List<int> { _port };
            if (_resourcePort is { } resourcePort)
            {
                ports.Add(resourcePort);
            }

            if (_videoPort is { } videoPort)
            {
                ports.Add(videoPort);
            }

            return ports;
        }
    }

    private AdbStatus Ready(string serial, DateTime timestamp)
    {
        var endpoints = string.Join(
            " and ",
            ReversePorts.Select(port => $"127.0.0.1:{port}"));
        return new AdbStatus(
            AdbMonitorState.Ready,
            serial,
            $"ADB 反向隧道已就绪（{serial}）：{endpoints}",
            timestamp);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    public static IReadOnlyList<AdbDevice> ParseDevices(string output)
    {
        var devices = new List<AdbDevice>();
        foreach (var rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices attached", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                devices.Add(new AdbDevice(parts[0], parts[1]));
            }
        }

        return devices;
    }

    private static string DescribeError(string standardError)
    {
        return string.IsNullOrWhiteSpace(standardError) ? "no error output" : standardError.Trim();
    }
}
