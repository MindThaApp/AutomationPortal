using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutomationPortal.Core;

public sealed class TriggerInstance
{
    public string TriggerId { get; set; } = "";
    /// <summary>Literal values only (no variables).</summary>
    public Dictionary<string, ParamValue> Parameters { get; set; } = new();
    /// <summary>Fields this version doesn't know (from a newer one), written back as they were.</summary>
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? ExtraFields { get; set; }
}

public sealed class ConditionInstance
{
    public string ConditionId { get; set; } = "";
    public Dictionary<string, ParamValue> Parameters { get; set; } = new();
    /// <summary>Fields this version doesn't know (from a newer one), written back as they were.</summary>
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? ExtraFields { get; set; }
}

/// <summary>"When this happens (and these conditions hold) run that shortcut."</summary>
public sealed class Automation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public bool Enabled { get; set; } = true;
    public TriggerInstance Trigger { get; set; } = new();
    public List<ConditionInstance> Conditions { get; set; } = new();
    public Guid ShortcutId { get; set; }
    public RunMode RunMode { get; set; } = RunMode.Immediately;
    public bool NotifyWhenRun { get; set; }
    public int CooldownSeconds { get; set; }
    public DateTimeOffset? LastRun { get; set; }
    /// <summary>Why Automation Portal turned this automation off by itself (for example "ran too often"), shown until the user resumes it. Null otherwise.</summary>
    public string? PausedReason { get; set; }
    /// <summary>"Don't pause this automation when it runs often": the runaway breaker leaves it alone. Off by default.</summary>
    public bool AllowFrequentRuns { get; set; }
    /// <summary>"If missed, run when Automation Portal next starts or the PC wakes": for schedule triggers, runs once for times missed in the last 24 hours. Off by default.</summary>
    public bool RunIfMissed { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    /// <summary>The newest item format this version can read.</summary>
    public const int CurrentSchemaVersion = 1;
    /// <summary>The format this was saved in. Higher than <see cref="CurrentSchemaVersion"/> means a newer version saved it: it is never written back.</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    /// <summary>Fields this version doesn't know (from a newer one), written back as they were.</summary>
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? ExtraFields { get; set; }

    public Automation Clone() => AutomationPortalJson.Clone(this);
}
