namespace HerdrBridge;

/// <summary>Topics nach contracts/mqtt-v1.md §3 (Phase 3).</summary>
public static class Topics
{
    public const string Availability = "herdr/bridge/availability";
    public const string HerdrLink = "herdr/bridge/herdr";
    public const string Info = "herdr/bridge/info";
    public const string StateAgents = "herdr/state/agents";
    public const string StateLocalAi = "herdr/state/local_ai";
    public const string EventAgentBlocked = "herdr/event/agent_blocked";
    public const string EventAgentDone = "herdr/event/agent_done";
    public const string HomeAssistantStatus = "homeassistant/status";

    public const string Online = "online";
    public const string Offline = "offline";
}
