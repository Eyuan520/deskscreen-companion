namespace PcCompanion.Core.Agents;

/// <summary>
/// Loops a fixed demo schedule so the tablet overlay can be exercised without
/// installing any agent application. A dedicated task and an inferred task run
/// concurrently for part of every cycle.
/// </summary>
public sealed class DemoAgentWindowSource : IAgentWindowSource
{
    private static readonly TimeSpan Cycle = TimeSpan.FromSeconds(75);
    private static readonly TimeSpan TraeStart = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan TraeEnd = TimeSpan.FromSeconds(26);
    private static readonly TimeSpan TraeWindowEnd = TimeSpan.FromSeconds(34);
    private static readonly TimeSpan DshStart = TimeSpan.FromSeconds(14);
    private static readonly TimeSpan DshEnd = TimeSpan.FromSeconds(34);

    private readonly TimeProvider _timeProvider;
    private readonly DateTimeOffset _startedAt;

    public DemoAgentWindowSource(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _startedAt = _timeProvider.GetUtcNow();
    }

    public IReadOnlyList<AgentWindowObservation> Observe()
    {
        var elapsed = TimeSpan.FromTicks((_timeProvider.GetUtcNow() - _startedAt).Ticks % Cycle.Ticks);
        var observations = new List<AgentWindowObservation>(2);
        if (elapsed >= TraeStart && elapsed < TraeWindowEnd)
        {
            observations.Add(new AgentWindowObservation(
                "Trae",
                42001,
                0x1001,
                elapsed < TraeEnd ? "Trae · 正在生成（演示）" : "Trae · 空闲（演示）"));
        }

        if (elapsed >= DshStart && elapsed < DshEnd)
        {
            observations.Add(new AgentWindowObservation(
                "Dsh",
                42002,
                0x1002,
                "Dsh · 运行中（演示）"));
        }

        return observations;
    }
}
