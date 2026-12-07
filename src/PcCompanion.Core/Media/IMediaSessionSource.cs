using PcCompanion.Core.Protocol;

namespace PcCompanion.Core.Media;

public enum MediaCommandAction
{
    Play,
    Pause,
    Stop,
    Next,
    Previous
}

public sealed record MediaCommandResult(bool Ok, string? ErrorCode = null);

public sealed record MediaSessionSnapshot(
    string SourceId,
    MediaPlaybackState State,
    string Title,
    string Artist,
    string Album,
    TimeSpan Position,
    TimeSpan Duration,
    double PlaybackRate,
    MediaControls Controls,
    DateTimeOffset ObservedAt,
    byte[]? ThumbnailData = null,
    bool IsSystemCurrent = false);

public interface IMediaSessionSource
{
    string Capability { get; }
    event EventHandler? Changed;

    Task StartAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MediaSessionSnapshot>> GetSessionsAsync(CancellationToken cancellationToken = default);
    Task<MediaCommandResult> ExecuteCommandAsync(
        string sourceId,
        MediaCommandAction action,
        CancellationToken cancellationToken = default);
}
