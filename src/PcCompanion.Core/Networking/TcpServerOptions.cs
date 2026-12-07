namespace PcCompanion.Core.Networking;

public sealed record TcpServerOptions(
    int Port,
    TimeSpan? HeartbeatInterval = null,
    TimeSpan? InactivityTimeout = null,
    TimeSpan? HandshakeTimeout = null)
{
    public TimeSpan HeartbeatPeriod { get; } = HeartbeatInterval ?? Protocol.ProtocolConstants.HeartbeatInterval;
    public TimeSpan InactivityPeriod { get; } = InactivityTimeout ?? Protocol.ProtocolConstants.InactivityTimeout;
    public TimeSpan HandshakePeriod { get; } = HandshakeTimeout ?? Protocol.ProtocolConstants.HandshakeTimeout;
}
