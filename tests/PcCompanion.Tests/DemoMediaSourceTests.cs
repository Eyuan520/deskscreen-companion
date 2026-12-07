using PcCompanion.Core.Media;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Tests;

public sealed class DemoMediaSourceTests
{
    [Fact]
    public async Task DemoSource_ExposesControls_AndMissingCover()
    {
        var demo = CreateDemo();

        var session = Assert.Single(await demo.GetSessionsAsync());

        Assert.Equal("simulation.v1", demo.Capability);
        Assert.True(session.Controls.Play);
        Assert.True(session.Controls.Pause);
        Assert.True(session.Controls.Stop);
        Assert.True(session.Controls.Next);
        Assert.True(session.Controls.Previous);
        Assert.Null(session.ThumbnailData);
    }

    [Fact]
    public async Task NextAndPrevious_ChangeTrack_AndKeepPlaying()
    {
        var demo = CreateDemo();
        await demo.PlayAsync();

        var next = await demo.NextAsync();
        var previous = await demo.PreviousAsync();

        Assert.Equal(MediaPlaybackState.Playing, next.Media.State);
        Assert.Equal("模拟歌曲 2", next.Media.Title);
        Assert.Equal(MediaPlaybackState.Playing, previous.Media.State);
        Assert.Equal("模拟歌曲", previous.Media.Title);
        Assert.Null(next.Media.CoverId);
    }

    [Fact]
    public async Task ExecuteCommand_UpdatesSourceWithoutDirectBroadcast()
    {
        var snapshots = new SnapshotStore();
        var broadcaster = new RecordingMediaBroadcaster();
        var demo = new DemoMediaController(snapshots, broadcaster, enabled: true);

        var result = await demo.ExecuteCommandAsync("simulation", MediaCommandAction.Play);
        var session = Assert.Single(await demo.GetSessionsAsync());

        Assert.True(result.Ok);
        Assert.Equal(MediaPlaybackState.Playing, session.State);
        Assert.Empty(broadcaster.Snapshots);
    }

    private static DemoMediaController CreateDemo()
    {
        return new DemoMediaController(new SnapshotStore(), new RecordingMediaBroadcaster(), enabled: true);
    }
}
