using System.Text.Json;
using System.Text.Json.Serialization;

namespace HerdrBridge.Herdr;

// Teilmengen der Typen aus contracts/herdr-api.schema.json (Protokoll 22). Unbekannte Felder werden ignoriert.

public sealed class SessionSnapshot
{
    public string? Version { get; set; }
    public uint Protocol { get; set; }
    public List<WorkspaceInfo> Workspaces { get; set; } = [];
    public List<TabInfo> Tabs { get; set; } = [];
    public List<PaneInfo> Panes { get; set; } = [];
    public List<AgentInfo> Agents { get; set; } = [];
}

public sealed class WorkspaceInfo
{
    public string WorkspaceId { get; set; } = "";
    public int Number { get; set; }
    public string Label { get; set; } = "";
}

public sealed class TabInfo
{
    public string TabId { get; set; } = "";
    public string WorkspaceId { get; set; } = "";
    public int Number { get; set; }
    public string? Label { get; set; }
}

public sealed class PaneInfo
{
    public string PaneId { get; set; } = "";
    public string WorkspaceId { get; set; } = "";
    public string TabId { get; set; } = "";
    public string? Label { get; set; }
    public string? Agent { get; set; }
    public string? AgentStatus { get; set; }
    public string? TerminalTitleStripped { get; set; }
}

public sealed class AgentInfo
{
    public string PaneId { get; set; } = "";
    public string WorkspaceId { get; set; } = "";
    public string TabId { get; set; } = "";
    public string? Name { get; set; }
    public string? Agent { get; set; }
    public string? AgentStatus { get; set; }
    public string? TerminalTitleStripped { get; set; }
}

/// <summary>Daten von <c>pane.agent_status_changed</c> (PaneAgentStatusChangedEvent).</summary>
public sealed class PaneAgentStatusChangedEvent
{
    public string PaneId { get; set; } = "";
    public string WorkspaceId { get; set; } = "";
    public string? Agent { get; set; }
    public string? AgentStatus { get; set; }
    public string? Title { get; set; }
}

/// <summary>Daten von <c>pane_agent_detected</c>.</summary>
public sealed class PaneAgentDetectedEvent
{
    public string PaneId { get; set; } = "";
    public string WorkspaceId { get; set; } = "";
    public string? Agent { get; set; }
    public string? FinalStatus { get; set; }
    public bool Released { get; set; }
}

public static class HerdrJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    public static T Deserialize<T>(JsonElement element) =>
        element.Deserialize<T>(Options) ?? throw new HerdrProtocolException($"leere Nutzlast für {typeof(T).Name}");
}

public class HerdrException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Herdr nicht erreichbar (Socket fehlt, Verbindung abgebrochen, Zeitüberschreitung).</summary>
public sealed class HerdrUnavailableException(string message, Exception? inner = null) : HerdrException(message, inner);

/// <summary>Antwort passt nicht zum erwarteten Protokoll.</summary>
public sealed class HerdrProtocolException(string message, Exception? inner = null) : HerdrException(message, inner);

/// <summary>Herdr hat mit einem Fehlerobjekt geantwortet.</summary>
public sealed class HerdrApiException(string code, string message) : HerdrException($"herdr error {code}: {message}")
{
    public string Code { get; } = code;
}

/// <summary>Aufruf einer Methode außerhalb der Allowlist.</summary>
public sealed class HerdrMethodNotAllowedException(string method)
    : InvalidOperationException($"Herdr-Methode '{method}' ist nicht erlaubt (Allowlist mqtt-v1 §14.5)");
