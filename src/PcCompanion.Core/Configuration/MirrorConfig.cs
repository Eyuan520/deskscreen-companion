namespace PcCompanion.Core.Configuration;

/// <summary>
/// 平板副屏镜像配置。镜像不依赖任何显示驱动，全部使用系统自带的 DXGI 采集与 Media Foundation 编码。
/// </summary>
public sealed class MirrorConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>视频端口，经 ADB 反向隧道转发；与主连接端口、媒体资源端口互不冲突。</summary>
    public int Port { get; set; } = 17862;

    /// <summary>推流帧率，1–60。</summary>
    public int Fps { get; set; } = 30;

    /// <summary>H.264 目标码率（Kbps）。</summary>
    public int BitrateKbps { get; set; } = 8000;

    /// <summary>编码宽度上限，按主屏比例等比缩放；0 表示使用主屏原始分辨率。</summary>
    public int MaxWidth { get; set; } = 1920;

    /// <summary>捕获的显示器序号，0 为主屏。</summary>
    public int MonitorIndex { get; set; }

    /// <summary>是否允许平板触控回传为鼠标操作。</summary>
    public bool InputEnabled { get; set; } = true;

    /// <summary>是否允许平板切换到扩展屏模式；需要安装内置的 Virtual Display Driver。</summary>
    public bool ExtensionEnabled { get; set; } = true;
}
