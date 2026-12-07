using PcCompanion.Core.Agents;
using PcCompanion.Core.Configuration;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Tests;

public sealed class AgentMonitorTests
{
    [Fact]
    public async Task DedicatedWindow_StartsOnce_AndCompletesWhenTitleStopsMatching()
    {
        var monitor = CreateMonitor(out var source, out var broadcaster);
        source.Windows.Add(new AgentWindowObservation("Demo", 10, 100, "Demo · 生成中"));

        await monitor.EvaluateAsync();

        var task = Assert.Single(broadcaster.Snapshots[^1].AgentTasks);
        Assert.Equal("demo", task.AppId);
        Assert.Equal("Demo", task.AppName);
        Assert.Equal("running", task.Status);
        Assert.Equal("dedicated", task.Confidence);
        var started = Assert.Single(broadcaster.Changes);
        Assert.Equal("started", started.Change);

        await monitor.EvaluateAsync();
        Assert.Single(broadcaster.Changes);
        Assert.Single(broadcaster.Snapshots[^1].AgentTasks);

        source.Windows[0] = source.Windows[0] with { WindowTitle = "Demo · 空闲" };
        await monitor.EvaluateAsync();

        Assert.Empty(broadcaster.Snapshots[^1].AgentTasks);
        var finished = broadcaster.Changes[^1];
        Assert.Equal("finished", finished.Change);
        Assert.Equal("completed", finished.Task.Status);
        Assert.Equal(task.Id, finished.Task.Id);
    }

    [Fact]
    public async Task WindowDisappearing_WhileDedicatedTaskRuns_ReportsFailure()
    {
        var monitor = CreateMonitor(out var source, out var broadcaster);
        source.Windows.Add(new AgentWindowObservation("Demo", 10, 100, "Demo · 生成中"));
        await monitor.EvaluateAsync();

        source.Windows.Clear();
        await monitor.EvaluateAsync();

        Assert.Empty(broadcaster.Snapshots[^1].AgentTasks);
        var finished = broadcaster.Changes[^1];
        Assert.Equal("failed", finished.Task.Status);
    }

    [Fact]
    public async Task GenericRule_ReportsInferredRunning_AndNeverEmitsCompletion()
    {
        var store = new SnapshotStore();
        var monitor = CreateMonitor(CreateConfig(includeTaskTitles: true), store, out var source, out var broadcaster);
        source.Windows.Add(new AgentWindowObservation("Generic", 30, 300, "Generic · 运行中"));
        await monitor.EvaluateAsync();

        var task = Assert.Single(broadcaster.Snapshots[^1].AgentTasks);
        Assert.Equal("inferred", task.Confidence);
        Assert.Equal("started", Assert.Single(broadcaster.Changes).Change);

        source.Windows.Clear();
        await monitor.EvaluateAsync();

        Assert.Empty(store.Latest.AgentTasks);
        Assert.Single(broadcaster.Changes);
        Assert.Empty(Assert.Single(broadcaster.States).AgentTasks);
    }

    [Fact]
    public async Task MultiInstanceWindows_ProduceIndependentTasks()
    {
        var monitor = CreateMonitor(out var source, out var broadcaster);
        source.Windows.Add(new AgentWindowObservation("Demo", 10, 100, "Demo · 生成中 A"));
        source.Windows.Add(new AgentWindowObservation("Demo", 10, 101, "Demo · 生成中 B"));
        await monitor.EvaluateAsync();

        var tasks = broadcaster.Snapshots[^1].AgentTasks;
        Assert.Equal(2, tasks.Count);
        Assert.Equal(2, tasks.Select(task => task.Id).Distinct().Count());
        Assert.Equal(2, broadcaster.Changes.Count(change => change.Change == "started"));

        source.Windows.RemoveAt(0);
        await monitor.EvaluateAsync();

        Assert.Single(broadcaster.Snapshots[^1].AgentTasks);
        Assert.Equal("finished", broadcaster.Changes[^1].Change);
    }

    [Fact]
    public async Task TaskTitles_AreHiddenByDefault()
    {
        var monitor = CreateMonitor(out var source, out var broadcaster, includeTaskTitles: false);
        source.Windows.Add(new AgentWindowObservation("Demo", 10, 100, "Demo · 生成中 · 机密项目"));
        await monitor.EvaluateAsync();

        Assert.Equal(string.Empty, Assert.Single(broadcaster.Snapshots[^1].AgentTasks).Title);
    }

    [Fact]
    public async Task InvalidDedicatedPattern_DegradesToInferred_WithoutAffectingOtherRules()
    {
        var config = CreateConfig(includeTaskTitles: true);
        config.Apps.Insert(0, new AgentAppRuleConfig
        {
            AppId = "broken",
            DisplayName = "Broken",
            ProcessNames = new List<string> { "Broken" },
            RunningTitlePatterns = new List<string> { "(" },
            Layer = "dedicated"
        });
        var monitor = CreateMonitor(config, out var source, out var broadcaster);

        Assert.Contains(monitor.Health, item => item.AppId == "broken" && item.State == "degraded");
        Assert.Contains(monitor.Health, item => item.AppId == "demo" && item.State == "active");

        source.Windows.Add(new AgentWindowObservation("Broken", 20, 200, "Broken · 生成中"));
        source.Windows.Add(new AgentWindowObservation("Demo", 10, 100, "Demo · 生成中"));
        await monitor.EvaluateAsync();

        Assert.Equal(2, broadcaster.Snapshots[^1].AgentTasks.Count);
        Assert.Equal("inferred", broadcaster.Snapshots[^1].AgentTasks.Single(task => task.AppId == "broken").Confidence);

        source.Windows.Clear();
        await monitor.EvaluateAsync();

        Assert.Contains(broadcaster.Changes, change => change.Task.AppId == "demo" && change.Change == "finished");
        Assert.DoesNotContain(broadcaster.Changes, change => change.Task.AppId == "broken" && change.Change == "finished");
    }

