using System.Collections.Concurrent;
using System.Runtime.Versioning;
using PcCompanion.Core.Protocol;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace PcCompanion.Core.Media;

[SupportedOSPlatform("windows10.0.17763.0")]
public sealed class SmtcMediaSessionSource : IMediaSessionSource, IDisposable
{
    private const long MaxThumbnailBytes = 16 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly BlockingCollection<Action> _dispatchQueue = new();
    private readonly Action<string, string>? _diagnostic;
    private readonly Dictionary<GlobalSystemMediaTransportControlsSession, SessionHandlers> _sessionHandlers = new();
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private IReadOnlyList<MediaSessionSnapshot> _lastSessions = Array.Empty<MediaSessionSnapshot>();
    private Thread? _dispatchThread;
    private bool _disposed;

    public SmtcMediaSessionSource(Action<string, string>? diagnostic = null)
    {
        _diagnostic = diagnostic;
    }

    public string Capability => "media.v1";
    public event EventHandler? Changed;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureDispatchThread();
        await InvokeAsync(async () =>
        {
            await StartCoreAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<MediaSessionSnapshot>> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_manager is null)
            {
                return Task.FromResult<IReadOnlyList<MediaSessionSnapshot>>(Array.Empty<MediaSessionSnapshot>());
            }
        }

