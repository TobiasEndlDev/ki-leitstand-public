namespace HerdrBridge.Agents;

public enum AgentState
{
    Idle,
    Working,
    Blocked,
    Done,
    Unknown,
}

public static class AgentStates
{
    /// <summary>Herdr-Wert → Zustand. Jeder andere Wert (auch null) → <see cref="AgentState.Unknown"/> (Vertrag §5.1).</summary>
    public static AgentState Parse(string? value) => value switch
    {
        "idle" => AgentState.Idle,
        "working" => AgentState.Working,
        "blocked" => AgentState.Blocked,
        "done" => AgentState.Done,
        _ => AgentState.Unknown,
    };

    public static string ToWire(this AgentState state) => state switch
    {
        AgentState.Idle => "idle",
        AgentState.Working => "working",
        AgentState.Blocked => "blocked",
        AgentState.Done => "done",
        _ => "unknown",
    };

    /// <summary>Sortierung §5.4: blocked → done → working → unknown → idle.</summary>
    public static int SortRank(this AgentState state) => state switch
    {
        AgentState.Blocked => 0,
        AgentState.Done => 1,
        AgentState.Working => 2,
        AgentState.Unknown => 3,
        _ => 4,
    };
}

/// <summary>Ein Agent so, wie er nach außen (MQTT) erscheint.</summary>
public sealed record AgentView(
    string PaneId,
    string Id,
    bool IdStable,
    string Workspace,
    string Label,
    string? Agent,
    AgentState Status,
    DateTimeOffset Since,
    bool SinceExact,
    string? Title)
{
    public bool Seen => Status != AgentState.Done;
}

/// <summary>Beobachteter Zustandswechsel eines Agenten.</summary>
/// <param name="Previous">vorheriger Zustand oder null (neu erkannt)</param>
/// <param name="Source"><c>event</c> oder <c>resync</c></param>
public sealed record AgentTransition(AgentView Agent, AgentState? Previous, string Source);

public static class TransitionSources
{
    public const string Event = "event";
    public const string Resync = "resync";
}