    [Fact]
    public async Task SourceFailure_IsReportedOnce_AndExistingTaskIsKept()
    {
        var monitor = CreateMonitor(out var source, out var broadcaster, out var diagnostics);
        source.Windows.Add(new AgentWindowObservation("Demo", 10, 100, "Demo · 生成中"));
        await monitor.EvaluateAsync();

        source.Error = new InvalidOperationException("enumeration failed");
        await monitor.EvaluateAsync();
        await monitor.EvaluateAsync();

        Assert.Single(broadcaster.Snapshots[^1].AgentTasks);
        Assert.Single(diagnostics.Entries, entry => entry.Code == "AGENT_SOURCE_FAILED");

        source.Error = null;
        source.Windows.Clear();
        await monitor.EvaluateAsync();
        Assert.Empty(broadcaster.Snapshots[^1].AgentTasks);
    }

    private static AgentMonitor CreateMonitor(out FakeWindowSource source, out RecordingAgentBroadcaster broadcaster)
    {
        return CreateMonitor(CreateConfig(includeTaskTitles: true), out source, out broadcaster);
    }

    private static AgentMonitor CreateMonitor(
        out FakeWindowSource source,
        out RecordingAgentBroadcaster broadcaster,
        bool includeTaskTitles)
    {
        return CreateMonitor(CreateConfig(includeTaskTitles), out source, out broadcaster);
    }

    private static AgentMonitor CreateMonitor(
        out FakeWindowSource source,
        out RecordingAgentBroadcaster broadcaster,
        out DiagnosticsStore diagnostics)
    {
        diagnostics = new DiagnosticsStore();
        return CreateMonitor(CreateConfig(includeTaskTitles: true), out source, out broadcaster, diagnostics);
    }

    private static AgentMonitor CreateMonitor(
        AgentMonitoringConfig config,
        out FakeWindowSource source,
        out RecordingAgentBroadcaster broadcaster)
    {
        return CreateMonitor(config, out source, out broadcaster, new DiagnosticsStore());
    }

    private static AgentMonitor CreateMonitor(
        AgentMonitoringConfig config,
        out FakeWindowSource source,
        out RecordingAgentBroadcaster broadcaster,
        DiagnosticsStore diagnostics)
    {
        return CreateMonitor(config, new SnapshotStore(), out source, out broadcaster, diagnostics);
    }

    private static AgentMonitor CreateMonitor(
        AgentMonitoringConfig config,
        SnapshotStore store,
        out FakeWindowSource source,
        out RecordingAgentBroadcaster broadcaster,
        DiagnosticsStore? diagnostics = null)
    {
        source = new FakeWindowSource();
        broadcaster = new RecordingAgentBroadcaster();
        return new AgentMonitor(
            source,
            store,
            diagnostics ?? new DiagnosticsStore(),
            config,
            broadcaster,
            TimeProvider.System);
    }

    private static AgentMonitoringConfig CreateConfig(bool includeTaskTitles) => new()
    {
        Enabled = true,
        IncludeTaskTitles = includeTaskTitles,
        PollIntervalMs = 500,
        Apps = new List<AgentAppRuleConfig>
        {
            new()
            {
                AppId = "demo",
                DisplayName = "Demo",
                ProcessNames = new List<string> { "Demo" },
                RunningTitlePatterns = new List<string> { "生成中" },
                Layer = "dedicated"
            },
            new()
            {
                AppId = "generic",
                DisplayName = "Generic",
                ProcessNames = new List<string> { "Generic" },
                RunningTitlePatterns = new List<string> { "运行中" },
                Layer = "generic"
            }
        }
    };

    private sealed class FakeWindowSource : IAgentWindowSource
    {
        public List<AgentWindowObservation> Windows { get; } = new();
        public Exception? Error { get; set; }

        public IReadOnlyList<AgentWindowObservation> Observe()
        {
            if (Error is not null)
            {
                throw Error;
            }

            return Windows.ToArray();
        }
    }

    private sealed class RecordingAgentBroadcaster : IAgentEventBroadcaster
    {
        public List<AgentTaskChange> Changes { get; } = new();
        public List<StateSnapshot> Snapshots { get; } = new();
        public List<StateSnapshot> States { get; } = new();

        public Task BroadcastAgentChangedAsync(StateSnapshot snapshot, AgentTaskChange change)
        {
            Changes.Add(change);
            Snapshots.Add(snapshot);
            return Task.CompletedTask;
        }

        public Task BroadcastAgentStateAsync(StateSnapshot snapshot)
        {
            States.Add(snapshot);
            return Task.CompletedTask;
        }
    }
}
