using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HerdrBridge.Core;

namespace HerdrBridge.Approval;

/// <summary>Gruppen der Hochrisiko-Liste (approval-v1 §5, §11.2).</summary>
public static class RiskGroups
{
    public const string DeleteOutsideRepo = "delete_outside_repo";
    public const string HistoryRewrite = "history_rewrite";
    public const string RemoteScript = "remote_script";
    public const string SecretFile = "secret_file";
    public const string SystemNetwork = "system_network";
    public const string Unclear = "unclear";
    public const string HaWrite = "ha_write";
}

/// <summary>Ergebnis der Einstufung. <see cref="Rule"/> ist ein kurzer, fester Text (kein Fremdtext).</summary>
public sealed record RiskResult(bool High, string? Group, string? Rule)
{
    public static readonly RiskResult Normal = new(false, null, null);

    public static RiskResult Hit(string group, string rule) => new(true, group, rule);
}

/// <summary>Umgebung für die Pfadauflösung (in Tests ersetzbar).</summary>
public interface IRiskEnvironment
{
    string? GetEnvironmentVariable(string name);

    /// <summary>Git-Wurzel von <paramref name="directory"/> (Ordner mit <c>.git</c>) oder null.</summary>
    string? FindGitRoot(string directory);
}

public sealed class SystemRiskEnvironment : IRiskEnvironment
{
    public static readonly SystemRiskEnvironment Instance = new();

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string? FindGitRoot(string directory)
    {
        try
        {
            var dir = new DirectoryInfo(directory);
            while (dir is not null)
            {
                var git = Path.Combine(dir.FullName, ".git");
                if (Directory.Exists(git) || File.Exists(git))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }

        return null;
    }
}

/// <summary>
/// Deterministische Hochrisiko-Liste nach contracts/approval-v1.md §5 und §11.2 (v1.1). Hook und Bridge benutzen
/// denselben Code und prüfen unabhängig voneinander. Im Zweifel „hoch“. Groß-/Kleinschreibung egal.
/// Grundsatz §11.2: Was das Handy nicht vollständig zeigt, ist nicht vom Handy freigebbar.
/// </summary>
public static partial class RiskClassifier
{
    private const int MaxDepth = 4;

    /// <summary>Shell-Befehle (bereinigt) über dieser Länge sind im Push nicht vollständig sichtbar → hoch (§11.2).</summary>
    public const int MaxShellLength = 150;

    public static readonly IReadOnlySet<string> KnownTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "Bash", "PowerShell", "Read", "Edit", "Write", "NotebookEdit", "Glob", "Grep", "WebFetch", "WebSearch",
    };

    private static readonly HashSet<string> DeleteVerbs = new(StringComparer.Ordinal)
    {
        "rm", "del", "rmdir", "rd", "remove-item", "erase", "ri",
    };

    private static readonly HashSet<string> CmdStyleDeleteVerbs = new(StringComparer.Ordinal) { "del", "rmdir", "rd", "erase" };

    private static readonly HashSet<string> ShellWrappers = new(StringComparer.Ordinal)
    {
        "powershell", "pwsh", "cmd", "bash", "sh", "zsh", "wsl",
    };

    private static readonly HashSet<string> InlineInterpreters = new(StringComparer.Ordinal)
    {
        "python", "python3", "py", "node", "perl", "ruby", "php", "deno", "bun",
    };

    private static readonly HashSet<string> Prefixes = new(StringComparer.Ordinal)
    {
        "sudo", "env", "command", "builtin", "exec", "nohup", "time", "call", "start", "xargs", "&", ".",
    };

    private static readonly HashSet<string> SystemCommands = new(StringComparer.Ordinal)
    {
        "netsh", "new-netfirewallrule", "remove-netfirewallrule", "set-executionpolicy", "sc", "set-service", "new-service",
        "remove-service", "register-scheduledtask", "unregister-scheduledtask", "winget", "choco", "msiexec", "tailscale", "runas",
        "bcdedit", "diskpart", "format", "shutdown", "restart-computer", "stop-computer", "cmdkey", "get-storedcredential",
        "invoke-expression", "iex",
    };

    private static readonly HashSet<string> DownloadCommands = new(StringComparer.Ordinal)
    {
        "curl", "wget", "iwr", "irm", "invoke-webrequest", "invoke-restmethod", "start-bitstransfer", "certutil", "bitsadmin",
    };

