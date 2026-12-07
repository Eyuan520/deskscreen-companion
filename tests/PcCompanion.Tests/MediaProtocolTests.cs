using System.Text;
using PcCompanion.Core.Protocol;

namespace PcCompanion.Tests;

public sealed class MediaProtocolTests
{
    [Fact]
    public void LegacyMediaSnapshot_DeserializesWithStage2Defaults()
    {
        const string json = """
            {"state":"playing","title":"Song","artist":"Artist","album":"Album","positionSeconds":12,"durationSeconds":180,"sourceId":"player","updatedAt":"2026-12-01T08:00:00Z"}
            """;

        var media = JsonLineCodec.Decode<MediaSnapshot>(Encoding.UTF8.GetBytes(json));

        Assert.Equal(MediaPlaybackState.Playing, media.State);
        Assert.Null(media.CoverId);
        Assert.Equal(1.0, media.PlaybackRate);
        Assert.Null(media.Controls);
    }

    [Fact]
    public void LegacyConstructor_RemainsSourceCompatible_AndUsesDefaults()
    {
        var media = new MediaSnapshot(
            MediaPlaybackState.Paused,
            "Song",
            "Artist",
            "Album",
            4,
            100,
            "player",
            DateTime.UtcNow);

        Assert.Null(media.CoverId);
        Assert.Equal(1.0, media.PlaybackRate);
        Assert.Null(media.Controls);
    }

    [Fact]
    public void Stage2MediaSnapshot_RoundTripsCoverRateAndControls()
    {
        var media = new MediaSnapshot(
            MediaPlaybackState.Playing,
            "Song",
            "Artist",
            "Album",
            4,
            100,
            "player",
            DateTime.UtcNow,
            new string('a', 64),
            1.25,
            new MediaControls(true, false, true, true, false));

        var line = JsonLineCodec.Encode(media);
        var decoded = JsonLineCodec.Decode<MediaSnapshot>(line.AsSpan(0, line.Length - 1));

        Assert.Equal(media, decoded);
        var json = Encoding.UTF8.GetString(line);
        Assert.Contains("\"coverId\"", json);
        Assert.Contains("\"playbackRate\":1.25", json);
        Assert.Contains("\"previous\":false", json);
    }

    [Fact]
    public void MediaMessages_RoundTripWithExpectedTypeNames()
    {
        var command = new MediaCommandMessage("request-1", "pause");
        var request = new CoverRequestMessage(new string('b', 64));
        var cover = new MediaCoverMessage(new string('b', 64), "image/jpeg", Convert.ToBase64String(new byte[] { 1, 2, 3 }));

        Assert.Equal("media.command", JsonLineCodec.Decode<MediaCommandMessage>(Encode(command)).Type);
        Assert.Equal("cover.request", JsonLineCodec.Decode<CoverRequestMessage>(Encode(request)).Type);
        Assert.Equal("media.cover", JsonLineCodec.Decode<MediaCoverMessage>(Encode(cover)).Type);
        Assert.Equal("request-1", command.RequestId);
        Assert.Equal("pause", command.Action);
        Assert.Equal(0, cover.Width);
        Assert.Equal(0, cover.Height);
        Assert.Equal(0, cover.TotalBytes);
        Assert.Equal(0, cover.ChunkIndex);
        Assert.Equal(1, cover.ChunkCount);
    }

    [Fact]
    public void MediaCoverMessage_RoundTripsChunkMetadata()
    {
        var cover = new MediaCoverMessage(
            new string('b', 64),
            "image/jpeg",
            Convert.ToBase64String(new byte[] { 1, 2, 3 }),
            Width: 1024,
            Height: 576,
            TotalBytes: 483920,
            ChunkIndex: 2,
            ChunkCount: 12);

        var decoded = JsonLineCodec.Decode<MediaCoverMessage>(Encode(cover));

        Assert.Equal(cover, decoded);
        var json = Encoding.UTF8.GetString(Encode(cover));
        Assert.Contains("\"width\":1024", json);
        Assert.Contains("\"height\":576", json);
        Assert.Contains("\"totalBytes\":483920", json);
        Assert.Contains("\"chunkIndex\":2", json);
        Assert.Contains("\"chunkCount\":12", json);
    }

