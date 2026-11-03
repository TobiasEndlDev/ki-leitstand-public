using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HerdrBridge.Rules;

/// <summary>Geprüfte Regel aus <c>herdr/config/power</c> (power-v1 §3).</summary>
public sealed record PowerRule(string Policy, int IdleMin, IReadOnlyList<string> Gruende, DateTimeOffset Ts)
{
    public bool SleepAllowed => Policy == PowerRules.SleepAllowed;
}

/// <summary>Ergebnis der Regelprüfung: entweder <see cref="Rule"/> oder ein Grund-Code (nie Inhalt der Nutzlast).</summary>
public sealed record PowerRuleResult(PowerRule? Rule, string? Code)
{
    public bool Ok => Rule is not null;
}

/// <summary>
/// Reine Prüfung der Regel <c>herdr/config/power</c> nach contracts/power-v1.md §3. Kein I/O, keine Uhr:
/// die aktuelle Zeit kommt vom Aufrufer.
/// </summary>
public static partial class PowerRules
{
    public const string KeepAwake = "wach_halten";
    public const string SleepAllowed = "schlafen_erlaubt";
    public const int MaxPayloadBytes = 512;
    public const int MinIdleMin = 10;
    public const int MaxIdleMin = 240;
    public static readonly TimeSpan MaxFuture = TimeSpan.FromMinutes(5);

    public static readonly IReadOnlySet<string> Reasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "ki_immer", "ki_zeitplan", "pc_immer", "pc_zeitplan", "leerlauf", "unlesbar",
    };

    private static readonly HashSet<string> Fields = new(StringComparer.Ordinal) { "v", "policy", "idle_min", "gruende", "ts" };

    public static PowerRuleResult Validate(ReadOnlySpan<byte> payload, DateTimeOffset now)
    {
        if (payload.Length > MaxPayloadBytes)
        {
            return Fail("too_large");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return Fail("bad_json");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail("not_object");
            }

            if (root.EnumerateObject().Any(p => !Fields.Contains(p.Name)))
            {
                return Fail("extra_field");
            }

            if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1)
            {
                return Fail("bad_version");
            }

            if (!root.TryGetProperty("policy", out var p) || p.ValueKind != JsonValueKind.String
                || p.GetString() is not (KeepAwake or SleepAllowed))
            {
                return Fail("bad_policy");
            }

            if (!root.TryGetProperty("idle_min", out var i) || i.ValueKind != JsonValueKind.Number || !i.TryGetInt32(out var idle)
                || idle < MinIdleMin || idle > MaxIdleMin)
            {
                return Fail("bad_idle_min");
            }

            if (!root.TryGetProperty("gruende", out var g) || g.ValueKind != JsonValueKind.Array)
            {
                return Fail("bad_gruende");
            }

            var gruende = new List<string>();
            foreach (var item in g.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } text || !Reasons.Contains(text))
                {
                    return Fail("unknown_grund");
                }

                if (gruende.Contains(text))
                {
                    return Fail("duplicate_grund");
                }

                gruende.Add(text);
            }

            // v1.1: "unlesbar" nur mit wach_halten gültig.
            if (gruende.Contains("unlesbar") && p.GetString() != KeepAwake)
            {
                return Fail("unlesbar_needs_wach_halten");
            }

            if (gruende.Count is < 1 or > 4)
            {
                return Fail("bad_gruende_count");
            }

            if (!root.TryGetProperty("ts", out var t) || t.ValueKind != JsonValueKind.String || !TryParseUtc(t.GetString()!, out var ts)
                || ts - now > MaxFuture)
            {
                return Fail("bad_ts");
            }

            return new PowerRuleResult(new PowerRule(p.GetString()!, idle, gruende, ts), null);
        }
    }

    /// <summary>ISO-8601 UTC mit abschließendem <c>Z</c>.</summary>
    public static bool TryParseUtc(string text, out DateTimeOffset ts)
    {
        ts = default;
        return UtcPattern().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out ts);
    }

    private static PowerRuleResult Fail(string code) => new(null, code);

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex UtcPattern();
}

/// <summary>Ergebnis der Prüfung von <c>power_hold</c>: Minuten oder Grund-Code.</summary>
public sealed record PowerHoldResult(int? Minutes, string? Code, string? RequestId)
{
    public bool Ok => Minutes is not null;
}

/// <summary>Reine Prüfung des Kommandos <c>power_hold</c> (power-v1 §7, cmd.schema.json v1.1).</summary>
public static partial class PowerHold
{
    private static readonly HashSet<string> Fields = new(StringComparer.Ordinal) { "v", "action", "request_id", "ts", "minutes" };

    public static bool IsValidMinutes(int minutes) => minutes is 0 or 30 or 60 or 120;

    /// <summary><c>minutes</c> aus einem bereits als Objekt geprüften Kommando (nur Ganzzahl 0/30/60/120, keine Zeichenkette).</summary>
    public static bool TryReadMinutes(JsonElement root, out int minutes)
    {
        minutes = 0;
        return root.TryGetProperty("minutes", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out minutes)
            && IsValidMinutes(minutes);
    }

    public static PowerHoldResult Validate(ReadOnlySpan<byte> payload)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return new PowerHoldResult(null, "bad_json", null);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new PowerHoldResult(null, "not_object", null);
            }

            string? requestId = root.TryGetProperty("request_id", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            if (requestId is null || !RequestIdPattern().IsMatch(requestId))
            {
                return new PowerHoldResult(null, "bad_request_id", null);
            }

            PowerHoldResult Fail(string code) => new(null, code, requestId);
            if (root.EnumerateObject().Any(p => !Fields.Contains(p.Name)))
            {
                return Fail("extra_field");
            }

            if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1)
            {
                return Fail("bad_version");
            }

            if (!root.TryGetProperty("action", out var a) || a.ValueKind != JsonValueKind.String || a.GetString() != "power_hold")
            {
                return Fail("bad_action");
            }

            if (!root.TryGetProperty("ts", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() is not { Length: <= 40 })
            {
                return Fail("bad_ts");
            }

            return TryReadMinutes(root, out var minutes) ? new PowerHoldResult(minutes, null, requestId) : Fail("bad_minutes");
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{8,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RequestIdPattern();
}
