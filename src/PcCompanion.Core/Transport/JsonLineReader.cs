using System.Text;
using PcCompanion.Core.Protocol;

namespace PcCompanion.Core.Transport;

public sealed class JsonLineReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[4096];
    private readonly MemoryStream _line = new();
    private int _bufferOffset;
    private int _bufferLength;

    public JsonLineReader(Stream stream)
    {
        _stream = stream;
    }

    public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (_bufferOffset == _bufferLength)
            {
                _bufferLength = await _stream.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                _bufferOffset = 0;
                if (_bufferLength == 0)
                {
                    if (_line.Length != 0)
                    {
                        throw new ProtocolException("UNTERMINATED_LINE", "Connection closed before the JSON line was terminated.");
                    }

                    return null;
                }
            }

            var value = _buffer[_bufferOffset++];
            if (value == (byte)'\n')
            {
                var payload = _line.ToArray();
                _line.SetLength(0);
                try
                {
                    var text = StrictUtf8.GetString(payload);
                    return text.EndsWith('\r') ? text[..^1] : text;
                }
                catch (DecoderFallbackException ex)
                {
                    throw new ProtocolException("INVALID_UTF8", $"JSON line is not valid UTF-8: {ex.Message}");
                }
            }

            if (_line.Length >= ProtocolConstants.MaxLineBytes)
            {
                throw new ProtocolException("MESSAGE_TOO_LARGE", "JSON line exceeds 64 KiB.");
            }

            _line.WriteByte(value);
        }
    }
}
