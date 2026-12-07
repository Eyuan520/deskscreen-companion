using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PcCompanion.Core.Configuration;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Vdd;

namespace PcCompanion.Core.Mirror;

/// <summary>
/// 副屏视频服务。使用独立端口与主连接完全隔离，仅在平板打开副屏页面时才开始采集与编码。
/// 每帧 H.264 码流带独立序号与关键帧标记，客户端按需丢弃非关键帧以快速起播。
/// </summary>
public sealed class MirrorStreamServer : IAsyncDisposable
{
    private readonly MirrorConfig _config;
    private readonly DiagnosticsStore _diagnostics;
    private readonly Action<string>? _log;
    private readonly VddExtensionService? _extension;
    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<Guid, ClientSession> _clients = new();
    private readonly object _statusGate = new();

    private CancellationTokenSource? _shutdown;
    private Task? _acceptTask;
    private Task? _captureTask;
    private MirrorStatus _status = MirrorStatus.Stopped();
    private MirrorCodecConfig? _codecConfig;
    private bool _started;

    public MirrorStreamServer(
        MirrorConfig config,
        DiagnosticsStore diagnostics,
        Action<string>? log = null,
        VddExtensionService? extension = null)
    {
        _config = config;
        _diagnostics = diagnostics;
        _log = log;
        _extension = extension;
        _listener = new TcpListener(IPAddress.Loopback, config.Port);
    }

    public MirrorStatus Status
    {
        get
        {
            lock (_statusGate)
            {
                return _status;
            }
        }
    }

    public event Action<MirrorStatus>? StatusChanged;

    public int Port => _config.Port;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listener.Start();
        _acceptTask = AcceptLoopAsync(_shutdown.Token);
        SetStatus(new MirrorStatus(
            MirrorState.WaitingForClient,
            "镜像服务已就绪，等待平板连接",
            0, 0, 0, 0, 0, 0, DateTime.UtcNow));
        _log?.Invoke($"副屏镜像服务监听 127.0.0.1:{_config.Port}（仅本机回环，经 ADB 反向隧道）。");
        await Task.CompletedTask.ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        _shutdown?.Cancel();
        try
        {
            _listener.Stop();
        }
        catch (Exception)
        {
            // 已停止。
        }

        foreach (var client in _clients.Values)
        {
            client.Abort();
        }

        _clients.Clear();

