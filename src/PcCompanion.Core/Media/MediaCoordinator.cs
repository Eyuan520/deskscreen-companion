using System.Security.Cryptography;
using System.Text;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Core.Media;

public sealed record MediaCoordinatorOptions(
    TimeSpan? StateDebounce = null,
    TimeSpan? MetadataDebounce = null,
    TimeSpan? ProgressInterval = null)
{
    public TimeSpan StateDebouncePeriod { get; } = StateDebounce ?? TimeSpan.FromMilliseconds(150);
    public TimeSpan MetadataDebouncePeriod { get; } = MetadataDebounce ?? TimeSpan.FromMilliseconds(250);
    public TimeSpan ProgressUpdatePeriod { get; } = ProgressInterval ?? TimeSpan.FromSeconds(1);
}

public sealed class MediaCoordinator : IDisposable
{
    private readonly IMediaSessionSource _source;
    private readonly SnapshotStore _snapshots;
    private readonly ISnapshotBroadcaster _broadcaster;
    private readonly CoverCache _covers;
    private readonly MediaCoordinatorOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string, string>? _diagnostic;
    private readonly MediaResourceStore? _resources;
    private readonly IOnlineMediaLookup? _onlineLookup;
    private readonly string? _resourceBaseUrl;
    private readonly MediaSessionSelector _selector = new();
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _publishGate = new(1, 1);
    private readonly SemaphoreSlim _coverGate = new(1, 1);
    private CancellationTokenSource? _stateDebounce;
    private CancellationTokenSource? _metadataDebounce;
    private CancellationTokenSource? _progressLoop;
    private MediaSessionSnapshot? _selected;
    private string? _coverInputHash;
    private string? _coverMetadataKey;
    private string? _coverId;
    private string? _fallbackCoverUrl;
    private long _coverRevision;
    private long _refreshVersion;
    private string? _onlineLookupKey;
    private string? _onlineAlbum;
    private string? _onlineCoverUrl;
    private string? _onlineLyricUrl;
    private double? _onlineDurationSeconds;
    private bool _started;
    private bool _disposed;

