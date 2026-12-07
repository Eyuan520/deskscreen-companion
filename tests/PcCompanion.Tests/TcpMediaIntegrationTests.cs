using System.Net;
using System.Text;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Logging;
using PcCompanion.Core.Media;
using PcCompanion.Core.Networking;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Tests;

public sealed class TcpMediaIntegrationTests
{
    [Fact]
    public async Task Welcome_AdvertisesRealMediaCapability()
    {
        await using var harness = await MediaServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);

        var welcome = await HandshakeAsync(client, timeout.Token);

        Assert.Contains("media.v1", welcome.Capabilities);
        Assert.DoesNotContain("simulation.v1", welcome.Capabilities);
        Assert.Contains("snapshot.v1", welcome.Capabilities);
        Assert.Contains("heartbeat.v1", welcome.Capabilities);
        Assert.Contains("event.v1", welcome.Capabilities);
    }

    [Fact]
    public async Task MediaCommand_EmitsResultEvent_AndPublishesNewSnapshot()
    {
        await using var harness = await MediaServerHarness.StartAsync(withCover: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await HandshakeAsync(client, timeout.Token);

        await client.SendAsync(new MediaCommandMessage("request-1", "play"), timeout.Token);
        var result = await client.ReadAsync<EventMessage>(timeout.Token);
        var snapshot = await client.ReadAsync<SnapshotMessage>(timeout.Token);
        var changed = await client.ReadAsync<EventMessage>(timeout.Token);

        Assert.Equal("media.command.result", result.EventType);
        Assert.Equal("request-1", result.Payload.GetProperty("requestId").GetString());
        Assert.Equal("play", result.Payload.GetProperty("action").GetString());
        Assert.True(result.Payload.GetProperty("ok").GetBoolean());
        Assert.Equal(MediaPlaybackState.Playing, snapshot.Snapshot.Media.State);
        Assert.Equal("media.changed", changed.EventType);
        Assert.Equal(("player-a", MediaCommandAction.Play), Assert.Single(harness.Source.Commands));
    }

    [Fact]
    public async Task CoverRequest_ReturnsOrderedJpegChunks_WithinFrameLimit_WithMatchingHash()
    {
        await using var harness = await MediaServerHarness.StartAsync(coverWidth: 1200, coverHeight: 800);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await HandshakeAsync(client, timeout.Token);
        var coverId = harness.Snapshots.Latest.Media.CoverId;
        Assert.NotNull(coverId);

        await client.SendAsync(new CoverRequestMessage(coverId!), timeout.Token);
        var chunks = new List<MediaCoverMessage>();
        MediaCoverMessage chunk;
        do
        {
            var line = await client.ReadLineAsync(timeout.Token);
            Assert.NotNull(line);
            Assert.True(Encoding.UTF8.GetByteCount(line!) < ProtocolConstants.MaxLineBytes);
            chunk = JsonLineCodec.Decode<MediaCoverMessage>(Encoding.UTF8.GetBytes(line));
            chunks.Add(chunk);
        }
        while (chunk.ChunkIndex + 1 < chunk.ChunkCount);

        Assert.True(chunks.Count > 1);
        Assert.Equal(chunks, chunks.OrderBy(item => item.ChunkIndex));
        Assert.All(chunks, item =>
        {
            Assert.Equal("media.cover", item.Type);
            Assert.Equal(coverId, item.CoverId);
            Assert.Equal("image/jpeg", item.MimeType);
            Assert.Equal(chunks[0].Width, item.Width);
            Assert.Equal(chunks[0].Height, item.Height);
            Assert.Equal(chunks[0].TotalBytes, item.TotalBytes);
            Assert.Equal(chunks.Count, item.ChunkCount);
            Assert.InRange(Convert.FromBase64String(item.DataBase64).Length, 1, MediaCoverChunker.MaxChunkBytes);
        });
        Assert.InRange(chunks[0].Width, 1, CoverTranscoder.MaxDimension);
        Assert.InRange(chunks[0].Height, 1, CoverTranscoder.MaxDimension);
        var bytes = chunks.SelectMany(item => Convert.FromBase64String(item.DataBase64)).ToArray();
        Assert.Equal(chunks[0].TotalBytes, bytes.Length);
        Assert.True(bytes.Length <= CoverTranscoder.MaxBytes);
        Assert.Equal(coverId, CoverCache.ComputeCoverId(bytes));
        Assert.Equal(coverId, harness.Snapshots.Latest.Media.CoverId);
    }

    [Fact]
    public async Task MissingCover_ReturnsNonFatalError_AndKeepsSessionAlive()
    {
        await using var harness = await MediaServerHarness.StartAsync(withCover: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await HandshakeAsync(client, timeout.Token);

        await client.SendAsync(new CoverRequestMessage(new string('0', 64)), timeout.Token);
        var error = await client.ReadAsync<ErrorMessage>(timeout.Token);

        Assert.Equal("COVER_NOT_FOUND", error.Code);
        Assert.False(error.Fatal);
        await client.SendHeartbeatAsync(timeout.Token);
        Assert.NotNull(harness.Server.CurrentSession);
    }

    [Fact]
    public async Task NoActiveSession_CommandReturnsNoActiveSource()
    {
        await using var harness = await MediaServerHarness.StartAsync(withCover: false, withSession: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await HandshakeAsync(client, timeout.Token);

        await client.SendAsync(new MediaCommandMessage("request-2", "pause"), timeout.Token);
        var result = await client.ReadAsync<EventMessage>(timeout.Token);

        Assert.Equal("media.command.result", result.EventType);
        Assert.False(result.Payload.GetProperty("ok").GetBoolean());
        Assert.Equal("NO_ACTIVE_SOURCE", result.Payload.GetProperty("errorCode").GetString());
    }

    private static async Task<WelcomeMessage> HandshakeAsync(LoopbackClient client, CancellationToken cancellationToken)
    {
        await client.SendAsync(new
        {
            type = "hello",
            protocolVersion = ProtocolConstants.Version,
            deviceId = "media-tablet",
            client = "android",
            appVersion = "0.2.0",
            capabilities = new[] { "snapshot.v1", "heartbeat.v1", "event.v1", "media.v1" }
        }, cancellationToken);
        return await client.ReadAsync<WelcomeMessage>(cancellationToken);
    }

    private sealed class MediaServerHarness : IAsyncDisposable
    {
        private readonly string _directory;
        private readonly RollingFileLogger _logger;
        private readonly CoverCache _covers;
        private readonly MediaCoordinator _coordinator;

        private MediaServerHarness(
            string directory,
            RollingFileLogger logger,
            CoverCache covers,
            MediaCoordinator coordinator,
            FakeMediaSessionSource source,
            SnapshotStore snapshots,
            TcpCompanionServer server)
        {
            _directory = directory;
            _logger = logger;
            _covers = covers;
            _coordinator = coordinator;
            Source = source;
            Snapshots = snapshots;
            Server = server;
        }

        public FakeMediaSessionSource Source { get; }
        public SnapshotStore Snapshots { get; }
        public TcpCompanionServer Server { get; }
        public IPEndPoint Endpoint => (IPEndPoint)Server.LocalEndpoint!;

        public static async Task<MediaServerHarness> StartAsync(
            bool withCover = true,
            bool withSession = true,
            int coverWidth = 500,
            int coverHeight = 400)
        {
            var directory = Path.Combine(Path.GetTempPath(), "PcCompanion.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var logger = new RollingFileLogger(Path.Combine(directory, "pc-companion.log"));
            var diagnostics = new DiagnosticsStore();
            var snapshots = new SnapshotStore();
            var source = new FakeMediaSessionSource();
            if (withSession)
            {
                source.SetSessions(MediaTestData.Session(
                    state: MediaPlaybackState.Paused,
                    thumbnail: withCover ? MediaTestData.CreatePng(coverWidth, coverHeight, seed: 23) : null));
            }

            var covers = new CoverCache(Path.Combine(directory, "covers"));
            var server = new TcpCompanionServer(
                snapshots,
                diagnostics,
                logger,
                new TcpServerOptions(0, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2)));
            var coordinator = new MediaCoordinator(source, snapshots, server, covers);
            server.MediaCoordinator = coordinator;
            server.MediaCapability = "media.v1";
            await coordinator.StartAsync();
            await TestWait.UntilAsync(
                () => snapshots.Latest.SnapshotId != "1" && (!withCover || snapshots.Latest.Media.CoverId is not null),
                TimeSpan.FromSeconds(5));
            await server.StartAsync();
            return new MediaServerHarness(directory, logger, covers, coordinator, source, snapshots, server);
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            _coordinator.Dispose();
            _covers.Dispose();
            _logger.Dispose();
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
