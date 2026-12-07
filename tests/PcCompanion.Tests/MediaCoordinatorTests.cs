using PcCompanion.Core.Media;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Tests;

public sealed class MediaCoordinatorTests
{
    [Fact]
    public async Task StateChanges_AreDebouncedFor150Milliseconds()
    {
        var clock = new ManualTimeProvider();
        var source = new FakeMediaSessionSource(sessions: new[] { MediaTestData.Session(state: MediaPlaybackState.Stopped, observedAt: clock.GetUtcNow()) });
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(source, new SnapshotStore(), broadcaster, cache, timeProvider: clock);
        await coordinator.StartAsync();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count >= 1);
        broadcaster.Clear();

        source.SetSessions(MediaTestData.Session(state: MediaPlaybackState.Playing, observedAt: clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromMilliseconds(149));
        Assert.Empty(broadcaster.Snapshots);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count > 0);
        Assert.Equal(MediaPlaybackState.Playing, broadcaster.Snapshots[0].Media.State);
    }

    [Fact]
    public async Task MetadataChanges_AreDebouncedFor250Milliseconds()
    {
        var clock = new ManualTimeProvider();
        var source = new FakeMediaSessionSource(sessions: new[] { MediaTestData.Session(title: "Before", observedAt: clock.GetUtcNow()) });
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(source, new SnapshotStore(), broadcaster, cache, timeProvider: clock);
        await coordinator.StartAsync();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count >= 1);
        broadcaster.Clear();

        source.SetSessions(MediaTestData.Session(title: "After", observedAt: clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromMilliseconds(249));
        Assert.Empty(broadcaster.Snapshots);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count > 0);
        Assert.Equal("After", broadcaster.Snapshots[0].Media.Title);
    }

    [Fact]
    public async Task PlayingSession_PublishesInterpolatedProgressEverySecond()
    {
        var clock = new ManualTimeProvider();
        var source = new FakeMediaSessionSource(sessions: new[]
        {
            MediaTestData.Session(position: TimeSpan.FromSeconds(10), playbackRate: 1.5, observedAt: clock.GetUtcNow())
        });
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(source, new SnapshotStore(), broadcaster, cache, timeProvider: clock);
        await coordinator.StartAsync();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count >= 1);
        broadcaster.Clear();

        clock.Advance(TimeSpan.FromSeconds(1));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count > 0);

        Assert.InRange(broadcaster.Snapshots[0].Media.PositionSeconds, 11.4, 12.1);
        Assert.Equal(1.5, broadcaster.Snapshots[0].Media.PlaybackRate);
    }

    [Fact]
    public async Task PausedSession_StopsProgressUpdates_AndFreezesPosition()
    {
        var clock = new ManualTimeProvider();
        var source = new FakeMediaSessionSource(sessions: new[] { MediaTestData.Session(observedAt: clock.GetUtcNow()) });
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(source, new SnapshotStore(), broadcaster, cache, timeProvider: clock);
        await coordinator.StartAsync();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count >= 1);
        broadcaster.Clear();

        source.SetSessions(MediaTestData.Session(state: MediaPlaybackState.Paused, position: TimeSpan.FromSeconds(42), observedAt: clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromMilliseconds(150));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count > 0);
        Assert.Equal(42, broadcaster.Snapshots[0].Media.PositionSeconds);
        broadcaster.Clear();

        clock.Advance(TimeSpan.FromSeconds(2));
        await Task.Delay(20);
        Assert.Empty(broadcaster.Snapshots);
    }

    [Fact]
    public async Task Command_UsesSelectedSource_AndPublishesResultingState()
    {
        var clock = new ManualTimeProvider();
        var source = new FakeMediaSessionSource(sessions: new[] { MediaTestData.Session(state: MediaPlaybackState.Stopped, observedAt: clock.GetUtcNow()) });
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(source, new SnapshotStore(), broadcaster, cache, timeProvider: clock);
        await coordinator.StartAsync();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count >= 1);
        broadcaster.Clear();

        var result = await coordinator.ExecuteCommandAsync(MediaCommandAction.Play);
        clock.Advance(TimeSpan.FromMilliseconds(150));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Count > 0);

        Assert.True(result.Ok);
        Assert.Equal(("player-a", MediaCommandAction.Play), Assert.Single(source.Commands));
        Assert.Equal(MediaPlaybackState.Playing, broadcaster.Snapshots[0].Media.State);
    }

    [Fact]
    public async Task NoSession_ReturnsNoActiveSource()
    {
        var source = new FakeMediaSessionSource();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(source, new SnapshotStore(), new RecordingMediaBroadcaster(), cache);

        var result = await coordinator.ExecuteCommandAsync(MediaCommandAction.Play);

        Assert.False(result.Ok);
        Assert.Equal("NO_ACTIVE_SOURCE", result.ErrorCode);
    }

    [Fact]
    public async Task Thumbnail_IsTransformedAsynchronously_AndPublishesCoverId()
    {
        var source = new FakeMediaSessionSource(sessions: new[]
        {
            MediaTestData.Session(thumbnail: MediaTestData.CreatePng(400, 300))
        });
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(source, new SnapshotStore(), broadcaster, cache);
        await coordinator.StartAsync();

        await TestWait.UntilAsync(() => broadcaster.Snapshots.Any(snapshot => snapshot.Media.CoverId is not null));
        var coverId = broadcaster.Snapshots.Last(snapshot => snapshot.Media.CoverId is not null).Media.CoverId;
        Assert.NotNull(coverId);
        Assert.True(CoverCache.IsValidCoverId(coverId));
        Assert.NotNull(await cache.GetAsync(coverId!));
    }

    [Fact]
    public async Task CoverId_RemainsStable_WhenMetadataChanges()
    {
        var thumbnail = MediaTestData.CreatePng(400, 300, seed: 31);
        var source = new FakeMediaSessionSource(sessions: new[]
        {
            MediaTestData.Session(title: "Before", thumbnail: thumbnail)
        });
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(source, new SnapshotStore(), broadcaster, cache);
        await coordinator.StartAsync();
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Any(snapshot => snapshot.Media.CoverId is not null));
        var coverId = broadcaster.Snapshots.Last(snapshot => snapshot.Media.CoverId is not null).Media.CoverId;

        source.SetSessions(MediaTestData.Session(title: "After", thumbnail: thumbnail));
        await TestWait.UntilAsync(() => broadcaster.Snapshots.Any(snapshot =>
            snapshot.Media.Title == "After" && snapshot.Media.CoverId is not null));

        Assert.NotNull(coverId);
        Assert.Equal(coverId, broadcaster.Snapshots.Last(snapshot => snapshot.Media.Title == "After").Media.CoverId);
    }

    [Fact]
    public async Task OnlineMetadata_PublishesAlbumCoverAndLyricUrls()
    {
        var source = new FakeMediaSessionSource(sessions: new[]
        {
            MediaTestData.Session(title: "Song", album: string.Empty)
        });
        var lookup = new FakeOnlineLookup(new OnlineMediaMetadata(
            "在线专辑",
            MediaTestData.CreatePng(64, 64),
            "[00:01.00]第一句\n[00:03.00]第二句"));
        var resources = new MediaResourceStore();
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(
            source,
            new SnapshotStore(),
            broadcaster,
            cache,
            diagnostic: null,
            resources: resources,
            onlineLookup: lookup,
            resourceBaseUrl: "http://127.0.0.1:19999");
        await coordinator.StartAsync();

        await TestWait.UntilAsync(() => broadcaster.Snapshots.Any(snapshot => snapshot.Media.LyricUrl is not null));
        var snapshot = broadcaster.Snapshots.Last(item => item.Media.LyricUrl is not null);

        Assert.Equal(1, lookup.Calls);
        Assert.Equal("在线专辑", snapshot.Media.Album);
        Assert.NotNull(snapshot.Media.CoverUrl);
        Assert.StartsWith("http://127.0.0.1:19999/media/cover/", snapshot.Media.CoverUrl);
        Assert.StartsWith("http://127.0.0.1:19999/media/lyrics/", snapshot.Media.LyricUrl);
        Assert.NotNull(resources.Get(MediaResourceKind.Lyrics, snapshot.Media.LyricUrl!.Split('/').Last().Replace(".lrc", string.Empty)));
    }

    [Fact]
    public async Task OnlineMetadata_DoesNotReplaceAlbumReportedByThePlayer()
    {
        var source = new FakeMediaSessionSource(sessions: new[]
        {
            MediaTestData.Session(title: "Song", album: "播放器专辑")
        });
        var lookup = new FakeOnlineLookup(new OnlineMediaMetadata("在线专辑", null, "[00:01.00]第一句"));
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(
            source,
            new SnapshotStore(),
            broadcaster,
            cache,
            diagnostic: null,
            resources: new MediaResourceStore(),
            onlineLookup: lookup,
            resourceBaseUrl: "http://127.0.0.1:19999");
        await coordinator.StartAsync();

        await TestWait.UntilAsync(() => broadcaster.Snapshots.Any(snapshot => snapshot.Media.LyricUrl is not null));
        var snapshot = broadcaster.Snapshots.Last(item => item.Media.LyricUrl is not null);

        Assert.Equal("播放器专辑", snapshot.Media.Album);
    }

    [Fact]
    public async Task OnlineMetadata_RelooksUpWhenAlbumChanges()
    {
        var clock = new ManualTimeProvider();
        var source = new FakeMediaSessionSource(sessions: new[]
        {
            MediaTestData.Session(title: "疯人院", album: "新世界NEW WORLD", observedAt: clock.GetUtcNow())
        });
        var lookup = new FakeOnlineLookup(new OnlineMediaMetadata(null, null, "[00:01.00]第一句"));
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(
            source,
            new SnapshotStore(),
            broadcaster,
            cache,
            timeProvider: clock,
            diagnostic: null,
            resources: new MediaResourceStore(),
            onlineLookup: lookup,
            resourceBaseUrl: "http://127.0.0.1:19999");
        await coordinator.StartAsync();
        await TestWait.UntilAsync(() => lookup.Calls == 1);

        source.SetSessions(MediaTestData.Session(
            title: "疯人院",
            album: "歌手·当打之年 第10期",
            observedAt: clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromMilliseconds(250));

        await TestWait.UntilAsync(() => lookup.Calls == 2);
        Assert.Equal(new[] { "新世界NEW WORLD", "歌手·当打之年 第10期" }, lookup.Albums);
    }

    [Fact]
    public async Task Thumbnail_PublishesOriginalCoverUrl_WhenAResourceServerIsConfigured()
    {
        var source = new FakeMediaSessionSource(sessions: new[]
        {
            MediaTestData.Session(title: "Song", thumbnail: MediaTestData.CreatePng(800, 800))
        });
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(
            source,
            new SnapshotStore(),
            broadcaster,
            cache,
            diagnostic: null,
            resources: new MediaResourceStore(),
            onlineLookup: null,
            resourceBaseUrl: "http://127.0.0.1:19998/");
        await coordinator.StartAsync();

        await TestWait.UntilAsync(() => broadcaster.Snapshots.Any(snapshot => snapshot.Media.CoverUrl is not null));
        var url = broadcaster.Snapshots.Last(snapshot => snapshot.Media.CoverUrl is not null).Media.CoverUrl;

        Assert.NotNull(url);
        Assert.StartsWith("http://127.0.0.1:19998/media/cover/", url);
    }

    [Fact]
    public async Task OnlineDuration_FillsMissingPlayerDuration()
    {
        var source = new FakeMediaSessionSource(sessions: new[]
        {
            MediaTestData.Session(title: "Song", duration: TimeSpan.Zero)
        });
        var lookup = new FakeOnlineLookup(new OnlineMediaMetadata("在线专辑", null, null, 233.018));
        var broadcaster = new RecordingMediaBroadcaster();
        using var cache = CreateCache();
        using var coordinator = new MediaCoordinator(
            source,
            new SnapshotStore(),
            broadcaster,
            cache,
            diagnostic: null,
            resources: new MediaResourceStore(),
            onlineLookup: lookup,
            resourceBaseUrl: "http://127.0.0.1:19999");
        await coordinator.StartAsync();

        await TestWait.UntilAsync(() => broadcaster.Snapshots.Any(snapshot => snapshot.Media.DurationSeconds > 0));
        var snapshot = broadcaster.Snapshots.Last(item => item.Media.DurationSeconds > 0);

        Assert.Equal(233.018, snapshot.Media.DurationSeconds, 0.001);
    }

    private static CoverCache CreateCache()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PcCompanion.Tests", Guid.NewGuid().ToString("N"));
        return new CoverCache(directory);
    }
}
