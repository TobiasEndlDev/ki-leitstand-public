using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HerdrBridge.Commands;

/// <summary>
/// Handgeschriebene Prüfung nach contracts/cmd.schema.json v1.0 (kein Schema-Paket). Reihenfolge:
/// kaputtes JSON → Objekt/Version/Aktion (unbekannte Aktion = <c>unknown_action</c>) → restliches Schema.
/// Regex-Muster enden mit <c>\z</c> (nicht <c>$</c>), damit kein Zeilenumbruch am Ende durchrutscht.
/// </summary>
public static partial class CommandParser
{
    public const int MaxPayloadBytes = 16 * 1024;

    private static readonly string[] BaseFields = ["v", "action", "request_id", "ts"];

    private static readonly Dictionary<string, string[]> BranchFields = new(StringComparer.Ordinal)
    {
        [CmdActions.Approval] = ["approval_id", "nonce", "decision"],
        [CmdActions.AgentStop] = ["target"],
        [CmdActions.JobRun] = ["job_id", "params"],
        [CmdActions.LeitstandAsk] = ["question"],
        [CmdActions.LocalAiMode] = ["mode"],
        [CmdActions.PowerHold] = ["minutes"],
        [CmdActions.BriefingDecision] = ["id", "nonce", "decision"],
        [CmdActions.SessionClose] = ["id"],
    };

