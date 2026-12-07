using PcCompanion.Core.Agents;
using PcCompanion.Core.Configuration;
using PcCompanion.Core.Protocol;

namespace PcCompanion.Core.Diagnostics;

public enum DiagnosticSeverity
{
    Information,
    Warning,
    Error
}

public sealed record DiagnosticEntry(
    DateTime TimestampUtc,
    string Category,
    string Code,
    string Message,
    DiagnosticSeverity Severity);

public sealed record SessionStatus(
    string SessionId,
    string DeviceId,
    string RemoteEndpoint,
    bool Active,
    DateTime ConnectedAtUtc,
    DateTime LastMessageAtUtc);

public enum AdbMonitorState
{
    NotChecked,
    Ready,
    NoAuthorizedDevices,
    Unauthorized,
    DeviceNotFound,
    MultipleDevices,
    AdbNotFound,
    AdbCommandFailed,
    ReverseFailed,
    Error
}

public sealed record AdbStatus(
    AdbMonitorState State,
    string? Serial,
    string Message,
    DateTime UpdatedAtUtc);

public sealed record DiagnoseReport(
    DateTime ServerTimeUtc,
    int ProtocolVersion,
    bool DemoMode,
    PcCompanionConfig Config,
    StateSnapshot Snapshot,
    SessionStatus? Session,
    AdbStatus Adb,
    string LogFilePath,
    IReadOnlyList<DiagnosticEntry> Diagnostics,
    IReadOnlyList<AgentAdapterHealth> AgentAdapters);

public sealed class DiagnosticsStore
{
    private const int MaxEntries = 200;
    private readonly object _gate = new();
    private readonly List<DiagnosticEntry> _entries = new();
    private AdbStatus _adbStatus = new(
        AdbMonitorState.NotChecked,
        null,
        "ADB polling has not completed yet.",
        DateTime.UtcNow);
    private SessionStatus? _sessionStatus;

    public void Add(string category, string code, string message, DiagnosticSeverity severity = DiagnosticSeverity.Information)
    {
        lock (_gate)
        {
            _entries.Add(new DiagnosticEntry(DateTime.UtcNow, category, code, message, severity));
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveRange(0, _entries.Count - MaxEntries);
            }
        }
    }

    public void SetAdbStatus(AdbStatus status)
    {
        lock (_gate)
        {
            _adbStatus = status;
            _entries.RemoveAll(entry => string.Equals(entry.Category, "ADB", StringComparison.Ordinal));
            if (status.State != AdbMonitorState.Ready && status.State != AdbMonitorState.NotChecked)
            {
                var severity = status.State is AdbMonitorState.AdbNotFound or AdbMonitorState.ReverseFailed
                    ? DiagnosticSeverity.Error
                    : DiagnosticSeverity.Warning;
                _entries.Add(new DiagnosticEntry(
                    DateTime.UtcNow,
                    "ADB",
                    status.State.ToString(),
                    status.Message,
                    severity));
            }
        }
    }

    public void SetSessionStatus(SessionStatus? status)
    {
        lock (_gate)
        {
            _sessionStatus = status;
        }
    }

    public IReadOnlyList<DiagnosticEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public DiagnoseReport CreateReport(
        PcCompanionConfig config,
        StateSnapshot snapshot,
        bool demoMode,
        string logFilePath,
        IReadOnlyList<AgentAdapterHealth>? agentAdapters = null)
    {
        lock (_gate)
        {
            return new DiagnoseReport(
                DateTime.UtcNow,
                ProtocolConstants.Version,
                demoMode,
                config,
                snapshot,
                _sessionStatus,
                _adbStatus,
                logFilePath,
                _entries.ToArray(),
                agentAdapters ?? Array.Empty<AgentAdapterHealth>());
        }
    }
}
