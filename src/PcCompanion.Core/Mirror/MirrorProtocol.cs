using System.Buffers.Binary;

namespace PcCompanion.Core.Mirror;

/// <summary>
/// 副屏视频通道的二进制帧协议。与主连接的 NDJSON 报文完全隔离，避免视频帧挤占心跳通道。
///
/// 客户端 → PC 握手（12 字节）：
///   magic "DSM1"(4) + version(1) + flags(1, bit0=扩展屏) + reserved(2) + maxWidth(2) + maxHeight(2)
///
/// 客户端 → PC 触控（10 字节）：
///   type(1)=0x10 + action(1: 0 抬起 / 1 按下 / 2 移动) + x(4 归一化 float) + y(4 归一化 float)
///
/// 客户端 → PC 滚动（3 字节）：
///   type(1)=0x11 + delta(2, int16)
///
/// PC → 客户端 编码参数（变长）：
///   type(1)=0x02 + width(2) + height(2) + fps(1) + reserved(1) + spsLen(2) + sps + ppsLen(2) + pps
///
/// PC → 客户端 视频帧：
///   type(1)=0x01 + sequence(4) + capturedAtMs(8) + flags(1, bit0=关键帧) + payloadLen(4) + payload
///
/// PC → 客户端 错误：
///   type(1)=0x03 + code(1) + messageLen(2) + message(UTF-8)
/// </summary>
public static class MirrorProtocol
{
    public const uint Magic = 0x314D5344; // "DSM1" little-endian
    public const byte Version = 1;

    public const byte TypeFrame = 0x01;
    public const byte TypeConfig = 0x02;
    public const byte TypeError = 0x03;
    public const byte TypeTouch = 0x10;
    public const byte TypeScroll = 0x11;

    public const int HandshakeSize = 12;
    public const int FrameHeaderSize = 18;
    public const int TouchSize = 10;
    public const int ScrollSize = 3;

    public const byte ErrorCaptureUnavailable = 1;
    public const byte ErrorEncoderUnavailable = 2;
    public const byte ErrorBusy = 3;
    public const byte ErrorVddNotInstalled = 4;
    public const byte ErrorVirtualDisplayUnavailable = 5;
    public const byte ErrorExtensionDisabled = 6;

    /// <summary>握手 flags 的 bit0：请求扩展屏而不是主屏镜像。</summary>
    public const byte HandshakeFlagExtended = 0x01;

