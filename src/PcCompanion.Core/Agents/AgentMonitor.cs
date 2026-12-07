using System.Text.RegularExpressions;
using PcCompanion.Core.Configuration;
using PcCompanion.Core.Diagnostics;
using PcCompanion.Core.Protocol;
using PcCompanion.Core.State;

namespace PcCompanion.Core.Agents;

/// <summary>
/// Maps observed windows to configured agent applications. Dedicated rules emit
/// start/finish events; generic rules only emit inferred running state and never
/// a completion event. A broken rule degrades to generic inference without
/// affecting other applications.
/// </summary>
public sealed class AgentMonitor : IAsyncDisposable
{
    private static readonly TimeSpan UpdateThrottle = TimeSpan.FromSeconds(5);
    private static readonly Regex GenericFallbackMatcher = CreateMatcher(AgentRuleDefaults.RunningPattern)!;

    private readonly IAgentWindowSource _source;
    private readonly SnapshotStore _snapshots;
    private readonly IAgentEventBroadcaster? _broadcaster;
    private readonly DiagnosticsStore _diagnostics;
    private readonly AgentMonitoringConfig _config;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string>? _log;
    private readonly object _healthGate = new();
    private readonly Dictionary<string, AgentAdapterHealth> _health = new(StringComparer.Ordinal);
    private readonly List<RuleRuntime> _rules = new();
    private readonly Dictionary<string, ActiveTask> _active = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _evaluateGate = new(1, 1);
    private CancellationTokenSource? _cancellation;
    private Task? _loop;
    private bool _started;
    private bool _disposed;
    private bool _sourceFailing;

    public AgentMonitor(
        IAgentWindowSource source,
        SnapshotStore snapshots,
        DiagnosticsStore diagnostics,
        AgentMonitoringConfig? config = null,
        IAgentEventBroadcaster? broadcaster = null,
        TimeProvider? timeProvider = null,
        Action<string>? log = null)
    {
        _source = source;
        _snapshots = snapshots;
        _diagnostics = diagnostics;
        _config = config ?? new AgentMonitoringConfig();
        _broadcaster = broadcaster;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _log = log;
        BuildRules();
    }

    public bool IsEnabled => _config.Enabled;

    public IReadOnlyList<AgentAdapterHealth> Health
    {
        get
        {
            lock (_healthGate)
            {
                return _health.Values.OrderBy(item => item.AppId, StringComparer.Ordinal).ToArray();
            }
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_config.Enabled)
        {
            _log?.Invoke("Agent 监控已关闭（配置 agent.enabled=false）。");
            return;
        }

        if (_started)
        {
            return;
        }

        _started = true;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _cancellation.Token;
        _log?.Invoke($"Agent 监控已启动：{_rules.Count} 个应用规则，轮询 {_config.PollIntervalMs} ms。");

        await EvaluateSafelyAsync(token).ConfigureAwait(false);
        _loop = RunLoopAsync(token);
    }

    public async Task StopAsync()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        _cancellation?.Cancel();
        var loop = _loop;
        _loop = null;
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cancellation?.Dispose();
        _cancellation = null;

        if (_active.Count > 0)
        {
            _active.Clear();
            _snapshots.UpdateAgentTasks(Array.Empty<AgentTaskSnapshot>());
        }

