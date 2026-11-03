using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace HerdrBridge.Herdr;

/// <summary>
/// Regeln für die Herdr-Aufrufe der Annahme-Sitzungen (workflow-v1 §5.5). Reine Logik ohne I/O: ob ein Ordner kanonisch
/// ist, kein Link ist und existiert, prüft der Aufrufer (<c>cwdValid</c>). Der Zustand (aufgelöster Workspace, eigene Panes,
/// gerenderte Prompts) wird von der Bridge nachgeführt; Änderungen sind thread-sicher.
/// </summary>
public sealed partial class WorkflowPolicy
{
    private const char Sep = (char)92;

    public const string WorkspaceLabel = "workflow";
    public const string EnvName = "ENABLE_CLAUDEAI_MCP_SERVERS";
    public const string EnvValue = "false";
    public const string AgentSuffix = "-koord";
    public const string Tools = "Read,Write,Edit,Glob,Grep";

    public static readonly IReadOnlyList<string> Models = ["opus", "sonnet"];

    private readonly Lock _gate = new();
    private readonly Func<string, bool> _cwdValid;
    private readonly Dictionary<string, string> _panes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _prompts = new(StringComparer.Ordinal);
    private HashSet<string>? _labels;
    private string? _workspaceId;

    public WorkflowPolicy(string root, Func<string, bool> cwdValid)
    {
        Root = root.TrimEnd(Sep, '/');
        _cwdValid = cwdValid;
    }

    public string Root { get; }

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    public string ProjectDir(string id) => Root + Sep + "projects" + Sep + id;

    public static string AgentName(string id) => id + AgentSuffix;

    /// <summary>Argumente von <c>agent.start</c> genau nach workflow-v1 §5.2; variabel sind nur Modell und id.</summary>
    public string[] AnnahmeArgs(string model, string id) =>
    [
        "--model", model, "--remote-control", AgentName(id), "--settings", Root + Sep + "config" + Sep + "annahme-settings.json",
        "--strict-mcp-config", "--tools", Tools,
    ];

    // ---- Zustand, den die Bridge nachführt ----

    /// <summary>Labels aus dem letzten <c>workspace.list</c> bzw. Snapshot; Voraussetzung für <c>workspace.create</c>.</summary>
    public void SetKnownLabels(IEnumerable<string> labels)
    {
        lock (_gate)
        {
            _labels = new HashSet<string>(labels, StringComparer.Ordinal);
        }
    }

    public void SetWorkspace(string? workspaceId)
    {
        lock (_gate)
        {
            _workspaceId = workspaceId;
        }
    }

    public string? WorkspaceId
    {
        get
        {
            lock (_gate)
            {
                return _workspaceId;
            }
        }
    }

    /// <summary>Pane einer Workflow-Sitzung (eben gesplittet oder nach Neustart wiedergefunden).</summary>
    public void AddPane(string paneId, string id)
    {
        lock (_gate)
        {
            _panes[paneId] = id;
        }
    }

    public void RemovePane(string paneId)
    {
        lock (_gate)
        {
            _panes.Remove(paneId);
        }
    }

    public void SetPrompt(string id, string text)
    {
        lock (_gate)
        {
            _prompts[id] = text;
        }
    }

    public void ClearPrompt(string id)
    {
        lock (_gate)
        {
            _prompts.Remove(id);
        }
    }

    public bool OwnsPane(string paneId)
    {
        lock (_gate)
        {
            return _panes.ContainsKey(paneId);
        }
    }

    // ---- Prüfungen je Methode ----

    internal bool CreateWorkspaceAllowed(IReadOnlyDictionary<string, object?> p)
    {
        if (!HerdrMethods.Keys(p, "label", "cwd", "focus") || p["label"] is not WorkspaceLabel || p["focus"] is not false
            || p["cwd"] is not string cwd || !string.Equals(cwd, Root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        lock (_gate)
        {
            return _labels is not null && !_labels.Contains(WorkspaceLabel);
        }
    }

    internal bool SplitAllowed(IReadOnlyDictionary<string, object?> p)
    {
        if (!HerdrMethods.Keys(p, "workspace_id", "direction", "focus", "cwd", "env") || p["direction"] is not "right" || p["focus"] is not false
            || p["workspace_id"] is not string ws || p["cwd"] is not string cwd || p["env"] is not IReadOnlyDictionary<string, string> env)
        {
            return false;
        }

        if (env.Count != 1 || !env.TryGetValue(EnvName, out var value) || value != EnvValue)
        {
            return false;
        }

        lock (_gate)
        {
            if (_workspaceId is null || ws != _workspaceId)
            {
                return false;
            }
        }

        var prefix = Root + Sep + "projects" + Sep;
        return cwd.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && IsValidId(cwd[prefix.Length..]) && _cwdValid(cwd);
    }

    internal bool StartAllowed(string name, string kind, string paneId, string[] args)
    {
        if (kind != "claude" || !name.EndsWith(AgentSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        var id = name[..^AgentSuffix.Length];
        if (!IsValidId(id) || args.Length != 9 || !Models.Contains(args[1]))
        {
            return false;
        }

        lock (_gate)
        {
            if (!_panes.TryGetValue(paneId, out var owner) || owner != id)
            {
                return false;
            }
        }

        return AnnahmeArgs(args[1], id).SequenceEqual(args, StringComparer.Ordinal);
    }

    internal bool PromptAllowed(string target, string text)
    {
        if (!target.EndsWith(AgentSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        var id = target[..^AgentSuffix.Length];
        lock (_gate)
        {
            return IsValidId(id) && _panes.ContainsValue(id) && _prompts.TryGetValue(id, out var expected)
                && string.Equals(expected, text, StringComparison.Ordinal);
        }
    }
}
