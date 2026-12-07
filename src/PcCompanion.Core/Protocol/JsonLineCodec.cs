using System.Text;
using System.Text.Json;

namespace PcCompanion.Core.Protocol;

public static class JsonLineCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static byte[] Encode<T>(T message)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Options);
        if (json.Length > ProtocolConstants.MaxLineBytes)
        {
            throw new ProtocolException("MESSAGE_TOO_LARGE", "JSON line exceeds 64 KiB.");
        }

        var line = new byte[json.Length + 1];
        json.CopyTo(line, 0);
        line[^1] = (byte)'\n';
        return line;
    }

    public static T Decode<T>(ReadOnlySpan<byte> payload)
    {
        var json = StrictUtf8.GetString(payload);
        return JsonSerializer.Deserialize<T>(json, ProtocolJson.Options)
            ?? throw new JsonException("JSON line cannot be null.");
    }

    public static bool TryReadHello(string line, out HelloMessage? hello, out ProtocolException? error)
    {
        hello = null;
        error = null;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            error = new ProtocolException("INVALID_JSON", $"Invalid JSON: {ex.Message}");
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = new ProtocolException("INVALID_HELLO", "The first message must be a hello object.");
                return false;
            }

            if (!root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String ||
                !string.Equals(typeElement.GetString(), "hello", StringComparison.Ordinal))
            {
                error = new ProtocolException("INVALID_HELLO", "The first message must have type 'hello'.");
                return false;
            }

            if (!root.TryGetProperty("protocolVersion", out var versionElement) ||
                versionElement.ValueKind != JsonValueKind.Number ||
                !versionElement.TryGetInt32(out var version))
            {
                error = new ProtocolException("INVALID_HELLO", "hello.protocolVersion must be an integer.");
                return false;
            }

            if (version != ProtocolConstants.Version)
            {
                error = new ProtocolException(
                    "PROTOCOL_VERSION_MISMATCH",
                    $"Unsupported protocol version '{version}'; expected {ProtocolConstants.Version}.");
                return false;
            }

            try
            {
                hello = root.Deserialize<HelloMessage>(ProtocolJson.Options);
            }
            catch (JsonException ex)
            {
                error = new ProtocolException("INVALID_HELLO", $"Invalid hello: {ex.Message}");
                return false;
            }

            if (hello is null || string.IsNullOrWhiteSpace(hello.DeviceId) ||
                string.IsNullOrWhiteSpace(hello.Client))
            {
                error = new ProtocolException("INVALID_HELLO", "hello.deviceId and hello.client are required.");
                return false;
            }

            hello = hello with
            {
                Type = "hello",
                AppVersion = hello.AppVersion ?? string.Empty,
                Capabilities = hello.Capabilities ?? Array.Empty<string>()
            };
            return true;
        }
    }

    public static bool TryReadClientType(string line, out string type, out ProtocolException? error)
    {
        type = string.Empty;
        error = null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                error = new ProtocolException("INVALID_MESSAGE", "Client messages must be objects with a string type.");
                return false;
            }

            type = typeElement.GetString() ?? string.Empty;
            return true;
        }
        catch (JsonException ex)
        {
            error = new ProtocolException("INVALID_JSON", $"Invalid JSON: {ex.Message}");
            return false;
        }
    }
}