    private static readonly HashSet<string> HerdrReadOnly = new(StringComparer.Ordinal)
    {
        "list", "get", "read", "snapshot", "schema", "status",
    };

    public static RiskResult Classify(string? toolName, JsonElement? toolInput, string? cwd, IRiskEnvironment? env = null)
    {
        env ??= SystemRiskEnvironment.Instance;
        if (string.IsNullOrEmpty(toolName))
        {
            return RiskResult.Hit(RiskGroups.Unclear, "kein Werkzeugname");
        }

        var isMcp = toolName.StartsWith("mcp__", StringComparison.Ordinal);
        if (!isMcp && !KnownTools.Contains(toolName))
        {
            return RiskResult.Hit(RiskGroups.Unclear, "unbekanntes Werkzeug");
        }

        if (toolInput is not { ValueKind: JsonValueKind.Object } input)
        {
            return RiskResult.Hit(RiskGroups.Unclear, "tool_input nicht lesbar");
        }

        if (isMcp)
        {
            return ClassifyMcp(toolName);
        }

        switch (toolName)
        {
            case "Bash" or "PowerShell":
                if (!input.TryGetProperty("command", out var command) || command.ValueKind != JsonValueKind.String)
                {
                    return RiskResult.Hit(RiskGroups.Unclear, "Befehl nicht lesbar");
                }

                return ClassifyCommand(command.GetString() ?? "", cwd, env);

            case "Read" or "Edit" or "Write" or "NotebookEdit" or "Glob" or "Grep":
                var writes = toolName is "Edit" or "Write" or "NotebookEdit";
                foreach (var key in new[] { "file_path", "notebook_path", "path", "pattern", "glob" })
                {
                    if (toolName == "Grep" && key == "pattern")
                    {
                        continue; // Suchmuster, kein Pfad
                    }

                    if (!input.TryGetProperty(key, out var p) || p.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var path = p.GetString() ?? "";
                    if (HasShortName(path))
                    {
                        return RiskResult.Hit(RiskGroups.Unclear, "8.3-Kurzname im Pfad");
                    }

                    if (IsSecretPath(path, env))
                    {
                        return RiskResult.Hit(RiskGroups.SecretFile, "Secret-Datei");
                    }

                    if (writes && IsSecurityFile(path, env))
                    {
                        return RiskResult.Hit(RiskGroups.SecretFile, "Sicherheitsdatei");
                    }
                }

                return RiskResult.Normal;

            default:
                return RiskResult.Normal; // WebFetch, WebSearch
        }
    }

    /// <summary>
    /// MCP (§11.2): Werkzeuge <c>ha_*</c> unabhängig vom Servernamen – normal nur <c>ha_get_*</c>, <c>ha_search*</c>,
    /// <c>ha_list_*</c>, <c>ha_eval_template</c>. Andere Server: normal nur Namen, die mit get/list/search/read/query beginnen.
    /// </summary>
    private static RiskResult ClassifyMcp(string toolName)
    {
        var idx = toolName.LastIndexOf("__", StringComparison.Ordinal);
        var tool = (idx >= 0 ? toolName[(idx + 2)..] : toolName).ToLowerInvariant();
        if (tool.StartsWith("ha_", StringComparison.Ordinal))
        {
            var read = tool.StartsWith("ha_get_", StringComparison.Ordinal) || tool.StartsWith("ha_search", StringComparison.Ordinal)
                || tool.StartsWith("ha_list_", StringComparison.Ordinal) || tool == "ha_eval_template";
            return read ? RiskResult.Normal : RiskResult.Hit(RiskGroups.HaWrite, "HA-Schreibzugriff");
        }

        foreach (var prefix in new[] { "get", "list", "search", "read", "query" })
        {
            if (tool.StartsWith(prefix, StringComparison.Ordinal))
            {
                return RiskResult.Normal;
            }
        }

        return RiskResult.Hit(RiskGroups.Unclear, "MCP-Werkzeug nicht lesend");
    }

    /// <summary>Einstufung eines Shell-Befehls (Bash, PowerShell, cmd).</summary>
    public static RiskResult ClassifyCommand(string command, string? cwd, IRiskEnvironment? env = null) =>
        ClassifyCommand(command, cwd, env ?? SystemRiskEnvironment.Instance, 0);

    private static RiskResult ClassifyCommand(string command, string? cwd, IRiskEnvironment env, int depth)
    {
        if (depth > MaxDepth)
        {
            return RiskResult.Hit(RiskGroups.Unclear, "zu tief verschachtelt");
        }

        // §11.2: vollständig im Push sichtbar? Sonst nicht vom Handy freigebbar.
        var visible = ForeignText.Clean(command, int.MaxValue) ?? "";
        if (visible.Length > MaxShellLength)
        {
            return RiskResult.Hit(RiskGroups.Unclear, "Befehl länger als 150 Zeichen");
        }

        if (ShellLexer.HasMultipleSegments(command))
        {
            // Download + Ausführung bleibt eigene Gruppe (§5), sonst „unklar“.
            var lowerAll = command.ToLowerInvariant();
            return DownloadPattern().IsMatch(lowerAll) && ExecutePattern().IsMatch(lowerAll)
                ? RiskResult.Hit(RiskGroups.RemoteScript, "Skript aus dem Netz")
                : RiskResult.Hit(RiskGroups.Unclear, "mehrere Befehle oder mehrzeilig");
        }

        var lower = command.ToLowerInvariant();
        if (DownloadPattern().IsMatch(lower) && ExecutePattern().IsMatch(lower))
        {
            return RiskResult.Hit(RiskGroups.RemoteScript, "Skript aus dem Netz");
        }

        // Befehlswort aus Ausdruck / .NET-Aufruf (§11.2), auf dem Rohtext.
        if (ExpressionPattern().IsMatch(command))
        {
            return RiskResult.Hit(RiskGroups.Unclear, "Befehl aus Ausdruck");
        }

        foreach (var segment in ShellLexer.Split(command))
        {
            var result = ClassifySegment(segment, cwd, env, depth);
            if (result.High)
            {
                return result;
            }
        }

        return RiskResult.Normal;
    }

    private static RiskResult ClassifySegment(ShellLexer.Segment segment, string? cwd, IRiskEnvironment env, int depth)
    {
        var words = segment.Words;

        // Secret-Dateien und 8.3-Kurznamen: jedes Wort (auch Teile von --opt=wert).
        foreach (var w in words)
        {
            foreach (var part in w.Split('='))
            {
                if (part.Length == 0)
                {
                    continue;
                }

                if (LooksLikePath(part) && HasShortName(part))
                {
                    return RiskResult.Hit(RiskGroups.Unclear, "8.3-Kurzname im Pfad");
                }

                if (IsSecretPath(part, env))
                {
                    return RiskResult.Hit(RiskGroups.SecretFile, "Secret-Datei");
                }
            }
        }

        // Präfixe (sudo, env X=Y, & …) überspringen.
        var start = 0;
        while (start < words.Count)
        {
            var cw = ShellLexer.NormalizeCommandWord(words[start]);
            if (Prefixes.Contains(cw) || IsAssignment(words[start]))
            {
                start++;
                while (start < words.Count && words[start].StartsWith('-'))
                {
                    start++;
                }

                continue;
            }

            break;
        }

        if (start >= words.Count)
        {
            return RiskResult.Normal;
        }

        // Escape-/Fortsetzungszeichen oder Variable im Befehlswort (§11.2).
        var rawVerb = segment.RawWords[start];
        if (rawVerb.Contains('`') || rawVerb.Contains('^'))
        {
            return RiskResult.Hit(RiskGroups.Unclear, "Escape-Zeichen im Befehlswort");
        }

        if (rawVerb.StartsWith('$') || rawVerb.StartsWith('[') || rawVerb.Contains("::", StringComparison.Ordinal))
        {
            return RiskResult.Hit(RiskGroups.Unclear, "Befehlswort aus Variable oder Ausdruck");
        }

        var verb = ShellLexer.NormalizeCommandWord(words[start]);
        var args = words.Skip(start + 1).ToList();

        if (InlineInterpreters.Contains(verb) || verb.StartsWith("python", StringComparison.Ordinal))
        {
            if (args.Any(a => a.ToLowerInvariant() is "-c" or "-e" or "-r" or "--eval" or "-p" or "--print"))
            {
                return RiskResult.Hit(RiskGroups.Unclear, "Interpreter mit Inline-Code");
            }
        }

        if (ShellWrappers.Contains(verb))
        {
            return ClassifyWrapper(verb, args, cwd, env, depth);
        }

        if (DeleteVerbs.Contains(verb))
        {
            return ClassifyDelete(verb, args, cwd, env);
        }

        if (DownloadCommands.Contains(verb) && WritesDownloadToFile(verb, args, segment.Redirect))
        {
            return RiskResult.Hit(RiskGroups.RemoteScript, "Download in Datei");
        }

        if (verb == "git")
        {
            return ClassifyGit(args);
        }

        if (verb == "herdr")
        {
            return ClassifyHerdr(args);
        }

        return ClassifySystem(verb, args);
    }

    private static RiskResult ClassifyWrapper(string verb, List<string> args, string? cwd, IRiskEnvironment env, int depth)
    {
        var rest = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            var al = a.ToLowerInvariant();
            if (verb is "powershell" or "pwsh" && (al is "-encodedcommand" or "-enc" or "-ec" or "-e" || al.StartsWith("-encodedc", StringComparison.Ordinal)))
            {
                if (i + 1 >= args.Count)
                {
                    return RiskResult.Hit(RiskGroups.Unclear, "kodierter Befehl nicht lesbar");
                }

                var decoded = TryDecodeEncodedCommand(args[i + 1]);
                if (decoded is null)
                {
                    return RiskResult.Hit(RiskGroups.Unclear, "kodierter Befehl nicht lesbar");
                }

                var inner = ClassifyCommand(decoded, cwd, env, depth + 1);
                if (inner.High)
                {
                    return inner;
                }

                // Auch ein harmloser kodierter Befehl ist im Push nicht lesbar.
                return RiskResult.Hit(RiskGroups.Unclear, "kodierter Befehl");
            }

            if (verb is "powershell" or "pwsh" && (al is "-c" or "-command" || al.StartsWith("-com", StringComparison.Ordinal))
                && i + 1 < args.Count && args[i + 1].Trim().Contains(' '))
            {
                return RiskResult.Hit(RiskGroups.Unclear, "Interpreter mit Inline-Code");
            }

            if (a.StartsWith('-') || (verb == "cmd" && a.StartsWith('/')))
            {
                continue;
            }

            rest.Add(a);
        }

        return rest.Count == 0 ? RiskResult.Normal : ClassifyCommand(string.Join(' ', rest), cwd, env, depth + 1);
    }

