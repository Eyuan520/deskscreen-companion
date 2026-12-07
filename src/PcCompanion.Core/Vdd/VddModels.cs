namespace PcCompanion.Core.Vdd;

/// <summary>虚拟显示器驱动的安装与运行状态。</summary>
public enum VddDriverState
{
    /// <summary>未安装驱动。</summary>
    NotInstalled,

    /// <summary>驱动已安装且有活动显示器。</summary>
    Installed,

    /// <summary>驱动已安装，但虚拟显示器未出现在桌面上。</summary>
    MissingDisplay,

    /// <summary>检测失败。</summary>
    Error,
}

public sealed record VddStatus(
    VddDriverState State,
    string Message,
    bool DisplayActive,
    int Width,
    int Height,
    int RefreshRate)
{
    public bool Installed => State is VddDriverState.Installed or VddDriverState.MissingDisplay;

    public static VddStatus NotInstalled() =>
        new(VddDriverState.NotInstalled, "未安装扩展屏驱动", false, 0, 0, 0);
}

/// <summary>虚拟显示器在 Windows 虚拟桌面中的位置与分辨率。</summary>
public sealed record VddDisplayInfo(
    string DeviceName,
    int Left,
    int Top,
    int Width,
    int Height,
    int RefreshRate);

/// <summary>扩展屏错误码，与副屏视频协议 0x03 错误消息的 code 字段一致。</summary>
public static class VddErrorCodes
{
    public const byte NotInstalled = 4;
    public const byte VirtualDisplayUnavailable = 5;
    public const byte ExtensionDisabled = 6;
}

/// <summary>扩展屏准备结果。错误码与副屏视频协议保持一致。</summary>
public sealed record VddPrepareResult(bool Ok, byte ErrorCode, string Message, VddDisplayInfo? Display)
{
    public static VddPrepareResult Success(VddDisplayInfo display) =>
        new(true, 0, "扩展屏已就绪", display);

    public static VddPrepareResult Failure(byte errorCode, string message) =>
        new(false, errorCode, message, null);
}

public sealed record VddInstallResult(bool Ok, string Message, bool RebootRequired = false);
