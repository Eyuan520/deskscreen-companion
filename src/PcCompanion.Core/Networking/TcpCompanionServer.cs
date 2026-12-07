using System.Net;
using System.Net.Sockets;
using PcCompanion.Core.Agents;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Logging;
using PcCompanion.Core.Media;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Core.Networking;

public sealed class TcpCompanionServer : ISnapshotBroadcaster, IAgentEventBroadcaster, IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly SnapshotStore _snapshots;
    private readonly DiagnosticsStore _diagnostics;
    private readonly RollingFileLogger _logger;
    private readonly TcpServerOptions _options;
    private readonly object _gate = new();
    private CancellationTokenSource? _acceptCancellation;
    private CancellationTokenSource? _sessionCancellation;
    private Task? _acceptTask;
    private Task? _sessionTask;
    private SessionConnection? _activeSession;
    private bool _started;
    private bool _stopping;

    public TcpCompanionServer(
        SnapshotStore snapshots,
        DiagnosticsStore diagnostics,
        RollingFileLogger logger,
        TcpServerOptions options)
    {
        _snapshots = snapshots;
        _diagnostics = diagnostics;
        _logger = logger;
        _options = options;
        _listener = new TcpListener(IPAddress.Loopback, options.Port);
    }

    public EndPoint? LocalEndpoint => _listener.LocalEndpoint;

    public MediaCoordinator? MediaCoordinator { get; set; }
    public string? MediaCapability { get; set; } = "simulation.v1";
    public bool AgentCapabilityEnabled { get; set; } = true;

    public SessionStatus? CurrentSession
    {
        get
        {
            lock (_gate)
            {
                return _activeSession?.Status;
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("Server is already started.");
        }

        _started = true;
        _stopping = false;
        _acceptCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _sessionCancellation = new CancellationTokenSource();
        _listener.Start();
        var endpoint = (IPEndPoint)_listener.LocalEndpoint;
        _logger.Log(LogLevel.Information, $"TCP server listening on {endpoint.Address}:{endpoint.Port} (loopback only).");
        _acceptTask = AcceptLoopAsync(_acceptCancellation.Token);
        return Task.CompletedTask;
    }

    public async Task BroadcastMediaChangedAsync(StateSnapshot snapshot)
    {
        SessionConnection? session;
        lock (_gate)
        {
            session = _activeSession;
        }

        if (session is null)
        {
            return;
        }

        try
        {
            await session.BroadcastMediaChangedAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _logger.Log(LogLevel.Warning, $"Failed to publish media change: {ex.Message}");
            session.Abort();
        }
    }

    public async Task BroadcastAgentChangedAsync(StateSnapshot snapshot, AgentTaskChange change)
    {
        SessionConnection? session;
        lock (_gate)
        {
            session = _activeSession;
        }

        if (session is null)
        {
            return;
        }

        try
        {
            await session.BroadcastAgentChangedAsync(snapshot, change, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _logger.Log(LogLevel.Warning, $"Failed to publish agent change: {ex.Message}");
            session.Abort();
        }
    }

    public async Task BroadcastAgentStateAsync(StateSnapshot snapshot)
    {
        SessionConnection? session;
        lock (_gate)
        {
            session = _activeSession;
        }

        if (session is null)
        {
            return;
        }

        try
        {
            await session.BroadcastAgentStateAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _logger.Log(LogLevel.Warning, $"Failed to publish agent state: {ex.Message}");
            session.Abort();
        }
    }

    public async Task StopAsync()
    {
        if (!_started || _stopping)
        {
            return;
        }

        _stopping = true;
        _acceptCancellation?.Cancel();
        _listener.Stop();

        SessionConnection? session;
        Task? sessionTask;
        Task? acceptTask;
        lock (_gate)
        {
            session = _activeSession;
            sessionTask = _sessionTask;
            acceptTask = _acceptTask;
        }

        if (session is not null)
        {
            await session.SendGoodbyeBestEffortAsync("server_shutdown").ConfigureAwait(false);
        }

        _sessionCancellation?.Cancel();
        session?.Abort();

        if (acceptTask is not null)
        {
            await ObserveShutdownAsync(acceptTask).ConfigureAwait(false);
        }

        if (sessionTask is not null)
        {
            await ObserveShutdownAsync(sessionTask).ConfigureAwait(false);
        }

        lock (_gate)
        {
            if (ReferenceEquals(_activeSession, session))
            {
                _activeSession = null;
                _sessionTask = null;
            }
        }

        _logger.Log(LogLevel.Information, "TCP server stopped.");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _acceptCancellation?.Dispose();
        _sessionCancellation?.Dispose();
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
            catch (SocketException) when (_stopping)
            {
                return;
            }
            catch (ObjectDisposedException) when (_stopping)
            {
                return;
            }

            client.NoDelay = true;
            SessionConnection? session;
            lock (_gate)
            {
                if (_stopping || _activeSession is not null)
                {
                    session = null;
                }
                else
                {
                    session = new SessionConnection(
                        Guid.NewGuid().ToString("N"),
                        _snapshots,
                        _diagnostics,
                        _logger,
                        _options,
                        MediaCoordinator,
                        ProtocolConstants.CreateServerCapabilities(MediaCapability, AgentCapabilityEnabled));
                    _activeSession = session;
                    _sessionTask = RunSessionAsync(session, client, _sessionCancellation?.Token ?? cancellationToken);
                }
            }

            if (session is null)
            {
                await RejectAsync(client).ConfigureAwait(false);
            }
        }
    }

    private async Task RunSessionAsync(SessionConnection session, TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            await session.RunAsync(client, endpoint, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            client.Dispose();
            lock (_gate)
            {
                if (ReferenceEquals(_activeSession, session))
                {
                    _activeSession = null;
                    _sessionTask = null;
                }
            }
        }
    }

    private async Task RejectAsync(TcpClient client)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var stream = client.GetStream();
            var error = new ErrorMessage(
                "error",
                "SESSION_ACTIVE",
                "Another tablet session is already active.",
                true);
            await stream.WriteAsync(JsonLineCodec.Encode(error), timeout.Token).ConfigureAwait(false);
            _diagnostics.Add(
                "Connection",
                "SESSION_ACTIVE",
                "Rejected a second connection because one session is already active.",
                DiagnosticSeverity.Warning);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            client.Dispose();
        }
    }

    private static async Task ObserveShutdownAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }
}
