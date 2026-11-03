using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HerdrBridge.Core;
using HerdrBridge.Rules;

namespace HerdrBridge.Workflow;

/// <summary>Werte von <c>status</c> (workflow-v1 §7.1).</summary>
public static class BriefingStatus
{
    public const string Warteschlange = "warteschlange";
    public const string Pruefung = "pruefung";
    public const string ZurEntscheidung = "zur_entscheidung";
    public const string Angenommen = "angenommen";
    public const string Abgelehnt = "abgelehnt";
    public const string Fehler = "fehler";

    public static bool IsOpen(string status) => status is Warteschlange or Pruefung or ZurEntscheidung or Fehler;
}

/// <summary>Ein Briefing im Bridge-Zustand (<c>state.json</c>). Die Bridge hält das selbst; Dateien im Projektordner sind nie Quelle.</summary>
public sealed class BriefingEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = BriefingStatus.Warteschlange;
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }

    /// <summary>Übernahme (Beginn der Entprellung).</summary>
    public DateTimeOffset ReadyAt { get; set; }

    public DateTimeOffset Since { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public string AmpelVorpruefung { get; set; } = Ampel.Gruen;
    public List<PreCheckPoint> Vorpruefung { get; set; } = [];

    public string? PaneId { get; set; }
    public string? Model { get; set; }
    public bool Zeitlimit { get; set; }
    public bool EscSent { get; set; }

    /// <summary><c>fertig</c>, <c>abgebrochen</c>, <c>ungueltig</c>, <c>zeitlimit</c> (Sitzung beendet).</summary>
    public string? Ergebnis { get; set; }

    public string AmpelWirksam { get; set; } = Ampel.Gruen;
    public bool AnnehmenErlaubt { get; set; }
    public string PushText { get; set; } = "";
    public List<string> Befunde { get; set; } = [];

    public string? Nonce { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public string? Outcome { get; set; }
}

public sealed class WorkflowStateFile
{
    public int V { get; set; } = 1;
    public List<BriefingEntry> Briefings { get; set; } = [];

    /// <summary>Zeitpunkte der Übernahmen (workflow-v1 §3 Punkt 1a: 5/h rollend, 20/Tag UTC).</summary>
    public List<DateTimeOffset> Intakes { get; set; } = [];
}

/// <summary><c>%APPDATA%\herdr-ha-bridge\workflow\state.json</c>: atomar geschrieben, bei Fehler leerer Zustand.</summary>
public sealed class WorkflowStateStore(string file)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string File => file;

    /// <summary>N-8: Unlesbare Datei wird als <c>.defekt-&lt;ts&gt;</c> gesichert; die <c>.tmp</c> dient als Rückfall.</summary>
    public WorkflowStateFile Load(out bool damaged)
    {
        damaged = false;
        foreach (var candidate in new[] { file, file + ".tmp" })
        {
            try
            {
                if (System.IO.File.Exists(candidate))
                {
                    var state = JsonSerializer.Deserialize<WorkflowStateFile>(System.IO.File.ReadAllText(candidate, Encoding.UTF8), Options);
                    if (state is not null)
                    {
                        return state;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // nächster Kandidat
            }
        }

        if (System.IO.File.Exists(file))
        {
            damaged = true;
            try
            {
                System.IO.File.Move(file, file + ".defekt-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture), overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Sicherung nicht möglich: trotzdem leer beginnen
            }
        }

        return new WorkflowStateFile();
    }

    public void Save(WorkflowStateFile state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(state, Options), new UTF8Encoding(false));
        System.IO.File.Move(temp, file, overwrite: true);
    }
}

/// <summary>Nutzlasten nach workflow-v1 §7.</summary>
public static class WorkflowPayloads
{
    public const int MaxStateBytes = 16 * 1024;
    public const int MaxBriefings = 10;
    public const int MaxPoints = 8;
    public static readonly TimeSpan ResolvedKeep = TimeSpan.FromHours(24);
    public static readonly TimeSpan NonceTtl = TimeSpan.FromDays(7);

    public static string State(IReadOnlyList<BriefingEntry> entries, bool enabled, DateTimeOffset now)
    {
        var shown = entries
            .Where(e => BriefingStatus.IsOpen(e.Status) || now - e.Since <= ResolvedKeep)
            .OrderByDescending(e => e.Since).Take(MaxBriefings).ToList();
        var running = entries.Count(e => e.Status == BriefingStatus.Pruefung);
        var waiting = entries.Count(e => e.Status == BriefingStatus.Warteschlange);
        while (true)
        {
            var json = Build(shown, enabled, running, waiting, now);
            if (System.Text.Encoding.UTF8.GetByteCount(json) <= MaxStateBytes || shown.Count == 0)
            {
                return json;
            }

            shown.RemoveAt(shown.Count - 1); // ältere Einträge weglassen
        }
    }

    private static string Build(IReadOnlyList<BriefingEntry> shown, bool enabled, int running, int waiting, DateTimeOffset now) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(now));
        w.WriteBoolean("enabled", enabled);
        w.WriteNumber("sessions_running", running);
        w.WriteNumber("sessions_waiting", waiting);
        w.WriteStartArray("briefings");
        foreach (var e in shown)
        {
            w.WriteStartObject();
            w.WriteString("id", e.Id);
            w.WriteString("title", e.Title);
            w.WriteString("status", e.Status);
            w.WriteString("ampel", e.AmpelWirksam);
            w.WriteString("ampel_vorpruefung", e.AmpelVorpruefung);
            w.WriteBoolean("annehmen_erlaubt", e.AnnehmenErlaubt && e.Status == BriefingStatus.ZurEntscheidung);
            w.WriteString("since", Iso.Format(e.Since));
            w.WriteBoolean("zeitlimit", e.Zeitlimit);
            w.WriteString("push_text", e.PushText);
            w.WriteStartArray("befunde");
            foreach (var b in e.Befunde)
            {
                w.WriteStringValue(b);
            }

            w.WriteEndArray();
            w.WriteStartArray("vorpruefung");
            foreach (var p in e.Vorpruefung.Where(p => p.Stufe is Stufe.Fehler or Stufe.Hinweis).Take(MaxPoints))
            {
                w.WriteStartObject();
                w.WriteString("code", p.Code);
                w.WriteString("stufe", p.Stufe);
                w.WriteString("text", p.Text);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string Ready(BriefingEntry e, DateTimeOffset now) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(now));
        w.WriteString("id", e.Id);
        w.WriteString("title", e.Title);
        w.WriteString("ampel", e.AmpelWirksam);
        w.WriteString("ampel_vorpruefung", e.AmpelVorpruefung);
        w.WriteBoolean("annehmen_erlaubt", e.AnnehmenErlaubt);
        w.WriteString("push_text", e.PushText);
        w.WriteString("nonce", e.Nonce);
        w.WriteString("expires_at", Iso.Format(e.ExpiresAt));
        w.WriteEndObject();
    });

    public static string Resolved(string id, string outcome, DateTimeOffset now) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(now));
        w.WriteString("id", id);
        w.WriteString("outcome", outcome);
        w.WriteEndObject();
    });

    public static string Notice(string art, string? id, string text, DateTimeOffset now) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(now));
        w.WriteString("art", art);
        w.WriteNullableString("id", id);
        w.WriteString("text", ForeignText.Clean(text, 200) ?? "");
        w.WriteEndObject();
    });
}
