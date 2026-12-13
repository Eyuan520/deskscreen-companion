using System.Text.Json.Serialization;

namespace PcCompanion.Core.Configuration;

public sealed class PcCompanionConfig
{
    public int Port { get; set; } = 17860;
    public string? AdbPath { get; set; }
    public string? Serial { get; set; }

    /// <summary>
    /// 在线歌词与高清封面查询依赖公共音乐目录服务。关闭后 PC 伴侣不再发起任何外联请求。
    /// </summary>
    public bool OnlineLookupEnabled { get; set; } = true;

    /// <summary>
    /// 自建 NeteaseCloudMusicApi 服务地址（默认本机 3000 端口），作为 QQ 音乐官方之后的自建歌词源。
    /// 留空则跳过该层，直接使用网易云官方接口与 LRCLIB。
    /// </summary>
    public string? NeteaseCloudMusicApiUrl { get; set; } = "http://127.0.0.1:3000";

    public AgentMonitoringConfig Agent { get; set; } = new();

    public MirrorConfig Mirror { get; set; } = new();

    /// <summary>
    /// Demo mode is a per-run switch. It is intentionally not persisted so a CLI
    /// <c>--demo</c> run cannot silently put the desktop companion into simulation mode.
    /// </summary>
    [JsonIgnore]
    public bool Demo { get; set; }
}

public sealed record ConfigLoadResult(PcCompanionConfig Config, string? Error);
