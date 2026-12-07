using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Core.Agents;

public enum AgentConfidence
{
    Dedicated,
    Inferred
}

public enum AgentTaskStatus
{
    Running,
    Completed,
    Failed
}

public static class AgentWireValues
{
    public static string ToWire(this AgentConfidence confidence) =>
        confidence == AgentConfidence.Dedicated ? "dedicated" : "inferred";

    public static string ToWire(this AgentTaskStatus status) => status switch
    {
        AgentTaskStatus.Running => "running",
        AgentTaskStatus.Completed => "completed",
        _ => "failed"
    };
}

/// <summary>
/// A single top-level window observed on the PC. The monitor maps windows to
/// configured agent applications; window handles keep multi-instance tasks apart.
/// </summary>
public sealed record AgentWindowObservation(
    string ProcessName,
    int ProcessId,
    long WindowHandle,
    string WindowTitle);

public interface IAgentWindowSource
{
    IReadOnlyList<AgentWindowObservation> Observe();
}

public sealed record AgentTaskChange(AgentTaskSnapshot Task, string Change);

public interface IAgentEventBroadcaster
{
    Task BroadcastAgentChangedAsync(StateSnapshot snapshot, AgentTaskChange change);

    /// <summary>Publishes a snapshot when tasks changed without a dedicated event.</summary>
    Task BroadcastAgentStateAsync(StateSnapshot snapshot);
}

public sealed record AgentAdapterHealth(
    string AppId,
    string DisplayName,
    string Layer,
    string State,
    string Message,
    DateTime UpdatedAtUtc);
