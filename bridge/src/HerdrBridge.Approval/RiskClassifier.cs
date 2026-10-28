using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HerdrBridge.Approval;

/// <summary>Gruppen der Hochrisiko-Liste (approval-v1 §5).</summary>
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
/// Deterministische Hochrisiko-Liste nach contracts/approval-v1.md §5. Hook und Bridge benutzen denselben Code
/// und prüfen unabhängig voneinander. Im Zweifel „hoch“. Groß-/Kleinschreibung egal.
/// </summary>
public static partial class RiskClassifier
{
    private const int MaxDepth = 4;

    public static readonly IReadOnlySet<string> KnownTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "Bash", "PowerShell", "Read", "Edit", "Write", "NotebookEdit", "Glob", "Grep", "WebFetch", "WebSearch",
    };

    private static readonly string[] HaWritePrefixes =
    [
        "ha_config_set_", "ha_config_remove_", "ha_call_service", "ha_restart", "ha_manage_", "ha_remove_", "ha_set_",
        "ha_bulk_control",
    ];

    private static readonly HashSet<string> DeleteVerbs = new(StringComparer.Ordinal)
    {
        "rm", "del", "rmdir", "rd", "remove-item", "erase", "ri",
    };

    private static readonly HashSet<string> CmdStyleDeleteVerbs = new(StringComparer.Ordinal) { "del", "rmdir", "rd", "erase" };

    private static readonly HashSet<string> ShellWrappers = new(StringComparer.Ordinal)
    {
        "powershell", "pwsh", "cmd", "bash", "sh", "zsh", "wsl", "iex", "invoke-expression",
    };

    private static readonly HashSet<string> Prefixes = new(StringComparer.Ordinal)
    {
        "sudo", "env", "command", "builtin", "exec", "nohup", "time", "call", "start", "xargs", "&", ".",
    };

    private static readonly HashSet<string> SystemCommands = new(StringComparer.Ordinal)
    {
        "netsh", "new-netfirewallrule", "set-executionpolicy", "sc", "set-service", "new-service", "register-scheduledtask",
        "winget", "choco", "msiexec", "tailscale", "runas", "bcdedit", "diskpart", "format", "shutdown", "restart-computer",
        "stop-computer", "cmdkey", "get-storedcredential",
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
                foreach (var key in new[] { "file_path", "notebook_path", "path", "pattern", "glob" })
                {
                    if (toolName == "Grep" && key == "pattern")
                    {
                        continue; // Suchmuster, kein Pfad
                    }

                    if (input.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String
                        && IsSecretPath(p.GetString() ?? "", env))
                    {
                        return RiskResult.Hit(RiskGroups.SecretFile, "Secret-Datei");
                    }
                }

                return RiskResult.Normal;

            default:
                return RiskResult.Normal; // WebFetch, WebSearch
        }
    }

    private static RiskResult ClassifyMcp(string toolName)
    {
        // mcp__<server>__<werkzeug>; F-4: schreibende HA-Werkzeuge = hoch.
        var parts = toolName.Split("__", 3);
        if (parts.Length == 3 && parts[1].Equals("HA", StringComparison.OrdinalIgnoreCase))
        {
            var tool = parts[2].ToLowerInvariant();
            if (HaWritePrefixes.Any(p => tool.StartsWith(p, StringComparison.Ordinal)))
            {
                return RiskResult.Hit(RiskGroups.HaWrite, "HA-Schreibzugriff");
            }
        }

        return RiskResult.Normal;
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

        // Download und Ausführung in einem Befehl (auf dem ganzen Text, unabhängig von der Zerlegung).
        var lower = command.ToLowerInvariant();
        if (DownloadPattern().IsMatch(lower) && ExecutePattern().IsMatch(lower))
        {
            return RiskResult.Hit(RiskGroups.RemoteScript, "Skript aus dem Netz");
        }

        foreach (var segment in ShellLexer.Split(command))
        {
            var result = ClassifySegment(segment.Words, cwd, env, depth);
            if (result.High)
            {
                return result;
            }
        }

        return RiskResult.Normal;
    }

    private static RiskResult ClassifySegment(IReadOnlyList<string> words, string? cwd, IRiskEnvironment env, int depth)
    {
        // Secret-Dateien: jedes Wort (auch Teile von --opt=wert).
        foreach (var w in words)
        {
            foreach (var part in w.Split('='))
            {
                if (part.Length > 0 && IsSecretPath(part, env))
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

        var verb = ShellLexer.NormalizeCommandWord(words[start]);
        var args = words.Skip(start + 1).ToList();

        if (ShellWrappers.Contains(verb))
        {
            return ClassifyWrapper(verb, args, cwd, env, depth);
        }

        if (DeleteVerbs.Contains(verb))
        {
            return ClassifyDelete(verb, args, cwd, env);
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

                i++;
                continue;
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
    /// (Variablen, Befehlsersetzung, Laufwerk-lose Sonderformen). Wildcard-Teile werden abgeschnitten.
    /// </summary>
    internal static string? ResolvePath(string raw, string cwd, IRiskEnvironment env)
    {
        var p = NormalizePathText(raw.Trim(), env);
        if (p is null || p.Length == 0)
        {
            return null;
        }

        if (p.Contains('$') || p.Contains('%') || p.Contains('`') || p.Contains('~') || p.Contains("::", StringComparison.Ordinal))
        {
            return null;
        }

        // Registry- u. a. PowerShell-Laufwerke (HKLM:, Env:, …) sind keine Dateipfade.
        var colon = p.IndexOf(':');
        if (colon >= 0 && colon != 1)
        {
            return null;
        }

        // Wildcards: nur der feste Teil zählt.
        var wild = p.IndexOfAny(['*', '?', '[']);
        if (wild >= 0)
        {
            var cut = p.LastIndexOf('\\', wild);
            p = cut >= 0 ? p[..(cut + 1)] : ".";
        }

        try
        {
            return Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(cwd, p));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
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

    private static bool IsInside(string path, string root)
    {
        var r = root.TrimEnd('\\') + "\\";
        var candidate = path.TrimEnd('\\') + "\\";
        return candidate.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- History umschreiben ----------

    private static RiskResult ClassifyGit(List<string> args)
    {
        var i = 0;
        while (i < args.Count && args[i].StartsWith('-'))
        {
            var a = args[i];
            i += a is "-C" or "-c" or "--git-dir" or "--work-tree" or "--namespace" ? 2 : 1;
        }

        if (i >= args.Count)
        {
            return RiskResult.Normal;
        }

        var sub = args[i].ToLowerInvariant();
        var rest = args.Skip(i + 1).ToList();
        var restLower = rest.Select(a => a.ToLowerInvariant()).ToList();
        var hit = RiskResult.Hit(RiskGroups.HistoryRewrite, "History umschreiben");
        switch (sub)
        {
            case "push":
                foreach (var a in restLower)
                {
                    if (a is "--force" or "--delete" or "--mirror" || a.StartsWith("--force-with-lease", StringComparison.Ordinal)
                        || (a.StartsWith('-') && !a.StartsWith("--", StringComparison.Ordinal) && (a.Contains('f') || a.Contains('d')))
                        || a.StartsWith('+') || (a.StartsWith(':') && a.Length > 1))
                    {
                        return hit;
                    }
                }

                return RiskResult.Normal;

            case "reset":
                if (!restLower.Contains("--hard"))
                {
                    return RiskResult.Normal;
                }

                return restLower.Any(a => !a.StartsWith('-') && (a.Contains('/') || a.Contains("@{", StringComparison.Ordinal) || a == "fetch_head"))
                    ? hit
                    : RiskResult.Normal;

            case "rebase" or "filter-branch" or "filter-repo":
                return hit;

            case "commit":
                return restLower.Any(a => a == "--amend" || a.StartsWith("--amend=", StringComparison.Ordinal)) ? hit : RiskResult.Normal;

            case "branch":
                return restLower.Any(a => a == "--delete" || (a.StartsWith('-') && !a.StartsWith("--", StringComparison.Ordinal) && a.Contains('d')))
                    ? hit
                    : RiskResult.Normal;

            default:
                return RiskResult.Normal;
        }
    }

    // ---------- System/Netz ----------

    private static RiskResult ClassifyHerdr(List<string> args)
    {
        var rest = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i].ToLowerInvariant();
            if (a is "--session" or "--remote" or "--machine")
            {
                i++;
                continue;
            }

            if (!a.StartsWith('-'))
            {
                rest.Add(a);
            }
        }

        if (rest.Count >= 2 && ((rest[0] == "server" && rest[1] == "stop")
            || (rest[0] == "session" && rest[1] is "stop" or "delete")))
        {
            return RiskResult.Hit(RiskGroups.SystemNetwork, "herdr stoppen");
        }

        return RiskResult.Normal;
    }

    private static RiskResult ClassifySystem(string verb, List<string> args)
    {
        var hit = RiskResult.Hit(RiskGroups.SystemNetwork, "System/Netz");
        if (SystemCommands.Contains(verb) || verb.StartsWith("set-netfirewall", StringComparison.Ordinal)
            || verb.StartsWith("disable-netfirewall", StringComparison.Ordinal))
        {
            return verb is "cmdkey" or "get-storedcredential" ? RiskResult.Hit(RiskGroups.SecretFile, "Anmeldeinformationen") : hit;
        }

        var lower = args.Select(a => a.ToLowerInvariant()).ToList();
        switch (verb)
        {
            case "reg":
                return lower.Count >= 2 && lower[0] is "add" or "delete" && IsHklm(lower[1]) ? hit : RiskResult.Normal;
            case "set-itemproperty" or "sp":
                return lower.Any(IsHklm) ? hit : RiskResult.Normal;
            case "schtasks":
                return lower.Contains("/create") ? hit : RiskResult.Normal;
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

    // ---------- Secret-Dateien ----------

    /// <summary>Pfad (oder Glob) zeigt auf eine Secret-Datei nach §5.</summary>
    public static bool IsSecretPath(string raw, IRiskEnvironment? env = null)
    {
        env ??= SystemRiskEnvironment.Instance;
        var p = raw.Trim().Trim('"', '\'').Replace('/', '\\').ToLowerInvariant();
        if (p.Length == 0)
        {
            return false;
        }

        // Umgebungsvariablen in Textform zusätzlich zur Auflösung prüfen.
        var expanded = (NormalizePathText(raw.Trim().Trim('"', '\''), env) ?? p).Replace('/', '\\').ToLowerInvariant();
        foreach (var candidate in new[] { p, expanded })
        {
            if (SecretLocation().IsMatch(candidate))
            {
                return true;
            }

            var name = candidate.TrimEnd('\\');
            var slash = name.LastIndexOf('\\');
            var basename = slash >= 0 ? name[(slash + 1)..] : name;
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

    private static bool IsAssignment(string word) => AssignmentPattern().IsMatch(word);

    [GeneratedRegex(@"(^|[^a-z0-9_-])(curl|wget|iwr|invoke-webrequest|irm|invoke-restmethod)([^a-z0-9_-]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex DownloadPattern();

    [GeneratedRegex(@"\|\s*&?\s*(sh|bash|zsh|iex|pwsh|powershell)([^a-z0-9_-]|$)|(^|[^a-z0-9_-])(iex|invoke-expression)([^a-z0-9_-]|$)|(^|[^a-z0-9_-])(powershell|pwsh)(\.exe)?\s+(\S+\s+)*-(c|command|e|ec|enc|encodedcommand)([^a-z0-9_-]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ExecutePattern();

    [GeneratedRegex(@"(^|\\)\.ssh(\\|$)|(appdata\\roaming|%appdata%|\$env:appdata)\\strata(\\|$)|(appdata\\local|%localappdata%|\$env:localappdata)\\strata\\launch(\\|$)|(^|\\)\.claude\\settings[^\\]*\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretLocation();

    [GeneratedRegex(@"^secrets[^\\]*\.ya?ml$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretsYaml();

    [GeneratedRegex(@"%([A-Za-z_][A-Za-z0-9_()]*)%", RegexOptions.CultureInvariant)]
    private static partial Regex EnvVarPercent();

    [GeneratedRegex(@"\$env:([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex EnvVarPowerShell();

    [GeneratedRegex(@"\$\{?HOME\}?", RegexOptions.CultureInvariant)]
    private static partial Regex EnvVarBashHome();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*=", RegexOptions.CultureInvariant)]
    private static partial Regex AssignmentPattern();
}
