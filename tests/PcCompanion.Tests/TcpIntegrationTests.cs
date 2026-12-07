using System.Net;
using System.Text.Json;
using PcCompanion.Core.Protocol;

namespace PcCompanion.Tests;

public sealed class TcpIntegrationTests
{
    [Fact]
    public async Task Handshake_ReturnsWelcomeWithAuthoritativeSnapshot()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);

        var welcome = await client.HandshakeAsync(timeout.Token);

        Assert.Equal("welcome", welcome.Type);
        Assert.Equal(ProtocolConstants.Version, welcome.ProtocolVersion);
        Assert.False(string.IsNullOrWhiteSpace(welcome.SessionId));
        Assert.Equal(DateTimeKind.Utc, welcome.ServerTime.Kind);
        Assert.Contains("snapshot.v1", welcome.Capabilities);
        Assert.Contains("heartbeat.v1", welcome.Capabilities);
        Assert.Contains("event.v1", welcome.Capabilities);
        Assert.Contains("simulation.v1", welcome.Capabilities);
        Assert.Equal("ready", welcome.Snapshot.Connection);
        Assert.Equal(MediaPlaybackState.Stopped, welcome.Snapshot.Media.State);
        Assert.Empty(welcome.Snapshot.AgentTasks);
        Assert.Equal(IPAddress.Loopback, harness.Endpoint.Address);
        await TestWait.UntilAsync(() => harness.Server.CurrentSession?.DeviceId == "test-tablet");
    }

    [Fact]
    public async Task VersionMismatch_ReturnsFatalErrorAndCloses()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);

        await client.SendHelloAsync(protocolVersion: 2, cancellationToken: timeout.Token);
        var error = await client.ReadAsync<ErrorMessage>(timeout.Token);

        Assert.Equal("PROTOCOL_VERSION_MISMATCH", error.Code);
        Assert.True(error.Fatal);
        Assert.Empty(await client.ReadUntilEofAsync(timeout.Token));
    }

    [Fact]
    public async Task InvalidJson_ClosesOnlyCurrentConnection()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var invalidClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await invalidClient.SendRawAsync("{not-json}\n", timeout.Token);
        Assert.Empty(await invalidClient.ReadUntilEofAsync(timeout.Token));
        await invalidClient.DisposeAsync();
        await TestWait.UntilAsync(() => harness.Server.CurrentSession is null);

        await using var validClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        var welcome = await validClient.HandshakeAsync(timeout.Token);
        Assert.Equal("welcome", welcome.Type);
    }

    [Fact]
    public async Task Heartbeat_IsSentPeriodically_AndInactivityTimeoutClosesSession()
    {
        await using var harness = await TestServerHarness.StartAsync(
            heartbeatInterval: TimeSpan.FromMilliseconds(100),
            inactivityTimeout: TimeSpan.FromMilliseconds(350));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await client.HandshakeAsync(timeout.Token);

        var first = await client.ReadAsync<HeartbeatMessage>(timeout.Token);
        var second = await client.ReadAsync<HeartbeatMessage>(timeout.Token);
        Assert.Equal("heartbeat", first.Type);
        Assert.Equal("heartbeat", second.Type);
        Assert.True(second.Timestamp >= first.Timestamp);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var remaining = await client.ReadUntilEofAsync(timeout.Token);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(50));
        Assert.All(remaining, line => Assert.Contains("\"type\":\"heartbeat\"", line));
        await TestWait.UntilAsync(() => harness.Server.CurrentSession is null);
        Assert.Contains(harness.Diagnostics.Entries, entry => entry.Code == "HEARTBEAT_TIMEOUT");
    }

    [Fact]
    public async Task DisconnectReconnect_RetainsLatestSnapshot_AndResetsEventSequence()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await firstClient.HandshakeAsync(timeout.Token);

        var playing = await harness.Demo.PlayAsync();
        var pushedSnapshot = await firstClient.ReadAsync<SnapshotMessage>(timeout.Token);
        var firstEvent = await firstClient.ReadAsync<EventMessage>(timeout.Token);
        Assert.Equal(playing.SnapshotId, pushedSnapshot.Snapshot.SnapshotId);
        Assert.Equal(1, firstEvent.Seq);
        await firstClient.DisposeAsync();
        await TestWait.UntilAsync(() => harness.Server.CurrentSession is null);

        await using var secondClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        var welcome = await secondClient.HandshakeAsync(timeout.Token);
        Assert.Equal(playing.SnapshotId, welcome.Snapshot.SnapshotId);
        Assert.Equal(MediaPlaybackState.Playing, welcome.Snapshot.Media.State);

        await harness.Demo.PauseAsync();
        await secondClient.ReadAsync<SnapshotMessage>(timeout.Token);
        var secondEvent = await secondClient.ReadAsync<EventMessage>(timeout.Token);
        Assert.Equal(1, secondEvent.Seq);
    }

    [Fact]
    public async Task DemoMode_EmitsSnapshotAndMediaChangedEventOverRealTcp()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await client.HandshakeAsync(timeout.Token);

        var snapshot = await harness.Demo.PlayAsync();
        var snapshotMessage = await client.ReadAsync<SnapshotMessage>(timeout.Token);
        var eventMessage = await client.ReadAsync<EventMessage>(timeout.Token);

        Assert.Equal("snapshot", snapshotMessage.Type);
        Assert.Equal(snapshot.SnapshotId, snapshotMessage.Snapshot.SnapshotId);
        Assert.Equal("event", eventMessage.Type);
        Assert.Equal("media.changed", eventMessage.EventType);
        Assert.Equal(1, eventMessage.Seq);
        Assert.Equal("playing", eventMessage.Payload.GetProperty("media").GetProperty("state").GetString());
        Assert.Equal("模拟歌曲", eventMessage.Payload.GetProperty("media").GetProperty("title").GetString());

        await harness.Demo.StopAsync();
        await client.ReadAsync<SnapshotMessage>(timeout.Token);
        var stopEvent = await client.ReadAsync<EventMessage>(timeout.Token);
        Assert.Equal(2, stopEvent.Seq);
        Assert.Equal("stopped", stopEvent.Payload.GetProperty("media").GetProperty("state").GetString());
    }

    [Fact]
    public async Task SnapshotUpdatedWithoutSession_IsIncludedInNextWelcome()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var snapshot = await harness.Demo.PlayAsync();
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        var welcome = await client.HandshakeAsync(timeout.Token);

        Assert.Equal(snapshot.SnapshotId, welcome.Snapshot.SnapshotId);
        Assert.Equal(MediaPlaybackState.Playing, welcome.Snapshot.Media.State);
    }

    [Fact]
    public async Task SecondSession_IsRejected_WithoutDisconnectingActiveSession()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var firstClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await firstClient.HandshakeAsync(timeout.Token);

        await using var secondClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        var error = await secondClient.ReadAsync<ErrorMessage>(timeout.Token);
        Assert.Equal("SESSION_ACTIVE", error.Code);
        Assert.True(error.Fatal);

        await harness.Demo.PlayAsync();
        var snapshot = await firstClient.ReadAsync<SnapshotMessage>(timeout.Token);
        var eventMessage = await firstClient.ReadAsync<EventMessage>(timeout.Token);
        Assert.Equal(MediaPlaybackState.Playing, snapshot.Snapshot.Media.State);
        Assert.Equal(1, eventMessage.Seq);
    }

    [Fact]
    public async Task UnknownClientMessage_IsIgnoredAndDiagnosed()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await client.HandshakeAsync(timeout.Token);

        await client.SendRawAsync("{\"type\":\"future.message\",\"unknown\":true}\n", timeout.Token);
        await harness.Demo.PlayAsync();
        var snapshot = await client.ReadAsync<SnapshotMessage>(timeout.Token);

        Assert.Equal(MediaPlaybackState.Playing, snapshot.Snapshot.Media.State);
        await TestWait.UntilAsync(() => harness.Diagnostics.Entries.Any(entry => entry.Code == "UNKNOWN_CLIENT_MESSAGE"));
    }

    [Fact]
    public async Task OversizedLine_ClosesConnection_AndServerRemainsAvailable()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var oversizedClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);

        await oversizedClient.SendRawAsync(new string('a', ProtocolConstants.MaxLineBytes + 1) + "\n", timeout.Token);
        Assert.Empty(await oversizedClient.ReadUntilEofAsync(timeout.Token));
        await oversizedClient.DisposeAsync();
        await TestWait.UntilAsync(() => harness.Server.CurrentSession is null);

        await using var validClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        var welcome = await validClient.HandshakeAsync(timeout.Token);
        Assert.Equal("welcome", welcome.Type);
    }

    [Fact]
    public async Task HandshakeTimeout_ClosesSilentClient()
    {
        await using var harness = await TestServerHarness.StartAsync(handshakeTimeout: TimeSpan.FromMilliseconds(100));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);

        Assert.Empty(await client.ReadUntilEofAsync(timeout.Token));
        await TestWait.UntilAsync(() => harness.Server.CurrentSession is null);
    }

    [Fact]
    public async Task DemoCommand_BeforeHandshake_DoesNotBlockAndUpdatesRetainedSnapshot()
    {
        await using var harness = await TestServerHarness.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var silentClient = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);

        var snapshot = await harness.Demo.PlayAsync().WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(MediaPlaybackState.Playing, snapshot.Media.State);
        Assert.Equal(snapshot.SnapshotId, harness.Snapshots.Latest.SnapshotId);
    }

    [Fact]
    public async Task GracefulShutdown_SendsGoodbyeBeforeClosing()
    {
        using var shutdown = new CancellationTokenSource();
        await using var harness = await TestServerHarness.StartAsync(cancellationToken: shutdown.Token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await LoopbackClient.ConnectAsync(harness.Endpoint, timeout.Token);
        await client.HandshakeAsync(timeout.Token);

        shutdown.Cancel();
        await harness.Server.StopAsync();
        var goodbye = await client.ReadAsync<GoodbyeMessage>(timeout.Token);

        Assert.Equal("goodbye", goodbye.Type);
        Assert.Equal("server_shutdown", goodbye.Reason);
        Assert.Empty(await client.ReadUntilEofAsync(timeout.Token));
    }
}