    [Fact]
    public void LegacyMediaCoverMessage_DeserializesWithChunkDefaults()
    {
        const string json = """
            {"coverId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","mimeType":"image/jpeg","dataBase64":"AQID"}
            """;

        var cover = JsonLineCodec.Decode<MediaCoverMessage>(Encoding.UTF8.GetBytes(json));

        Assert.Equal(0, cover.Width);
        Assert.Equal(0, cover.Height);
        Assert.Equal(0, cover.TotalBytes);
        Assert.Equal(0, cover.ChunkIndex);
        Assert.Equal(1, cover.ChunkCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(40 * 1024)]
    [InlineData(40 * 1024 + 1)]
    [InlineData(80 * 1024)]
    [InlineData(80 * 1024 + 1)]
    [InlineData(512 * 1024)]
    public void MediaCoverChunker_SplitsAt40KiBBoundaries_AndStaysBelowFrameLimit(int totalBytes)
    {
        var data = new byte[totalBytes];
        for (var index = 0; index < data.Length; index++)
        {
            data[index] = (byte)(index % 251);
        }

        var cover = new MediaCoverMessage(
            new string('c', 64),
            "image/jpeg",
            Convert.ToBase64String(data),
            Width: 1024,
            Height: 768);
        var chunks = MediaCoverChunker.Split(cover);
        var expectedCount = Math.Max(1, (totalBytes + MediaCoverChunker.MaxChunkBytes - 1) / MediaCoverChunker.MaxChunkBytes);

        Assert.Equal(expectedCount, chunks.Count);
        Assert.Equal(chunks, chunks.OrderBy(chunk => chunk.ChunkIndex));
        Assert.All(chunks, chunk =>
        {
            Assert.Equal(cover.CoverId, chunk.CoverId);
            Assert.Equal(cover.MimeType, chunk.MimeType);
            Assert.Equal(cover.Width, chunk.Width);
            Assert.Equal(cover.Height, chunk.Height);
            Assert.Equal(totalBytes, chunk.TotalBytes);
            Assert.Equal(expectedCount, chunk.ChunkCount);
            Assert.InRange(Convert.FromBase64String(chunk.DataBase64).Length, 1, MediaCoverChunker.MaxChunkBytes);
            Assert.True(JsonLineCodec.Encode(chunk).Length < ProtocolConstants.MaxLineBytes);
        });
        Assert.Equal(0, chunks[0].ChunkIndex);
        Assert.Equal(expectedCount - 1, chunks[^1].ChunkIndex);
        Assert.Equal(data, chunks.SelectMany(chunk => Convert.FromBase64String(chunk.DataBase64)).ToArray());
    }

    [Fact]
    public void Capabilities_AlwaysContainRequiredEntries_AndOnlySelectedMediaMode()
    {
        var media = ProtocolConstants.CreateServerCapabilities("media.v1");
        var simulation = ProtocolConstants.CreateServerCapabilities("simulation.v1");
        var skeleton = ProtocolConstants.CreateServerCapabilities(null);

        Assert.All(new[] { media, simulation, skeleton }, capabilities =>
        {
            Assert.Contains("snapshot.v1", capabilities);
            Assert.Contains("heartbeat.v1", capabilities);
            Assert.Contains("event.v1", capabilities);
        });
        Assert.Contains("media.v1", media);
        Assert.DoesNotContain("simulation.v1", media);
        Assert.Contains("simulation.v1", simulation);
        Assert.DoesNotContain("media.v1", simulation);
        Assert.DoesNotContain("media.v1", skeleton);
        Assert.DoesNotContain("simulation.v1", skeleton);
        Assert.Equal(1, ProtocolConstants.Version);
    }

    private static ReadOnlySpan<byte> Encode<T>(T message)
    {
        var bytes = JsonLineCodec.Encode(message);
        return bytes.AsSpan(0, bytes.Length - 1);
    }
}