        foreach (var task in new[] { _acceptTask, _captureTask })
        {
            if (task is null)
            {
                continue;
            }

            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log?.Invoke($"副屏镜像停止时出现异常：{ex.Message}");
            }
        }

        _acceptTask = null;
        _captureTask = null;
        _shutdown?.Dispose();
        _shutdown = null;
        _codecConfig = null;
        SetStatus(MirrorStatus.Stopped("镜像服务已停止"));
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            client.NoDelay = true;
            _ = HandleClientAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        ClientSession? session = null;
        try
        {
            var stream = client.GetStream();
            var handshake = new byte[MirrorProtocol.HandshakeSize];
            await ReadExactlyAsync(stream, handshake, TimeSpan.FromSeconds(5), cancellationToken)
                .ConfigureAwait(false);
            if (!MirrorProtocol.TryParseHandshake(
                    handshake,
                    out var maxWidth,
                    out var maxHeight,
                    out var flags))
            {
                client.Dispose();
                return;
            }

            var extended = (flags & MirrorProtocol.HandshakeFlagExtended) != 0;
            session = new ClientSession(id, client, stream, maxWidth, extended);
            _clients[id] = session;
            _log?.Invoke($"副屏客户端已连接（{_clients.Count} 个），" +
                         $"{(extended ? "扩展屏" : "镜像")}模式，请求 {maxWidth}x{maxHeight}。");

            if (extended)
            {
                var prepared = _extension?.Prepare(maxWidth, maxHeight, _config.MaxWidth)
                               ?? VddPrepareResult.Failure(
                                   VddErrorCodes.ExtensionDisabled,
                                   "扩展屏已在电脑端关闭，请重新开启后再试。");
                if (!prepared.Ok || prepared.Display is null)
                {
                    _log?.Invoke($"扩展屏准备失败：{prepared.Message}");
                    session.Send(MirrorProtocol.BuildError(prepared.ErrorCode, prepared.Message));
                    await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                    return;
                }

                _log?.Invoke($"扩展屏已就绪：{prepared.Display.DeviceName} " +
                             $"{prepared.Display.Width}x{prepared.Display.Height}@{prepared.Display.RefreshRate}Hz " +
                             $"位置 ({prepared.Display.Left},{prepared.Display.Top})。");
            }

            // 已有编码参数时先补发，客户端可立即初始化解码器。
            var config = _codecConfig;
            if (config is not null)
            {
                session.Send(MirrorProtocol.BuildConfig(config));
                _log?.Invoke($"向新客户端补发编码参数：{config.Width}x{config.Height}。");
            }

            EnsureCaptureLoop();
            await ReadClientInputsAsync(session, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log?.Invoke($"副屏客户端连接异常：{ex.Message}");
        }
        finally
        {
            if (session is not null)
            {
                _clients.TryRemove(id, out _);
                session.Abort();
                _injector?.Release();
                _log?.Invoke($"副屏客户端已断开（剩余 {_clients.Count} 个）。");
            }
            else
            {
                client.Dispose();
            }

            UpdateClientStatus();
        }
    }

    private WindowsInputInjector? _injector;

    private async Task ReadClientInputsAsync(ClientSession session, CancellationToken cancellationToken)
    {
        var stream = session.Stream;
        var buffer = new byte[MirrorProtocol.HandshakeSize];
        _log?.Invoke($"副屏输入通道已启动（{session.ModeText}）。");
        while (!cancellationToken.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"副屏输入读取异常：{ex.Message}");
                return;
            }

            if (read <= 0)
            {
                _log?.Invoke("副屏输入通道已关闭。");
                return;
            }

            var type = buffer[0];
            var size = type == MirrorProtocol.TypeTouch
                ? MirrorProtocol.TouchSize
                : type == MirrorProtocol.TypeScroll
                    ? MirrorProtocol.ScrollSize
                    : 0;
            if (size == 0)
            {
                _log?.Invoke($"副屏输入通道收到未知类型 0x{type:X2}，已关闭。");
                return;
            }

            try
            {
                await ReadExactlyAsync(stream, buffer.AsMemory(1, size - 1), TimeSpan.FromSeconds(2), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }

            if (type == MirrorProtocol.TypeTouch && MirrorProtocol.TryParseTouch(buffer, out var touch))
            {
                if (session.TouchDiagnosticsPrinted < 10)
                {
                    session.TouchDiagnosticsPrinted++;
                    _log?.Invoke($"收到触控：{(touch.Pressed ? "按下" : "抬起")} " +
                                 $"x={touch.X:0.00} y={touch.Y:0.00} " +
                                 $"inputEnabled={_config.InputEnabled} injector={_injector is not null}");
                }

                if (!_config.InputEnabled || _injector is null)
                {
                    continue;
                }

                _injector.Apply(touch);
            }
            else if (type == MirrorProtocol.TypeScroll)
            {
                if (!_config.InputEnabled || _injector is null)
                {
                    continue;
                }

                var delta = BitConverter.ToInt16(buffer, 1);
                _injector.Scroll(delta);
            }
        }
    }

    private void EnsureCaptureLoop()
    {
        if (_captureTask is not null)
        {
            return;
        }

        _captureTask = CaptureLoopAsync(_shutdown?.Token ?? CancellationToken.None);
    }

    private async Task CaptureLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            // 采集失败（如显示拓扑变化、UAC 安全桌面）时保留客户端连接，1 秒后重建采集器重试。
            while (!cancellationToken.IsCancellationRequested && _clients.Count > 0)
            {
                DesktopDuplicator? duplicator = null;
                H264Encoder? encoder = null;
                byte[]? nv12 = null;
                try
                {
                    var targetWidth = _config.MaxWidth;
                    while (!cancellationToken.IsCancellationRequested && _clients.Count > 0)
                    {
                var useVirtual = _clients.Values.Any(client => client.Extended);
                if ((duplicator is not null || encoder is not null) && useVirtual != _capturingVirtual)
                {
                    // 镜像与扩展屏分辨率不同，切换时重建采集器与编码器并重新下发编码参数。
                    duplicator?.Dispose();
                    duplicator = null;
                    encoder?.Dispose();
                    encoder = null;
                    _injector?.Release();
                    _injector = null;
                    _codecConfig = null;
                }

                if (duplicator is null || encoder is null)
                {
                    WindowsInputInjector.EnsureDpiAwareness();
                    if (useVirtual)
                    {
                        var display = _extension?.Current;
                        if (display is null)
                        {
                            throw new InvalidOperationException("虚拟显示器尚未就绪。");
                        }

                        duplicator = DesktopDuplicator.CreateForBounds(
                            display.Left,
                            display.Top,
                            display.Width,
                            display.Height);
                    }
                    else
                    {
                        duplicator = DesktopDuplicator.Create(_config.MonitorIndex);
                    }

                    var (width, height) = BgraToNv12Converter.ComputeTargetSize(
                        duplicator.Width,
                        duplicator.Height,
                        targetWidth);
                    encoder = new H264Encoder(width, height, _config.Fps, _config.BitrateKbps);
                    _injector = new WindowsInputInjector(
                        duplicator.Left,
                        duplicator.Top,
                        duplicator.Width,
                        duplicator.Height);
                    _capturingVirtual = useVirtual;
                    if (_codecConfig is not null &&
                        (_codecConfig.Width != width || _codecConfig.Height != height))
                    {
                        _codecConfig = null;
                    }

                    var modeText = useVirtual ? "扩展屏" : "镜像";
                    _log?.Invoke($"副屏{modeText}开始采集：{duplicator.Width}x{duplicator.Height} → {width}x{height}，" +
                                 $"{_config.Fps}fps，{_config.BitrateKbps}Kbps。");
                    SetStatus(new MirrorStatus(
                        MirrorState.Streaming,
                        useVirtual ? "正在扩展桌面" : "正在镜像",
                        _clients.Count, 0, 0, 0, width, height, DateTime.UtcNow,
                        useVirtual ? MirrorCaptureMode.Extended : MirrorCaptureMode.Mirror));
                }

                var frame = duplicator.TryCapture(CaptureTimeoutMs, out var capturedAt);
                if (frame is null)
                {
                    continue;
                }

                if (_pointerDiagnosticsPrinted < 20 && (duplicator.LastPointerShapeBytes > 0 || duplicator.LastPointerVisible))
                {
                    _pointerDiagnosticsPrinted++;
                    _log?.Invoke($"光标诊断：visible={duplicator.LastPointerVisible} " +
                                 $"shapeBytes={duplicator.LastPointerShapeBytes} " +
                                 $"hasShape={duplicator.HasPointerShape} " +
                                 $"error={duplicator.LastPointerError ?? "-"} " +
                                 $"detail={duplicator.LastPointerDetail ?? "-"}");
                }

                nv12 = BgraToNv12Converter.Convert(
                    frame,
                    duplicator.Width,
                    duplicator.Height,
                    encoder.Width,
                    encoder.Height,
                    nv12);
                var payload = encoder.Encode(nv12);
                if (payload is null || payload.Length == 0)
                {
                    continue;
                }

                var keyFrame = IsKeyFrame(payload);
                if (keyFrame && _codecConfig is null)
                {
                    var extracted = MirrorProtocol.ExtractCodecConfig(payload, encoder.Width, encoder.Height);
                    if (extracted is not null)
                    {
                        _codecConfig = extracted;
                        Broadcast(MirrorProtocol.BuildConfig(extracted));
                        _log?.Invoke($"已下发编码参数：sps={extracted.Sps.Length}B pps={extracted.Pps.Length}B。");
                    }
                    else
                    {
                        _log?.Invoke($"关键帧中未找到 SPS/PPS（{payload.Length}B），客户端将等待下一个关键帧。");
                    }
                }

                var sequence = ++_frameSequence;
                var message = MirrorProtocol.BuildFrame(
                    new MirrorFrame(sequence, keyFrame, capturedAt, payload, encoder.Width, encoder.Height));
                Broadcast(message, keyFrame);

                        _encodedFrames++;
                        _encodedBytes += payload.Length;
                        UpdateStreamingStatus(encoder);
                        await ThrottleAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    var extendedFailure = _capturingVirtual;
                    _diagnostics.Add("Mirror", "MIRROR_CAPTURE_FAILED", ex.Message, DiagnosticSeverity.Warning);
                    _log?.Invoke($"副屏{(extendedFailure ? "扩展屏" : "镜像")}采集失败：{ex}");
                    SetStatus(new MirrorStatus(
                        MirrorState.Error,
                        (extendedFailure ? "扩展屏采集失败：" : "镜像采集失败：") + ex.Message,
                        _clients.Count, 0, 0, 0, 0, 0, DateTime.UtcNow,
                        extendedFailure ? MirrorCaptureMode.Extended : MirrorCaptureMode.Mirror));
                    Broadcast(MirrorProtocol.BuildError(MirrorProtocol.ErrorCaptureUnavailable, ex.Message));
                    try
                    {
                        await Task.Delay(1_000, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
                finally
                {
                    encoder?.Dispose();
                    duplicator?.Dispose();
                    _injector?.Release();
                    _injector = null;
                    _codecConfig = null;
                    _capturingVirtual = false;
                }
            }
        }
        finally
        {
            _captureTask = null;
            if (!cancellationToken.IsCancellationRequested)
            {
                UpdateClientStatus();
            }
        }
    }

    private bool _capturingVirtual;

    private long _frameSequence;
    private long _encodedFrames;
    private long _encodedBytes;
    private int _pointerDiagnosticsPrinted;
    private readonly Stopwatch _fpsWindow = Stopwatch.StartNew();
    private double _lastFps;
    private int _lastBitrateKbps;

    private void UpdateStreamingStatus(H264Encoder encoder)
    {
        if (_fpsWindow.ElapsedMilliseconds < 1000)
        {
            return;
        }

        var elapsed = _fpsWindow.Elapsed.TotalSeconds;
        _lastFps = _encodedFrames / elapsed;
        _lastBitrateKbps = (int)(_encodedBytes * 8 / 1000 / elapsed);
        _encodedFrames = 0;
        _encodedBytes = 0;
        _fpsWindow.Restart();
        var extended = _capturingVirtual;
        SetStatus(new MirrorStatus(
            MirrorState.Streaming,
            extended ? "正在扩展桌面" : "正在镜像",
            _clients.Count,
            _lastFps,
            _lastFps,
            _lastBitrateKbps,
            encoder.Width,
            encoder.Height,
            DateTime.UtcNow,
            extended ? MirrorCaptureMode.Extended : MirrorCaptureMode.Mirror));
    }

    private async Task ThrottleAsync(CancellationToken cancellationToken)
    {
        var intervalMs = 1000.0 / Math.Clamp(_config.Fps, 1, 60);
        var now = _throttleClock.Elapsed.TotalMilliseconds;
        var wait = intervalMs - now;
        if (wait > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(wait), cancellationToken).ConfigureAwait(false);
        }

        _throttleClock.Restart();
    }

    private readonly Stopwatch _throttleClock = Stopwatch.StartNew();

    private void Broadcast(byte[] message, bool keyFrame = false)
    {
        foreach (var client in _clients.Values)
        {
            if (client.NeedsKeyFrame && !keyFrame && message[0] == MirrorProtocol.TypeFrame)
            {
                continue;
            }

            if (keyFrame)
            {
                client.NeedsKeyFrame = false;
            }

            if (!client.Send(message))
            {
                client.Abort();
            }
        }
    }

    private void UpdateClientStatus()
    {
        var count = _clients.Count;
        if (count == 0)
        {
            _extension?.Clear();
            SetStatus(new MirrorStatus(
                MirrorState.WaitingForClient,
                "镜像服务已就绪，等待平板连接",
                0, 0, 0, 0, 0, 0, DateTime.UtcNow));
            return;
        }

        var current = Status;
        SetStatus(current with { Clients = count, TimestampUtc = DateTime.UtcNow });
    }

    private void SetStatus(MirrorStatus status)
    {
        lock (_statusGate)
        {
            _status = status;
        }

        StatusChanged?.Invoke(status);
    }

    private static bool IsKeyFrame(ReadOnlySpan<byte> annexB)
    {
        // 查找 IDR（nal type 5）。SPS/PPS 通常与 IDR 出现在同一个访问单元。
        var index = 0;
        while (index + 4 < annexB.Length)
        {
            if (annexB[index] == 0 && annexB[index + 1] == 0 && annexB[index + 2] == 1)
            {
                var nalType = annexB[index + 3] & 0x1F;
                if (nalType == 5)
                {
                    return true;
                }

                index += 3;
            }
            else
            {
                index++;
            }
        }

        return false;
    }

    private static async Task ReadExactlyAsync(
        NetworkStream stream,
        Memory<byte> buffer,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer[read..], timeoutCts.Token).ConfigureAwait(false);
            if (count <= 0)
            {
                throw new IOException("连接已关闭");
            }

            read += count;
        }
    }

    private const int CaptureTimeoutMs = 8;

    private sealed class ClientSession
    {
        private readonly object _writeLock = new();

        public ClientSession(Guid id, TcpClient client, NetworkStream stream, int maxWidth, bool extended)
        {
            Id = id;
            Client = client;
            Stream = stream;
            MaxWidth = maxWidth;
            Extended = extended;
            Stream.WriteTimeout = SendTimeoutMs;
        }

        public Guid Id { get; }

        public TcpClient Client { get; }

        public NetworkStream Stream { get; }

        public int MaxWidth { get; }

        public bool Extended { get; }

        public string ModeText => Extended ? "扩展屏" : "镜像";

        public bool NeedsKeyFrame { get; set; } = true;

        public int TouchDiagnosticsPrinted { get; set; }

        /// <summary>
        /// 同步有序写入。配置消息与关键帧不能丢，因此不使用有界队列，
        /// 由调用方（采集循环）串行写入，慢客户端会在此超时并被断开。
        /// </summary>
        public bool Send(byte[] message)
        {
            if (message.Length > MaxMessageBytes)
            {
                return true;
            }

            try
            {
                lock (_writeLock)
                {
                    Stream.Write(message, 0, message.Length);
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void Abort()
        {
            try
            {
                Stream.Close();
            }
            catch (Exception)
            {
                // 已关闭。
            }

            Client.Dispose();
        }

        private const int SendTimeoutMs = 400;
        private const int MaxMessageBytes = 16 * 1024 * 1024;
    }
}

