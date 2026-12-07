namespace PcCompanion.Core.Protocol;

public static class ProtocolConstants
{
    public const int Version = 1;
    public const int DefaultPort = 17860;
    public const int MaxLineBytes = 64 * 1024;

    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan InactivityTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    public static readonly IReadOnlyList<string> RequiredServerCapabilities = new[]
    {
        "snapshot.v1",
        "heartbeat.v1",
        "event.v1"
    };

    public static readonly IReadOnlyList<string> ServerCapabilities = CreateServerCapabilities("simulation.v1");

    public static IReadOnlyList<string> CreateServerCapabilities(string? mediaCapability, bool agentEnabled = true)
    {
        var capabilities = RequiredServerCapabilities.ToList();
        if (mediaCapability is "media.v1" or "simulation.v1")
        {
            capabilities.Add(mediaCapability);
        }

        if (agentEnabled)
        {
            capabilities.Add("agent.v1");
        }

        return capabilities;
    }
}