    public static byte[] BuildHandshake(int maxWidth, int maxHeight, byte flags = 0)
    {
        var buffer = new byte[HandshakeSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), Magic);
        buffer[4] = Version;
        buffer[5] = flags;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8), (ushort)Math.Clamp(maxWidth, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), (ushort)Math.Clamp(maxHeight, 0, ushort.MaxValue));
        return buffer;
    }

    public static bool TryParseHandshake(ReadOnlySpan<byte> buffer, out int maxWidth, out int maxHeight) =>
        TryParseHandshake(buffer, out maxWidth, out maxHeight, out _);

    public static bool TryParseHandshake(
        ReadOnlySpan<byte> buffer,
        out int maxWidth,
        out int maxHeight,
        out byte flags)
    {
        maxWidth = 0;
        maxHeight = 0;
        flags = 0;
        if (buffer.Length < HandshakeSize)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(buffer) != Magic || buffer[4] != Version)
        {
            return false;
        }

        flags = buffer[5];
        maxWidth = BinaryPrimitives.ReadUInt16LittleEndian(buffer[8..]);
        maxHeight = BinaryPrimitives.ReadUInt16LittleEndian(buffer[10..]);
        return true;
    }

    public static byte[] BuildConfig(MirrorCodecConfig config)
    {
        var sps = config.Sps;
        var pps = config.Pps;
        var buffer = new byte[11 + sps.Length + pps.Length];
        buffer[0] = TypeConfig;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(1), (ushort)config.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(3), (ushort)config.Height);
        buffer[5] = 0;
        buffer[6] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(7), (ushort)sps.Length);
        sps.CopyTo(buffer.AsSpan(9));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(9 + sps.Length), (ushort)pps.Length);
        pps.CopyTo(buffer.AsSpan(11 + sps.Length));
        return buffer;
    }

    public static byte[] BuildFrame(MirrorFrame frame)
    {
        var buffer = new byte[FrameHeaderSize + frame.Payload.Length];
        buffer[0] = TypeFrame;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(1), (int)frame.Sequence);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(5), frame.CapturedAtMs);
        buffer[13] = (byte)(frame.KeyFrame ? 1 : 0);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(14), frame.Payload.Length);
        frame.Payload.CopyTo(buffer.AsSpan(FrameHeaderSize));
        return buffer;
    }

    public static byte[] BuildError(byte code, string message)
    {
        var body = System.Text.Encoding.UTF8.GetBytes(message);
        var buffer = new byte[4 + body.Length];
        buffer[0] = TypeError;
        buffer[1] = code;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(2), (ushort)body.Length);
        body.CopyTo(buffer.AsSpan(4));
        return buffer;
    }

    public static bool TryParseTouch(ReadOnlySpan<byte> buffer, out MirrorTouchEvent touch)
    {
        touch = new MirrorTouchEvent(0, 0, false);
        if (buffer.Length < TouchSize || buffer[0] != TypeTouch)
        {
            return false;
        }

        var action = buffer[1];
        if (action > 2)
        {
            return false;
        }

        var x = BinaryPrimitives.ReadSingleLittleEndian(buffer[2..]);
        var y = BinaryPrimitives.ReadSingleLittleEndian(buffer[6..]);
        touch = new MirrorTouchEvent(
            Math.Clamp(x, 0f, 1f),
            Math.Clamp(y, 0f, 1f),
            action != 0);
        return true;
    }

    public static byte[] BuildTouch(byte action, float x, float y)
    {
        var buffer = new byte[TouchSize];
        buffer[0] = TypeTouch;
        buffer[1] = action;
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(2), x);
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(6), y);
        return buffer;
    }

    public static byte[] BuildScroll(int delta)
    {
        var buffer = new byte[ScrollSize];
        buffer[0] = TypeScroll;
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(1), (short)Math.Clamp(delta, short.MinValue, short.MaxValue));
        return buffer;
    }

    /// <summary>
    /// 从 Annex B 码流中提取 SPS(nal type 7) 与 PPS(nal type 8)，返回不含起始码的 NAL 负载。
    /// </summary>
    public static MirrorCodecConfig? ExtractCodecConfig(ReadOnlySpan<byte> annexB, int width, int height)
    {
        byte[]? sps = null;
        byte[]? pps = null;
        var index = 0;
        while (index + 3 < annexB.Length)
        {
            var startLength = annexB[index] == 0 && annexB[index + 1] == 0 && annexB[index + 2] == 1
                ? 3
                : annexB[index] == 0 && annexB[index + 1] == 0 && annexB[index + 2] == 0 && annexB[index + 3] == 1
                    ? 4
                    : 0;
            if (startLength == 0)
            {
                index++;
                continue;
            }

            var nalStart = index + startLength;
            var next = FindNextStart(annexB, nalStart);
            var nalEnd = next < 0 ? annexB.Length : next;
            if (nalEnd > nalStart)
            {
                var nalType = annexB[nalStart] & 0x1F;
                var payload = annexB[nalStart..nalEnd].ToArray();
                if (nalType == 7 && sps is null)
                {
                    sps = payload;
                }
                else if (nalType == 8 && pps is null)
                {
                    pps = payload;
                }
            }

            if (next < 0)
            {
                break;
            }

            index = next;
        }

        return sps is null || pps is null ? null : new MirrorCodecConfig(sps, pps, width, height);
    }

    private static int FindNextStart(ReadOnlySpan<byte> data, int from)
    {
        for (var i = from; i + 2 < data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                return i;
            }
        }

        return -1;
    }
}
