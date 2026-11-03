namespace HerdrBridge;

/// <summary>Topics nach contracts/mqtt-v1.md §3 (Phase 3) und §14.1 (Phase 4).</summary>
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

    // Phase 4
    public const string StateApprovals = "herdr/state/approvals";
    public const string StateJobs = "herdr/state/jobs";
    public const string EventApprovalRequested = "herdr/event/approval_requested";
    public const string EventApprovalResolved = "herdr/event/approval_resolved";
    public const string CommandPrefix = "herdr/cmd/";
    public const string CommandFilter = "herdr/cmd/+";
    public const string CommandResultPrefix = "herdr/cmd_result/";
    public const string UiAgentsTarget = "herdr/ui/agents_target";
    public const string UiAgentsJob = "herdr/ui/agents_job";

    // Phase 5 (mqtt-v1 §15.2)
    public const string StateLeitstand = "herdr/state/leitstand";
    public const string EventLeitstandAnswer = "herdr/event/leitstand_answer";
    public const string UiLeitstandQuestion = "herdr/ui/leitstand_question";

    // briefing-workflow P1 (power-v1 §2)
    public const string ConfigPower = "herdr/config/power";
    public const string StatePower = "herdr/state/power";

    // briefing-workflow P2 (workflow-v1 §7)
    public const string StateWorkflow = "herdr/state/workflow";
    public const string EventBriefingReady = "herdr/event/briefing_ready";
    public const string EventBriefingResolved = "herdr/event/briefing_resolved";
    public const string EventWorkflowNotice = "herdr/event/workflow_notice";

    public const string Online = "online";
    public const string Offline = "offline";
}
