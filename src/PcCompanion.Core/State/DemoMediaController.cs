using PcCompanion.Core.Media;
using PcCompanion.Core.Protocol;

namespace PcCompanion.Core.State;

public interface ISnapshotBroadcaster
{
    Task BroadcastMediaChangedAsync(StateSnapshot snapshot);
}

public sealed class DemoMediaController : IMediaSessionSource
{
    private static readonly MediaControls AllControls = new(true, true, true, true, true);
    private readonly SnapshotStore _snapshots;
    private readonly ISnapshotBroadcaster _broadcaster;
    private readonly bool _enabled;
    private readonly string[] _titles = { "模拟歌曲", "模拟歌曲 2", "模拟歌曲 3" };
    private readonly string[] _artists = { "开发测试", "开发测试", "开发测试" };
    private readonly string[] _albums = { "阶段1联调", "阶段2联调", "阶段2联调" };
    private MediaSnapshot _current;
    private int _trackIndex;

    public DemoMediaController(SnapshotStore snapshots, ISnapshotBroadcaster broadcaster, bool enabled)
    {
        _snapshots = snapshots;
        _broadcaster = broadcaster;
        _enabled = enabled;
        _current = snapshots.Latest.Media.SourceId == "simulation"
            ? snapshots.Latest.Media
            : CreateStopped(DateTime.UtcNow);
    }

    public string Capability => "simulation.v1";
    public bool IsEnabled => _enabled;
    public StateSnapshot Current => _snapshots.Latest;
    public event EventHandler? Changed;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MediaSessionSnapshot>> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_enabled)
        {
            return Task.FromResult<IReadOnlyList<MediaSessionSnapshot>>(Array.Empty<MediaSessionSnapshot>());
        }

        return Task.FromResult<IReadOnlyList<MediaSessionSnapshot>>(new[] { CreateSessionSnapshot() });
    }

    public Task<MediaCommandResult> ExecuteCommandAsync(
        string sourceId,
        MediaCommandAction action,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_enabled || !string.Equals(sourceId, "simulation", StringComparison.Ordinal))
        {
            return Task.FromResult(new MediaCommandResult(false, "UNSUPPORTED"));
        }

        ApplyCommand(action);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(new MediaCommandResult(true));
    }

    public Task<StateSnapshot> PlayAsync() => PublishCommandAsync(MediaCommandAction.Play);

    public Task<StateSnapshot> PauseAsync() => PublishCommandAsync(MediaCommandAction.Pause);

    public Task<StateSnapshot> StopAsync() => PublishCommandAsync(MediaCommandAction.Stop);

    public Task<StateSnapshot> NextAsync() => PublishCommandAsync(MediaCommandAction.Next);

    public Task<StateSnapshot> PreviousAsync() => PublishCommandAsync(MediaCommandAction.Previous);

    private async Task<StateSnapshot> PublishCommandAsync(MediaCommandAction action)
    {
        var session = ApplyCommand(action);
        var media = ToMediaSnapshot(session, session.ObservedAt.UtcDateTime);
        var snapshot = _snapshots.UpdateMedia(media);
        _current = media;
        await _broadcaster.BroadcastMediaChangedAsync(snapshot).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return snapshot;
    }

    private MediaSessionSnapshot ApplyCommand(MediaCommandAction action)
    {
        if (!_enabled)
        {
            throw new InvalidOperationException("Demo mode is not enabled. Start the CLI with --demo.");
        }

        var now = DateTime.UtcNow;
        var state = action switch
        {
            MediaCommandAction.Play => MediaPlaybackState.Playing,
            MediaCommandAction.Pause => MediaPlaybackState.Paused,
            _ => MediaPlaybackState.Playing
        };
        if (action is MediaCommandAction.Next or MediaCommandAction.Previous)
        {
            var direction = action == MediaCommandAction.Next ? 1 : -1;
            _trackIndex = (_trackIndex + direction + _titles.Length) % _titles.Length;
        }

        if (action == MediaCommandAction.Stop)
        {
            _current = CreateStopped(now);
        }
        else
        {
            _current = new MediaSnapshot(
                state,
                _titles[_trackIndex],
                _artists[_trackIndex],
                _albums[_trackIndex],
                _current.State == MediaPlaybackState.Stopped || action is MediaCommandAction.Next or MediaCommandAction.Previous
                    ? 0
                    : _current.PositionSeconds,
                180,
                "simulation",
                now,
                CoverId: null,
                PlaybackRate: 1.0,
                Controls: AllControls);
        }

        return CreateSessionSnapshot(now);
    }

    private MediaSessionSnapshot CreateSessionSnapshot(DateTime? now = null)
    {
        return new MediaSessionSnapshot(
            "simulation",
            _current.State,
            _current.Title,
            _current.Artist,
            _current.Album,
            TimeSpan.FromSeconds(Math.Max(0, _current.PositionSeconds)),
            TimeSpan.FromSeconds(Math.Max(0, _current.DurationSeconds)),
            1.0,
            AllControls,
            now is null ? DateTimeOffset.UtcNow : new DateTimeOffset(now.Value, TimeSpan.Zero));
    }

    private static MediaSnapshot ToMediaSnapshot(MediaSessionSnapshot session, DateTime updatedAt)
    {
        return new MediaSnapshot(
            session.State,
            session.Title,
            session.Artist,
            session.Album,
            session.Position.TotalSeconds,
            session.Duration.TotalSeconds,
            session.SourceId,
            updatedAt,
            CoverId: null,
            PlaybackRate: session.PlaybackRate,
            Controls: session.Controls);
    }

    private static MediaSnapshot CreateStopped(DateTime now)
    {
        return new MediaSnapshot(
            MediaPlaybackState.Stopped,
            string.Empty,
            string.Empty,
            string.Empty,
            0,
            0,
            "simulation",
            now,
            CoverId: null,
            PlaybackRate: 1.0,
            Controls: AllControls);
    }
}
