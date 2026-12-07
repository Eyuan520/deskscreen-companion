using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcCompanion.Core.Protocol;

public enum MediaPlaybackState
{
    Stopped,
    Playing,
    Paused
}

public sealed record MediaControls(
    [property: JsonPropertyName("play")] bool Play,
    [property: JsonPropertyName("pause")] bool Pause,
    [property: JsonPropertyName("stop")] bool Stop,
    [property: JsonPropertyName("next")] bool Next,
    [property: JsonPropertyName("previous")] bool Previous);

[method: JsonConstructor]
public sealed record MediaSnapshot(
    [property: JsonPropertyName("state")] MediaPlaybackState State,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("album")] string Album,
    [property: JsonPropertyName("positionSeconds")] double PositionSeconds,
    [property: JsonPropertyName("durationSeconds")] double DurationSeconds,
    [property: JsonPropertyName("sourceId")] string SourceId,
    [property: JsonPropertyName("updatedAt")] DateTime UpdatedAt,
    [property: JsonPropertyName("coverId")] string? CoverId = null,
    [property: JsonPropertyName("playbackRate")] double PlaybackRate = 1.0,
    [property: JsonPropertyName("controls")] MediaControls? Controls = null,
    [property: JsonPropertyName("coverUrl")] string? CoverUrl = null,
    [property: JsonPropertyName("lyricUrl")] string? LyricUrl = null)
{
    public MediaSnapshot(
        MediaPlaybackState state,
        string title,
        string artist,
        string album,
        double positionSeconds,
        double durationSeconds,
        string sourceId,
        DateTime updatedAt)
        : this(
            state,
            title,
            artist,
            album,
            positionSeconds,
            durationSeconds,
            sourceId,
            updatedAt,
            CoverId: null,
            PlaybackRate: 1.0,
            Controls: null)
    {
    }
}

public sealed record MediaCommandMessage(
    [property: JsonPropertyName("requestId")] string RequestId,
    [property: JsonPropertyName("action")] string Action)
{
    [property: JsonPropertyName("type")]
    public string Type { get; init; } = "media.command";
}

public sealed record CoverRequestMessage(
    [property: JsonPropertyName("coverId")] string CoverId)
{
    [property: JsonPropertyName("type")]
    public string Type { get; init; } = "cover.request";
}

public sealed record MediaCoverMessage(
    [property: JsonPropertyName("coverId")] string CoverId,
    [property: JsonPropertyName("mimeType")] string MimeType,
    [property: JsonPropertyName("dataBase64")] string DataBase64,
    [property: JsonPropertyName("width")] int Width = 0,
    [property: JsonPropertyName("height")] int Height = 0,
    [property: JsonPropertyName("totalBytes")] int TotalBytes = 0,
    [property: JsonPropertyName("chunkIndex")] int ChunkIndex = 0,
    [property: JsonPropertyName("chunkCount")] int ChunkCount = 1)
{
    [property: JsonPropertyName("type")]
    public string Type { get; init; } = "media.cover";
}

public static class MediaCoverChunker
{
    public const int MaxChunkBytes = 40 * 1024;

    public static IReadOnlyList<MediaCoverMessage> Split(MediaCoverMessage cover)
    {
        ArgumentNullException.ThrowIfNull(cover);
        var data = Convert.FromBase64String(cover.DataBase64);
        var chunkCount = Math.Max(1, (data.Length + MaxChunkBytes - 1) / MaxChunkBytes);
        var chunks = new List<MediaCoverMessage>(chunkCount);
        for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            var offset = chunkIndex * MaxChunkBytes;
            var length = Math.Min(MaxChunkBytes, data.Length - offset);
            chunks.Add(new MediaCoverMessage(
                cover.CoverId,
                cover.MimeType,
                Convert.ToBase64String(data, offset, length),
                cover.Width,
                cover.Height,
                data.Length,
                chunkIndex,
                chunkCount));
        }

        return chunks;
    }
}

public sealed record AgentTaskSnapshot(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("appId")] string AppId = "",
    [property: JsonPropertyName("appName")] string AppName = "",
    [property: JsonPropertyName("confidence")] string Confidence = "dedicated",
    [property: JsonPropertyName("startedAt")] DateTime? StartedAt = null,
    [property: JsonPropertyName("updatedAt")] DateTime? UpdatedAt = null);

public sealed record AgentTaskChangedPayload(
    [property: JsonPropertyName("change")] string Change,
    [property: JsonPropertyName("task")] AgentTaskSnapshot Task);

public sealed record StateSnapshot(
    [property: JsonPropertyName("snapshotId")] string SnapshotId,
    [property: JsonPropertyName("createdAt")] DateTime CreatedAt,
    [property: JsonPropertyName("connection")] string Connection,
    [property: JsonPropertyName("media")] MediaSnapshot Media,
    [property: JsonPropertyName("agentTasks")] IReadOnlyList<AgentTaskSnapshot> AgentTasks);

public sealed record HelloMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("protocolVersion")] int ProtocolVersion,
    [property: JsonPropertyName("deviceId")] string DeviceId,
    [property: JsonPropertyName("client")] string Client,
    [property: JsonPropertyName("appVersion")] string AppVersion,
    [property: JsonPropertyName("capabilities")] IReadOnlyList<string> Capabilities);

public sealed record HeartbeatMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("timestamp")] DateTime Timestamp);

public sealed record WelcomeMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("protocolVersion")] int ProtocolVersion,
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("serverTime")] DateTime ServerTime,
    [property: JsonPropertyName("capabilities")] IReadOnlyList<string> Capabilities,
    [property: JsonPropertyName("snapshot")] StateSnapshot Snapshot);

public sealed record SnapshotMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("snapshot")] StateSnapshot Snapshot);

public sealed record EventMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("seq")] long Seq,
    [property: JsonPropertyName("eventType")] string EventType,
    [property: JsonPropertyName("occurredAt")] DateTime OccurredAt,
    [property: JsonPropertyName("payload")] JsonElement Payload);

public sealed record ErrorMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("fatal")] bool Fatal);

public sealed record GoodbyeMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("reason")] string Reason);