    public static ParseResult Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayloadBytes)
        {
            return new ParseResult(null, CmdReasons.Schema, "Nutzlast zu groß", null, null);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return new ParseResult(null, CmdReasons.BadJson, "kein gültiges JSON", null, null);
        }

        using (doc)
        {
            return Validate(doc.RootElement);
        }
    }

    private static ParseResult Validate(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new ParseResult(null, CmdReasons.Schema, "kein JSON-Objekt", null, null);
        }

        // request_id zuerst lesen: Nur eine gültige ID bekommt eine Antwort auf herdr/cmd_result/<id>.
        var requestId = root.GetStringOrNull("request_id");
        if (requestId is not null && !RequestIdPattern().IsMatch(requestId))
        {
            requestId = null;
        }

        var actionRaw = root.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
        ParseResult Fail(string reason, string detail) => new(null, reason, detail, requestId,
            actionRaw is not null && CmdActions.All.Contains(actionRaw) ? actionRaw : null);

        if (actionRaw is null)
        {
            return Fail(CmdReasons.Schema, "action fehlt");
        }

        if (!CmdActions.All.Contains(actionRaw))
        {
            return new ParseResult(null, CmdReasons.UnknownAction, "Aktion nicht erlaubt", requestId,
                Core.ForeignText.Clean(actionRaw, 32));
        }

        var action = actionRaw;
        if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out var vd) || vd != 1)
        {
            return Fail(CmdReasons.Schema, "v muss 1 sein");
        }

        if (requestId is null)
        {
            return Fail(CmdReasons.Schema, "request_id fehlt oder ungültig");
        }

        var tsRaw = root.GetStringOrNull("ts");
        if (tsRaw is null || tsRaw.Length > 40 || !TryParseTimestamp(tsRaw, out var ts))
        {
            return Fail(CmdReasons.Schema, "ts fehlt oder ungültig");
        }

        var allowed = new HashSet<string>(BaseFields.Concat(BranchFields[action]), StringComparer.Ordinal);
        foreach (var prop in root.EnumerateObject())
        {
            if (!allowed.Contains(prop.Name))
            {
                return Fail(CmdReasons.Schema, "unbekanntes Feld");
            }
        }

        switch (action)
        {
            case CmdActions.Approval:
            {
                var approvalId = root.GetStringOrNull("approval_id");
                var nonce = root.GetStringOrNull("nonce");
                var decision = root.GetStringOrNull("decision");
                if (approvalId is null || !UuidPattern().IsMatch(approvalId))
                {
                    return Fail(CmdReasons.Schema, "approval_id fehlt oder ungültig");
                }

                if (nonce is null || !NoncePattern().IsMatch(nonce))
                {
                    return Fail(CmdReasons.Schema, "nonce fehlt oder ungültig");
                }

                if (decision is not ("allow" or "deny"))
                {
                    return Fail(CmdReasons.Schema, "decision muss allow oder deny sein");
                }

                return Ok(new Command(action, requestId, ts, ApprovalId: approvalId.ToLowerInvariant(), Nonce: nonce, Decision: decision));
            }

            case CmdActions.AgentStop:
            {
                var target = root.GetStringOrNull("target");
                if (target is null || target.Length > 80 || !TargetPattern().IsMatch(target))
                {
                    return Fail(CmdReasons.Schema, "target fehlt oder ungültig");
                }

                return Ok(new Command(action, requestId, ts, Target: target));
            }

            case CmdActions.JobRun:
            {
                var jobId = root.GetStringOrNull("job_id");
                if (jobId is null || !JobIdPattern().IsMatch(jobId))
                {
                    return Fail(CmdReasons.Schema, "job_id fehlt oder ungültig");
                }

                Dictionary<string, string>? parameters = null;
                if (root.TryGetProperty("params", out var p))
                {
                    if (p.ValueKind != JsonValueKind.Object)
                    {
                        return Fail(CmdReasons.Schema, "params muss ein Objekt sein");
                    }

                    parameters = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var prop in p.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.String || CodePoints(prop.Value.GetString()!) > 200)
                        {
                            return Fail(CmdReasons.Schema, "params-Wert ungültig");
                        }

                        parameters[prop.Name] = prop.Value.GetString()!;
                    }

                    if (parameters.Count > 5)
                    {
                        return Fail(CmdReasons.Schema, "zu viele params");
                    }
                }

                return Ok(new Command(action, requestId, ts, JobId: jobId, Params: parameters));
            }

            case CmdActions.LeitstandAsk:
            {
                var question = root.GetStringOrNull("question");
                if (question is null || CodePoints(question) is < 1 or > 500)
                {
                    return Fail(CmdReasons.Schema, "question fehlt oder zu lang");
                }

                // Leeres Frage-Feld in HA: states() liefert dann "unknown"/"unavailable" (Abnahme Phase 5, Test A).
                if (question.Trim() is "" or "unknown" or "unavailable")
                {
                    return Fail(CmdReasons.Schema, "question leer (Frage-Feld in HA nicht übernommen)");
                }

                return Ok(new Command(action, requestId, ts, Question: question));
            }

            case CmdActions.PowerHold:
            {
                // Prüfung der Minuten liegt in HerdrBridge.Rules (reine Funktion, power-v1 §7).
                if (!Rules.PowerHold.TryReadMinutes(root, out var minutes))
                {
                    return Fail(CmdReasons.Schema, "minutes muss 0, 30, 60 oder 120 sein");
                }

                return Ok(new Command(action, requestId, ts, Minutes: minutes));
            }

            case CmdActions.BriefingDecision:
            {
                var id = root.GetStringOrNull("id");
                var nonce = root.GetStringOrNull("nonce");
                var decision = root.GetStringOrNull("decision");
                if (id is null || !ProjectIdPattern().IsMatch(id))
                {
                    return Fail(CmdReasons.Schema, "id fehlt oder ungültig");
                }

                if (nonce is null || !NoncePattern().IsMatch(nonce))
                {
                    return Fail(CmdReasons.Schema, "nonce fehlt oder ungültig");
                }

                if (decision is not ("annehmen" or "ablehnen"))
                {
                    return Fail(CmdReasons.Schema, "decision muss annehmen oder ablehnen sein");
                }

                return Ok(new Command(action, requestId, ts, Nonce: nonce, Decision: decision, Id: id));
            }

            case CmdActions.SessionClose:
            {
                var id = root.GetStringOrNull("id");
                if (id is null || !ProjectIdPattern().IsMatch(id))
                {
                    return Fail(CmdReasons.Schema, "id fehlt oder ungültig");
                }

                return Ok(new Command(action, requestId, ts, Id: id));
            }

            default: // local_ai_mode
            {
                var mode = root.GetStringOrNull("mode");
                if (mode is not ("aus" or "bereit"))
                {
                    return Fail(CmdReasons.Schema, "mode muss aus oder bereit sein");
                }

                return Ok(new Command(action, requestId, ts, Mode: mode));
            }
        }

        ParseResult Ok(Command c) => new(c, null, null, requestId, action);
    }

    /// <summary>RFC-3339-Zeitstempel mit Zeitzone (<c>Z</c> oder <c>±hh:mm</c>).</summary>
    public static bool TryParseTimestamp(string text, out DateTimeOffset ts)
    {
        ts = default;
        return DateTimePattern().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out ts);
    }

    private static int CodePoints(string s) => s.EnumerateRunes().Count();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{8,64}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex RequestIdPattern();

    [GeneratedRegex(@"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UuidPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{22,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NoncePattern();

    [GeneratedRegex(@"^[a-z0-9-]{1,32}/[a-z0-9-]{1,32}(~[0-9]{1,3})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex TargetPattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectIdPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex JobIdPattern();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(\.\d{1,9})?([Zz]|[+-]\d{2}:\d{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex DateTimePattern();
}
