using PcCompanion.Core.Media;
using PcCompanion.Core.Protocol;

namespace PcCompanion.Tests;

public sealed class MediaSessionSelectorTests
{
    [Fact]
    public void StickyPlayingSession_WinsOverAnotherPlayingSession()
    {
        var selector = new MediaSessionSelector();
        var current = MediaTestData.Session("a", MediaPlaybackState.Playing);
        var other = MediaTestData.Session("b", MediaPlaybackState.Playing, isSystemCurrent: true);

        Assert.Same(current, selector.Select(new[] { current, other }));
        Assert.Same(current, selector.Select(new[] { other, current }));
        Assert.Equal("a", selector.CurrentSourceId);
    }

    [Fact]
    public void PausedCurrentSession_SwitchesToAnotherPlayingSession()
    {
        var selector = new MediaSessionSelector();
        var paused = MediaTestData.Session("a", MediaPlaybackState.Paused);
        var playing = MediaTestData.Session("b", MediaPlaybackState.Playing);
        selector.Select(new[] { paused });

        var selected = selector.Select(new[] { paused, playing });

        Assert.Same(playing, selected);
        Assert.Equal("b", selector.CurrentSourceId);
    }

    [Fact]
    public void PausedCurrentSession_RemainsSelectedOverStoppedSessions()
    {
        var selector = new MediaSessionSelector();
        var paused = MediaTestData.Session("a", MediaPlaybackState.Paused);
        var stopped = MediaTestData.Session("b", MediaPlaybackState.Stopped);
        selector.Select(new[] { paused });

        Assert.Same(paused, selector.Select(new[] { stopped, paused }));
    }

    [Fact]
    public void InitialSelection_PrefersSystemCurrentSession()
    {
        var selector = new MediaSessionSelector();
        var first = MediaTestData.Session("a", MediaPlaybackState.Paused);
        var systemCurrent = MediaTestData.Session("b", MediaPlaybackState.Paused, isSystemCurrent: true);

        Assert.Same(systemCurrent, selector.Select(new[] { first, systemCurrent }));
    }

    [Fact]
    public void MissingCurrentSession_FallsBackToPlayingThenSystemCurrent()
    {
        var stopped = MediaTestData.Session("a", MediaPlaybackState.Stopped);
        var playing = MediaTestData.Session("b", MediaPlaybackState.Playing);
        var systemCurrent = MediaTestData.Session("c", MediaPlaybackState.Paused, isSystemCurrent: true);

        Assert.Same(playing, MediaSessionSelector.Select(new[] { stopped, systemCurrent, playing }, "missing"));
        Assert.Same(systemCurrent, MediaSessionSelector.Select(new[] { stopped, systemCurrent }, "missing"));
    }

    [Fact]
    public void NoSessions_ClearsStickySelection()
    {
        var selector = new MediaSessionSelector();
        selector.Select(new[] { MediaTestData.Session("a") });

        Assert.Null(selector.Select(Array.Empty<MediaSessionSnapshot>()));
        Assert.Null(selector.CurrentSourceId);
    }
}
