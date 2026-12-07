using System.Net;
using System.Net.Sockets;
using System.Text;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Logging;
using PcCompanion.Core.Networking;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;
using PcCompanion.Core.Transport;

namespace PcCompanion.Tests;

internal sealed class TestServerHarness : IAsyncDisposable
{
    private readonly RollingFileLogger _logger;

    private TestServerHarness(
        string tempDirectory,
        RollingFileLogger logger,
        DiagnosticsStore diagnostics,
        SnapshotStore snapshots,
        TcpCompanionServer server,
        bool demo)
    {
        TempDirectory = tempDirectory;
        _logger = logger;
        Diagnostics = diagnostics;
        Snapshots = snapshots;
        Server = server;
        Demo = new DemoMediaController(snapshots, server, demo);
    }

    public string TempDirectory { get; }
    public DiagnosticsStore Diagnostics { get; }
    public SnapshotStore Snapshots { get; }
    public TcpCompanionServer Server { get; }
    public DemoMediaController Demo { get; }
    public IPEndPoint Endpoint => (IPEndPoint)Server.LocalEndpoint!;

    public static async Task<TestServerHarness> StartAsync(
        bool demo = true,
        TimeSpan? heartbeatInterval = null,
        TimeSpan? inactivityTimeout = null,
        TimeSpan? handshakeTimeout = null,
        CancellationToken cancellationToken = default)
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "PcCompanion.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        var logger = new RollingFileLogger(Path.Combine(tempDirectory, "pc-companion.log"));
        var diagnostics = new DiagnosticsStore();
        var snapshots = new SnapshotStore();
        var server = new TcpCompanionServer(
            snapshots,
            diagnostics,
            logger,
            new TcpServerOptions(
                0,
                heartbeatInterval ?? TimeSpan.FromSeconds(5),
                inactivityTimeout ?? TimeSpan.FromSeconds(10),
                handshakeTimeout ?? TimeSpan.FromSeconds(2)));
        await server.StartAsync(cancellationToken);
        return new TestServerHarness(tempDirectory, logger, diagnostics, snapshots, server, demo);
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        _logger.Dispose();
        try
        {
            Directory.Delete(TempDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal sealed class LoopbackClient : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly JsonLineReader _reader;

    private LoopbackClient(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
        _reader = new JsonLineReader(_stream);
    }

    public static async Task<LoopbackClient> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken = default)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(endpoint, cancellationToken);
            return new LoopbackClient(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public Task SendHelloAsync(
        int protocolVersion = ProtocolConstants.Version,
        string deviceId = "test-tablet",
        CancellationToken cancellationToken = default)
    {
        return SendAsync(new
        {
            type = "hello",
            protocolVersion,
            deviceId,
            client = "android",
            appVersion = "0.1.0",
            capabilities = new[] { "snapshot.v1", "heartbeat.v1", "event.v1" }
        }, cancellationToken);
    }

    public Task SendHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync(new { type = "heartbeat", timestamp = DateTime.UtcNow }, cancellationToken);
    }

    public async Task<WelcomeMessage> HandshakeAsync(CancellationToken cancellationToken = default)
    {
        await SendHelloAsync(cancellationToken: cancellationToken);
        return await ReadAsync<WelcomeMessage>(cancellationToken);
    }

    public Task SendAsync<T>(T message, CancellationToken cancellationToken = default)
    {
        return _stream.WriteAsync(JsonLineCodec.Encode(message), cancellationToken).AsTask();
    }

    public Task SendRawAsync(string text, CancellationToken cancellationToken = default)
    {
        return _stream.WriteAsync(Encoding.UTF8.GetBytes(text), cancellationToken).AsTask();
    }

    public async Task<string?> ReadLineAsync(CancellationToken cancellationToken = default)
    {
        return await _reader.ReadLineAsync(cancellationToken);
    }

    public async Task<T> ReadAsync<T>(CancellationToken cancellationToken = default)
    {
        var line = await _reader.ReadLineAsync(cancellationToken);
        if (line is null)
        {
            throw new EndOfStreamException("The server closed the connection.");
        }

        return JsonLineCodec.Decode<T>(Encoding.UTF8.GetBytes(line));
    }

    public async Task<List<string>> ReadUntilEofAsync(CancellationToken cancellationToken = default)
    {
        var lines = new List<string>();
        try
        {
            while (await _reader.ReadLineAsync(cancellationToken) is { } line)
            {
                lines.Add(line);
            }
        }
        catch (SocketException)
        {
        }

        return lines;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await Task.CompletedTask;
    }
}

internal static class TestWait
{
    public static async Task UntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(3));
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not met before the timeout.");
            }

            await Task.Delay(20);
        }
    }
}
