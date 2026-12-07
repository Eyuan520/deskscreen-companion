using System.Text.Json.Serialization;

namespace PcCompanion.Core.Configuration;

public sealed class AgentMonitoringConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Task descriptions are derived from window titles. They stay disabled by
    /// default because titles can contain project or document names.
    /// </summary>
    public bool IncludeTaskTitles { get; set; }

    public int PollIntervalMs { get; set; } = 2000;

    public List<AgentAppRuleConfig> Apps { get; set; } = AgentRuleDefaults.CreateApps();
}

public sealed class AgentAppRuleConfig
{
    public string AppId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Process names without the .exe suffix; comparison ignores case.</summary>
    public List<string> ProcessNames { get; set; } = new();

    /// <summary>Window title patterns that indicate a task is running.</summary>
    public List<string> RunningTitlePatterns { get; set; } = new();

    /// <summary>"dedicated" adapters emit completion events; "generic" ones stay inferred.</summary>
    public string Layer { get; set; } = "generic";

    public bool Enabled { get; set; } = true;

    [JsonIgnore]
    public bool IsDedicated =>
        string.Equals(Layer, "dedicated", StringComparison.OrdinalIgnoreCase);
}

public static class AgentRuleDefaults
{
    public const string RunningPattern =
        "(生成中|正在生成|运行中|执行中|思考中|处理中|生成|thinking|generating|running|working|busy)";

    public static List<AgentAppRuleConfig> CreateApps() => new()
    {
        Create("trae", "Trae", true, "Trae"),
        Create("qoder", "Qoder", true, "Qoder"),
        Create("workbuddy", "WorkBuddy", true, "WorkBuddy"),
        Create("dsh", "Dsh", false, "Dsh"),
        Create("chatgpt", "ChatGPT", false, "ChatGPT")
    };

    private static AgentAppRuleConfig Create(string appId, string displayName, bool dedicated, params string[] processNames) =>
        new()
        {
            AppId = appId,
            DisplayName = displayName,
            ProcessNames = processNames.ToList(),
            RunningTitlePatterns = new List<string> { RunningPattern },
            Layer = dedicated ? "dedicated" : "generic"
        };
}
