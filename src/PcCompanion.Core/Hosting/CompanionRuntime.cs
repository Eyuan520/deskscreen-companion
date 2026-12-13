using PcCompanion.Core.Adb;
using PcCompanion.Core.Agents;
using PcCompanion.Core.Configuration;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Logging;
using PcCompanion.Core.Media;
using PcCompanion.Core.Mirror;
using PcCompanion.Core.Networking;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;
using PcCompanion.Core.Vdd;

namespace PcCompanion.Core.Hosting;

/// <summary>
/// 在进程内托管完整的伴侣服务，供命令行和桌面控制台复用，避免依赖子进程。
/// </summary>
public sealed class CompanionRuntime : IAsyncDisposable
{
    private readonly Action<string>? _log;
    private readonly Action<AdbStatus>? _adbStatus;
    private readonly PcCompanionConfig _config;
    private readonly RollingFileLogger _logger;
    private readonly DiagnosticsStore _diagnostics = new();
    private readonly SnapshotStore _snapshots = new();
    private TcpCompanionServer? _server;
    private AdbDeviceMonitor? _adbMonitor;
    private Task? _adbTask;
    private MediaCoordinator? _mediaCoordinator;
    private CoverCache? _coverCache;
    private SmtcMediaSessionSource? _smtcSource;
    private MediaResourceStore? _resourceStore;
    private MediaResourceServer? _resourceServer;
    private OnlineMediaLookup? _onlineLookup;
    private AgentMonitor? _agentMonitor;
    private MirrorStreamServer? _mirrorServer;
    private VddExtensionService? _vddExtension;
    private CancellationTokenSource? _shutdown;
    private string? _lastAdbStatusText;
    private AdbResolution? _adbResolution;
    private MirrorState? _lastMirrorState;
    private bool _disposed;

    public CompanionRuntime(
        string? configPath = null,
        Action<PcCompanionConfig>? configure = null,
        Action<string>? log = null,
        Action<AdbStatus>? adbStatus = null)
    {
        _log = log;
        _adbStatus = adbStatus;

        var fullConfigPath = Path.GetFullPath(configPath ?? ConfigStore.DefaultPath);
        var loaded = ConfigStore.Load(fullConfigPath);
        _config = loaded.Config;
        configure?.Invoke(_config);

        if (_config.Port is < 1 or > 65534)
        {
            throw new ArgumentException("端口必须在 1 到 65534 之间，以便为媒体资源服务保留下一个端口。");
        }

        LogFilePath = Path.Combine(Path.GetDirectoryName(fullConfigPath)!, "logs", "pc-companion.log");
        _logger = new RollingFileLogger(LogFilePath);

        if (loaded.Error is not null)
        {
            _diagnostics.Add("Config", "CONFIG_LOAD_FAILED", loaded.Error, DiagnosticSeverity.Warning);
            Write(LogLevel.Warning, $"Config load failed; defaults were used: {loaded.Error}");
        }

        try
        {
            ConfigStore.Save(fullConfigPath, _config);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _diagnostics.Add("Config", "CONFIG_SAVE_FAILED", ex.Message, DiagnosticSeverity.Warning);
            Write(LogLevel.Warning, $"Config save failed: {ex.Message}");
        }
    }

    public PcCompanionConfig Config => _config;

    public string LogFilePath { get; }

    public bool IsRunning => _server is not null;

    public bool IsMediaAvailable => _mediaCoordinator is not null;

    public bool IsAgentMonitoring => _agentMonitor is not null;

    public bool IsMirrorAvailable => _mirrorServer is not null;

    public MirrorStatus? MirrorStatus => _mirrorServer?.Status;

    public string? ListeningEndpoint { get; private set; }

    public string? ResourceBaseUrl { get; private set; }

    public string? MediaCapability { get; private set; }

    public string? AdbExecutable => _adbResolution?.Executable;

