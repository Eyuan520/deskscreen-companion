using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Tests;

public sealed class SnapshotStoreTests
{
    [Fact]
    public void InitialSnapshot_IsStoppedAndHasNoAgentTasks()
    {
        var store = new SnapshotStore();

        var snapshot = store.Latest;

        Assert.Equal("1", snapshot.SnapshotId);
        Assert.Equal("ready", snapshot.Connection);
        Assert.Equal(MediaPlaybackState.Stopped, snapshot.Media.State);
        Assert.Equal("simulation", snapshot.Media.SourceId);
        Assert.Empty(snapshot.AgentTasks);
    }

    [Fact]
    public void UpdateMedia_ReplacesLatestSnapshot_AndMonotonicallyIncrementsId()
    {
        var store = new SnapshotStore();
        var now = DateTime.UtcNow;
        var media = new MediaSnapshot(MediaPlaybackState.Playing, "Song", "Artist", "Album", 4, 200, "simulation", now);

        var first = store.UpdateMedia(media);
        var second = store.UpdateMedia(media with { State = MediaPlaybackState.Paused });

        Assert.Equal("2", first.SnapshotId);
        Assert.Equal("3", second.SnapshotId);
        Assert.Same(second, store.Latest);
        Assert.Equal(MediaPlaybackState.Paused, store.Latest.Media.State);
        Assert.Empty(store.Latest.AgentTasks);
    }

    [Fact]
    public void UpdateAgentTasks_PreservesMedia_AndMediaUpdatesPreserveAgentTasks()
    {
        var store = new SnapshotStore();
        var media = new MediaSnapshot(
            MediaPlaybackState.Playing,
            "Song",
            "Artist",
            "Album",
            4,
            200,
            "simulation",
            DateTime.UtcNow);
        store.UpdateMedia(media);
        var task = new AgentTaskSnapshot(
            "trae:1:2",
            string.Empty,
            "running",
            "trae",
            "Trae",
            "dedicated",
            DateTime.UtcNow,
            DateTime.UtcNow);

        var withAgent = store.UpdateAgentTasks(new[] { task });
        var withMedia = store.UpdateMedia(media with { State = MediaPlaybackState.Paused });

        Assert.Equal(MediaPlaybackState.Playing, withAgent.Media.State);
        Assert.Equal("trae", Assert.Single(withAgent.AgentTasks).AppId);
        Assert.Equal("trae", Assert.Single(withMedia.AgentTasks).AppId);
        Assert.Equal(MediaPlaybackState.Paused, withMedia.Media.State);
    }

    [Fact]
    public async Task ConcurrentUpdates_ProduceUniqueSnapshotIds()
    {
        var store = new SnapshotStore();
        var media = SnapshotStore.CreateInitialSnapshot().Media;

        var snapshots = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => store.UpdateMedia(media))));

        Assert.Equal(snapshots.Length, snapshots.Select(snapshot => snapshot.SnapshotId).Distinct().Count());
        Assert.Equal(snapshots.Length + 1, long.Parse(store.Latest.SnapshotId));
    }

    [Fact]
    public async Task DemoController_UpdatesState_AndBroadcastsEachChange()
    {
        var store = new SnapshotStore();
        var broadcaster = new RecordingBroadcaster();
        var demo = new DemoMediaController(store, broadcaster, enabled: true);

        var playing = await demo.PlayAsync();
        var paused = await demo.PauseAsync();
        var stopped = await demo.StopAsync();

        Assert.Equal(MediaPlaybackState.Playing, playing.Media.State);
        Assert.Equal("模拟歌曲", playing.Media.Title);
        Assert.Equal(MediaPlaybackState.Paused, paused.Media.State);
        Assert.Equal(MediaPlaybackState.Stopped, stopped.Media.State);
        Assert.Equal(string.Empty, stopped.Media.Title);
        Assert.Equal(3, broadcaster.Snapshots.Count);
        Assert.Same(stopped, store.Latest);
    }

    [Fact]
    public async Task DemoController_RejectsCommandsWhenDisabled()
    {
        var store = new SnapshotStore();
        var demo = new DemoMediaController(store, new RecordingBroadcaster(), enabled: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => demo.PlayAsync());
        Assert.Equal(MediaPlaybackState.Stopped, store.Latest.Media.State);
    }

    private sealed class RecordingBroadcaster : ISnapshotBroadcaster
    {
        public List<StateSnapshot> Snapshots { get; } = new();

        public Task BroadcastMediaChangedAsync(StateSnapshot snapshot)
        {
            Snapshots.Add(snapshot);
            return Task.CompletedTask;
        }
    }
}
