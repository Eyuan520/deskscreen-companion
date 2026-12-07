using System.Net.Sockets;
using System.Text.Json;
using PcCompanion.Core.Agents;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Logging;
using PcCompanion.Core.Media;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;
using PcCompanion.Core.Transport;

namespace PcCompanion.Core.Networking;

internal sealed class SessionConnection
{
    private readonly string _sessionId;
    private readonly SnapshotStore _snapshots;
    private readonly DiagnosticsStore _diagnostics;
    private readonly RollingFileLogger _logger;
    private readonly TcpServerOptions _options;
    private readonly MediaCoordinator? _media;
    private readonly IReadOnlyList<string> _capabilities;
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private NetworkStream? _stream;
    private long _seq;
    private SessionStatus? _status;

    public SessionConnection(
        string sessionId,
        SnapshotStore snapshots,
        DiagnosticsStore diagnostics,
        RollingFileLogger logger,
        TcpServerOptions options,
        MediaCoordinator? media = null,
        IReadOnlyList<string>? capabilities = null)
    {
        _sessionId = sessionId;
        _snapshots = snapshots;
        _diagnostics = diagnostics;
        _logger = logger;
        _options = options;
        _media = media;
        _capabilities = capabilities ?? ProtocolConstants.CreateServerCapabilities(media is null ? null : "media.v1");
    }

    public SessionStatus? Status => _status;

