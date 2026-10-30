using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HerdrBridge.Agents;
using HerdrBridge.Approvals;
using HerdrBridge.Core;

namespace HerdrBridge.Leitstand;

/// <summary>Feste Auslöser-Vorlagen der Bridge (mqtt-v1 §15.4) und ihre Prüfung für die Allowlist (§15.5 a).</summary>
public static partial class TriggerText
{
    public const string Ereignis = "ereignis";
    public const string Lage = "lage";
    public const string Frage = "frage";

    private const string AgentId = @"[^\s·]{1,140}";
    private const string Ts = @"[0-9][0-9T:.Z+\-]{9,40}";
    private const string EventLine = @"\[EREIGNIS\] " + AgentId + @" (?:wartet seit [0-9]{1,6} min|ist fertig)";

    [GeneratedRegex(
        @"\A(?:\[LAGE\]|\[FRAGE [A-Za-z0-9_-]{8,64}\] [^\n\r]{1,500}|" + EventLine + @"(?:\n" + EventLine + @"){0,19})"
        + @"\n\nStand " + Ts + @":(?:\n" + AgentId + @" · (?:idle|working|blocked|done|unknown) · seit " + Ts + @"){0,60}\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string text) => Pattern().IsMatch(text);

    public static string EventWaiting(string agentId, int minutes) => $"[EREIGNIS] {agentId} wartet seit {minutes} min";

    public static string EventDone(string agentId) => $"[EREIGNIS] {agentId} ist fertig";

    public static string Question(string requestId, string question) => $"[FRAGE {requestId}] {question}";

    /// <summary>Angehängter Stand (maßgeblich, §15.4): <c>Stand &lt;ts&gt;:</c> und je Agent eine Zeile.</summary>
    public static string WithState(string head, IReadOnlyList<AgentView> agents, DateTimeOffset now)
    {
        var sb = new StringBuilder(head).Append("\n\nStand ").Append(Iso.Format(now)).Append(':');
        foreach (var a in agents.OrderBy(a => a.Id, StringComparer.Ordinal).Take(60))
        {
            sb.Append('\n').Append(a.Id).Append(" · ").Append(a.Status.ToWire()).Append(" · seit ").Append(Iso.Format(a.Since));
        }

        return sb.ToString();
    }
}

/// <summary>Prüfung einer Outbox-Datei nach leitstand-outbox.schema.json v1.0 und mqtt-v1 §15.3.</summary>
public static partial class ProposalValidator
{
    public const int MaxBytes = 4096;

    /// <summary>Schema v1.1 / mqtt-v1 §15.9 Nr. 1 (M-1): so viel zeigt der Push.</summary>
    public const int MaxPromptText = 200;

    public const string TooLarge = "too_large";
    public const string NotUtf8 = "not_utf8";
    public const string BadJson = "bad_json";
    public const string Schema = "schema";
    public const string FileName = "filename";
    public const string UnknownTarget = "unknown_target";
    public const string BadText = "bad_text";
    public const string UnknownJob = "unknown_job";
    public const string TooMany = "too_many";
    public const string Duplicate = "duplicate";

    private static readonly string[] Fields = ["id", "type", "target", "text", "route", "data_class", "reason", "risk"];

    [GeneratedRegex("^[A-Za-z0-9_-]{8,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    public sealed record Proposal(ProposalInfo Info, string Text);

    public static (Proposal? Proposal, string? Reason) Validate(byte[] bytes, string fileStem, IReadOnlyCollection<string> agentIds,
        string leitstandId, IReadOnlyCollection<string> jobIds)
    {
        if (bytes.Length > MaxBytes)
        {
            return (null, TooLarge);
        }

        string json;
        try
        {
            json = new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            return (null, NotUtf8);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return (null, BadJson);
        }

        using (doc)
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object)
            {
                return (null, Schema);
            }

            var props = r.EnumerateObject().ToList();
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in props)
            {
                // additionalProperties: false; doppelte Schlüssel und Nicht-Strings sind ungültig.
                if (!Fields.Contains(p.Name) || p.Value.ValueKind != JsonValueKind.String || !values.TryAdd(p.Name, p.Value.GetString()!))
                {
                    return (null, Schema);
                }
            }

            if (values.Count != Fields.Length)
            {
                return (null, Schema);
            }

            var (id, type, target, text) = (values["id"], values["type"], values["target"], values["text"]);
            var (route, dataClass, reason) = (values["route"], values["data_class"], values["reason"]);
            var ok = IdPattern().IsMatch(id)
                && type is "prompt_agent" or "run_job" or "note"
                && Len(target) is >= 1 and <= 128
                && Len(text) is >= 1 and <= 500
                && route is "local" or "cloud"
                && dataClass is "grün" or "gelb" or "rot"
                && Len(reason) is >= 1 and <= 300
                && values["risk"] == "low"
                && (type != "note" || target == "tobias")
                && (type != "prompt_agent" || Len(text) <= MaxPromptText)
                && !(route == "cloud" && dataClass == "rot");
            if (!ok)
            {
                return (null, Schema);
            }

            if (id != fileStem)
            {
                return (null, FileName);
            }

            switch (type)
            {
                case "prompt_agent":
                    if (target == leitstandId || !agentIds.Contains(target))
                    {
                        return (null, UnknownTarget);
                    }

                    if (text.Any(c => c != '\n' && (char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)))
                    {
                        return (null, BadText);
                    }

                    break;
                case "run_job":
                    if (!jobIds.Contains(target))
                    {
                        return (null, UnknownJob);
                    }

                    break;
            }

            return (new Proposal(new ProposalInfo(id, type, target, route, dataClass, ForeignText.Clean(reason, 300) ?? "-"), text), null);
        }
    }

    private static int Len(string s) => s.EnumerateRunes().Count();
}

/// <summary>Neuester Bericht aus <c>reports/</c> und sein Abschnitt „Kurzfassung“ (mqtt-v1 §15.2).</summary>
public static class ReportReader
{
    public const int MaxSummary = 600;
    private const int MaxReadBytes = 256 * 1024;

    /// <summary>Abschnitt „Kurzfassung“ bis zur nächsten Überschrift, bereinigt und gekürzt; null ohne Abschnitt.</summary>
    public static string? Summary(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimStart().StartsWith('#')
            && l.Trim().TrimStart('#').Trim().StartsWith("Kurzfassung", StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            return null;
        }

        var body = lines.Skip(start + 1).TakeWhile(l => !l.TrimStart().StartsWith('#'));
        return ForeignText.Clean(string.Join("\n", body).Trim(), MaxSummary);
    }

    public static string ReadCapped(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[(int)Math.Min(fs.Length, MaxReadBytes)];
        fs.ReadExactly(buffer);
        return Encoding.UTF8.GetString(buffer);
    }
}
