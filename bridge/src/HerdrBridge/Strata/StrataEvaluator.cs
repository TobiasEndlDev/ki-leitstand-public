using System.Text.Json;
using HerdrBridge.Core;

namespace HerdrBridge.Strata;

public static class LocalAiStatus
{
    public const string Off = "aus";
    public const string Loading = "lädt";
    public const string Ready = "bereit";
    public const string Busy = "beschäftigt";
    public const string Unknown = "unbekannt";

    /// <summary>mqtt-v1 §14.2: /health erreichbar, running[].state = ready, aber loaded = false (Modell im Leerlauf entladen).</summary>
    public const string Resting = "ruht";

    public static readonly IReadOnlyList<string> All = [Off, Loading, Ready, Busy, Resting, Unknown];
}

/// <summary>Inhalt von <c>herdr/state/local_ai</c> (§6) ohne <c>ts</c>.</summary>
public sealed record LocalAiState(string Status, string? Model, long? MaxContext, long? Queued, DateTimeOffset? LastCheck, string? Detail,
    string? Mode = null)
{
    public static LocalAiState Pending { get; } = new(LocalAiStatus.Unknown, null, null, null, null, "pending");

    public string ToJson(DateTimeOffset ts) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(ts));
        w.WriteString("status", Status);
        w.WriteNullableString("model", Model);
        w.WriteNullableNumber("max_context", MaxContext);
        w.WriteNullableNumber("queued", Queued);
        w.WriteNullableString("last_check", Iso.Format(LastCheck));
        w.WriteNullableString("detail", Detail);
        w.WriteNullableString("mode", Mode);
        w.WriteEndObject();
    });
}

public enum ProbeOutcome
{
    Ok,
    Unreachable,
    Timeout,
    Failed,
}

/// <summary>Ergebnis eines HTTP-Aufrufs. Body nur bei Ok bzw. HTTP-Antwort, nie geloggt.</summary>
public sealed record HttpProbeResult(ProbeOutcome Outcome, int? StatusCode, string? Body)
{
    public static HttpProbeResult Unreachable { get; } = new(ProbeOutcome.Unreachable, null, null);
    public static HttpProbeResult TimedOut { get; } = new(ProbeOutcome.Timeout, null, null);
}

/// <summary>Ergebnis von <c>strata launch --status --output json</c>. Stdout nie loggen (enthält Key-Anfang).</summary>
public sealed record CommandProbeResult(ProbeOutcome Outcome, int? ExitCode, string? Stdout);

public interface IStrataProbe
{
    Task<HttpProbeResult> GetHealthAsync(CancellationToken ct);
    Task<HttpProbeResult> GetMetricsAsync(string apiKey, CancellationToken ct);
    Task<CommandProbeResult> GetLaunchStatusAsync(CancellationToken ct);
}

/// <summary>
/// Abbildung nach contracts/strata-control.md („Abbildung auf sensor.local_ai_status“).
/// Im Zweifel <c>unbekannt</c>, nie <c>bereit</c>; fehlende Werte <c>null</c>, nie 0.
/// </summary>
public static class StrataEvaluator
{
    public static async Task<LocalAiState> EvaluateAsync(IStrataProbe probe, string? apiKey, DateTimeOffset now, CancellationToken ct)
    {
        var healthTask = probe.GetHealthAsync(ct);
        var statusTask = probe.GetLaunchStatusAsync(ct);
        var health = await healthTask.ConfigureAwait(false);
        var status = await statusTask.ConfigureAwait(false);
        var state = await EvaluateCoreAsync(probe, apiKey, now, health, status, ct).ConfigureAwait(false);

        // Modus (§14.2): aus dem Lauf von `strata launch`, nicht aus dem letzten Kommando – übersteht Neustarts der Bridge.
        var running = ParseLaunchStatus(status, out _);
        return state with { Mode = running is null ? null : running.Count == 0 ? "aus" : "bereit" };
    }

