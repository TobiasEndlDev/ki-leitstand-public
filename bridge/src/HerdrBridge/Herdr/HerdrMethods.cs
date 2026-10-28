namespace HerdrBridge.Herdr;

/// <summary>
/// Allowlist der Herdr-Methoden (Phase 3: nur lesend). Jeder andere Methodenname wirft
/// <see cref="HerdrMethodNotAllowedException"/>, bevor etwas an Herdr gesendet wird.
/// </summary>
public static class HerdrMethods
{
    public const string SessionSnapshot = "session.snapshot";
    public const string EventsSubscribe = "events.subscribe";
    public const string AgentList = "agent.list";
    public const string AgentGet = "agent.get";
    public const string WorkspaceList = "workspace.list";
    public const string PaneList = "pane.list";
    public const string PaneGet = "pane.get";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        SessionSnapshot, EventsSubscribe, AgentList, AgentGet, WorkspaceList, PaneList, PaneGet,
    };

    public static void EnsureAllowed(string method)
    {
        if (!Allowed.Contains(method))
        {
            throw new HerdrMethodNotAllowedException(method);
        }
    }
}
