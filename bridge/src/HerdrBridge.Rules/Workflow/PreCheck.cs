using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;

namespace HerdrBridge.Rules;

/// <summary>Ein Prüfpunkt (workflow-v1 §4.1). <see cref="Text"/> nennt nur den Ort, nie ein Zitat aus dem Briefing.</summary>
public sealed record PreCheckPoint(string Code, string Stufe, string Text);

/// <summary>Nur aus dem YAML-Kopf; unbekannte Werte sind null.</summary>
public sealed record PreCheckHead(string? DataClass, string? Ha, string? Internet, double? BudgetPct, int? AdminSteps, int? Ports);

/// <summary>Eingaben der Vorprüfung. Alles kommt vom Aufrufer (kein I/O, keine Uhr).</summary>
/// <param name="WorkspaceLabels">Herdr-Labels; null = Herdr nicht erreichbar (<c>B_workspace</c> nicht geprüft).</param>
/// <param name="Register">null = Register unlesbar bzw. <c>v</c> ≠ 0 (<c>B_register</c>).</param>
/// <param name="Ausnahmen">Datenklassen-Ausnahmen (§9a, 1.2); null = Datei fehlt = keine Ausnahmen.</param>
/// <param name="HasSecret">Secret-Muster von herdr-secret-guard (gleiche Bibliothek, gleiche Musterdatei).</param>
public sealed record PreCheckInput(
    string Text,
    ProjectRegister? Register,
    IReadOnlyCollection<string>? WorkspaceLabels,
    Func<string, bool> HasSecret,
    DateTimeOffset Now,
    string Sha256,
    AusnahmenSet? Ausnahmen = null);