        return InvokeAsync(() => GetSessionsCoreAsync(cancellationToken), cancellationToken);
    }

    public Task<MediaCommandResult> ExecuteCommandAsync(
        string sourceId,
        MediaCommandAction action,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return InvokeAsync(() => ExecuteCommandCoreAsync(sourceId, action, cancellationToken), cancellationToken);
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            thread = _dispatchThread;
        }

        if (thread is not null && thread.ManagedThreadId == Thread.CurrentThread.ManagedThreadId)
        {
            DisposeCore();
            _dispatchQueue.CompleteAdding();
            return;
        }

        if (thread is not null)
        {
            try
            {
                _dispatchQueue.Add(DisposeCore);
            }
            catch (InvalidOperationException)
            {
            }
        }

        _dispatchQueue.CompleteAdding();
        thread?.Join(TimeSpan.FromSeconds(2));
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SmtcMediaSessionSource));
            }

            _manager = manager;
            manager.CurrentSessionChanged += OnCurrentSessionChanged;
            manager.SessionsChanged += OnSessionsChanged;
        }

        _lastSessions = await GetSessionsCoreAsync(cancellationToken);
        RaiseChanged();
    }

    private async Task<IReadOnlyList<MediaSessionSnapshot>> GetSessionsCoreAsync(CancellationToken cancellationToken)
    {
        GlobalSystemMediaTransportControlsSessionManager? manager;
        lock (_gate)
        {
            manager = _manager;
        }

        if (manager is null)
        {
            return Array.Empty<MediaSessionSnapshot>();
        }

        try
        {
            var sessions = manager.GetSessions();
            UpdateSessionSubscriptions(sessions);
            var snapshots = new List<MediaSessionSnapshot>(sessions.Count);
            foreach (var session in sessions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    snapshots.Add(await ReadSessionAsync(manager, session, cancellationToken).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    ReportDiagnostic("SMTC_SESSION_READ_FAILED", $"Failed to read an SMTC session: {ex.Message}");
                }
            }

            lock (_gate)
            {
                _lastSessions = snapshots;
            }

            return snapshots;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportDiagnostic("SMTC_ENUMERATE_FAILED", $"Failed to enumerate SMTC sessions: {ex.Message}");
            IReadOnlyList<MediaSessionSnapshot> cached;
            lock (_gate)
            {
                cached = _lastSessions;
            }

            return cached;
        }
    }

    private async Task<MediaCommandResult> ExecuteCommandCoreAsync(
        string sourceId,
        MediaCommandAction action,
        CancellationToken cancellationToken)
    {
        GlobalSystemMediaTransportControlsSessionManager? manager;
        lock (_gate)
        {
            manager = _manager;
        }

        if (manager is null)
        {
            return new MediaCommandResult(false, "NO_ACTIVE_SOURCE");
        }

        try
        {
            var session = manager.GetSessions().FirstOrDefault(candidate =>
                string.Equals(candidate.SourceAppUserModelId, sourceId, StringComparison.OrdinalIgnoreCase));
            if (session is null)
            {
                return new MediaCommandResult(false, "NO_ACTIVE_SOURCE");
            }

            var controls = session.GetPlaybackInfo()?.Controls;
            var supported = action switch
            {
                MediaCommandAction.Play => controls?.IsPlayEnabled == true,
                MediaCommandAction.Pause => controls?.IsPauseEnabled == true,
                MediaCommandAction.Stop => controls?.IsStopEnabled == true,
                MediaCommandAction.Next => controls?.IsNextEnabled == true,
                MediaCommandAction.Previous => controls?.IsPreviousEnabled == true,
                _ => false
            };
            if (!supported)
            {
                return new MediaCommandResult(false, "UNSUPPORTED");
            }

            var success = action switch
            {
                MediaCommandAction.Play => await session.TryPlayAsync(),
                MediaCommandAction.Pause => await session.TryPauseAsync(),
                MediaCommandAction.Stop => await session.TryStopAsync(),
                MediaCommandAction.Next => await session.TrySkipNextAsync(),
                MediaCommandAction.Previous => await session.TrySkipPreviousAsync(),
                _ => false
            };
            cancellationToken.ThrowIfCancellationRequested();
            return success
                ? new MediaCommandResult(true)
                : new MediaCommandResult(false, "MEDIA_SOURCE_ERROR");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportDiagnostic("SMTC_COMMAND_FAILED", $"SMTC command '{action}' failed: {ex.Message}");
            return new MediaCommandResult(false, "MEDIA_SOURCE_ERROR");
        }
    }

    private void EnsureDispatchThread()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SmtcMediaSessionSource));
            }

            if (_dispatchThread is not null)
            {
                return;
            }

            var thread = new Thread(DispatchLoop)
            {
                IsBackground = true,
                Name = "DesktopCompanion.SMTC"
            };
            thread.SetApartmentState(ApartmentState.STA);
            _dispatchThread = thread;
            thread.Start();
        }
    }

    private void DispatchLoop()
    {
        foreach (var action in _dispatchQueue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                ReportDiagnostic("SMTC_DISPATCH_FAILED", $"SMTC dispatch failed: {ex.Message}");
            }
        }
    }

    private Task<T> InvokeAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _dispatchQueue.Add(() => _ = ExecuteOnDispatchThreadAsync(action, completion, cancellationToken));
        }
        catch (InvalidOperationException ex)
        {
            throw new ObjectDisposedException(nameof(SmtcMediaSessionSource), ex);
        }

        return completion.Task;
    }

    private static async Task ExecuteOnDispatchThreadAsync<T>(
        Func<Task<T>> action,
        TaskCompletionSource<T> completion,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            completion.TrySetResult(await action().ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            completion.TrySetCanceled(cancellationToken);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private void DisposeCore()
    {
        GlobalSystemMediaTransportControlsSessionManager? manager;
        KeyValuePair<GlobalSystemMediaTransportControlsSession, SessionHandlers>[] handlers;
        lock (_gate)
        {
            manager = _manager;
            _manager = null;
            handlers = _sessionHandlers.ToArray();
            _sessionHandlers.Clear();
        }

        if (manager is not null)
        {
            try
            {
                manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                manager.SessionsChanged -= OnSessionsChanged;
            }
            catch (Exception ex)
            {
                ReportDiagnostic("SMTC_DISPOSE_FAILED", $"Failed to detach SMTC manager events: {ex.Message}");
            }
        }

        foreach (var pair in handlers)
        {
            DetachSessionHandlers(pair.Key, pair.Value);
        }
    }

    private void UpdateSessionSubscriptions(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
    {
        var current = sessions.ToHashSet();
        KeyValuePair<GlobalSystemMediaTransportControlsSession, SessionHandlers>[] removed;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            removed = _sessionHandlers.Where(pair => !current.Contains(pair.Key)).ToArray();
            foreach (var pair in removed)
            {
                _sessionHandlers.Remove(pair.Key);
            }
        }

        foreach (var pair in removed)
        {
            DetachSessionHandlers(pair.Key, pair.Value);
        }

        foreach (var session in sessions)
        {
            SessionHandlers handlers;
            lock (_gate)
            {
                if (_disposed || _sessionHandlers.ContainsKey(session))
                {
                    continue;
                }

                handlers = new SessionHandlers(
                    (_, _) => RaiseChanged(),
                    (_, _) => RaiseChanged(),
                    (_, _) => RaiseChanged());
                _sessionHandlers.Add(session, handlers);
            }

            try
            {
                session.PlaybackInfoChanged += handlers.PlaybackInfoChanged;
                session.MediaPropertiesChanged += handlers.MediaPropertiesChanged;
                session.TimelinePropertiesChanged += handlers.TimelinePropertiesChanged;
            }
            catch (Exception ex)
            {
                ReportDiagnostic("SMTC_SUBSCRIBE_FAILED", $"Failed to subscribe to an SMTC session: {ex.Message}");
            }
        }
    }

    private void DetachSessionHandlers(GlobalSystemMediaTransportControlsSession session, SessionHandlers handlers)
    {
        try
        {
            session.PlaybackInfoChanged -= handlers.PlaybackInfoChanged;
            session.MediaPropertiesChanged -= handlers.MediaPropertiesChanged;
            session.TimelinePropertiesChanged -= handlers.TimelinePropertiesChanged;
        }
        catch (Exception ex)
        {
            ReportDiagnostic("SMTC_UNSUBSCRIBE_FAILED", $"Failed to detach from an SMTC session: {ex.Message}");
        }
    }

    private async Task<MediaSessionSnapshot> ReadSessionAsync(
        GlobalSystemMediaTransportControlsSessionManager manager,
        GlobalSystemMediaTransportControlsSession session,
        CancellationToken cancellationToken)
    {
        var playback = session.GetPlaybackInfo();
        var state = playback?.PlaybackStatus switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
            _ => MediaPlaybackState.Stopped
        };
        var properties = await session.TryGetMediaPropertiesAsync();
        var timeline = session.GetTimelineProperties();
        var duration = timeline is null ? TimeSpan.Zero : timeline.EndTime - timeline.StartTime;
        if (duration <= TimeSpan.Zero && timeline?.EndTime > TimeSpan.Zero)
        {
            duration = timeline.EndTime;
        }

        var position = timeline?.Position ?? TimeSpan.Zero;
        if (duration > TimeSpan.Zero)
        {
            position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks));
        }
        else
        {
            position = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        }

        var controls = playback?.Controls;
        var thumbnail = await ReadThumbnailAsync(properties?.Thumbnail, cancellationToken).ConfigureAwait(false);
        string sourceId;
        try
        {
            sourceId = session.SourceAppUserModelId;
        }
        catch (Exception ex)
        {
            ReportDiagnostic("SMTC_SOURCE_ID_FAILED", $"Failed to read an SMTC source id: {ex.Message}");
            sourceId = "smtc";
        }

        return new MediaSessionSnapshot(
            string.IsNullOrWhiteSpace(sourceId) ? "smtc" : sourceId,
            state,
            properties?.Title ?? string.Empty,
            properties?.Artist ?? string.Empty,
            properties?.AlbumTitle ?? string.Empty,
            position,
            duration < TimeSpan.Zero ? TimeSpan.Zero : duration,
            playback?.PlaybackRate ?? 1.0,
            new MediaControls(
                controls?.IsPlayEnabled == true,
                controls?.IsPauseEnabled == true,
                controls?.IsStopEnabled == true,
                controls?.IsNextEnabled == true,
                controls?.IsPreviousEnabled == true),
            DateTimeOffset.UtcNow,
            thumbnail,
            IsCurrentSession(manager, session));
    }

    private static bool IsCurrentSession(
        GlobalSystemMediaTransportControlsSessionManager manager,
        GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return ReferenceEquals(manager.GetCurrentSession(), session);
        }
        catch
        {
            return false;
        }
    }

    private async Task<byte[]?> ReadThumbnailAsync(IRandomAccessStreamReference? reference, CancellationToken cancellationToken)
    {
        if (reference is null)
        {
            return null;
        }

        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > (ulong)MaxThumbnailBytes)
            {
                return null;
            }

            using var reader = new DataReader(stream);
            await reader.LoadAsync((uint)stream.Size);
            var bytes = new byte[reader.UnconsumedBufferLength];
            reader.ReadBytes(bytes);
            cancellationToken.ThrowIfCancellationRequested();
            return bytes.Length == 0 ? null : bytes;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportDiagnostic("SMTC_THUMBNAIL_FAILED", $"Failed to read an SMTC thumbnail: {ex.Message}");
            return null;
        }
    }

    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        CurrentSessionChangedEventArgs args)
    {
        RaiseChanged();
    }

    private void OnSessionsChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        SessionsChangedEventArgs args)
    {
        RaiseChanged();
    }

    private sealed record SessionHandlers(
        TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> PlaybackInfoChanged,
        TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> MediaPropertiesChanged,
        TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> TimelinePropertiesChanged);

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ReportDiagnostic("SMTC_EVENT_FAILED", $"An SMTC event subscriber failed: {ex.Message}");
        }
    }

    private void ReportDiagnostic(string code, string message)
    {
        _diagnostic?.Invoke(code, message);
    }
}
