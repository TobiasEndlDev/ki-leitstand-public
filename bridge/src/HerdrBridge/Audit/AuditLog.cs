using System.Globalization;
using System.Text;
using HerdrBridge.Core;
using HerdrBridge.Secrets;

namespace HerdrBridge.Audit;

public static class AuditEvents
{
    public const string ApprovalRequested = "approval_requested";
    public const string HighRisk = "high_risk";
    public const string DecisionReceived = "decision_received";
    public const string DecisionRejected = "decision_rejected";
    public const string Resolved = "resolved";
    public const string Expired = "expired";
    public const string CmdReceived = "cmd_received";
    public const string CmdRejected = "cmd_rejected";
    public const string CmdExecuted = "cmd_executed";

    // Phase 5 (mqtt-v1 §15.6)
    public const string ProposalReceived = "proposal_received";
    public const string ProposalRejected = "proposal_rejected";
    public const string ProposalExecuted = "proposal_executed";
    public const string TriggerSent = "trigger_sent";
    public const string AnswerPublished = "answer_published";

    // briefing-workflow P1 (power-v1 §3, §6, §9)
    public const string PowerPolicyRejected = "power_policy_rejected";
    public const string PowerStandbyAnnounced = "power_standby_announced";
    public const string PowerStandbyCancelled = "power_standby_cancelled";
    public const string PowerSuspendSimulated = "power_suspend_simulated";
    public const string PowerSuspend = "power_suspend";
    public const string PowerSuspendFailed = "power_suspend_failed";
    public const string AutologonLock = "autologon_lock";

    // briefing-workflow P2 (workflow-v1 §7.5): nie Briefing-Inhalt, Push-Text oder Befunde
    public const string BriefingReceived = "briefing_received";
    public const string BriefingRejected = "briefing_rejected";
    public const string VorpruefungDone = "vorpruefung_done";
    public const string SessionStarted = "session_started";
    public const string SessionDone = "session_done";
    public const string SessionTimeout = "session_timeout";
    public const string SessionClosed = "session_closed";
    public const string SessionFailed = "session_failed";
    public const string SessionSkipped = "session_skipped";
    public const string BriefingDecided = "briefing_decided";
}

/// <summary>Eine Audit-Zeile (approval-v1 §8). Kein <c>tool_input</c> außer <c>summary</c>, keine Secrets.</summary>
public sealed record AuditEntry(
    string Event,
    string? ApprovalId = null,
    string? RequestId = null,
    string? AgentId = null,
    string? Tool = null,
    string? Summary = null,
    string? Outcome = null,
    string? Reason = null,
    string? Action = null);

public interface IAuditLog
{
    void Write(AuditEntry entry);
}

/// <summary>
/// JSONL, eine Datei je Monat: <c>%LOCALAPPDATA%\herdr-ha-bridge\audit\audit-JJJJ-MM.jsonl</c>.
/// Jede Zeile läuft zusätzlich durch den <see cref="SecretRedactor"/>.
/// </summary>
public sealed class JsonlAuditLog(string directory, TimeProvider time) : IAuditLog
{
    private readonly Lock _gate = new();

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "herdr-ha-bridge", "audit");

    public string Directory => directory;

    public string FileFor(DateTimeOffset ts) =>
        Path.Combine(directory, "audit-" + ts.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".jsonl");

    public void Write(AuditEntry entry)
    {
        var now = time.GetUtcNow();
        var line = SecretRedactor.Redact(Format(entry, now));
        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(directory);
                File.AppendAllText(FileFor(now), line + "\n", new UTF8Encoding(false));
            }
            catch (IOException)
            {
                // Audit darf die Bridge nicht stoppen; Fehler sieht man im normalen Log.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public static string Format(AuditEntry e, DateTimeOffset now) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("ts", Iso.Format(now));
        w.WriteString("event", e.Event);
        w.WriteNullableString("approval_id", e.ApprovalId);
        w.WriteNullableString("request_id", e.RequestId);
        w.WriteNullableString("action", e.Action);
        w.WriteNullableString("agent_id", e.AgentId);
        w.WriteNullableString("tool", e.Tool);
        w.WriteNullableString("summary", e.Summary);
        w.WriteNullableString("outcome", e.Outcome);
        w.WriteNullableString("reason", e.Reason);
        w.WriteEndObject();
    });
}
