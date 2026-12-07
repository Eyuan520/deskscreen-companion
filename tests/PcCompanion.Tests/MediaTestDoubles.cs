using System.Collections.Concurrent;
using System.Drawing;
using PcCompanion.Core.Media;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Tests;

internal sealed class FakeMediaSessionSource : IMediaSessionSource
{
    private IReadOnlyList<MediaSessionSnapshot> _sessions;

    public FakeMediaSessionSource(string capability = "media.v1", params MediaSessionSnapshot[] sessions)
    {
        Capability = capability;
        _sessions = sessions;
    }

    public string Capability { get; }
    public event EventHandler? Changed;
    public IReadOnlyList<MediaSessionSnapshot> Sessions => Volatile.Read(ref _sessions);
    public List<(string SourceId, MediaCommandAction Action)> Commands { get; } = new();

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MediaSessionSnapshot>> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Sessions);
    }

    public Task<MediaCommandResult> ExecuteCommandAsync(
        string sourceId,
        MediaCommandAction action,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Commands.Add((sourceId, action));
        var session = Sessions.FirstOrDefault(item => item.SourceId == sourceId);
        if (session is null)
        {
            return Task.FromResult(new MediaCommandResult(false, "NO_ACTIVE_SOURCE"));
        }

        var state = action switch
        {
            MediaCommandAction.Play => MediaPlaybackState.Playing,
            MediaCommandAction.Pause => MediaPlaybackState.Paused,
            MediaCommandAction.Stop => MediaPlaybackState.Stopped,
            _ => MediaPlaybackState.Playing
        };
        var title = action == MediaCommandAction.Next ? session.Title + " next" : session.Title;
        var updated = session with
        {
            State = state,
            Title = state == MediaPlaybackState.Stopped ? string.Empty : title,
            Position = state == MediaPlaybackState.Stopped ? TimeSpan.Zero : session.Position,
            ObservedAt = DateTimeOffset.UtcNow
        };
        SetSessions(updated);
        return Task.FromResult(new MediaCommandResult(true));
    }

    public void SetSessions(params MediaSessionSnapshot[] sessions)
    {
        Volatile.Write(ref _sessions, sessions);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class RecordingMediaBroadcaster : ISnapshotBroadcaster
{
    private readonly ConcurrentQueue<StateSnapshot> _snapshots = new();

    public IReadOnlyList<StateSnapshot> Snapshots => _snapshots.ToArray();

    public Task BroadcastMediaChangedAsync(StateSnapshot snapshot)
    {
        _snapshots.Enqueue(snapshot);
        return Task.CompletedTask;
    }

    public void Clear()
    {
        while (_snapshots.TryDequeue(out _))
        {
        }
    }
}

internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<FakeTimer> _timers = new();
    private DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state, dueTime, period);
        lock (_gate)
        {
            _timers.Add(timer);
        }

        return timer;
    }

    public void Advance(TimeSpan amount)
    {
        if (amount < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(amount));
        }

        var target = GetUtcNow() + amount;
        while (true)
        {
            FakeTimer? next;
            lock (_gate)
            {
                next = _timers.Where(timer => timer.DueTime <= target).OrderBy(timer => timer.DueTime).FirstOrDefault();
                if (next is null)
                {
                    _now = target;
                    return;
                }

                _now = next.DueTime;
                if (next.Period == Timeout.InfiniteTimeSpan)
                {
                    _timers.Remove(next);
                }
                else
                {
                    next.DueTime += next.Period;
                }
            }

            next.Callback(next.State);
        }
    }

    private sealed class FakeTimer : ITimer
    {
        private readonly ManualTimeProvider _owner;

        public FakeTimer(
            ManualTimeProvider owner,
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            _owner = owner;
            Callback = callback;
            State = state;
            DueTime = owner.GetUtcNow() + dueTime;
            Period = period;
        }

        public TimerCallback Callback { get; }
        public object? State { get; }
        public DateTimeOffset DueTime { get; set; }
        public TimeSpan Period { get; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._gate)
            {
                DueTime = _owner._now + dueTime;
                return _owner._timers.Contains(this);
            }
        }

        public void Dispose()
        {
            lock (_owner._gate)
            {
                _owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal static class MediaTestData
{
    public static byte[] CreatePng(int width = 800, int height = 600, int seed = 1)
    {
        var random = new Random(seed);
        using var bitmap = new Bitmap(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
            }
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    public static MediaSessionSnapshot Session(
        string sourceId = "player-a",
        MediaPlaybackState state = MediaPlaybackState.Playing,
        string title = "Song",
        TimeSpan? position = null,
        double playbackRate = 1.0,
        DateTimeOffset? observedAt = null,
        byte[]? thumbnail = null,
        bool isSystemCurrent = false,
        string album = "Album",
        TimeSpan? duration = null)
    {
        return new MediaSessionSnapshot(
            sourceId,
            state,
            title,
            "Artist",
            album,
            position ?? TimeSpan.FromSeconds(10),
            duration ?? TimeSpan.FromSeconds(200),
            playbackRate,
            new MediaControls(true, true, true, true, true),
            observedAt ?? DateTimeOffset.UtcNow,
            thumbnail,
            isSystemCurrent);
    }
}

internal sealed class FakeOnlineLookup : IOnlineMediaLookup
{
    private readonly OnlineMediaMetadata? _metadata;

    public FakeOnlineLookup(OnlineMediaMetadata? metadata)
    {
        _metadata = metadata;
    }

    public int Calls { get; private set; }

    public List<string> Albums { get; } = new();

    public Task<OnlineMediaMetadata?> LookupAsync(
        string title,
        string artist,
        string album,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        Albums.Add(album);
        return Task.FromResult(_metadata);
    }
}
