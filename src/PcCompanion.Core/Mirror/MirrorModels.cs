namespace PcCompanion.Core.Mirror;

public enum MirrorState
{
    Stopped,
    WaitingForCapture,
    WaitingForClient,
    Streaming,
    Error,
}

public enum MirrorCaptureMode
{
    /// <summary>镜像主屏。</summary>
    Mirror,

    /// <summary>采集虚拟显示器，作为平板的扩展桌面。</summary>
    Extended,
}

public sealed record MirrorStatus(
    MirrorState State,
    string Message,
    int Clients,
    double CaptureFps,
    double EncodeFps,
    int BitrateKbps,
    int Width,
    int Height,
    DateTime TimestampUtc,
    MirrorCaptureMode Mode = MirrorCaptureMode.Mirror)
{
    public static MirrorStatus Stopped(string message = "镜像未启动") =>
        new(MirrorState.Stopped, message, 0, 0, 0, 0, 0, 0, DateTime.UtcNow);
}

/// <summary>
/// 一帧 H.264 访问单元。数据为 Annex B 字节流，关键帧包含 SPS/PPS/IDR。
/// </summary>
public sealed record MirrorFrame(
    long Sequence,
    bool KeyFrame,
    long CapturedAtMs,
    byte[] Payload,
    int Width,
    int Height);

/// <summary>
/// 从 Annex B 码流中提取的 SPS/PPS。Android 侧据此初始化 MediaCodec。
/// </summary>
public sealed record MirrorCodecConfig(byte[] Sps, byte[] Pps, int Width, int Height);

public sealed record MirrorTouchEvent(float X, float Y, bool Pressed);

public sealed record MirrorScrollEvent(int Delta);