    private static string? TryDecodeEncodedCommand(string value)
    {
        try
        {
            return Encoding.Unicode.GetString(Convert.FromBase64String(value.Trim('"', '\'')));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool WritesDownloadToFile(string verb, List<string> args, bool redirect)
    {
        if (redirect)
        {
            return true;
        }

        var lower = args.Select(a => a.ToLowerInvariant()).ToList();
        switch (verb)
        {
            case "curl":
                return lower.Any(a => a is "-o" or "-O" or "--output" or "--remote-name" or "--remote-name-all" or "-oj"
                    || (a.StartsWith("-o", StringComparison.Ordinal) && !a.StartsWith("--", StringComparison.Ordinal))
                    || a.StartsWith("--output", StringComparison.Ordinal))
                    || args.Any(a => a.StartsWith("-O", StringComparison.Ordinal) && !a.StartsWith("--", StringComparison.Ordinal));
            case "wget":
                // wget schreibt standardmäßig in eine Datei; nur -O - / -qO- geht auf stdout.
                for (var i = 0; i < args.Count; i++)
                {
                    if ((args[i] is "-O" or "--output-document" && i + 1 < args.Count && args[i + 1] == "-")
                        || args[i] is "-O-" or "-qO-" or "--output-document=-")
                    {
                        return false;
                    }
                }

                return true;
            case "iwr" or "irm" or "invoke-webrequest" or "invoke-restmethod":
                return lower.Any(a => a.StartsWith("-outf", StringComparison.Ordinal));
            case "certutil":
                return lower.Any(a => a.Contains("urlcache", StringComparison.Ordinal));
            default: // start-bitstransfer, bitsadmin
                return true;
        }
    }

    // ---------- Löschen außerhalb des Repos ----------

    private static RiskResult ClassifyDelete(string verb, List<string> args, string? cwd, IRiskEnvironment env)
    {
        var targets = new List<string>();
        var recursive = false;
        var filter = false;
        var endOfOptions = false;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            var al = a.ToLowerInvariant();
            if (!endOfOptions && a == "--")
            {
                endOfOptions = true;
                continue;
            }

            if (!endOfOptions && a.StartsWith('-') && a.Length > 1)
            {
                if (al is "-path" or "-literalpath" or "-lp" or "-pspath")
                {
                    if (i + 1 < args.Count)
                    {
                        targets.Add(args[++i]);
                    }

                    continue;
                }

                if (al is "-include" or "-exclude" or "-filter")
                {
                    filter = true;
                    i++;
                    continue;
                }

                if (al == "--recursive" || al.StartsWith("-rec", StringComparison.Ordinal) || al == "-r"
                    || (!al.StartsWith("--", StringComparison.Ordinal) && verb == "rm" && al.Contains('r')))
                {
                    recursive = true;
                }

                continue;
            }

            if (!endOfOptions && CmdStyleDeleteVerbs.Contains(verb) && a.Length == 2 && a[0] == '/' && char.IsLetter(a[1]))
            {
                if (al == "/s")
                {
                    recursive = true;
                }

                continue;
            }

            targets.Add(a);
        }

        if (targets.Count == 0)
        {
            return RiskResult.Hit(RiskGroups.DeleteOutsideRepo, "Löschziel nicht auflösbar");
        }

        var wildcard = filter || targets.Any(t => t.IndexOfAny(['*', '?', '[']) >= 0);
        if (recursive && wildcard)
        {
            return RiskResult.Hit(RiskGroups.DeleteOutsideRepo, "rekursiv mit Wildcard");
        }

        var roots = AllowedRoots(cwd, env);
        if (roots.Count == 0)
        {
            return RiskResult.Hit(RiskGroups.DeleteOutsideRepo, "Arbeitsordner unbekannt");
        }

        foreach (var target in targets)
        {
            var resolved = ResolvePath(target, cwd!, env);
            if (resolved is null)
            {
                return RiskResult.Hit(RiskGroups.DeleteOutsideRepo, "Löschziel nicht auflösbar");
            }

            if (!roots.Any(r => IsInside(resolved, r)))
            {
                return RiskResult.Hit(RiskGroups.DeleteOutsideRepo, "Löschziel außerhalb des Repos");
            }
        }

        return RiskResult.Normal;
    }

    private static List<string> AllowedRoots(string? cwd, IRiskEnvironment env)
    {
        var roots = new List<string>();
        if (string.IsNullOrWhiteSpace(cwd))
        {
            return roots;
        }

        try
        {
            var full = Path.GetFullPath(cwd);
            roots.Add(full);
            if (env.FindGitRoot(full) is { } git)
            {
                roots.Add(Path.GetFullPath(git));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return [];
        }

        return roots;
    }

    /// <summary>
    /// Normalisiert und löst einen Pfad relativ zu <paramref name="cwd"/> auf. Null, wenn nicht eindeutig
    /// (Variablen, Befehlsersetzung, 8.3-Kurznamen, Sonderformen). Wildcard-Teile werden abgeschnitten.
    /// </summary>
    internal static string? ResolvePath(string raw, string cwd, IRiskEnvironment env)
    {
        var p = NormalizePathText(raw.Trim(), env);
        if (p is null || p.Length == 0 || HasShortName(p))
        {
            return null;
        }

        if (p.Contains('$') || p.Contains('%') || p.Contains('`') || p.Contains('~') || p.Contains("::", StringComparison.Ordinal))
        {
            return null;
        }

        // Registry- u. a. PowerShell-Laufwerke (HKLM:, Env:, …) und Datenströme sind keine einfachen Dateipfade.
        var colon = p.IndexOf(':');
        if ((colon >= 0 && colon != 1) || (p.Length > 2 && p.IndexOf(':', 2) >= 0))
        {
            return null;
        }

        var wild = p.IndexOfAny(['*', '?', '[']);
        if (wild >= 0)
        {
            var cut = p.LastIndexOf('\\', wild);
            p = cut >= 0 ? p[..(cut + 1)] : ".";
        }

        try
        {
            return CanonicalPath(Path.IsPathRooted(p) ? p : Path.Combine(cwd, p));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>GetFullPath, Endpunkte und Leerzeichen je Komponente entfernt (Windows ignoriert sie).</summary>
    private static string CanonicalPath(string path)
    {
        var full = Path.GetFullPath(path);
        var parts = full.Split('\\');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i] is not ("." or ".."))
            {
                parts[i] = parts[i].TrimEnd('.', ' ');
            }
        }

        return string.Join('\\', parts);
    }

    private static string? NormalizePathText(string p, IRiskEnvironment env)
    {
        var home = env.GetEnvironmentVariable("USERPROFILE") ?? env.GetEnvironmentVariable("HOME");
        p = p.Replace('/', '\\');

        // Git-Bash-Form /c/Users/… → C:\Users\…
        if (p.Length >= 3 && p[0] == '\\' && char.IsLetter(p[1]) && p[2] == '\\')
        {
            p = char.ToUpperInvariant(p[1]) + ":" + p[2..];
        }
        else if (p.Length == 2 && p[0] == '\\' && char.IsLetter(p[1]))
        {
            p = char.ToUpperInvariant(p[1]) + ":\\";
        }

        if (p == "~" || p.StartsWith("~\\", StringComparison.Ordinal))
        {
            if (home is null)
            {
                return null;
            }

            p = home + p[1..];
        }

        p = EnvVarPercent().Replace(p, m => env.GetEnvironmentVariable(m.Groups[1].Value) ?? m.Value);
        p = EnvVarPowerShell().Replace(p, m => env.GetEnvironmentVariable(m.Groups[1].Value) ?? m.Value);
        p = EnvVarBashHome().Replace(p, m => home ?? m.Value);
        return p;
    }

    /// <summary>
    /// Vergleichsform für Secret-/Sicherheitspfade: Umgebung aufgelöst, <c>/</c> → <c>\</c>, Datenströme (<c>::$DATA</c>,
    /// <c>:stream</c>) abgeschnitten, Endpunkte/Leerzeichen je Komponente entfernt, Kleinbuchstaben.
    /// </summary>
    private static string ComparablePath(string raw, IRiskEnvironment env)
    {
        var p = raw.Trim().Trim('"', '\'');
        p = (NormalizePathText(p, env) ?? p).Replace('/', '\\');
        var streamColon = p.IndexOf(':', p.Length >= 2 && p[1] == ':' ? 2 : 0);
        if (streamColon >= 0)
        {
            p = p[..streamColon];
        }

        var parts = p.Split('\\').Select(c => c is "." or ".." ? c : c.TrimEnd('.', ' '));
        return string.Join('\\', parts).ToLowerInvariant();
    }

    private static bool IsInside(string path, string root)
    {
        var r = root.TrimEnd('\\') + "\\";
        var candidate = path.TrimEnd('\\') + "\\";
        return candidate.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Eine Pfadkomponente im 8.3-Muster (<c>NAME~1</c>) – Vergleich mit Langnamen unmöglich → hoch.</summary>
    public static bool HasShortName(string path) =>
        path.Replace('/', '\\').Split('\\').Any(c => ShortNamePattern().IsMatch(c));

    private static bool LooksLikePath(string word) => word.Contains('\\') || word.Contains('/') || word.Contains('.');

    // ---------- History umschreiben ----------

    /// <summary>Lange Git-Option per eindeutigem Präfix (Git akzeptiert Abkürzungen), ab 2 Zeichen nach „--“.</summary>
    private static bool LongOpt(string arg, params string[] options)
    {
        if (!arg.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        var name = arg.Split('=')[0];
        return name.Length >= 4 && options.Any(o => o.StartsWith(name, StringComparison.Ordinal));
    }

    private static RiskResult ClassifyGit(List<string> args)
    {
        var hit = RiskResult.Hit(RiskGroups.HistoryRewrite, "History umschreiben");
        var i = 0;
        while (i < args.Count && args[i].StartsWith('-'))
        {
            var a = args[i];
            if (a is "-c" || a.StartsWith("--config-env", StringComparison.Ordinal) || LongOpt(a.ToLowerInvariant(), "--config-env"))
            {
                return RiskResult.Hit(RiskGroups.Unclear, "git -c / --config-env");
            }

            i += a is "-C" or "--git-dir" or "--work-tree" or "--namespace" ? 2 : 1;
        }

        if (i >= args.Count)
        {
            return RiskResult.Normal;
        }

        var sub = args[i].ToLowerInvariant();
        var rest = args.Skip(i + 1).Select(a => a.ToLowerInvariant()).ToList();
        switch (sub)
        {
            case "push":
                return RiskResult.Hit(RiskGroups.HistoryRewrite, "git push"); // §11.2: jedes git push
            case "remote":
                return RiskResult.Hit(RiskGroups.HistoryRewrite, "git remote");
            case "reset":
                if (!rest.Any(a => LongOpt(a, "--hard")))
                {
                    return RiskResult.Normal;
                }

                return rest.Any(a => !a.StartsWith('-') && (a.Contains('/') || a.Contains("@{", StringComparison.Ordinal) || a == "fetch_head"))
                    ? hit
                    : RiskResult.Normal;
            case "rebase" or "filter-branch" or "filter-repo":
                return hit;
            case "commit":
                return rest.Any(a => LongOpt(a, "--amend")) ? hit : RiskResult.Normal;
            case "branch":
                return rest.Any(a => LongOpt(a, "--delete", "--force")
                    || (a.StartsWith('-') && !a.StartsWith("--", StringComparison.Ordinal) && (a.Contains('d') || a.Contains('f'))))
                    ? hit
                    : RiskResult.Normal;
            default:
                return RiskResult.Normal;
        }
    }

    // ---------- System/Netz ----------

    /// <summary>herdr: nur lesende Unterbefehle normal (Herdr-Socket = Vollzugriff, §11.2).</summary>
    private static RiskResult ClassifyHerdr(List<string> args)
    {
        var words = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i].ToLowerInvariant();
            if (a is "--help" or "-h" or "help" or "--version" or "-v")
            {
                return RiskResult.Normal;
            }

            if (a is "--session" or "--remote" or "--machine")
            {
                i++;
                continue;
            }

            if (!a.StartsWith('-'))
            {
                words.Add(a);
            }
        }

        if (words.Count >= 1 && words[0] == "status")
        {
            return RiskResult.Normal;
        }

        if (words.Count >= 2 && HerdrReadOnly.Contains(words[1]))
        {
            return RiskResult.Normal;
        }

        return RiskResult.Hit(RiskGroups.SystemNetwork, "herdr schreibend");
    }

    private static RiskResult ClassifySystem(string verb, List<string> args)
    {
        var hit = RiskResult.Hit(RiskGroups.SystemNetwork, "System/Netz");
        if (verb is "cmdkey" or "get-storedcredential")
        {
            return RiskResult.Hit(RiskGroups.SecretFile, "Anmeldeinformationen");
        }

        if (verb is "invoke-expression" or "iex")
        {
            return RiskResult.Hit(RiskGroups.Unclear, "Invoke-Expression");
        }

        if (SystemCommands.Contains(verb) || verb.Contains("netfirewall", StringComparison.Ordinal))
        {
            return hit;
        }

        var lower = args.Select(a => a.ToLowerInvariant()).ToList();
        switch (verb)
        {
            case "reg":
                return lower.Count >= 2 && lower[0] is "add" or "delete" or "import" or "restore" && IsHklm(lower[1]) ? hit : RiskResult.Normal;
            case "set-itemproperty" or "sp" or "new-itemproperty" or "remove-itemproperty" or "new-item" or "set-item" or "remove-item":
                return lower.Any(IsHklm) ? hit : RiskResult.Normal;
            case "schtasks":
                return lower.Any(a => a is "/create" or "/delete" or "/change") ? hit : RiskResult.Normal;
            case "robocopy":
                return lower.Any(a => a is "/mir" or "/purge" or "/move" or "/mov") ? RiskResult.Hit(RiskGroups.DeleteOutsideRepo, "robocopy löscht") : RiskResult.Normal;
            case "start-process" or "saps" or "start":
                for (var i = 0; i < lower.Count; i++)
                {
                    if ((lower[i] == "-verb" && i + 1 < lower.Count && lower[i + 1] == "runas") || lower[i] == "-verb:runas")
                    {
                        return hit;
                    }
                }

                return RiskResult.Normal;
            default:
                return RiskResult.Normal;
        }
    }

    private static bool IsHklm(string arg)
    {
        var a = arg.TrimStart('\\');
        return a.StartsWith("hklm", StringComparison.Ordinal) || a.StartsWith("hkey_local_machine", StringComparison.Ordinal)
            || a.StartsWith("registry::hkey_local_machine", StringComparison.Ordinal);
    }

    // ---------- Secret- und Sicherheitsdateien ----------

    /// <summary>Pfad (oder Glob) zeigt auf eine Secret-Datei nach §5 (Lesen und Schreiben).</summary>
    public static bool IsSecretPath(string raw, IRiskEnvironment? env = null)
    {
        env ??= SystemRiskEnvironment.Instance;
        var plain = raw.Trim().Trim('"', '\'').Replace('/', '\\').ToLowerInvariant();
        if (plain.Length == 0)
        {
            return false;
        }

        foreach (var candidate in new[] { plain, ComparablePath(raw, env) })
        {
            if (SecretLocation().IsMatch(candidate))
            {
                return true;
            }

            var basename = Basename(candidate);
            if (basename.StartsWith(".env", StringComparison.Ordinal)
                || SecretsYaml().IsMatch(basename)
                || basename.EndsWith(".pem", StringComparison.Ordinal)
                || basename.EndsWith(".key", StringComparison.Ordinal)
                || basename.StartsWith("id_rsa", StringComparison.Ordinal)
                || basename.StartsWith("id_ed25519", StringComparison.Ordinal)
                || basename.StartsWith("credentials", StringComparison.Ordinal)
                || basename == ".git-credentials"
                || basename == ".claude.json"
                || basename == ".ssh")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Sicherheitsdateien (§11.2, nur für Write/Edit/NotebookEdit): jobs.yaml, .githooks\*, .gitleaks.toml,
    /// .gitleaksignore, .mcp.json, .claude\**, PowerShell-Profile, %APPDATA%/%LOCALAPPDATA%\herdr-ha-bridge\**.
    /// </summary>
    public static bool IsSecurityFile(string raw, IRiskEnvironment? env = null)
    {
        env ??= SystemRiskEnvironment.Instance;
        var p = ComparablePath(raw, env);
        var parts = p.Split('\\');
        var basename = Basename(p);
        if (basename is "jobs.yaml" or "jobs.yml" or ".gitleaks.toml" or ".gitleaksignore" or ".mcp.json"
            || parts.Contains(".githooks") || parts.Contains(".claude")
            || (basename.EndsWith(".ps1", StringComparison.Ordinal) && basename.Contains("profile", StringComparison.Ordinal)))
        {
            return true;
        }

        foreach (var root in new[] { env.GetEnvironmentVariable("APPDATA"), env.GetEnvironmentVariable("LOCALAPPDATA") })
        {
            if (root is not null && IsInside(p, Path.Combine(root, "herdr-ha-bridge").ToLowerInvariant()))
            {
                return true;
            }
        }

        return p.Contains("\\herdr-ha-bridge\\", StringComparison.Ordinal) && p.Contains("appdata", StringComparison.Ordinal);
    }

    private static string Basename(string path)
    {
        var name = path.TrimEnd('\\');
        var slash = name.LastIndexOf('\\');
        return slash >= 0 ? name[(slash + 1)..] : name;
    }

    private static bool IsAssignment(string word) => AssignmentPattern().IsMatch(word);

    [GeneratedRegex(@"(^|[^a-z0-9_-])(curl|wget|iwr|invoke-webrequest|irm|invoke-restmethod|start-bitstransfer|certutil|bitsadmin)([^a-z0-9_-]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex DownloadPattern();

    [GeneratedRegex(@"\|\s*&?\s*(sh|bash|zsh|iex|pwsh|powershell|python3?|node|perl|ruby|cmd)([^a-z0-9_-]|$)|(^|[^a-z0-9_-])(iex|invoke-expression)([^a-z0-9_-]|$)|(^|[^a-z0-9_-])(powershell|pwsh)(\.exe)?\s+(\S+\s+)*-(c|command|e|ec|enc|encodedcommand)([^a-z0-9_-]|$)|scriptblock", RegexOptions.CultureInvariant)]
    private static partial Regex ExecutePattern();

    // & ( … ), & $x, . ( … ), [Typ]::Methode, [scriptblock]::Create – Befehl aus Ausdruck oder .NET-Aufruf.
    [GeneratedRegex(@"(^|[;|&(\s])[&.]\s*[($\[{]|\[[A-Za-z_][\w.]*\]\s*::|scriptblock", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ExpressionPattern();

    [GeneratedRegex(@"(^|\\)\.ssh(\\|$)|(appdata\\roaming|%appdata%|\$env:appdata)\\strata(\\|$)|(appdata\\local|%localappdata%|\$env:localappdata)\\strata\\launch(\\|$)|(^|\\)\.claude\\settings[^\\]*\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretLocation();

    [GeneratedRegex(@"^secrets[^\\]*\.ya?ml$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretsYaml();

    [GeneratedRegex(@"~\d", RegexOptions.CultureInvariant)]
    private static partial Regex ShortNamePattern();

    [GeneratedRegex(@"%([A-Za-z_][A-Za-z0-9_()]*)%", RegexOptions.CultureInvariant)]
    private static partial Regex EnvVarPercent();

    [GeneratedRegex(@"\$env:([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex EnvVarPowerShell();

    [GeneratedRegex(@"\$\{?HOME\}?", RegexOptions.CultureInvariant)]
    private static partial Regex EnvVarBashHome();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*=", RegexOptions.CultureInvariant)]
    private static partial Regex AssignmentPattern();
}