    private static async Task<LocalAiState> EvaluateCoreAsync(IStrataProbe probe, string? apiKey, DateTimeOffset now,
        HttpProbeResult health, CommandProbeResult status, CancellationToken ct)
    {

        LocalAiState Unknown(string detail, string? model = null, long? maxContext = null) =>
            new(LocalAiStatus.Unknown, model, maxContext, null, now, detail);

        var running = ParseLaunchStatus(status, out var statusError);

        // /health nicht erreichbar
        if (health.Outcome == ProbeOutcome.Unreachable)
        {
            if (running is null)
            {
                return Unknown(statusError!);
            }

            if (running.Count == 0)
            {
                return new LocalAiState(LocalAiStatus.Off, null, null, null, now, null);
            }

            return running.Any(s => s != "ready")
                ? new LocalAiState(LocalAiStatus.Loading, null, null, null, now, null)
                : Unknown("health_unreachable");
        }

        if (health.Outcome == ProbeOutcome.Timeout)
        {
            return Unknown("health_timeout");
        }

        if (health.Outcome != ProbeOutcome.Ok)
        {
            return Unknown("health_failed");
        }

        if (health.StatusCode != 200)
        {
            return Unknown($"health_http_{health.StatusCode}");
        }

        if (!TryParseHealth(health.Body, out var loaded, out var model, out var maxContext))
        {
            return Unknown("health_bad_json");
        }

        if (loaded == false)
        {
            // §14.2: Start läuft → lädt; Lauf bereit, Modell aber entladen → ruht.
            if (running is null)
            {
                return Unknown(statusError!, model, maxContext);
            }

            if (running.Count == 0)
            {
                return Unknown("not_launched", model, maxContext);
            }

            return running.Any(s => s != "ready")
                ? new LocalAiState(LocalAiStatus.Loading, model, maxContext, null, now, null)
                : new LocalAiState(LocalAiStatus.Resting, model, maxContext, null, now, null);
        }

        if (running is null)
        {
            return Unknown(statusError!, model, maxContext);
        }

        if (running.Any(s => s != "ready"))
        {
            return new LocalAiState(LocalAiStatus.Loading, model, maxContext, null, now, null);
        }

        if (running.Count == 0)
        {
            // /health antwortet, aber strata launch kennt keinen Lauf – nicht in der Tabelle → unbekannt.
            return Unknown("not_launched", model, maxContext);
        }

        if (loaded != true)
        {
            return Unknown("health_bad_json", model, maxContext);
        }

        if (string.IsNullOrEmpty(apiKey))
        {
            return Unknown("no_key", model, maxContext);
        }

        var metrics = await probe.GetMetricsAsync(apiKey, ct).ConfigureAwait(false);
        switch (metrics.Outcome)
        {
            case ProbeOutcome.Timeout:
                return Unknown("timeout", model, maxContext);
            case ProbeOutcome.Unreachable:
                return Unknown("metrics_unreachable", model, maxContext);
            case ProbeOutcome.Failed:
                return Unknown("metrics_failed", model, maxContext);
        }

        if (metrics.StatusCode != 200)
        {
            return Unknown($"http_{metrics.StatusCode}", model, maxContext);
        }

        if (!TryParseMetrics(metrics.Body, out var liveState, out var queued, out var engineModel))
        {
            return Unknown("bad_json", model, maxContext);
        }

        model ??= engineModel;
        if (liveState is null)
        {
            return Unknown("bad_json", model, maxContext);
        }

        if (liveState != "idle" || queued > 0)
        {
            return new LocalAiState(LocalAiStatus.Busy, model, maxContext, queued, now, null);
        }

        if (queued is null)
        {
            // idle, aber Warteschlange unbekannt → nicht „bereit“ raten.
            return Unknown("bad_json", model, maxContext);
        }

        return new LocalAiState(LocalAiStatus.Ready, model, maxContext, queued, now, null);
    }

    /// <summary>Liste der <c>running[].state</c> oder null bei Fehler (mit Grund in <paramref name="error"/>).</summary>
    internal static List<string>? ParseLaunchStatus(CommandProbeResult result, out string? error)
    {
        error = null;
        switch (result.Outcome)
        {
            case ProbeOutcome.Timeout:
                error = "status_timeout";
                return null;
            case ProbeOutcome.Unreachable or ProbeOutcome.Failed:
                error = "status_failed";
                return null;
        }

        if (result.ExitCode != 0)
        {
            error = "status_exit_code";
            return null;
        }

        try
        {
            // Strata 0.2.7 schreibt das JSON in die erste Zeile und danach eine Textzusammenfassung
            // („<name>: ready at …“). Maßgeblich ist nur die erste Zeile, die mit "{" beginnt.
            var jsonLine = (result.Stdout ?? "")
                .Split('\n')
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith('{'));
            if (jsonLine is null)
            {
                error = "status_bad_json";
                return null;
            }

            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema_version", out var sv) || sv.ValueKind != JsonValueKind.Number || sv.GetInt32() != 1
                || !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("running", out var running) || running.ValueKind != JsonValueKind.Array)
            {
                error = "status_bad_json";
                return null;
            }

            var states = new List<string>();
            foreach (var entry in running.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("state", out var st) || st.ValueKind != JsonValueKind.String)
                {
                    error = "status_bad_json";
                    return null;
                }

                states.Add(st.GetString()!);
            }

            return states;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            error = "status_bad_json";
            return null;
        }
    }

    internal static bool TryParseHealth(string? body, out bool? loaded, out string? model, out long? maxContext)
    {
        loaded = null;
        model = null;
        maxContext = null;
        try
        {
            using var doc = JsonDocument.Parse(body ?? "");
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("loaded", out var l) && l.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                loaded = l.GetBoolean();
            }

            if (root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String)
            {
                model = ForeignText.Clean(m.GetString(), 128);
            }

            if (root.TryGetProperty("max_context", out var mc) && mc.ValueKind == JsonValueKind.Number && mc.TryGetInt64(out var v) && v >= 0)
            {
                maxContext = v;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryParseMetrics(string? body, out string? liveState, out long? queued, out string? engineModel)
    {
        liveState = null;
        queued = null;
        engineModel = null;
        try
        {
            using var doc = JsonDocument.Parse(body ?? "");
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("live", out var live) && live.ValueKind == JsonValueKind.Object)
            {
                if (live.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.String)
                {
                    liveState = st.GetString();
                }

                if (live.TryGetProperty("queued", out var q) && q.ValueKind == JsonValueKind.Number && q.TryGetInt64(out var qv) && qv >= 0)
                {
                    queued = qv;
                }
            }

            if (root.TryGetProperty("engine", out var engine) && engine.ValueKind == JsonValueKind.Object
                && engine.TryGetProperty("model", out var em) && em.ValueKind == JsonValueKind.String)
            {
                engineModel = ForeignText.Clean(em.GetString(), 128);
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