    public string? AdbSourceLabel => _adbResolution?.SourceLabel;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_server is not null)
        {
            return;
        }

        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _shutdown.Token;
        var resourcePort = _config.Port + 1;

        var server = new TcpCompanionServer(
            _snapshots,
            _diagnostics,
            _logger,
            new TcpServerOptions(_config.Port))
        {
            AgentCapabilityEnabled = _config.Agent.Enabled
        };
        _server = server;

        _adbResolution = AdbProvisioner.Resolve(_config.AdbPath);
        Write(LogLevel.Information, $"ADB 来源：{_adbResolution.SourceLabel}（{_adbResolution.Executable}）");
        if (_adbResolution.Source == AdbSource.SystemPath)
        {
            _diagnostics.Add(
                "ADB",
                "ADB_SYSTEM_PATH",
                "未找到内置 ADB，正在使用系统 PATH 中的 adb；若连接失败请检查 platform-tools。",
                DiagnosticSeverity.Warning);
        }

        _adbMonitor = new AdbDeviceMonitor(
            new AdbProcessRunner(),
            _diagnostics,
            _adbResolution.Executable,
            _config.Serial,
            _config.Port,
            onStatus: status =>
            {
                var statusText = $"{status.State}: {status.Message}";
                if (!string.Equals(statusText, _lastAdbStatusText, StringComparison.Ordinal))
                {
                    _lastAdbStatusText = statusText;
                    Write(LogLevel.Information, $"ADB {status.State}: {status.Message}");
                }

                _adbStatus?.Invoke(status);
            },
            resourcePort: resourcePort,
            videoPort: _config.Mirror.Enabled ? _config.Mirror.Port : null);

        try
        {
            var mediaSource = await CreateMediaSourceAsync(server, token).ConfigureAwait(false);

            if (mediaSource is not null)
            {
                if (!_config.Demo)
                {
                    _resourceStore = new MediaResourceStore();
                    try
                    {
                        _resourceServer = new MediaResourceServer(_resourceStore, resourcePort);
                        await _resourceServer.StartAsync(token).ConfigureAwait(false);
                        if (_config.OnlineLookupEnabled)
                        {
                            _onlineLookup = new OnlineMediaLookup(
                                diagnostic: ReportMediaDiagnostic,
                                neteaseCloudMusicApiUrl: _config.NeteaseCloudMusicApiUrl);
                            Write(
                                LogLevel.Information,
                                string.IsNullOrWhiteSpace(_config.NeteaseCloudMusicApiUrl)
                                    ? "在线歌词源：QQ 音乐官方 → 网易云官方 → LRCLIB（未配置 NeteaseCloudMusicApi）。"
                                    : $"在线歌词源：QQ 音乐官方 → NeteaseCloudMusicApi（{_config.NeteaseCloudMusicApiUrl}）→ 网易云官方 → LRCLIB。");
                        }
                        else
                        {
                            Write(LogLevel.Information, "在线歌词与封面查询已关闭，PC 伴侣不发起外联请求。");
                        }
                    }
                    catch (Exception ex)
                    {
                        ReportMediaDiagnostic(
                            "MEDIA_RESOURCE_SERVER_FAILED",
                            $"媒体资源服务未能在 127.0.0.1:{resourcePort} 启动：{ex.Message}");
                        if (_resourceServer is not null)
                        {
                            await _resourceServer.DisposeAsync().ConfigureAwait(false);
                            _resourceServer = null;
                        }

                        _resourceStore = null;
                        _onlineLookup?.Dispose();
                        _onlineLookup = null;
                    }
                }

                var coverDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DesktopCompanion",
                    "covers");
                _coverCache = new CoverCache(coverDirectory);
                _mediaCoordinator = new MediaCoordinator(
                    mediaSource,
                    _snapshots,
                    server,
                    _coverCache,
                    diagnostic: ReportMediaDiagnostic,
                    resources: _resourceStore,
                    onlineLookup: _onlineLookup,
                    resourceBaseUrl: _resourceServer?.BaseUrl);
                await _mediaCoordinator.StartAsync(token).ConfigureAwait(false);
                server.MediaCoordinator = _mediaCoordinator;
            }

            if (_config.Agent.Enabled)
            {
                IAgentWindowSource agentSource = _config.Demo
                    ? new DemoAgentWindowSource()
                    : new WindowsAgentWindowSource();
                _agentMonitor = new AgentMonitor(
                    agentSource,
                    _snapshots,
                    _diagnostics,
                    _config.Agent,
                    server,
                    log: message => Write(LogLevel.Information, message));
            }

            await server.StartAsync(token).ConfigureAwait(false);
            _adbTask = _adbMonitor.StartAsync(token);
            if (_agentMonitor is not null)
            {
                await _agentMonitor.StartAsync(token).ConfigureAwait(false);
            }

            if (_config.Mirror.Enabled)
            {
                try
                {
                    if (_config.Mirror.ExtensionEnabled)
                    {
                        _vddExtension = new VddExtensionService(
                            message => Write(LogLevel.Information, message));
                        var vdd = VddDriverInstaller.Detect();
                        Write(LogLevel.Information, $"扩展屏：{vdd.Message}");
                    }

                    _mirrorServer = new MirrorStreamServer(
                        _config.Mirror,
                        _diagnostics,
                        message => Write(LogLevel.Information, message),
                        _vddExtension);
                    _mirrorServer.StatusChanged += status =>
                    {
                        if (_lastMirrorState != status.State)
                        {
                            _lastMirrorState = status.State;
                            Write(LogLevel.Information, $"副屏状态：{status.State} · {status.Message}");
                        }
                    };
                    await _mirrorServer.StartAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _diagnostics.Add("Mirror", "MIRROR_START_FAILED", ex.Message, DiagnosticSeverity.Warning);
                    Write(LogLevel.Warning, $"副屏镜像服务启动失败：{ex.Message}");
                    if (_mirrorServer is not null)
                    {
                        await _mirrorServer.DisposeAsync().ConfigureAwait(false);
                        _mirrorServer = null;
                    }
                }
            }
            else
            {
                Write(LogLevel.Information, "副屏镜像已在配置中关闭。");
            }

            var endpoint = (System.Net.IPEndPoint?)server.LocalEndpoint;
            ListeningEndpoint = endpoint is null ? null : $"{endpoint.Address}:{endpoint.Port}";
            ResourceBaseUrl = _resourceServer?.BaseUrl;
            MediaCapability = server.MediaCapability;

            Write(LogLevel.Information, $"伴侣服务已启动，监听 {ListeningEndpoint}（仅本机回环）。");
            if (ResourceBaseUrl is not null)
            {
                Write(LogLevel.Information, $"媒体资源服务：{ResourceBaseUrl}（仅本机回环，经 ADB 反向转发）。");
            }

            if (_mediaCoordinator is null)
            {
                Write(LogLevel.Warning, "未启用媒体源，媒体控制不可用。");
            }

            if (!_config.Agent.Enabled)
            {
                Write(LogLevel.Information, "Agent 监控已在配置中关闭。");
            }
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task StopAsync()
    {
        var server = _server;
        var adbTask = _adbTask;
        var shutdown = _shutdown;

        _server = null;
        _adbTask = null;
        _shutdown = null;
        _lastAdbStatusText = null;

        shutdown?.Cancel();

        if (server is not null)
        {
            try
            {
                await server.StopAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }

        if (adbTask is not null)
        {
            try
            {
                await adbTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_agentMonitor is not null)
        {
            await _agentMonitor.DisposeAsync().ConfigureAwait(false);
            _agentMonitor = null;
        }

        if (_mirrorServer is not null)
        {
            await _mirrorServer.DisposeAsync().ConfigureAwait(false);
            _mirrorServer = null;
        }

        _vddExtension = null;
        _lastMirrorState = null;

        _mediaCoordinator?.Dispose();
        _mediaCoordinator = null;
        _coverCache?.Dispose();
        _coverCache = null;
        _smtcSource?.Dispose();
        _smtcSource = null;
        _onlineLookup?.Dispose();
        _onlineLookup = null;

        if (_resourceServer is not null)
        {
            await _resourceServer.DisposeAsync().ConfigureAwait(false);
            _resourceServer = null;
        }

        _resourceStore = null;
        if (server is not null)
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }

        shutdown?.Dispose();
        ListeningEndpoint = null;
        ResourceBaseUrl = null;
        MediaCapability = null;

        Write(LogLevel.Information, "伴侣服务已停止。");
    }

    public async Task<MediaCommandResult> ExecuteCommandAsync(
        MediaCommandAction action,
        CancellationToken cancellationToken = default)
    {
        var coordinator = _mediaCoordinator;
        if (coordinator is null)
        {
            return new MediaCommandResult(false, "NO_ACTIVE_SOURCE");
        }

        return await coordinator.ExecuteCommandAsync(action, cancellationToken).ConfigureAwait(false);
    }

    public DiagnoseReport CreateReport() =>
        _diagnostics.CreateReport(
            _config,
            _snapshots.Latest,
            _config.Demo,
            LogFilePath,
            _agentMonitor?.Health);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _logger.Dispose();
    }

    private async Task<IMediaSessionSource?> CreateMediaSourceAsync(
        TcpCompanionServer server,
        CancellationToken cancellationToken)
    {
        if (_config.Demo)
        {
            server.MediaCapability = "simulation.v1";
            return new DemoMediaController(_snapshots, server, enabled: true);
        }

        try
        {
            _smtcSource = new SmtcMediaSessionSource(ReportMediaDiagnostic);
            await _smtcSource.StartAsync(cancellationToken).ConfigureAwait(false);
            server.MediaCapability = "media.v1";
            return _smtcSource;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportMediaDiagnostic("SMTC_START_FAILED", $"SMTC 初始化失败：{ex.Message}");
            _smtcSource?.Dispose();
            _smtcSource = null;
            server.MediaCapability = null;
            Write(LogLevel.Warning, "SMTC 不可用，仅保留连接骨架。");
            return null;
        }
    }

    private void ReportMediaDiagnostic(string code, string message)
    {
        _diagnostics.Add("Media", code, message, DiagnosticSeverity.Warning);
        Write(LogLevel.Warning, $"{code}: {message}");
    }

    private void Write(LogLevel level, string message)
    {
        _logger.Log(level, message);
        _log?.Invoke(message);
    }
}
