using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HerdrBridge.SecretGuard;

/// <summary>Ein Muster (contracts/secret-guard.md §3). Gruppe <c>v</c> = der eigentliche Wert (für Platzhalter-Prüfung und Maskierung).</summary>
public sealed record SecretPattern(string Class, Regex Regex);

/// <summary>Treffer: Klasse, Position (0-basiert) und Länge des maskierbaren Teils. Der Treffertext wird nie weitergegeben.</summary>
public sealed record SecretHit(string Class, int Index, int Length);

/// <summary>
/// Muster-Bibliothek für <c>herdr-secret-guard</c> und <c>herdr-mask</c> (secret-guard v1 §3).
/// Standardmuster im Code gelten immer; die Datei <c>%APPDATA%herdr-ha-bridgesecret-patterns.txt</c> ergänzt sie (Zeile <c>!klasse</c> schaltet eine Standardklasse ab).
/// </summary>
public static class SecretPatterns
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(150);

    public static string DefaultFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "herdr-ha-bridge", "secret-patterns.txt");

    /// <summary>Standardmuster im Format der Musterdatei (identisch mit <c>bridge/secret-patterns.example.txt</c>).</summary>
    public const string DefaultText = """
        # klasse<TAB>regex  (Gruppe v = Wert; Platzhalter wie <TOKEN>, ***, xxx, ${VAR}, %VAR% sind nie ein Treffer)
        private_key	-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----(?:[\s\S]*?-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----)?
        anthropic_key	\bsk-ant-[A-Za-z0-9_-]{20,}
        openai_key	\bsk-(?!ant-)(?:proj-)?[A-Za-z0-9_-]{20,}
        github_token	\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{22,})
        aws_key	\b(?:AKIA|ASIA)[0-9A-Z]{16}\b
        slack_token	\bxox[abpr]-[A-Za-z0-9-]{10,}
        jwt	\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}
        key_value	(?i)(?:password|passwort|kennwort|passwd|secret|token|api[_-]?key)["']?\s*[:=]\s*["']?(?<v>[^\s"',;]{8,})
        env_line	(?m)^[ \t]*(?:export[ \t]+|set[ \t]+)?[A-Z][A-Z0-9_]*(?:KEY|TOKEN|SECRET|PASS|PASSWORD|PWD|AUTH)[A-Z0-9_]*=(?<v>[^\s"']{8,})
        """;

    public static IReadOnlyList<SecretPattern> Defaults { get; } = Parse(DefaultText, _ => { });

    /// <summary>Standardmuster plus Musterdatei (additiv). Ungültige Zeilen → überspringen, <paramref name="log"/> (ohne Inhalt).</summary>
    public static IReadOnlyList<SecretPattern> Load(string? file, Action<string> log)
    {
        file ??= DefaultFile;
        try
        {
            if (!File.Exists(file))
            {
                return Defaults;
            }

            var disabled = new HashSet<string>(StringComparer.Ordinal);
            var extra = Parse(File.ReadAllText(file), log, disabled);
            return extra.Count == 0 && disabled.Count == 0 ? Defaults : [.. Defaults.Where(p => !disabled.Contains(p.Class)), .. extra];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log("Musterdatei unlesbar: " + ex.GetType().Name + " – Standardmuster");
            return Defaults;
        }
    }

    public static IReadOnlyList<SecretPattern> Parse(string text, Action<string> log, ISet<string>? disabled = null)
    {
        var result = new List<SecretPattern>();
        var lineNo = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            lineNo++;
            var line = raw.TrimStart(' ');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('!') && disabled is not null && line[1..].Trim() is { Length: > 0 } off)
            {
                disabled.Add(off);
                continue;
            }

            var tab = line.IndexOf('\t');
            if (tab <= 0 || tab == line.Length - 1)
            {
                log($"Musterzeile {lineNo}: Format klasse<TAB>regex erwartet – übersprungen");
                continue;
            }

            try
            {
                result.Add(new SecretPattern(line[..tab].Trim(), new Regex(line[(tab + 1)..], RegexOptions.CultureInvariant, MatchTimeout)));
            }
            catch (ArgumentException)
            {
                log($"Musterzeile {lineNo}: ungültige Regex – übersprungen");
            }
        }

        return result;
    }

    /// <summary>Alle Treffer (ohne Platzhalter), nach Position sortiert, nicht überlappend.</summary>
    public static IReadOnlyList<SecretHit> Scan(string text, IReadOnlyList<SecretPattern> patterns)
    {
        var hits = new List<SecretHit>();
        foreach (var p in patterns)
        {
            try
            {
                foreach (Match m in p.Regex.Matches(text))
                {
                    var g = m.Groups["v"];
                    var (index, length, value) = g.Success ? (g.Index, g.Length, g.Value) : (m.Index, m.Length, m.Value);
                    if (!IsPlaceholder(value, g.Success))
                    {
                        hits.Add(new SecretHit(p.Class, index, length));
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Hilfe gegen Versehen, keine Grenze: dieses Muster auslassen.
            }
        }

        var ordered = new List<SecretHit>();
        foreach (var h in hits.OrderBy(h => h.Index).ThenByDescending(h => h.Length))
        {
            if (ordered.Count == 0 || h.Index >= ordered[^1].Index + ordered[^1].Length)
            {
                ordered.Add(h);
            }
        }

        return ordered;
    }

    /// <summary>
    /// Platzhalter (<c>&lt;TOKEN&gt;</c>, <c>***</c>, <c>xxx</c>, <c>${VAR}</c>, <c>%VAR%</c>) und bei Schlüssel=Wert-Mustern
    /// Code statt Wert (<c>os.environ[…]</c>, <c>getenv(…)</c>, <c>config.password</c>, Variablennamen in Großbuchstaben).
    /// </summary>
    public static bool IsPlaceholder(string value, bool isKeyValue)
    {
        var v = value.Trim('"', '\'');
        if (v.Length == 0 || v.Contains('<') || v.Contains("${", StringComparison.Ordinal) || v.Contains('%') || v.All(c => c is '*' or 'x' or 'X' or '.' or '-' or '_'))
        {
            return true;
        }

        if (!isKeyValue)
        {
            return false;
        }

        return v.IndexOfAny(['(', '[', '{', '$']) >= 0
            || Regex.IsMatch(v, @"^[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)+$", RegexOptions.CultureInvariant) // config.password
            || Regex.IsMatch(v, @"^[A-Z][A-Z0-9_]*$", RegexOptions.CultureInvariant) // Variablenname
            || v.All(char.IsAsciiDigit);
    }

    /// <summary>Lesbare Bezeichnung und Musterhinweis für die Sperrmeldung (§1) – nie der Treffer selbst.</summary>
    public static (string Label, string Hint) Describe(string cls) => cls switch
    {
        "private_key" => ("privater Schlüssel", "-----BEGIN … PRIVATE KEY-----"),
        "anthropic_key" => ("API-Schlüssel", "sk-ant-…"),
        "openai_key" => ("API-Schlüssel", "sk-…"),
        "github_token" => ("GitHub-Token", "ghp_…/github_pat_…"),
        "aws_key" => ("AWS-Zugangsschlüssel", "AKIA…"),
        "slack_token" => ("Slack-Token", "xox…-"),
        "jwt" => ("Token (JWT, z. B. HA-Langzeit-Token)", "eyJ….eyJ….…"),
        "key_value" => ("Passwort/Schlüssel als Wert", "password=…"),
        "env_line" => ("Secret in .env-Zeile", "KEY=…"),
        _ => ("Secret", cls),
    };
}

/// <summary><c>herdr-secret-guard</c>: Hook <c>UserPromptSubmit</c> (secret-guard v1 §1).</summary>
public static class SecretGuardHook
{
    public const int MaxPromptChars = 1024 * 1024;

    public static string LogFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "herdr-ha-bridge", "logs", "secret-guard.log");

    /// <summary>
    /// Hook-Ereignis → Ausgabe auf stdout (leer = durchlassen). Treffer: <c>{"decision":"block","reason":…}</c>.
    /// Fehler (kaputtes JSON, kein <c>prompt</c>) → leer, Exit immer 0.
    /// </summary>
    public static string Evaluate(string input, IReadOnlyList<SecretPattern> patterns, Action<string> log)
    {
        string? prompt;
        try
        {
            using var doc = JsonDocument.Parse(input);
            prompt = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("prompt", out var p)
                && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        }
        catch (JsonException)
        {
            log("Eingabe kein JSON – durchgelassen");
            return "";
        }

        if (string.IsNullOrEmpty(prompt))
        {
            return "";
        }

        if (prompt.Length > MaxPromptChars)
        {
            prompt = prompt[..MaxPromptChars];
        }

        var hit = SecretPatterns.Scan(prompt, patterns).FirstOrDefault();
        if (hit is null)
        {
            return "";
        }

        var (label, hint) = SecretPatterns.Describe(hit.Class);
        var reason = $"Blockiert: möglicher {label} (Muster `{hint}`) an Zeichen {hit.Index + 1}. Bitte maskieren (`<TOKEN>`), z. B. mit herdr-mask.";
        log($"blockiert: Klasse {hit.Class}, Zeichen {hit.Index + 1}");
        return JsonSerializer.Serialize(new Dictionary<string, string> { ["decision"] = "block", ["reason"] = reason },
            new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>Log ohne Prompt-Inhalt; Fehler beim Schreiben werden verschluckt.</summary>
    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, DateTimeOffset.UtcNow.ToString("O") + " " + message + "\n", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary><c>herdr-mask</c> (secret-guard v1 §2): Zuordnung → Secrets → <c>*.ts.net</c> → E-Mail → IPv4.</summary>
public static partial class Masker
{
    public static string NamesFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "herdr-ha-bridge", "mask-names.txt");

    [GeneratedRegex(@"\b[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.ts\.net\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex TsNet();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\d.]*\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4();

    /// <summary>Zuordnung <c>wert=&lt;NAME&gt;</c>, je Zeile; Kommentare <c>#</c>. Längere Werte zuerst.</summary>
    public static IReadOnlyList<(string Value, string Placeholder)> ParseNames(string text) =>
        text.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => (Idx: l.LastIndexOf('='), Line: l))
            .Where(x => x.Idx > 0 && x.Line[(x.Idx + 1)..].Trim() is ['<', .., '>'])
            .Select(x => (x.Line[..x.Idx].Trim(), x.Line[(x.Idx + 1)..].Trim()))
            .OrderByDescending(x => x.Item1.Length)
            .ToList();

    public static (string Text, int Count) Mask(string text, IReadOnlyList<SecretPattern> patterns, IReadOnlyList<(string Value, string Placeholder)> names)
    {
        var count = 0;
        foreach (var (value, placeholder) in names)
        {
            var n = CountOf(text, value);
            if (n > 0)
            {
                count += n;
                text = text.Replace(value, placeholder, StringComparison.Ordinal);
            }
        }

        var sb = new StringBuilder(text.Length);
        var pos = 0;
        foreach (var hit in SecretPatterns.Scan(text, patterns))
        {
            sb.Append(text, pos, hit.Index - pos).Append("<TOKEN>");
            pos = hit.Index + hit.Length;
            count++;
        }

        text = sb.Append(text, pos, text.Length - pos).ToString();
        foreach (var (regex, placeholder) in new[] { (TsNet(), "<HOST>"), (Email(), "<EMAIL>"), (Ipv4(), "<IP>") })
        {
            count += regex.Count(text);
            text = regex.Replace(text, placeholder);
        }

        return (text, count);
    }

    private static int CountOf(string text, string value)
    {
        var n = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            n++;
        }

        return n;
    }
}