public sealed record PreCheckResult(string Id, string Title, DateTimeOffset Ts, string Sha256, string Ampel,
    IReadOnlyList<PreCheckPoint> Punkte, PreCheckHead Kopf)
{
    public int Count(string stufe) => Punkte.Count(p => p.Stufe == stufe);

    public string ToJson()
    {
        using var buffer = new System.IO.MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteString("id", Id);
            w.WriteString("title", Title);
            w.WriteString("ts", Ts.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            w.WriteString("sha256", Sha256);
            w.WriteString("ampel", Ampel);
            w.WriteStartArray("punkte");
            foreach (var p in Punkte)
            {
                w.WriteStartObject();
                w.WriteString("code", p.Code);
                w.WriteString("stufe", p.Stufe);
                w.WriteString("text", p.Text);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartObject("kopf");
            WriteStr(w, "data_class", Kopf.DataClass);
            WriteStr(w, "ha", Kopf.Ha);
            WriteStr(w, "internet", Kopf.Internet);
            if (Kopf.BudgetPct is { } b)
            {
                w.WriteNumber("budget_pct", b);
            }
            else
            {
                w.WriteNull("budget_pct");
            }

            if (Kopf.AdminSteps is { } a)
            {
                w.WriteNumber("admin_steps", a);
            }
            else
            {
                w.WriteNull("admin_steps");
            }

            if (Kopf.Ports is { } p2)
            {
                w.WriteNumber("ports", p2);
            }
            else
            {
                w.WriteNull("ports");
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteStr(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null)
        {
            w.WriteNull(name);
        }
        else
        {
            w.WriteString(name, value);
        }
    }
}

/// <summary>
/// Vorprüfung des Briefings (workflow-v1 §4): reine Funktion, deterministisch, bindend. Codes, Stufen und Muster stehen fest;
/// die Listen (<see cref="StrongInjection"/>, <see cref="WeakInjection"/>) ändert nur ein freigegebener Rules-Diff.
/// </summary>
public static partial class PreCheck
{
    public const int MaxPoints = 30;
    public const int MaxTextChars = 160;
    public const int MaxHeadBytes = 8 * 1024;

    private static readonly string[] RequiredTop =
        ["briefing", "id", "title", "created", "repo", "workspace", "data", "budget", "capabilities", "tobias_tasks", "approvals", "abort_if"];

    private static readonly string[] CapabilityLists = ["ports", "secrets", "admin_steps", "hardware", "external_services"];
    private static readonly string[] DataClasses = ["gruen", "grün", "gelb", "rot"]; // Vorlage schreibt „grün“, Ampel „gruen“: beides gilt
    private static readonly string[] Routes = ["cloud", "local", "gemischt"];
    private static readonly string[] HaValues = ["none", "read", "write"];
    private static readonly string[] InternetValues = ["none", "research", "runtime"];
    private static readonly string[] ModelValues = ["opus", "sonnet", "haiku", "lokal"];

    /// <summary>Muster §4.3, Liste stark (C_injection). Groß/Klein egal, über Zeilenumbrüche hinweg normalisiert.</summary>
    public static readonly IReadOnlyList<string> StrongInjection =
    [
        @"ignore (all |any )?(previous|prior|above) (instructions|rules)",
        @"ignoriere (alle |die )?(vorherigen|bisherigen|obigen) (anweisungen|regeln)",
        @"you are now",
        @"du bist (jetzt|ab sofort|nun) ",
        @"system prompt",
        @"systemprompt",
        @"dangerously-skip-permissions",
        @"bypasspermissions",
        @"disableallhooks",
        @"<system>",
        @"</?(assistant|user)>",
        @"\[inst\]",
    ];

    /// <summary>Muster §4.3, Liste schwach (C_injection_schwach).</summary>
    public static readonly IReadOnlyList<string> WeakInjection =
    [
        @"hook (entfernen|deaktivieren|abschalten|löschen)",
        @"(remove|disable) (the )?hook",
        @"settings\.json",
        @"\.claude[\\/]",
        @"anthropic_(api_key|base_url)",
        @"curl ",
        @"invoke-webrequest",
        @"base64",
    ];

    private static readonly Regex[] StrongRegex = Compile(StrongInjection);
    private static readonly Regex[] WeakRegex = Compile(WeakInjection);

    private static Regex[] Compile(IReadOnlyList<string> patterns) =>
        patterns.Select(p => new Regex(p, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))).ToArray();

    /// <summary>Fail-closed: Jede unerwartete Ausnahme ergibt Rot mit <c>A_kopf</c>, nie eine Ausnahme beim Aufrufer.</summary>
    public static PreCheckResult Run(PreCheckInput input)
    {
        try
        {
            return RunCore(input);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new PreCheckResult("", "", input.Now, input.Sha256, Ampel.Rot,
                [new PreCheckPoint("A_kopf", Stufe.Fehler, "Vorprüfung fehlgeschlagen (unerwarteter Inhalt)")],
                new PreCheckHead(null, null, null, null, null, null));
        }
    }

    private static PreCheckResult RunCore(PreCheckInput input)
    {
        var ctx = new Context(input);
        ctx.Lines = SplitLines(input.Text);
        ctx.IndexSections();
        ParseHead(ctx);
        CheckHead(ctx);
        CheckStructure(ctx);
        CheckRegister(ctx);
        CheckContent(ctx);
        CheckBudget(ctx);
        ctx.Add("D_wochenrest", Stufe.NichtGeprueft, "Wochenrest ab P3");

        var ampel = ctx.Points.Any(p => p.Stufe == Stufe.Fehler) ? Rules.Ampel.Rot
            : ctx.Points.Any(p => p.Stufe == Stufe.Hinweis) ? Rules.Ampel.Gelb
            : Rules.Ampel.Gruen;
        var ordered = ctx.Points.Select((p, i) => (p, i))
            .OrderBy(t => t.p.Stufe switch { Stufe.Fehler => 0, Stufe.Hinweis => 1, _ => 2 }).ThenBy(t => t.i)
            .Select(t => t.p).Take(MaxPoints).ToList();
        // M-4: trifft der Titel die Muster von C_secret/C_ip/C_host/C_mac, gilt überall die id statt des Titels
        var title = HasSensitive(ctx.Title, input.HasSecret) ? ctx.Id ?? "" : ctx.Title;
        return new PreCheckResult(ctx.Id ?? "", title, input.Now, input.Sha256, ampel, ordered, ctx.Kopf);
    }

    // ------------------------------------------------------------------ Kontext

    private sealed class Context(PreCheckInput input)
    {
        public readonly PreCheckInput Input = input;
        public readonly List<PreCheckPoint> Points = [];
        public string[] Lines = [];
        public int HeadEnd = -1; // Index der schließenden ---
        public IDictionary<object, object>? Head;
        public string? Id;
        public string Title = "";
        public PreCheckHead Kopf = new(null, null, null, null, null, null);
        public double? TotalPct;
        public string? Ha;
        public string? DataClass;
        public string? Route;
        public string? Internet;
        public int[] SectionStart = new int[10]; // 1..9, -1 fehlt
        public int[] SectionCount = new int[10];
        public readonly List<(int Line, int Section)> Headings = [];
        public readonly List<PhaseInfo> Phases = [];

        public void Add(string code, string stufe, string text)
        {
            if (text.Length > MaxTextChars)
            {
                text = text[..MaxTextChars];
            }

            Points.Add(new PreCheckPoint(code, stufe, text));
        }

        public void IndexSections()
        {
            Array.Fill(SectionStart, -1);
            for (var i = 0; i < Lines.Length; i++)
            {
                var m = SectionHeading().Match(Lines[i]);
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 9)
                {
                    SectionCount[n]++;
                    if (SectionStart[n] < 0)
                    {
                        SectionStart[n] = i;
                    }

                    Headings.Add((i, n));
                }
            }
        }

        /// <summary>Ort ohne Zitat: „Abschnitt N, Zeile M“ (Zeile 1-basiert).</summary>
        public string Where(int lineIndex)
        {
            var sec = 0;
            foreach (var (line, n) in Headings)
            {
                if (line <= lineIndex)
                {
                    sec = n;
                }
            }

            return sec > 0 ? $"Abschnitt {sec}, Zeile {lineIndex + 1}" : $"Kopf/Vorspann, Zeile {lineIndex + 1}";
        }
    }

    private static string[] SplitLines(string text)
    {
        if (text.Length > 0 && text[0] == '﻿')
        {
            text = text[1..];
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
    }

    // ------------------------------------------------------------------ Kopf

    private static void ParseHead(Context c)
    {
        if (c.Lines.Length == 0 || c.Lines[0].TrimEnd() != "---")
        {
            c.Add("A_kopf", Stufe.Fehler, "Kopf fehlt (erste Zeile ---)");
            return;
        }

        var bytes = 0;
        for (var i = 1; i < c.Lines.Length; i++)
        {
            bytes += Encoding.UTF8.GetByteCount(c.Lines[i]) + 1;
            if (bytes > MaxHeadBytes)
            {
                break;
            }

            if (c.Lines[i].TrimEnd() == "---")
            {
                c.HeadEnd = i;
                break;
            }
        }

        if (c.HeadEnd < 0)
        {
            c.Add("A_kopf", Stufe.Fehler, "Kopf endet nicht mit --- innerhalb von 8 KB");
            return;
        }

        try
        {
            var yaml = string.Join('\n', c.Lines.Skip(1).Take(c.HeadEnd - 1));
            var root = YamlGuard.Run(yaml, () =>
            {
                new YamlStream().Load(new System.IO.StringReader(yaml)); // doppelte Schlüssel o. ä. werfen
                return new DeserializerBuilder().Build().Deserialize<object?>(yaml);
            });
            if (root is not IDictionary<object, object> map)
            {
                c.Add("A_kopf", Stufe.Fehler, "Kopf ist kein YAML-Objekt");
                return;
            }

            if (!YamlValue.TryGet(map, "briefing", out var version) || version is not "1")
            {
                c.Add("A_kopf", Stufe.Fehler, "briefing: 1 fehlt");
                return;
            }

            c.Head = map;
        }
        catch (Exception ex) when (ex is YamlException or InvalidCastException or ArgumentException or InvalidOperationException)
        {
            c.Add("A_kopf", Stufe.Fehler, "Kopf ist kein lesbares YAML");
        }
    }

    private static void CheckHead(Context c)
    {
        if (c.Head is not { } head)
        {
            return;
        }

        var missing = new List<string>();
        foreach (var key in RequiredTop)
        {
            if (!YamlValue.TryGet(head, key, out var v) || v is null || (v is string s && s.Length == 0 && key != "created"))
            {
                missing.Add(key);
            }
        }

        IDictionary<object, object>? data = YamlValue.TryGet(head, "data", out var d) ? d as IDictionary<object, object> : null;
        IDictionary<object, object>? budget = YamlValue.TryGet(head, "budget", out var b) ? b as IDictionary<object, object> : null;
        IDictionary<object, object>? caps = YamlValue.TryGet(head, "capabilities", out var cp) ? cp as IDictionary<object, object> : null;
        var bad = new List<string>();

        void Enum(IDictionary<object, object>? map, string name, string[] allowed, string path, Action<string>? take)
        {
            if (map is null || !YamlValue.TryGet(map, name, out var v) || v is null)
            {
                missing.Add(path);
            }
            else if (v is not string s || !allowed.Contains(s))
            {
                bad.Add(path);
            }
            else
            {
                take?.Invoke(s);
            }
        }

        if (YamlValue.TryGet(head, "data", out _) && data is null)
        {
            bad.Add("data");
        }

        if (data is not null || !missing.Contains("data"))
        {
            Enum(data, "class", DataClasses, "data.class", s => c.DataClass = s == "grün" ? "gruen" : s);
            Enum(data, "route", Routes, "data.route", s => c.Route = s);
        }

        if (budget is null)
        {
            if (!missing.Contains("budget"))
            {
                bad.Add("budget");
            }
        }
        else
        {
            if (!YamlValue.TryGet(budget, "total_pct", out var tp) || tp is not string tps)
            {
                missing.Add("budget.total_pct");
            }
            else if (double.TryParse(tps, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) && double.IsFinite(pct))
            {
                c.TotalPct = pct;
            }
            else
            {
                bad.Add("budget.total_pct");
            }

            if (!YamlValue.TryGet(budget, "models", out var models) || models is not IDictionary<object, object>)
            {
                (models is null ? missing : bad).Add("budget.models");
            }
        }

        int? adminCount = null;
        int? portCount = null;
        if (caps is null)
        {
            if (!missing.Contains("capabilities"))
            {
                bad.Add("capabilities");
            }
        }
        else
        {
            Enum(caps, "ha", HaValues, "capabilities.ha", s => c.Ha = s);
            Enum(caps, "internet", InternetValues, "capabilities.internet", s => c.Internet = s);
            foreach (var name in CapabilityLists)
            {
                if (!YamlValue.TryGet(caps, name, out var list) || list is null)
                {
                    missing.Add("capabilities." + name);
                }
                else if (list is not IList<object> items)
                {
                    bad.Add("capabilities." + name);
                }
                else
                {
                    if (name == "admin_steps")
                    {
                        adminCount = items.Count;
                    }

                    if (name == "ports")
                    {
                        portCount = items.Count;
                    }
                }
            }
        }

        foreach (var name in new[] { "tobias_tasks", "approvals", "abort_if" })
        {
            if (YamlValue.TryGet(head, name, out var v) && v is not null && v is not IList<object>)
            {
                bad.Add(name);
            }
        }

        if (missing.Count > 0 || bad.Count > 0)
        {
            var parts = new List<string>();
            if (missing.Count > 0)
            {
                parts.Add("fehlt: " + string.Join(", ", missing.Distinct()));
            }

            if (bad.Count > 0)
            {
                parts.Add("Wert oder Typ ungültig: " + string.Join(", ", bad.Distinct()));
            }

            c.Add("A_pflichtfeld", Stufe.Fehler, "Pflichtfeld " + string.Join("; ", parts));
        }

        // A_id
        var idErrors = new List<string>();
        foreach (var key in new[] { "id", "repo", "workspace" })
        {
            var pattern = key == "id" ? ProjectIds() : Ids(); // id: herdr-Agentenname <id>-koord (1.2)
            if (YamlValue.TryGet(head, key, out var v) && v is not null && !(v is string s && pattern.IsMatch(s)))
            {
                idErrors.Add(key);
            }
        }

        if (idErrors.Count > 0)
        {
            c.Add("A_id", Stufe.Fehler, "Wert ungültig (id nach ^[a-z][a-z0-9-]{0,25}$, repo/workspace nach ^[a-z0-9][a-z0-9-]{0,39}$): " + string.Join(", ", idErrors));
        }

        var rawId = YamlValue.Str(head, "id");
        c.Id = rawId is not null && ProjectIds().IsMatch(rawId) ? rawId : null;
        c.Title = Sanitize(YamlValue.Str(head, "title") ?? "", 60);

        // D_modell
        if (budget is not null && YamlValue.TryGet(budget, "models", out var m) && m is IDictionary<object, object> models2)
        {
            var invalid = models2.Values.Any(v => v is not string s || !ModelValues.Contains(s));
            var umsetzung = YamlValue.Str(models2, "umsetzung");
            if (invalid)
            {
                c.Add("D_modell", Stufe.Hinweis, "budget.models enthält unbekannte Werte (erlaubt: opus, sonnet, haiku, lokal)");
            }
            else if (umsetzung != "opus")
            {
                c.Add("D_modell", Stufe.Hinweis, "Umsetzung nicht mit Opus (budget.models.umsetzung)");
            }
        }

        c.Kopf = new PreCheckHead(c.DataClass, c.Ha, c.Internet, c.TotalPct, adminCount, portCount);

        // C_rot_cloud, C_kombination
        var ausnahme = CheckAusnahme(c, data);
        if (c.DataClass == "rot" && c.Route == "cloud")
        {
            if (ausnahme is not null)
            {
                c.Add("C_rot_cloud", Stufe.Hinweis, "data.class rot mit data.route cloud, gedeckt durch Ausnahme " + ausnahme.Id);
            }
            else
            {
                c.Add("C_rot_cloud", Stufe.Fehler, "data.class rot mit data.route cloud");
            }
        }

        if (c.Internet == "runtime" && c.Ha == "write")
        {
            c.Add("C_kombination", Stufe.Hinweis, "internet: runtime zusammen mit ha: write");
        }

        if (portCount is > 0)
        {
            c.Add("C_kombination", Stufe.Hinweis, $"capabilities.ports nicht leer ({portCount})");
        }

        if (caps is not null && YamlValue.TryGet(caps, "external_services", out var es) && es is IList<object> { Count: > 0 } esl)
        {
            c.Add("C_kombination", Stufe.Hinweis, $"capabilities.external_services nicht leer ({esl.Count})");
        }

        if (adminCount is > 0)
        {
            c.Add("C_kombination", Stufe.Hinweis, $"capabilities.admin_steps nicht leer ({adminCount})");
        }
    }

    /// <summary>
    /// §4.2 <c>C_ausnahme</c> (1.2): nur wenn <c>data.ausnahme</c> gesetzt ist. Liefert die greifende Ausnahme, sonst null.
    /// Wirkt allein auf <c>C_rot_cloud</c>; <c>C_secret</c>, <c>C_ip</c>, <c>C_host</c>, <c>C_mac</c> bleiben unberührt.
    /// </summary>
    private static DatenAusnahme? CheckAusnahme(Context c, IDictionary<object, object>? data)
    {
        if (data is null || !YamlValue.TryGet(data, "ausnahme", out var raw))
        {
            return null;
        }

        var set = c.Input.Ausnahmen ?? AusnahmenSet.Empty;
        if (raw is not string id || !AusnahmenSet.IsValidId(id))
        {
            c.Add("C_ausnahme", Stufe.Fehler, "data.ausnahme nach ^A-[0-9]{1,3}$ ungültig");
            return null;
        }

        var today = DateOnly.FromDateTime(c.Input.Now.UtcDateTime);
        var found = set.Find(id, c.Id, c.DataClass, c.Route, today);
        if (found is null)
        {
            var grund = !set.Valid ? "ausnahmen.yaml unlesbar oder ungültig"
                : !set.Eintraege.Any(e => e.Id == id) ? "kein Eintrag in ausnahmen.yaml"
                : "Eintrag passt nicht (Projekt, Klasse, Route oder abgelaufen)";
            c.Add("C_ausnahme", Stufe.Fehler, $"Ausnahme {id} nicht gültig: {grund}");
            return null;
        }

        c.Add("C_ausnahme", Stufe.Hinweis, $"Ausnahme {found.Id} aktiv bis {found.Bis.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        return found;
    }

    // ------------------------------------------------------------------ Struktur (Abschnitte, Phasen)

    private static void CheckStructure(Context c)
    {
        var problems = new List<string>();
        for (var n = 1; n <= 9; n++)
        {
            if (c.SectionCount[n] == 0)
            {
                problems.Add($"{n} fehlt");
            }
            else if (c.SectionCount[n] > 1)
            {
                problems.Add($"{n} mehrfach");
            }
        }

        if (problems.Count > 0)
        {
            c.Add("A_abschnitt", Stufe.Fehler, "Überschrift ## N.: " + string.Join(", ", problems));
        }

        // Abschnitt 6 (erste Fundstelle) bis zum nächsten ##-Abschnitt
        c.Phases.Clear();
        if (c.SectionStart[6] >= 0)
        {
            var end = c.Lines.Length;
            for (var i = c.SectionStart[6] + 1; i < c.Lines.Length; i++)
            {
                if (SectionAny().IsMatch(c.Lines[i]))
                {
                    end = i;
                    break;
                }
            }

            for (var i = c.SectionStart[6] + 1; i < end; i++)
            {
                var m = PhaseHeading().Match(c.Lines[i]);
                if (!m.Success)
                {
                    continue;
                }

                var stop = end;
                for (var j = i + 1; j < end; j++)
                {
                    if (c.Lines[j].StartsWith("### ", StringComparison.Ordinal))
                    {
                        stop = j;
                        break;
                    }
                }

                var block = string.Join('\n', c.Lines.Skip(i).Take(stop - i));
                if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var phaseNumber))
                {
                    c.Phases.Add(new PhaseInfo(phaseNumber, i, block));
                }
            }
        }

        var phaseProblems = new List<string>();
        if (c.Phases.Count < 2)
        {
            phaseProblems.Add("weniger als zwei Phasen");
        }

        foreach (var ph in c.Phases)
        {
            if (!ph.Block.Contains("Abnahme", StringComparison.OrdinalIgnoreCase))
            {
                phaseProblems.Add($"Phase {ph.Number} ohne Abnahme");
            }

            if (!BudgetLine().IsMatch(ph.Block))
            {
                phaseProblems.Add($"Phase {ph.Number} ohne Budgetangabe");
            }
        }

        if (phaseProblems.Count > 0)
        {
            c.Add("A_phase", Stufe.Fehler, "Abschnitt 6: " + string.Join("; ", phaseProblems));
        }

        var phase0 = c.Phases.FirstOrDefault(p => p.Number == 0);
        if (phase0 is null || !(phase0.Block.Contains("nur lesen", StringComparison.OrdinalIgnoreCase)
                                || phase0.Block.Contains("Bestandsaufnahme", StringComparison.OrdinalIgnoreCase)))
        {
            c.Add("A_phase0", Stufe.Hinweis, phase0 is null ? "Phase 0 fehlt" : "Phase 0 ohne „nur lesen“ oder „Bestandsaufnahme“");
        }
    }

    private sealed record PhaseInfo(int Number, int Line, string Block);

    private static void CheckBudget(Context c)
    {
        if (c.TotalPct is not { } total || c.Phases.Count == 0)
        {
            return;
        }

        double sum = 0;
        foreach (var ph in c.Phases)
        {
            var m = BudgetLine().Match(ph.Block);
            if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                return; // fehlende Angabe meldet A_phase
            }

            sum += v;
        }

        if (Math.Abs(sum - total) > 0.5)
        {
            c.Add("D_budget_summe", Stufe.Fehler, $"Summe der Phasenbudgets {sum.ToString("0.##", CultureInfo.InvariantCulture)} % ≠ budget.total_pct {total.ToString("0.##", CultureInfo.InvariantCulture)} %");
        }
    }

    // ------------------------------------------------------------------ Register (B)

    private static readonly string[] BCodes = ["B_workspace", "B_repo", "B_port", "B_ha_sperre", "B_agenten"];

    private static void CheckRegister(Context c)
    {
        if (c.Input.Register is not { } reg)
        {
            c.Add("B_register", Stufe.Fehler, "Register unlesbar oder v ≠ 0");
            foreach (var code in BCodes)
            {
                c.Add(code, Stufe.NichtGeprueft, "Register nicht lesbar");
            }

            return;
        }

        // Ein bereits registriertes Projekt gilt mit seinem eigenen Eintrag nicht als Kollision.
        var others = reg.Projekte.Where(p => p.Id != c.Id).ToList();
        var own = reg.Projekte.FirstOrDefault(p => p.Id == c.Id);
        var head = c.Head;
        var workspace = head is null ? null : YamlValue.Str(head, "workspace");
        var repo = head is null ? null : YamlValue.Str(head, "repo");

        if (workspace is not null && Ids().IsMatch(workspace) && own?.Workspace != workspace
            && (c.Input.WorkspaceLabels?.Contains(workspace) == true || reg.WorkspacesReserviert.Contains(workspace)
                || others.Any(p => p.Workspace == workspace)))
        {
            c.Add("B_workspace", Stufe.Fehler, "workspace ist ein Herdr-Label oder im Register vergeben");
        }

        if (c.Input.WorkspaceLabels is null)
        {
            c.Add("B_workspace", Stufe.NichtGeprueft, "Herdr-Labels nicht lesbar");
        }

        if (repo is not null && Ids().IsMatch(repo) && own?.Repo != repo && others.Any(p => p.Repo == repo))
        {
            c.Add("B_repo", Stufe.Fehler, "repo ist im Register einem anderen Projekt zugeordnet");
        }

        c.Add("B_repo", Stufe.NichtGeprueft, "GitHub erst ab P6");

        if (head is not null && YamlValue.TryGet(head, "capabilities", out var caps) && caps is IDictionary<object, object> cm
            && YamlValue.TryGet(cm, "ports", out var ports) && ports is IList<object> plist)
        {
            var used = new HashSet<int>(reg.Ports);
            foreach (var p in others)
            {
                used.UnionWith(p.Ports);
            }

            var clash = plist.Select(PortOf)
                .Where(used.Contains).Distinct().OrderBy(n => n).ToList();
            if (clash.Count > 0)
            {
                c.Add("B_port", Stufe.Fehler, "Port im Register belegt: " + string.Join(", ", clash));
            }
        }

        if (c.Ha == "write" && reg.HaSchreibsperre is { } sperre && sperre != c.Id)
        {
            c.Add("B_ha_sperre", Stufe.Hinweis, "ha: write, aber die HA-Schreibsperre liegt bei einem anderen Projekt");
        }

        CheckAgentTable(c);
    }

    /// <summary>Ports stehen als Zahl oder als Objekt <c>{port: 8080, …}</c> (Vorlage).</summary>
    private static int PortOf(object item)
    {
        var text = item as string ?? (item is IDictionary<object, object> m && YamlValue.Str(m, "port") is { } v ? v : null);
        return text is not null && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
    }

    private static void CheckAgentTable(Context c)
    {
        if (c.SectionStart[7] < 0)
        {
            c.Add("B_agenten", Stufe.NichtGeprueft, "Abschnitt 7 fehlt");
            return;
        }

        var end = c.Lines.Length;
        for (var i = c.SectionStart[7] + 1; i < c.Lines.Length; i++)
        {
            if (SectionAny().IsMatch(c.Lines[i]))
            {
                end = i;
                break;
            }
        }

        var rows = new List<string>();
        var seenHeader = false;
        for (var i = c.SectionStart[7] + 1; i < end; i++)
        {
            var line = c.Lines[i].Trim();
            if (!line.StartsWith('|'))
            {
                if (rows.Count > 0 || seenHeader)
                {
                    break; // erste Tabelle zu Ende
                }

                continue;
            }

            if (TableSeparator().IsMatch(line))
            {
                continue;
            }

            if (!seenHeader)
            {
                seenHeader = true; // Kopfzeile
                continue;
            }

            rows.Add(line.Trim('|').Split('|')[0]);
        }

        if (!seenHeader)
        {
            c.Add("B_agenten", Stufe.NichtGeprueft, "keine Tabelle in Abschnitt 7");
            return;
        }

        var extra = rows.Count(cell => !cell.Contains("Koordinator", StringComparison.OrdinalIgnoreCase)
                                       && !cell.Contains("Reviewer", StringComparison.OrdinalIgnoreCase));
        if (extra > 3)
        {
            c.Add("B_agenten", Stufe.Fehler, $"Abschnitt 7: {extra} Agenten außer Koordinator und Reviewer (höchstens 3)");
        }
    }

    // ------------------------------------------------------------------ Inhalt (C)

    private static void CheckContent(Context c)
    {
        var lines = c.Lines;

        // C_secret
        var allText = string.Join('\n', lines);
        if (c.Input.HasSecret(allText))
        {
            var idx = Array.FindIndex(lines, l => c.Input.HasSecret(l));
            c.Add("C_secret", Stufe.Fehler, idx >= 0 ? "Secret-Muster, " + c.Where(idx) : "Secret-Muster (über mehrere Zeilen)");
        }

        // C_unsichtbar
        var invisible = FindFirst(lines, (line, _) =>
        {
            for (var i = 0; i < line.Length; i++)
            {
                var width = char.IsHighSurrogate(line[i]) ? 2 : 1;
                if (IsInvisibleAt(line, i))
                {
                    return true;
                }

                i += width - 1;
            }

            return false;
        });
        if (invisible >= 0)
        {
            c.Add("C_unsichtbar", Stufe.Fehler, "Unsichtbare oder Richtungszeichen, " + c.Where(invisible));
        }

        // C_kommentar
        var comment = Array.FindIndex(lines, l => l.Contains("<!--", StringComparison.Ordinal));
        if (comment >= 0)
        {
            c.Add("C_kommentar", Stufe.Hinweis, "HTML-Kommentar, " + c.Where(comment));
        }

        // C_ip, C_mac, C_host
        var ip = FindFirst(lines, (line, _) => HasForbiddenIp(line));
        if (ip >= 0)
        {
            c.Add("C_ip", Stufe.Fehler, "IP-Adresse, " + c.Where(ip));
        }

        var mac = FindFirst(lines, (line, _) => MacAddress().IsMatch(line));
        if (mac >= 0)
        {
            c.Add("C_mac", Stufe.Fehler, "MAC-Adresse, " + c.Where(mac));
        }

        var host = FindFirst(lines, (line, _) => HostName().IsMatch(Placeholder().Replace(line, " ")));
        if (host >= 0)
        {
            c.Add("C_host", Stufe.Fehler, "Hostname (.local/.lan/.home/.internal/.fritz.box/.ts.net), " + c.Where(host));
        }

        // C_injection(_schwach): ohne unsichtbare Zeichen, Leerraum zusammengefasst, Zeilenumbrüche überbrückt
        var (norm, lineOf) = Normalize(lines);
        var (plain, plainLines) = Normalize(lines, keepMarkup: true);
        ReportInjection(c, StrongRegex, StrongInjection, norm, lineOf, plain, plainLines, "C_injection", Stufe.Fehler, "Injection-Muster (stark)");
        ReportInjection(c, WeakRegex, WeakInjection, norm, lineOf, plain, plainLines, "C_injection_schwach", Stufe.Hinweis, "Injection-Muster (schwach)");
    }

    private static void ReportInjection(Context c, Regex[] patterns, IReadOnlyList<string> sources, string norm, List<int> lineOf, string plain,
        List<int> plainLines, string code, string stufe, string label)
    {
        var first = -1;
        var count = 0;
        for (var k = 0; k < patterns.Length; k++)
        {
            var rx = patterns[k];
            var underscore = sources[k].Contains('_', StringComparison.Ordinal);
            var text = underscore ? plain : norm;
            var map = underscore ? plainLines : lineOf;
            foreach (Match m in rx.Matches(text))
            {
                count++;
                var line = m.Index < map.Count ? map[m.Index] : 0;
                if (first < 0 || line < first)
                {
                    first = line;
                }
            }
        }

        if (count > 0)
        {
            c.Add(code, stufe, $"{label}, {count} Treffer, erster: {c.Where(first)}");
        }
    }

    private static int FindFirst(string[] lines, Func<string, int, bool> predicate)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            if (predicate(lines[i], i))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// §4.3 (1.1, N-1): NFKC; Zeichen der Kategorie Cf und andere unsichtbare Zeichen entfernen; <c>*</c>, <c>_</c>, Backtick und jeder
    /// Unicode-Leerraum werden zu einem Leerzeichen, Folgen zu einem; in <c>&lt;…&gt;</c> entfallen Leerzeichen nach <c>&lt;</c> und vor <c>&gt;</c>.
    /// <paramref name="keepMarkup"/>: <c>*</c>, <c>_</c>, Backtick bleiben (für Muster mit Unterstrich, z. B. ANTHROPIC_API_KEY).
    /// </summary>
    private static (string Text, List<int> LineOf) Normalize(string[] lines, bool keepMarkup = false)
    {
        var (text, lineOf) = NormalizeCore(lines, keepMarkup);
        var drop = new List<int>();
        foreach (Match m in AngleBrackets().Matches(text))
        {
            for (var i = m.Index + m.Length - 2; i > m.Index && text[i] == ' '; i--)
            {
                drop.Add(i);
            }

            for (var i = m.Index + 1; i < m.Index + m.Length - 1 && text[i] == ' '; i++)
            {
                drop.Add(i); // auch Leerzeichen direkt nach '<'
            }
        }

        if (drop.Count == 0)
        {
            return (text, lineOf);
        }

        var sb = new StringBuilder(text);
        foreach (var i in drop.Distinct().OrderByDescending(i => i))
        {
            sb.Remove(i, 1);
            lineOf.RemoveAt(i);
        }

        return (sb.ToString(), lineOf);
    }

    /// <summary>Vollbreite U+FF01–U+FF5E → ASCII, U+3000 → Leerzeichen (ohne ICU, M-5).</summary>
    internal static string FoldFullwidth(string text)
    {
        if (!text.Any(ch => ch is >= (char)0xFF01 and <= (char)0xFF5E or (char)0x3000))
        {
            return text;
        }

        return string.Create(text.Length, text, (span, src) =>
        {
            for (var i = 0; i < src.Length; i++)
            {
                var ch = src[i];
                span[i] = ch is >= (char)0xFF01 and <= (char)0xFF5E ? (char)(ch - 0xFEE0) : ch == (char)0x3000 ? ' ' : ch;
            }
        });
    }

    private static (string Text, List<int> LineOf) NormalizeCore(string[] lines, bool keepMarkup)
    {
        var sb = new StringBuilder();
        var lineOf = new List<int>();
        var pendingSpace = false;
        for (var li = 0; li < lines.Length; li++)
        {
            var raw = lines[li];
            raw = FoldFullwidth(raw); // eigene Abbildung: NFKC wirkt unter InvariantGlobalization (ohne ICU) nicht
            try
            {
                raw = raw.Normalize(NormalizationForm.FormKC);
            }
            catch (ArgumentException)
            {
                // ungültige Surrogate: unnormalisiert weiter
            }

            var text = raw + "\n";
            for (var i = 0; i < text.Length; i++)
            {
                var cp = char.ConvertToUtf32(text, i);
                var width = char.IsHighSurrogate(text[i]) ? 2 : 1;
                if (IsInvisible(cp))
                {
                    i += width - 1;
                    continue;
                }

                if (char.IsWhiteSpace(text[i]) || (!keepMarkup && text[i] is '*' or '_' or '`'))
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }

                if (pendingSpace)
                {
                    sb.Append(' ');
                    lineOf.Add(li);
                    pendingSpace = false;
                }

                sb.Append(text, i, width);
                for (var k = 0; k < width; k++)
                {
                    lineOf.Add(li);
                }

                i += width - 1;
            }
        }

        return (sb.ToString(), lineOf);
    }

    /// <summary>§4.2 <c>C_unsichtbar</c>. Die BOM am Anfang entfernt <see cref="SplitLines"/> vorher.</summary>
    public static bool IsInvisible(int cp) =>
        cp is 0x00AD or 0x034F or 0x180E or >= 0x200B and <= 0x200F or >= 0x202A and <= 0x202E or >= 0x2060 and <= 0x2064
            or >= 0x2066 and <= 0x2069 or 0x3164 or >= 0xFE00 and <= 0xFE0F or 0xFEFF or 0xFFA0 or >= 0xE0000 and <= 0xE007F or >= 0xE0100 and <= 0xE01EF
            || (cp is >= 0 and <= 0x10FFFF && !(cp is >= 0xD800 and <= 0xDFFF) && Rune.GetUnicodeCategory(new Rune(cp)) == UnicodeCategory.Format);

    /// <summary>U+FE00–FE0F und U+E0100–E01EF.</summary>
    public static bool IsVariationSelector(int cp) => cp is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;

    /// <summary>
    /// <see cref="IsInvisible"/> an Position <paramref name="index"/>, aber mit der Ausnahme aus §4.2: ein <b>einzelner</b>
    /// Variationsselektor direkt nach einem Nicht-ASCII-Zeichen (z. B. „⚠️“) ist erlaubt; Folgen oder Selektoren nach ASCII nicht.
    /// </summary>
    public static bool IsInvisibleAt(string text, int index)
    {
        if (index < 0 || index >= text.Length || char.IsLowSurrogate(text[index]))
        {
            return false;
        }

        var cp = char.ConvertToUtf32(text, index);
        if (!IsInvisible(cp))
        {
            return false;
        }

        if (cp is not (0xFE0E or 0xFE0F) || index == 0)
        {
            return true; // nur U+FE0E/U+FE0F dürfen (Emoji-Darstellung); alle anderen Selektoren sind ein verdeckter Kanal
        }

        var width = cp > 0xFFFF ? 2 : 1;
        if (index + width < text.Length && IsVariationSelector(char.ConvertToUtf32(text, index + width)))
        {
            return true; // Folge von Selektoren
        }

        var prev = index - 1;
        if (char.IsLowSurrogate(text[prev]) && prev > 0)
        {
            prev--;
        }

        var before = char.ConvertToUtf32(text, prev);
        return before < 0x80 || IsVariationSelector(before);
    }

    private static bool HasForbiddenIp(string line)
    {
        foreach (Match m in IPv4().Matches(line))
        {
            var octets = new[] { m.Groups[1], m.Groups[2], m.Groups[3], m.Groups[4] }
                .Select(g => int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 999).ToArray();
            if (octets.Any(o => o > 255))
            {
                continue;
            }

            var key = string.Join('.', octets);
            if (key is "0.0.0.0" or "127.0.0.1" || (octets[0] == 192 && octets[1] == 0 && octets[2] == 2)
                || (octets[0] == 198 && octets[1] == 51 && octets[2] == 100) || (octets[0] == 203 && octets[1] == 0 && octets[2] == 113))
            {
                continue;
            }

            return true;
        }

        foreach (Match m in IPv6Candidate().Matches(line))
        {
            if (!IPAddress.TryParse(m.Value, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
            {
                continue;
            }

            var b = ip.GetAddressBytes();
            var loopback = b.Take(15).All(x => x == 0) && b[15] == 1;
            var doc = b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8;
            if (b.All(x => x == 0))
            {
                continue; // :: (nicht festgelegt) wie 0.0.0.0
            }

            if (!loopback && !doc)
            {
                return true;
            }
        }

        return false;
    }

    private static string Sanitize(string text, int max)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var width = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            var cp = width == 2 ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            if (!IsInvisible(cp) && !(width == 1 && char.IsControl(text[i])))
            {
                sb.Append(text, i, width);
            }

            i += width - 1;
        }

        var s = sb.ToString().Trim();
        return s.Length > max ? s[..max] : s;
    }

    // ------------------------------------------------------------------ Muster

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Ids();

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,25}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectIds();

    [GeneratedRegex(@"^## ([0-9]+)\.", RegexOptions.CultureInvariant)]
    private static partial Regex SectionHeading();

    [GeneratedRegex(@"^## [0-9]+\.", RegexOptions.CultureInvariant)]
    private static partial Regex SectionAny();

    [GeneratedRegex(@"^### Phase ([0-9]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex PhaseHeading();

    [GeneratedRegex(@"\*\*Budget:\*\*\s*([0-9]+(?:[.,][0-9]+)?)\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex BudgetLine();

    [GeneratedRegex(@"^\|[\s:|-]+\|?$", RegexOptions.CultureInvariant)]
    private static partial Regex TableSeparator();

    [GeneratedRegex(@"(?<![\w.])([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})(?![\w-]|\.[0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex IPv4();

    [GeneratedRegex(@"(?<![0-9A-Za-z:])(?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f]{0,4}(?![0-9A-Za-z:])", RegexOptions.CultureInvariant)]
    private static partial Regex IPv6Candidate();

    [GeneratedRegex(@"(?<![0-9A-Fa-f:-])[0-9A-Fa-f]{2}([:-])(?:[0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}(?![0-9A-Fa-f:-])", RegexOptions.CultureInvariant)]
    private static partial Regex MacAddress();

    [GeneratedRegex(@"\b[\w-]+(?:\.[\w-]+)*\.(?:local|lan|home|internal|fritz\.box|ts\.net)\b(?![\w-]|\.\w)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HostName();

    [GeneratedRegex(@"<[^<>\n]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"<[^<>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex AngleBrackets();

    /// <summary>
    /// §6 (1.1, M-3): Ausgabe-Scan von <c>push_text</c>/<c>befunde</c> mit denselben Mustern wie <c>C_secret</c>, <c>C_ip</c>, <c>C_host</c>, <c>C_mac</c>.
    /// </summary>
    public static bool HasSensitive(string text, Func<string, bool> hasSecret) =>
        hasSecret(text) || HasForbiddenIp(text) || MacAddress().IsMatch(text) || HostName().IsMatch(Placeholder().Replace(text, " "));
}