    public MediaCoordinator(
        IMediaSessionSource source,
        SnapshotStore snapshots,
        ISnapshotBroadcaster broadcaster,
        CoverCache covers,
        MediaCoordinatorOptions? options = null,
        TimeProvider? timeProvider = null,
        Action<string, string>? diagnostic = null,
        MediaResourceStore? resources = null,
        IOnlineMediaLookup? onlineLookup = null,
        string? resourceBaseUrl = null)
    {
        _source = source;
        _snapshots = snapshots;
        _broadcaster = broadcaster;
        _covers = covers;
        _options = options ?? new MediaCoordinatorOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _diagnostic = diagnostic;
        _resources = resources;
        _onlineLookup = onlineLookup;
        _resourceBaseUrl = resourceBaseUrl;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        _source.Changed += OnSourceChanged;
        await _source.StartAsync(cancellationToken).ConfigureAwait(false);
        _started = true;
        var version = Interlocked.Increment(ref _refreshVersion);
        await RefreshAsync(version, forcePublish: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<MediaCommandResult> ExecuteCommandAsync(
        MediaCommandAction action,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (action is < MediaCommandAction.Play or > MediaCommandAction.Previous)
        {
            return new MediaCommandResult(false, "UNSUPPORTED");
        }

        string sourceId;
        lock (_stateGate)
        {
            if (_selected is null)
            {
                return new MediaCommandResult(false, "NO_ACTIVE_SOURCE");
            }

            sourceId = _selected.SourceId;
        }

        try
        {
            var result = await _source.ExecuteCommandAsync(sourceId, action, cancellationToken).ConfigureAwait(false);
            if (result.Ok)
            {
                var version = Interlocked.Increment(ref _refreshVersion);
                await RefreshAsync(version, forcePublish: false, cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportDiagnostic("MEDIA_COMMAND_FAILED", $"Media command '{action}' failed: {ex.Message}");
            return new MediaCommandResult(false, "MEDIA_SOURCE_ERROR");
        }
    }

    public async Task<MediaCoverMessage?> GetCoverAsync(string coverId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CoverCache.IsValidCoverId(coverId))
        {
            return null;
        }

        var cached = await _covers.GetAsync(coverId, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            return ToMessage(cached);
        }

        try
        {
            var version = Interlocked.Increment(ref _refreshVersion);
            await RefreshAsync(version, forcePublish: false, cancellationToken).ConfigureAwait(false);
            await ProcessSelectedCoverAsync(version, cancellationToken, publishWhenReady: false, force: true).ConfigureAwait(false);
            cached = await _covers.GetAsync(coverId, cancellationToken).ConfigureAwait(false);
            return cached is null ? null : ToMessage(cached);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportDiagnostic("COVER_REQUEST_FAILED", $"Cover request failed: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _source.Changed -= OnSourceChanged;
        Cancel(ref _stateDebounce);
        Cancel(ref _metadataDebounce);
        Cancel(ref _progressLoop);
        _refreshGate.Dispose();
        _publishGate.Dispose();
        _coverGate.Dispose();
    }

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_started)
        {
            return;
        }

        var version = Interlocked.Increment(ref _refreshVersion);
        _ = RefreshSafelyAsync(version);
    }

    private async Task RefreshSafelyAsync(long version)
    {
        try
        {
            await RefreshAsync(version, forcePublish: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception ex)
        {
            ReportDiagnostic("MEDIA_REFRESH_FAILED", $"Failed to refresh media sessions: {ex.Message}");
        }
    }

    private async Task RefreshAsync(long version, bool forcePublish, CancellationToken cancellationToken)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (version != Interlocked.Read(ref _refreshVersion) && !forcePublish)
            {
                return;
            }

            var sessions = await _source.GetSessionsAsync(cancellationToken).ConfigureAwait(false);
            if (version != Interlocked.Read(ref _refreshVersion) && !forcePublish)
            {
                return;
            }

            bool stateChanged;
            bool metadataChanged;
            bool coverInputChanged;
            MediaSessionSnapshot? onlineLookupTarget = null;
            string? onlineLookupKey = null;
            lock (_stateGate)
            {
                var previous = _selected;
                var selected = _selector.Select(sessions);
                _selected = selected;
                stateChanged = !forcePublish && StateKey(previous) != StateKey(selected);
                metadataChanged = !forcePublish && MetadataKey(previous) != MetadataKey(selected);
                coverInputChanged = ThumbnailHash(previous?.ThumbnailData) != ThumbnailHash(selected?.ThumbnailData);
                if (coverInputChanged || metadataChanged)
                {
                    _coverRevision++;
                    _coverInputHash = null;
                    _coverId = null;
                    _fallbackCoverUrl = null;
                    _coverMetadataKey = MetadataKey(selected);
                }

                var lookupKey = LookupKey(selected);
                if (lookupKey != _onlineLookupKey)
                {
                    _onlineLookupKey = lookupKey;
                    _onlineAlbum = null;
                    _onlineCoverUrl = null;
                    _onlineLyricUrl = null;
                    _onlineDurationSeconds = null;
                    if (selected is not null && lookupKey.Length > 0)
                    {
                        onlineLookupTarget = selected;
                        onlineLookupKey = lookupKey;
                    }
                }
            }

            if (forcePublish)
            {
                await PublishCurrentAsync().ConfigureAwait(false);
            }
            else if (stateChanged)
            {
                var cancellation = ResetDebounce(ref _stateDebounce);
                _ = PublishAfterDelayAsync(cancellation, _options.StateDebouncePeriod);
            }

            if (metadataChanged)
            {
                ScheduleMetadataPublication();
            }

            UpdateProgressLoop();
            if (coverInputChanged || metadataChanged)
            {
                _ = ProcessSelectedCoverSafelyAsync(version);
            }

            if (onlineLookupTarget is not null &&
                onlineLookupKey is not null &&
                _onlineLookup is not null &&
                _resources is not null &&
                !string.IsNullOrWhiteSpace(_resourceBaseUrl))
            {
                _ = ResolveOnlineMetadataSafelyAsync(onlineLookupTarget, onlineLookupKey);
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task ProcessSelectedCoverSafelyAsync(long version)
    {
        try
        {
            await ProcessSelectedCoverAsync(version, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception ex)
        {
            ReportDiagnostic("COVER_PROCESS_FAILED", $"Failed to process media cover: {ex.Message}");
        }
    }

    private async Task ProcessSelectedCoverAsync(
        long version,
        CancellationToken cancellationToken,
        bool publishWhenReady = true,
        bool force = false)
    {
        await _coverGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            MediaSessionSnapshot? selected;
            byte[]? thumbnail;
            string? inputHash;
            string metadataKey;
            long revision = 0;
            bool clearAndPublish;
            lock (_stateGate)
            {
                selected = _selected;
                thumbnail = selected?.ThumbnailData;
                inputHash = ThumbnailHash(thumbnail);
                metadataKey = MetadataKey(selected) ?? string.Empty;
                if (!force && inputHash is not null && inputHash == _coverInputHash && metadataKey == _coverMetadataKey)
                {
                    return;
                }

                clearAndPublish = inputHash is null &&
                    (_coverId is not null || _coverInputHash is not null || _fallbackCoverUrl is not null);
                if (inputHash is null)
                {
                    _coverId = null;
                    _coverInputHash = null;
                    _fallbackCoverUrl = null;
                    _coverMetadataKey = metadataKey;
                    _coverRevision++;
                }
                else
                {
                    revision = ++_coverRevision;
                    _coverInputHash = inputHash;
                    _coverMetadataKey = metadataKey;
                    _coverId = null;
                    _fallbackCoverUrl = null;
                }
            }

            if (inputHash is null)
            {
                if (clearAndPublish && publishWhenReady)
                {
                    ScheduleMetadataPublication();
                }

                return;
            }

            var fallbackCoverUrl = PublishOriginalCover(thumbnail!);
            var cached = await _covers.GetOrAddAsync(thumbnail!, cancellationToken).ConfigureAwait(false);
            bool publish;
            lock (_stateGate)
            {
                publish = revision == _coverRevision &&
                    ReferenceEquals(selected, _selected) &&
                    metadataKey == _coverMetadataKey;
                if (publish)
                {
                    _coverId = cached?.CoverId;
                    _fallbackCoverUrl = fallbackCoverUrl;
                }
            }

            if (publish && publishWhenReady)
            {
                ScheduleMetadataPublication();
            }
        }
        finally
        {
            _coverGate.Release();
        }
    }

    private string? PublishOriginalCover(byte[] thumbnail)
    {
        if (_resources is null || string.IsNullOrWhiteSpace(_resourceBaseUrl))
        {
            return null;
        }

        if (thumbnail.Length == 0 || thumbnail.Length > MediaResourceStore.MaxCoverBytes)
        {
            return null;
        }

        try
        {
            var id = _resources.Put(MediaResourceKind.Cover, thumbnail, GuessImageContentType(thumbnail));
            return $"{_resourceBaseUrl.TrimEnd('/')}/media/cover/{id}";
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string GuessImageContentType(byte[] data)
    {
        if (data.Length >= 4 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            return "image/png";
        }

        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (data.Length >= 4 &&
            data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F')
        {
            return "image/webp";
        }

        if (data.Length >= 3 && data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F')
        {
            return "image/gif";
        }

        return "image/jpeg";
    }

    private async Task ResolveOnlineMetadataSafelyAsync(MediaSessionSnapshot target, string lookupKey)
    {
        try
        {
            var metadata = await _onlineLookup!
                .LookupAsync(target.Title, target.Artist, target.Album)
                .ConfigureAwait(false);
            if (metadata is null)
            {
                return;
            }

            var baseUrl = _resourceBaseUrl!.TrimEnd('/');
            string? coverUrl = null;
            string? lyricUrl = null;
            if (metadata.CoverData is { Length: > 0 } coverData)
            {
                var coverId = _resources!.Put(MediaResourceKind.Cover, coverData, "image/jpeg");
                coverUrl = $"{baseUrl}/media/cover/{coverId}";
            }

            if (!string.IsNullOrWhiteSpace(metadata.LyricText))
            {
                var lyricBytes = Encoding.UTF8.GetBytes(metadata.LyricText);
                if (lyricBytes.Length <= MediaResourceStore.MaxLyricBytes)
                {
                    var lyricId = _resources!.Put(MediaResourceKind.Lyrics, lyricBytes, "text/plain; charset=utf-8");
                    lyricUrl = $"{baseUrl}/media/lyrics/{lyricId}.lrc";
                }
            }

            if (coverUrl is null && lyricUrl is null && metadata.Album is null && metadata.DurationSeconds is null)
            {
                return;
            }

            bool publish;
            lock (_stateGate)
            {
                publish = LookupKey(_selected) == lookupKey;
                if (publish)
                {
                    _onlineAlbum = metadata.Album;
                    _onlineCoverUrl = coverUrl;
                    _onlineLyricUrl = lyricUrl;
                    _onlineDurationSeconds = metadata.DurationSeconds is > 0
                        ? metadata.DurationSeconds
                        : null;
                }
            }

            if (publish)
            {
                ScheduleMetadataPublication();
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception ex)
        {
            ReportDiagnostic("ONLINE_METADATA_FAILED", $"Online metadata lookup failed: {ex.Message}");
        }
    }

    private void ScheduleMetadataPublication()
    {
        var cancellation = ResetDebounce(ref _metadataDebounce);
        _ = PublishAfterDelayAsync(cancellation, _options.MetadataDebouncePeriod);
    }

    private async Task PublishAfterDelayAsync(CancellationTokenSource cancellation, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _timeProvider, cancellation.Token).ConfigureAwait(false);
            await PublishCurrentAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_stateDebounce, cancellation))
                {
                    _stateDebounce = null;
                }
                else if (ReferenceEquals(_metadataDebounce, cancellation))
                {
                    _metadataDebounce = null;
                }
            }
        }
    }

    private async Task PublishCurrentAsync()
    {
        await _publishGate.WaitAsync().ConfigureAwait(false);
        try
        {
            MediaSnapshot media;
            lock (_stateGate)
            {
                media = CreateMediaSnapshot(_selected, _coverId);
            }

            var snapshot = _snapshots.UpdateMedia(media);
            await _broadcaster.BroadcastMediaChangedAsync(snapshot).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportDiagnostic("MEDIA_PUBLISH_FAILED", $"Failed to publish media snapshot: {ex.Message}");
        }
        finally
        {
            _publishGate.Release();
        }
    }

    private MediaSnapshot CreateMediaSnapshot(MediaSessionSnapshot? selected, string? coverId)
    {
        var now = DateTime.UtcNow;
        if (selected is null)
        {
            var sourceId = _source.Capability == "simulation.v1" ? "simulation" : "smtc";
            return new MediaSnapshot(
                MediaPlaybackState.Stopped,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                sourceId,
                now,
                CoverId: null,
                PlaybackRate: 1.0,
                Controls: new MediaControls(false, false, false, false, false));
        }

        var position = selected.Position.TotalSeconds;
        if (selected.State == MediaPlaybackState.Playing)
        {
            var elapsed = Math.Max(0, (_timeProvider.GetUtcNow() - selected.ObservedAt).TotalSeconds);
            position += elapsed * NormalizeRate(selected.PlaybackRate);
        }

        if (selected.State == MediaPlaybackState.Stopped)
        {
            position = 0;
        }

        var duration = Math.Max(0, selected.Duration.TotalSeconds);
        if (duration <= 0 && _onlineDurationSeconds is > 0)
        {
            duration = _onlineDurationSeconds.Value;
        }

        position = duration > 0 ? Math.Clamp(position, 0, duration) : Math.Max(0, position);
        var album = string.IsNullOrWhiteSpace(selected.Album) ? _onlineAlbum ?? string.Empty : selected.Album;
        return new MediaSnapshot(
            selected.State,
            selected.Title ?? string.Empty,
            selected.Artist ?? string.Empty,
            album,
            position,
            duration,
            string.IsNullOrWhiteSpace(selected.SourceId) ? "unknown" : selected.SourceId,
            now,
            coverId,
            NormalizeRate(selected.PlaybackRate),
            selected.Controls,
            _onlineCoverUrl ?? _fallbackCoverUrl,
            _onlineLyricUrl);
    }

    private void UpdateProgressLoop()
    {
        bool playing;
        lock (_stateGate)
        {
            playing = _selected?.State == MediaPlaybackState.Playing;
            if (!playing && _progressLoop is not null)
            {
                Cancel(ref _progressLoop);
            }

            if (playing && _progressLoop is null)
            {
                _progressLoop = new CancellationTokenSource();
                _ = ProgressLoopAsync(_progressLoop);
            }
        }
    }

    private async Task ProgressLoopAsync(CancellationTokenSource cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                await Task.Delay(_options.ProgressUpdatePeriod, _timeProvider, cancellation.Token).ConfigureAwait(false);
                bool playing;
                lock (_stateGate)
                {
                    playing = _selected?.State == MediaPlaybackState.Playing;
                }

                if (!playing)
                {
                    return;
                }

                await PublishCurrentAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_progressLoop, cancellation))
                {
                    _progressLoop = null;
                }
            }
        }
    }

    private static CancellationTokenSource ResetDebounce(ref CancellationTokenSource? field)
    {
        Cancel(ref field);
        var cancellation = new CancellationTokenSource();
        field = cancellation;
        return cancellation;
    }

    private static void Cancel(ref CancellationTokenSource? cancellation)
    {
        var previous = cancellation;
        cancellation = null;
        if (previous is null)
        {
            return;
        }

        previous.Cancel();
        previous.Dispose();
    }

    private static string? StateKey(MediaSessionSnapshot? selected)
    {
        return selected is null
            ? null
            : $"{selected.State}|{NormalizeRate(selected.PlaybackRate):0.###}|{selected.Controls.Play}|{selected.Controls.Pause}|{selected.Controls.Stop}|{selected.Controls.Next}|{selected.Controls.Previous}";
    }

    private static string? MetadataKey(MediaSessionSnapshot? selected)
    {
        return selected is null
            ? null
            : $"{selected.SourceId}|{selected.Title}|{selected.Artist}|{selected.Album}|{selected.Duration.Ticks}";
    }

    private static string LookupKey(MediaSessionSnapshot? selected)
    {
        return selected is null
            ? string.Empty
            : $"{selected.Title}\u0000{selected.Artist}\u0000{selected.Album}".Trim().ToLowerInvariant();
    }

    private static string? ThumbnailHash(byte[]? bytes)
    {
        return bytes is null || bytes.Length == 0
            ? null
            : Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static double NormalizeRate(double rate)
    {
        return double.IsFinite(rate) && rate > 0 ? rate : 1.0;
    }

    private static MediaCoverMessage ToMessage(CachedCover cover)
    {
        var chunkCount = Math.Max(1, (cover.Data.Length + MediaCoverChunker.MaxChunkBytes - 1) / MediaCoverChunker.MaxChunkBytes);
        return new MediaCoverMessage(
            cover.CoverId,
            cover.MimeType,
            Convert.ToBase64String(cover.Data),
            cover.Width,
            cover.Height,
            cover.Data.Length,
            0,
            chunkCount);
    }

    private void ReportDiagnostic(string code, string message)
    {
        _diagnostic?.Invoke(code, message);
    }
}
