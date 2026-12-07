using System.Text;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;
using PcCompanion.Core.Transport;

namespace PcCompanion.Tests;

public sealed class CodecTests
{
    [Fact]
    public void Hello_RoundTrips_AndIgnoresUnknownFields()
    {
        const string json = """
            {"type":"hello","protocolVersion":1,"deviceId":"pad","client":"android","appVersion":"0.1.0","capabilities":["snapshot.v1"],"future":{"x":1}}
            """;

        var parsed = JsonLineCodec.TryReadHello(json, out var hello, out var error);

        Assert.True(parsed);
        Assert.Null(error);
        Assert.Equal("pad", hello!.DeviceId);
        Assert.Equal("android", hello.Client);
        Assert.Equal("snapshot.v1", Assert.Single(hello.Capabilities));
    }

    [Fact]
    public void Hello_RejectsProtocolVersionMismatch()
    {
        const string json = """
            {"type":"hello","protocolVersion":2,"deviceId":"pad","client":"android"}
            """;

        var parsed = JsonLineCodec.TryReadHello(json, out _, out var error);

        Assert.False(parsed);
        Assert.NotNull(error);
        Assert.Equal("PROTOCOL_VERSION_MISMATCH", error.Code);
        Assert.True(error.Fatal);
    }

    [Fact]
    public void Hello_RequiresDeviceAndClient()
    {
        const string json = """
            {"type":"hello","protocolVersion":1,"deviceId":"","client":""}
            """;

        Assert.False(JsonLineCodec.TryReadHello(json, out _, out var error));
        Assert.Equal("INVALID_HELLO", error!.Code);
    }

    [Fact]
    public void Encode_AppendsExactlyOneNewline_AndRoundTripsCamelCaseEnum()
    {
        var snapshot = SnapshotStore.CreateInitialSnapshot() with
        {
            Media = SnapshotStore.CreateInitialSnapshot().Media with { State = MediaPlaybackState.Playing }
        };

        var line = JsonLineCodec.Encode(new SnapshotMessage("snapshot", snapshot));
        var decoded = JsonLineCodec.Decode<SnapshotMessage>(line.AsSpan(0, line.Length - 1));

        Assert.Equal((byte)'\n', line[^1]);
        Assert.DoesNotContain((byte)'\n', line.AsSpan(0, line.Length - 1).ToArray());
        Assert.Equal(MediaPlaybackState.Playing, decoded.Snapshot.Media.State);
        Assert.Contains("\"state\":\"playing\"", Encoding.UTF8.GetString(line));
        Assert.Contains("\"snapshotId\"", Encoding.UTF8.GetString(line));
    }

    [Fact]
    public void Encode_RejectsPayloadLargerThan64KiB()
    {
        var message = new { type = "unknown", payload = new string('x', ProtocolConstants.MaxLineBytes) };

        var error = Assert.Throws<ProtocolException>(() => JsonLineCodec.Encode(message));

        Assert.Equal("MESSAGE_TOO_LARGE", error.Code);
    }

    [Fact]
    public async Task JsonLineReader_AcceptsExactly64KiB()
    {
        var bytes = new byte[ProtocolConstants.MaxLineBytes + 1];
        Array.Fill(bytes, (byte)'a');
        bytes[^1] = (byte)'\n';
        using var stream = new MemoryStream(bytes);
        var reader = new JsonLineReader(stream);

        var line = await reader.ReadLineAsync(CancellationToken.None);

        Assert.NotNull(line);
        Assert.Equal(ProtocolConstants.MaxLineBytes, line!.Length);
    }

    [Fact]
    public async Task JsonLineReader_RejectsMoreThan64KiB()
    {
        var bytes = new byte[ProtocolConstants.MaxLineBytes + 2];
        Array.Fill(bytes, (byte)'a');
        bytes[^1] = (byte)'\n';
        using var stream = new MemoryStream(bytes);
        var reader = new JsonLineReader(stream);

        var error = await Assert.ThrowsAsync<ProtocolException>(() => reader.ReadLineAsync(CancellationToken.None).AsTask());

        Assert.Equal("MESSAGE_TOO_LARGE", error.Code);
    }

    [Fact]
    public async Task JsonLineReader_RejectsInvalidUtf8AndUnterminatedLines()
    {
        var invalidUtf8 = new byte[] { 0x7b, 0x22, 0x78, 0x22, 0x3a, 0x22, 0xff, 0x22, 0x7d, 0x0a };
        using var invalidStream = new MemoryStream(invalidUtf8);
        var invalidReader = new JsonLineReader(invalidStream);
        var utf8Error = await Assert.ThrowsAsync<ProtocolException>(() => invalidReader.ReadLineAsync(CancellationToken.None).AsTask());
        Assert.Equal("INVALID_UTF8", utf8Error.Code);

        using var unterminatedStream = new MemoryStream(Encoding.UTF8.GetBytes("{\"type\":\"heartbeat\"}"));
        var unterminatedReader = new JsonLineReader(unterminatedStream);
        var lineError = await Assert.ThrowsAsync<ProtocolException>(() => unterminatedReader.ReadLineAsync(CancellationToken.None).AsTask());
        Assert.Equal("UNTERMINATED_LINE", lineError.Code);
    }

    [Fact]
    public void ClientType_AllowsUnknownFields_ButRejectsMalformedJson()
    {
        const string valid = """{"type":"future.message","unknown":true}""";
        Assert.True(JsonLineCodec.TryReadClientType(valid, out var type, out _));
        Assert.Equal("future.message", type);

        Assert.False(JsonLineCodec.TryReadClientType("{bad", out _, out var error));
        Assert.Equal("INVALID_JSON", error!.Code);
    }
}
