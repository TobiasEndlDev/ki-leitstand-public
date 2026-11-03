using System.Text.Json;
using HerdrBridge.Core;

namespace HerdrBridge.Commands;

/// <summary>Aktionen nach contracts/cmd.schema.json (Allowlist).</summary>
public static class CmdActions
{
    public const string Approval = "approval";
    public const string AgentStop = "agent_stop";
    public const string JobRun = "job_run";
    public const string LeitstandAsk = "leitstand_ask";
    public const string LocalAiMode = "local_ai_mode";
    public const string PowerHold = "power_hold";
    public const string BriefingDecision = "briefing_decision";
    public const string SessionClose = "session_close";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Approval, AgentStop, JobRun, LeitstandAsk, LocalAiMode, PowerHold, BriefingDecision, SessionClose,
    };
}

/// <summary>Werte für <c>cmd_result.reason</c> (cmd.schema.json <c>$defs.cmd_result</c>).</summary>
public static class CmdReasons
{
    public const string BadJson = "bad_json";
    public const string Schema = "schema";
    public const string TopicMismatch = "topic_mismatch";
    public const string UnknownAction = "unknown_action";
    public const string StaleTs = "stale_ts";
    public const string FutureTs = "future_ts";
    public const string DuplicateRequest = "duplicate_request";
    public const string UnknownApproval = "unknown_approval";
    public const string NonceMismatch = "nonce_mismatch";
    public const string Expired = "expired";
    public const string AlreadyResolved = "already_resolved";
    public const string UnknownTarget = "unknown_target";
    public const string TargetNotRunning = "target_not_running";
    public const string TargetBusy = "target_busy";
    public const string UnknownJob = "unknown_job";
    public const string UnknownParam = "unknown_param";
    public const string JobPrecondition = "job_precondition";
    public const string RateLimited = "rate_limited";
    public const string NotEnabled = "not_enabled";
    public const string NotAllowed = "not_allowed";
    public const string HerdrUnavailable = "herdr_unavailable";
    public const string StrataCliFailed = "strata_cli_failed";
    public const string Internal = "internal";
}

public static class CmdResults
{
    public const string Ok = "ok";
    public const string Rejected = "rejected";
    public const string Error = "error";
}

/// <summary>Geprüftes Kommando (Schema bestanden). Felder je Aktion; nicht benutzte sind null.</summary>
public sealed record Command(
    string Action,
    string RequestId,
    DateTimeOffset Ts,
    string? ApprovalId = null,
    string? Nonce = null,
    string? Decision = null,
    string? Target = null,
    string? JobId = null,
    IReadOnlyDictionary<string, string>? Params = null,
    string? Question = null,
    string? Mode = null,
    int? Minutes = null,
    string? Id = null);

/// <summary>Ergebnis eines Kommandos für <c>herdr/cmd_result/&lt;request_id&gt;</c>.</summary>
public sealed record CmdOutcome(string Result, string? Reason, string? Detail)
{
    public static CmdOutcome Ok(string? detail = null) => new(CmdResults.Ok, null, detail);

    public static CmdOutcome Reject(string reason, string? detail = null) => new(CmdResults.Rejected, reason, detail);

    public static CmdOutcome Fail(string reason, string? detail = null) => new(CmdResults.Error, reason, detail);

    public string ToJson(string requestId, string action, DateTimeOffset ts) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("request_id", requestId);
        w.WriteString("ts", Iso.Format(ts));
        w.WriteString("action", action);
        w.WriteString("result", Result);
        if (Reason is not null)
        {
            w.WriteString("reason", Reason);
        }

        if (ForeignText.Clean(Detail, 200) is { } detail)
        {
            w.WriteString("detail", detail);
        }

        w.WriteEndObject();
    });
}

/// <summary>Ergebnis des Parsens: entweder <see cref="Command"/> oder ein Ablehnungsgrund.</summary>
public sealed record ParseResult(Command? Command, string? Reason, string? Detail, string? RequestId, string? Action)
{
    public bool Ok => Command is not null;
}

internal static class JsonElementExtensions
{
    public static string? GetStringOrNull(this JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
