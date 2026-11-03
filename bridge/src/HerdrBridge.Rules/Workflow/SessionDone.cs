using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HerdrBridge.Rules;

/// <summary>Geprüfter und bereinigter Inhalt von <c>session-done.json</c> (workflow-v1 §6).</summary>
public sealed record SessionDoneData(string Ergebnis, string Ampel, string PushText, IReadOnlyList<string> Befunde, bool Plan, DateTimeOffset Ts);

/// <summary>Ergebnis der Prüfung: entweder <see cref="Data"/> oder ein Grund-Code (nie Inhalt der Datei).</summary>
public sealed record SessionDoneResult(SessionDoneData? Data, string? Code)
{
    public bool Valid => Data is not null;
}

/// <summary>
/// Prüfung von <c>session-done.json</c> nach workflow-v1 §6. Reine Funktion: Der Aufrufer liest die Datei (≤ 4 KB, kein
/// Reparse-Point) und gibt die Bytes und die Projekt-id hinein.
/// </summary>
public static partial class SessionDone
{
    public const int MaxBytes = 4096;
    public const int MaxPushChars = 300;
    public const int MaxBefunde = 5;
    public const int MaxBefundChars = 120;
    public const string Fertig = "fertig";
    public const string Abgebrochen = "abgebrochen";
    public const string Ungueltig = "ungueltig";
    public const string Zeitlimit = "zeitlimit";
    public const string Gesperrt = "gesperrt";

    private static readonly HashSet<string> Fields =
        new(["v", "ereignis", "id", "ergebnis", "ampel", "push_text", "befunde", "plan", "ts"], StringComparer.Ordinal);

    public static SessionDoneResult Validate(ReadOnlySpan<byte> bytes, string projectId)
    {
        if (bytes.Length > MaxBytes)
        {
            return Fail("zu_gross");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return Fail("kein_json");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail("kein_objekt");
            }

            var count = 0;
            foreach (var prop in root.EnumerateObject())
            {
                if (!Fields.Contains(prop.Name))
                {
                    return Fail("zusatzfeld");
                }

                count++;
            }

            if (count != Fields.Count)
            {
                return Fail("feld_fehlt");
            }

            if (root.GetProperty("v") is not { ValueKind: JsonValueKind.Number } v || !v.TryGetInt32(out var version) || version != 1)
            {
                return Fail("v");
            }

            if (Str(root, "ereignis") != "briefing_neu")
            {
                return Fail("ereignis");
            }

            if (Str(root, "id") != projectId)
            {
                return Fail("id");
            }

            var ergebnis = Str(root, "ergebnis");
            if (ergebnis is not (Fertig or Abgebrochen))
            {
                return Fail("ergebnis");
            }

            var ampel = Str(root, "ampel");
            if (ampel is not (Rules.Ampel.Gruen or Rules.Ampel.Gelb or Rules.Ampel.Rot))
            {
                return Fail("ampel");
            }

            var push = Str(root, "push_text");
            if (push is null || CodePoints(push) is < 1 or > MaxPushChars || OneLine(push) is false)
            {
                return Fail("push_text");
            }

            if (root.GetProperty("befunde") is not { ValueKind: JsonValueKind.Array } befunde || befunde.GetArrayLength() > MaxBefunde)
            {
                return Fail("befunde");
            }

            var cleanBefunde = new List<string>();
            foreach (var item in befunde.EnumerateArray())
            {
                var text = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                if (text is null || CodePoints(text) is < 1 or > MaxBefundChars || !OneLine(text))
                {
                    return Fail("befund");
                }

                cleanBefunde.Add(Clean(text));
            }

            var planElement = root.GetProperty("plan");
            if (planElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return Fail("plan");
            }

            var tsText = Str(root, "ts");
            if (tsText is null || tsText.Length > 40 || !IsoWithZone().IsMatch(tsText)
                || !DateTimeOffset.TryParse(tsText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var ts))
            {
                return Fail("ts");
            }

            var cleanPush = Clean(push);
            if (cleanPush.Length == 0 || cleanBefunde.Any(b => b.Length == 0))
            {
                return Fail("leer_nach_bereinigung"); // N-5: nie ein leerer Push
            }

            return new SessionDoneResult(
                new SessionDoneData(ergebnis, ampel, cleanPush, cleanBefunde, planElement.GetBoolean(), ts), null);
        }
    }

    /// <summary>Wirksame Ampel = die schlechtere aus Vorprüfung und Sitzung (§6).</summary>
    public static string EffectiveAmpel(string vorpruefung, string? sitzung) =>
        sitzung is null ? vorpruefung : Ampel.Worse(vorpruefung, sitzung);

    /// <summary>
    /// <c>annehmen_erlaubt</c> = wirksame Ampel ≠ rot <b>und</b> <c>ergebnis == fertig</c> <b>und</b> Datei gültig (§6).
    /// </summary>
    public static bool AnnehmenErlaubt(string effectiveAmpel, string? ergebnis, bool fileValid) =>
        fileValid && effectiveAmpel != Ampel.Rot && ergebnis == Fertig;

    /// <summary>
    /// Entfernt Steuerzeichen, unsichtbare Zeichen (§4.2 <c>C_unsichtbar</c>) und alles, was wie ein Link aussieht
    /// (Wörter mit <c>://</c>), bevor Text veröffentlicht wird (§6).
    /// </summary>
    public static string Clean(string text)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var width = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            var cp = width == 2 ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            if (!PreCheck.IsInvisible(cp) && !(width == 1 && char.IsControl(text[i])))
            {
                sb.Append(text, i, width);
            }

            i += width - 1;
        }

        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.Contains("://", StringComparison.Ordinal));
        return string.Join(' ', words).Trim();
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int CodePoints(string s) => s.EnumerateRunes().Count();

    private static bool OneLine(string s) => s.All(ch => ch is not ((char)10 or (char)13 or (char)0x2028 or (char)0x2029));

    private static SessionDoneResult Fail(string code) => new(null, code);

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}[Tt][0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,9})?([Zz]|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex IsoWithZone();
}