        _log?.Invoke("Agent 监控已停止。");
    }

    /// <summary>Runs one detection pass. Public so tests can drive it deterministically.</summary>
    public async Task EvaluateAsync(CancellationToken cancellationToken = default)
    {
        if (!_config.Enabled || _rules.Count == 0)
        {
            return;
        }

        await _evaluateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IReadOnlyList<AgentWindowObservation> windows;
            try
            {
                windows = await Task.Run(_source.Observe, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                ReportSourceFailure(ex);
                return;
            }

            ReportSourceRecovered();

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var changes = new List<AgentTaskChange>();
            var dirty = false;

            foreach (var rule in _rules)
            {
                var observedKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var observation in windows)
                {
                    if (!rule.ProcessNames.Contains(observation.ProcessName))
                    {
                        continue;
                    }

                    var key = BuildWindowKey(rule.Config.AppId, observation);
                    observedKeys.Add(key);
                    var title = observation.WindowTitle ?? string.Empty;
                    var matched = rule.TryMatch(title, out var failure);
                    if (failure is not null)
                    {
                        DegradeRule(rule, failure);
                    }

                    if (matched)
                    {
                        if (_active.TryGetValue(key, out var active))
                        {
                            if (TryUpdateTitle(active, title, now))
                            {
                                changes.Add(new AgentTaskChange(active.Task, "updated"));
                                dirty = true;
                            }
                        }
                        else
                        {
                            var task = CreateTask(rule, observation, key, now);
                            _active[key] = new ActiveTask(key, rule, task, now);
                            changes.Add(new AgentTaskChange(task, "started"));
                            dirty = true;
                        }
                    }
                    else if (_active.TryGetValue(key, out var ended))
                    {
                        FinishTask(ended, AgentTaskStatus.Completed, now, changes, ref dirty);
                    }
                }

                foreach (var key in _active.Keys
                             .Where(candidate => ReferenceEquals(_active[candidate].Rule, rule) && !observedKeys.Contains(candidate))
                             .ToArray())
                {
                    FinishTask(_active[key], AgentTaskStatus.Failed, now, changes, ref dirty);
                }
            }

            if (!dirty)
            {
                return;
            }

            var tasks = _active.Values
                .Select(item => item.Task)
                .OrderBy(item => item.StartedAt)
                .ThenBy(item => item.AppName, StringComparer.Ordinal)
                .ToArray();
            var snapshot = _snapshots.UpdateAgentTasks(tasks);
            if (_broadcaster is null)
            {
                return;
            }

            if (changes.Count == 0)
            {
                await _broadcaster.BroadcastAgentStateAsync(snapshot).ConfigureAwait(false);
                return;
            }

            foreach (var change in changes)
            {
                await _broadcaster.BroadcastAgentChangedAsync(snapshot, change).ConfigureAwait(false);
            }
        }
        finally
        {
            _evaluateGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _evaluateGate.Dispose();
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.PollIntervalMs, 500, 60_000));
        using var timer = new PeriodicTimer(interval, _timeProvider);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            await EvaluateSafelyAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task EvaluateSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await EvaluateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _diagnostics.Add(
                "Agent",
                "AGENT_EVALUATION_FAILED",
                $"Agent 检测轮询失败：{ex.Message}",
                DiagnosticSeverity.Warning);
            _log?.Invoke($"Agent 检测轮询失败：{ex.Message}");
        }
    }

    private void BuildRules()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var app in _config.Apps)
        {
            if (!app.Enabled)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(app.AppId) || !seen.Add(app.AppId.Trim()))
            {
                continue;
            }

            app.AppId = app.AppId.Trim();
            if (string.IsNullOrWhiteSpace(app.DisplayName))
            {
                app.DisplayName = app.AppId;
            }

            var processNames = app.ProcessNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(NormalizeProcessName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (processNames.Count == 0)
            {
                SetHealth(app, "disabled", "未配置进程名，规则已禁用。");
                AddDiagnostic(
                    "AGENT_RULE_INVALID",
                    $"{app.DisplayName}（{app.AppId}）未配置进程名，规则已禁用。");
                continue;
            }

            var patterns = app.RunningTitlePatterns
                .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
                .ToArray();
            if (patterns.Length == 0)
            {
                patterns = new[] { AgentRuleDefaults.RunningPattern };
            }

            var matcher = CreateMatcher(string.Join("|", patterns.Select(pattern => $"(?:{pattern})")));
            var degraded = false;
            var message = string.Empty;
            if (matcher is null)
            {
                matcher = GenericFallbackMatcher;
                degraded = true;
                message = "窗口标题规则无效，已降级为通用推断。";
                AddDiagnostic("AGENT_RULE_DEGRADED", $"{app.DisplayName}：{message}");
            }

            var rule = new RuleRuntime(app, processNames, matcher, degraded);
            _rules.Add(rule);
            SetHealth(app, degraded ? "degraded" : "active", message);
        }
    }

    private void DegradeRule(RuleRuntime rule, string failure)
    {
        if (rule.Degraded)
        {
            return;
        }

        rule.Degraded = true;
        rule.Matcher = GenericFallbackMatcher;
        SetHealth(rule.Config, "degraded", $"{failure}，已降级为通用推断。");
        AddDiagnostic("AGENT_ADAPTER_DEGRADED", $"{rule.Config.DisplayName}：{failure}，已降级为通用推断。");
    }

    private AgentTaskSnapshot CreateTask(
        RuleRuntime rule,
        AgentWindowObservation observation,
        string windowKey,
        DateTime now)
    {
        var id = $"{windowKey}:{now.Ticks}";
        var title = _config.IncludeTaskTitles ? TruncateTitle(observation.WindowTitle) : string.Empty;
        return new AgentTaskSnapshot(
            id,
            title,
            AgentTaskStatus.Running.ToWire(),
            rule.Config.AppId,
            rule.Config.DisplayName,
            rule.Confidence.ToWire(),
            now,
            now);
    }

    private bool TryUpdateTitle(ActiveTask active, string title, DateTime now)
    {
        if (!_config.IncludeTaskTitles)
        {
            return false;
        }

        var normalized = TruncateTitle(title);
        if (normalized == active.Task.Title || now - active.LastUpdateAt < UpdateThrottle)
        {
            return false;
        }

        active.Task = active.Task with { Title = normalized, UpdatedAt = now };
        active.LastUpdateAt = now;
        return true;
    }

    private void FinishTask(
        ActiveTask active,
        AgentTaskStatus status,
        DateTime now,
        List<AgentTaskChange> changes,
        ref bool dirty)
    {
        _active.Remove(active.WindowKey);
        dirty = true;
        if (!string.Equals(active.Task.Confidence, "dedicated", StringComparison.Ordinal))
        {
            return;
        }

        var finalTask = active.Task with { Status = status.ToWire(), UpdatedAt = now };
        changes.Add(new AgentTaskChange(finalTask, "finished"));
    }

    private void ReportSourceFailure(Exception error)
    {
        if (_sourceFailing)
        {
            return;
        }

        _sourceFailing = true;
        var message = $"Agent 窗口检测失败：{error.Message}";
        _diagnostics.Add("Agent", "AGENT_SOURCE_FAILED", message, DiagnosticSeverity.Warning);
        _log?.Invoke(message);
    }

    private void ReportSourceRecovered()
    {
        if (!_sourceFailing)
        {
            return;
        }

        _sourceFailing = false;
        _log?.Invoke("Agent 窗口检测已恢复。");
    }

    private void SetHealth(AgentAppRuleConfig app, string state, string message)
    {
        lock (_healthGate)
        {
            _health[app.AppId] = new AgentAdapterHealth(
                app.AppId,
                app.DisplayName,
                app.IsDedicated ? "dedicated" : "generic",
                state,
                message,
                DateTime.UtcNow);
        }
    }

    private void AddDiagnostic(string code, string message)
    {
        _diagnostics.Add("Agent", code, message, DiagnosticSeverity.Warning);
        _log?.Invoke(message);
    }

    private static string BuildWindowKey(string appId, AgentWindowObservation observation) =>
        $"{appId}:{observation.ProcessId}:{observation.WindowHandle:x}";

    private static string NormalizeProcessName(string name) =>
        name.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? name.Trim()[..^4]
            : name.Trim();

    private static string TruncateTitle(string? title)
    {
        var value = (title ?? string.Empty).Trim();
        return value.Length <= 80 ? value : value[..80];
    }

    private static Regex? CreateMatcher(string pattern)
    {
        try
        {
            return new Regex(
                pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
                TimeSpan.FromMilliseconds(150));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private sealed class RuleRuntime
    {
        public RuleRuntime(
            AgentAppRuleConfig config,
            HashSet<string> processNames,
            Regex matcher,
            bool degraded)
        {
            Config = config;
            ProcessNames = processNames;
            Matcher = matcher;
            Degraded = degraded;
        }

        public AgentAppRuleConfig Config { get; }
        public HashSet<string> ProcessNames { get; }
        public Regex Matcher { get; set; }
        public bool Degraded { get; set; }

        public AgentConfidence Confidence =>
            Config.IsDedicated && !Degraded ? AgentConfidence.Dedicated : AgentConfidence.Inferred;

        public bool TryMatch(string title, out string? failure)
        {
            try
            {
                failure = null;
                return Matcher.IsMatch(title);
            }
            catch (RegexMatchTimeoutException)
            {
                failure = "窗口标题规则匹配超时";
                return GenericFallbackMatcher.IsMatch(title);
            }
        }
    }

    private sealed class ActiveTask
    {
        public ActiveTask(string windowKey, RuleRuntime rule, AgentTaskSnapshot task, DateTime lastUpdateAt)
        {
            WindowKey = windowKey;
            Rule = rule;
            Task = task;
            LastUpdateAt = lastUpdateAt;
        }

        public string WindowKey { get; }
        public RuleRuntime Rule { get; }
        public AgentTaskSnapshot Task { get; set; }
        public DateTime LastUpdateAt { get; set; }
    }
}