    public async Task RunAsync(TcpClient client, string remoteEndpoint, CancellationToken cancellationToken)
    {
        try
        {
            _stream = client.GetStream();
            var reader = new JsonLineReader(_stream);
            if (!await HandshakeAsync(reader, remoteEndpoint, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var receiveTask = ReceiveLoopAsync(reader, sessionCancellation.Token);
            var heartbeatTask = HeartbeatLoopAsync(sessionCancellation.Token);
            try
            {
                await Task.WhenAny(receiveTask, heartbeatTask).ConfigureAwait(false);
            }
            finally
            {
                sessionCancellation.Cancel();
                try
                {
                    await Task.WhenAll(receiveTask, heartbeatTask).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (sessionCancellation.IsCancellationRequested)
                {
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or ProtocolException)
        {
            _logger.Log(LogLevel.Warning, $"Session {_sessionId} closed: {ex.Message}");
        }
        finally
        {
            _ready.TrySetResult(false);
            if (_status is not null)
            {
                _diagnostics.SetSessionStatus(_status with { Active = false });
            }
        }
    }

    public async Task BroadcastMediaChangedAsync(StateSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!_ready.Task.IsCompletedSuccessfully || !_ready.Task.Result)
        {
            return;
        }

        var eventMessage = new EventMessage(
            "event",
            Interlocked.Increment(ref _seq),
            "media.changed",
            DateTime.UtcNow,
            JsonSerializer.SerializeToElement(new { media = snapshot.Media }, ProtocolJson.Options));

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stream = _stream ?? throw new InvalidOperationException("Session stream is not available.");
            await stream.WriteAsync(JsonLineCodec.Encode(new SnapshotMessage("snapshot", snapshot)), cancellationToken)
                .ConfigureAwait(false);
            await stream.WriteAsync(JsonLineCodec.Encode(eventMessage), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task BroadcastAgentChangedAsync(
        StateSnapshot snapshot,
        AgentTaskChange change,
        CancellationToken cancellationToken)
    {
        if (!_ready.Task.IsCompletedSuccessfully || !_ready.Task.Result)
        {
            return;
        }

        var eventMessage = new EventMessage(
            "event",
            Interlocked.Increment(ref _seq),
            "agent.task.changed",
            DateTime.UtcNow,
            JsonSerializer.SerializeToElement(
                new AgentTaskChangedPayload(change.Change, change.Task),
                ProtocolJson.Options));

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stream = _stream ?? throw new InvalidOperationException("Session stream is not available.");
            await stream.WriteAsync(JsonLineCodec.Encode(new SnapshotMessage("snapshot", snapshot)), cancellationToken)
                .ConfigureAwait(false);
            await stream.WriteAsync(JsonLineCodec.Encode(eventMessage), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task BroadcastAgentStateAsync(StateSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!_ready.Task.IsCompletedSuccessfully || !_ready.Task.Result)
        {
            return;
        }

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stream = _stream ?? throw new InvalidOperationException("Session stream is not available.");
            await stream.WriteAsync(JsonLineCodec.Encode(new SnapshotMessage("snapshot", snapshot)), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task SendGoodbyeBestEffortAsync(string reason)
    {
        if (!_ready.Task.IsCompletedSuccessfully || !_ready.Task.Result)
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await SendAsync(new GoodbyeMessage("goodbye", reason), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    public void Abort()
    {
        try
        {
            _stream?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    private async Task<bool> HandshakeAsync(JsonLineReader reader, string remoteEndpoint, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.HandshakePeriod);
        string? line;
        try
        {
            line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.Log(LogLevel.Warning, "Session handshake timed out.");
            return false;
        }

        if (line is null)
        {
            return false;
        }

        if (!JsonLineCodec.TryReadHello(line, out var hello, out var error))
        {
            _diagnostics.Add("Protocol", error!.Code, error.Message, DiagnosticSeverity.Warning);
            _logger.Log(LogLevel.Warning, $"Handshake rejected: {error.Code}: {error.Message}");
            if (error.Code == "PROTOCOL_VERSION_MISMATCH")
            {
                await SendAsync(new ErrorMessage("error", error.Code, error.Message, true), cancellationToken)
                    .ConfigureAwait(false);
            }

            return false;
        }

        var now = DateTime.UtcNow;
        _status = new SessionStatus(
            _sessionId,
            hello!.DeviceId,
            remoteEndpoint,
            true,
            now,
            now);
        var welcome = new WelcomeMessage(
            "welcome",
            ProtocolConstants.Version,
            _sessionId,
            now,
            _capabilities,
            _snapshots.Latest);
        await SendAsync(welcome, cancellationToken).ConfigureAwait(false);
        _ready.TrySetResult(true);
        _logger.Log(LogLevel.Information, $"Session {_sessionId} handshaken with {hello.DeviceId} ({hello.Client}).");
        return true;
    }

    private async Task ReceiveLoopAsync(JsonLineReader reader, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.InactivityPeriod);
            string? line;
            try
            {
                line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _diagnostics.Add(
                    "Connection",
                    "HEARTBEAT_TIMEOUT",
                    $"Session {_sessionId} exceeded {_options.InactivityPeriod.TotalSeconds:0.##}s without a client message.",
                    DiagnosticSeverity.Warning);
                _logger.Log(LogLevel.Warning, $"Session {_sessionId} heartbeat timed out.");
                return;
            }

            if (line is null)
            {
                return;
            }

            if (_status is not null)
            {
                _status = _status with { LastMessageAtUtc = DateTime.UtcNow };
                _diagnostics.SetSessionStatus(_status);
            }

            if (!JsonLineCodec.TryReadClientType(line, out var type, out var error))
            {
                _diagnostics.Add("Protocol", error!.Code, error.Message, DiagnosticSeverity.Warning);
                throw error;
            }

            if (type == "heartbeat")
            {
                continue;
            }

            if (type == "media.command")
            {
                await HandleMediaCommandAsync(line, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (type == "cover.request")
            {
                await HandleCoverRequestAsync(line, cancellationToken).ConfigureAwait(false);
                continue;
            }

            _diagnostics.Add(
                "Protocol",
                "UNKNOWN_CLIENT_MESSAGE",
                $"Ignored unsupported client message type '{type}'.",
                DiagnosticSeverity.Warning);
        }
    }

    private async Task HandleMediaCommandAsync(string line, CancellationToken cancellationToken)
    {
        MediaCommandMessage? command;
        try
        {
            command = JsonSerializer.Deserialize<MediaCommandMessage>(line, ProtocolJson.Options);
        }
        catch (JsonException ex)
        {
            _diagnostics.Add("Protocol", "INVALID_MEDIA_COMMAND", ex.Message, DiagnosticSeverity.Warning);
            return;
        }

        if (command is null || string.IsNullOrWhiteSpace(command.RequestId) || string.IsNullOrWhiteSpace(command.Action))
        {
            _diagnostics.Add(
                "Protocol",
                "INVALID_MEDIA_COMMAND",
                "media.command requires non-empty requestId and action values.",
                DiagnosticSeverity.Warning);
            return;
        }

        if (!TryParseAction(command.Action, out var action))
        {
            await SendEventAsync(
                "media.command.result",
                new { requestId = command.RequestId, action = command.Action, ok = false, errorCode = "UNSUPPORTED" },
                cancellationToken).ConfigureAwait(false);
            return;
        }

        MediaCommandResult result;
        try
        {
            result = _media is null
                ? new MediaCommandResult(false, "NO_ACTIVE_SOURCE")
                : await _media.ExecuteCommandAsync(action, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Warning, $"Media command '{command.Action}' failed: {ex.Message}");
            result = new MediaCommandResult(false, "MEDIA_SOURCE_ERROR");
        }

        await SendEventAsync(
            "media.command.result",
            new { requestId = command.RequestId, action = command.Action, ok = result.Ok, errorCode = result.ErrorCode },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleCoverRequestAsync(string line, CancellationToken cancellationToken)
    {
        CoverRequestMessage? request;
        try
        {
            request = JsonSerializer.Deserialize<CoverRequestMessage>(line, ProtocolJson.Options);
        }
        catch (JsonException ex)
        {
            _diagnostics.Add("Protocol", "INVALID_COVER_REQUEST", ex.Message, DiagnosticSeverity.Warning);
            return;
        }

        if (request is null || !CoverCache.IsValidCoverId(request.CoverId))
        {
            _diagnostics.Add(
                "Protocol",
                "INVALID_COVER_REQUEST",
                "cover.request requires a SHA-256 coverId.",
                DiagnosticSeverity.Warning);
            return;
        }

        MediaCoverMessage? cover = null;
        if (_media is not null)
        {
            try
            {
                cover = await _media.GetCoverAsync(request.CoverId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, $"Cover request failed: {ex.Message}");
            }
        }

        if (cover is null)
        {
            _diagnostics.Add("Media", "COVER_NOT_FOUND", $"Cover '{request.CoverId}' was not found.", DiagnosticSeverity.Warning);
            await SendAsync(
                new ErrorMessage("error", "COVER_NOT_FOUND", "The requested cover was not found.", false),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        foreach (var chunk in MediaCoverChunker.Split(cover))
        {
            await SendAsync(chunk, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendEventAsync(string eventType, object payload, CancellationToken cancellationToken)
    {
        await SendAsync(
            new EventMessage(
                "event",
                Interlocked.Increment(ref _seq),
                eventType,
                DateTime.UtcNow,
                JsonSerializer.SerializeToElement(payload, ProtocolJson.Options)),
            cancellationToken).ConfigureAwait(false);
    }

    private static bool TryParseAction(string value, out MediaCommandAction action)
    {
        switch (value.ToLowerInvariant())
        {
            case "play":
                action = MediaCommandAction.Play;
                return true;
            case "pause":
                action = MediaCommandAction.Pause;
                return true;
            case "stop":
                action = MediaCommandAction.Stop;
                return true;
            case "next":
                action = MediaCommandAction.Next;
                return true;
            case "previous":
                action = MediaCommandAction.Previous;
                return true;
            default:
                action = default;
                return false;
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_options.HeartbeatPeriod);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            await SendAsync(new HeartbeatMessage("heartbeat", DateTime.UtcNow), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendAsync<T>(T message, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stream = _stream ?? throw new InvalidOperationException("Session stream is not available.");
            await stream.WriteAsync(JsonLineCodec.Encode(message), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
