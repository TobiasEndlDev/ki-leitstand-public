using System;
using System.Collections.Generic;
using System.Linq;

namespace HerdrBridge.Herdr;

/// <summary>Aufruf einer Methode außerhalb der Allowlist.</summary>
public sealed class HerdrMethodNotAllowedException(string method)
    : InvalidOperationException($"Herdr-Methode '{method}' ist nicht erlaubt (Allowlist mqtt-v1 §14.5)");

/// <summary>
/// Allowlist der Herdr-Methoden (umgezogen nach HerdrBridge.Rules, briefing-workflow Ä6). Lesend (Phase 3): sieben Methoden
/// ohne Argumentprüfung. Schreibend (Phase 4, mqtt-v1 §14.5): vier Methoden, jeweils mit fester Argumentprüfung gegen die
/// <see cref="MutationPolicy"/> (aus jobs.yaml). Workflow (workflow-v1 §5.5): <c>workspace.create</c>, <c>pane.close</c> und
/// Sonderfälle von <c>pane.split</c>, <c>agent.start</c>, <c>agent.prompt</c> nur gegen die <see cref="WorkflowPolicy"/>.
/// Alles andere wirft <see cref="HerdrMethodNotAllowedException"/>, bevor etwas an Herdr gesendet wird.
/// </summary>
public static class HerdrMethods
{
    public const string SessionSnapshot = "session.snapshot";
    public const string EventsSubscribe = "events.subscribe";
    public const string AgentList = "agent.list";
    public const string AgentGet = "agent.get";
    public const string WorkspaceList = "workspace.list";
    public const string PaneList = "pane.list";
    public const string PaneGet = "pane.get";

    public const string AgentSendKeys = "agent.send_keys";
    public const string AgentPrompt = "agent.prompt";
    public const string PaneSplit = "pane.split";
    public const string AgentStart = "agent.start";

    // workflow-v1 §5.5
    public const string WorkspaceCreate = "workspace.create";
    public const string PaneClose = "pane.close";

    /// <summary>Lesend, aber nur geprüft: source visible, ≤ 40 Zeilen (approval-v1 §10.1, Vertrauensdialog).</summary>
    public const string AgentRead = "agent.read";
    public const int AgentReadMaxLines = 40;

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        SessionSnapshot, EventsSubscribe, AgentList, AgentGet, WorkspaceList, PaneList, PaneGet,
    };

    public static readonly IReadOnlySet<string> Mutating = new HashSet<string>(StringComparer.Ordinal)
    {
        AgentSendKeys, AgentPrompt, PaneSplit, AgentStart, AgentRead, WorkspaceCreate, PaneClose,
    };

    /// <summary>Nur lesende Methoden (Phase-3-Pfad).</summary>
    public static void EnsureAllowed(string method)
    {
        if (!Allowed.Contains(method))
        {
            throw new HerdrMethodNotAllowedException(method);
        }
    }

    /// <summary>Lesend ohne Prüfung, schreibend nur mit passenden Argumenten.</summary>
    /// <param name="promptCheck">Phase 5 (mqtt-v1 §15.5): ersetzt die Prompt-Prüfung (Ziel, Text); null = nur Job-Prompts.</param>
    /// <param name="workflow">workflow-v1 §5.5: zusätzliche Regeln der Annahme-Sitzungen; null = keine Workflow-Aufrufe.</param>
    public static void EnsureAllowed(string method, object parameters, MutationPolicy policy, Func<string, string, bool>? promptCheck = null,
        WorkflowPolicy? workflow = null)
    {
        if (Allowed.Contains(method))
        {
            return;
        }

        if (!Mutating.Contains(method) || parameters is not IReadOnlyDictionary<string, object?> p)
        {
            throw new HerdrMethodNotAllowedException(method);
        }

        var ok = method switch
        {
            AgentSendKeys => Keys(p, "target", "keys") && NonEmpty(p, "target")
                && p["keys"] is string[] { Length: 1 } keys && keys[0] == "esc",
            AgentPrompt => Keys(p, "target", "text") && NonEmpty(p, "target")
                && p["text"] is string text
                && ((workflow?.PromptAllowed((string)p["target"]!, text) ?? false)
                    || (promptCheck?.Invoke((string)p["target"]!, text) ?? policy.Prompts.Contains(text))),
            PaneSplit => p.ContainsKey("env")
                ? workflow?.SplitAllowed(p) ?? false
                : Keys(p, "workspace_id", "direction", "focus", "cwd") && NonEmpty(p, "workspace_id")
                    && p["direction"] is "right" && p["focus"] is false
                    && p["cwd"] is string cwd && policy.Workdirs.Contains(cwd)
                    && policy.SplitTarget is { } split && split.WorkspaceId == (string)p["workspace_id"]! && split.Workdir == cwd,
            AgentStart => Keys(p, "name", "kind", "pane_id", "args", "timeout_ms") && NonEmpty(p, "pane_id")
                && p["name"] is string name && p["kind"] is string kind && p["args"] is string[] args
                && p["timeout_ms"] is long
                && (policy.Starts.Any(s => s.Name == name && s.Kind == kind && s.Args.SequenceEqual(args, StringComparer.Ordinal))
                    || (workflow?.StartAllowed(name, kind, (string)p["pane_id"]!, args) ?? false)),
            AgentRead => Keys(p, "target", "source", "lines") && NonEmpty(p, "target") && p["source"] is "visible"
                && p["lines"] is long lines && lines is > 0 and <= AgentReadMaxLines,
            WorkspaceCreate => workflow?.CreateWorkspaceAllowed(p) ?? false,
            PaneClose => Keys(p, "pane_id") && p["pane_id"] is string closeId && (workflow?.OwnsPane(closeId) ?? false),
            _ => false,
        };

        if (!ok)
        {
            throw new HerdrMethodNotAllowedException(method + " (Argumente nicht erlaubt)");
        }
    }

    internal static bool Keys(IReadOnlyDictionary<string, object?> p, params string[] keys) =>
        p.Count == keys.Length && keys.All(p.ContainsKey);

    internal static bool NonEmpty(IReadOnlyDictionary<string, object?> p, string key) =>
        p[key] is string s && s.Length is > 0 and <= 64;
}

/// <summary>Erlaubte Starts: Agentenname, Art und Argumente genau wie in jobs.yaml.</summary>
public sealed record AgentStartSpec(string Name, string Kind, IReadOnlyList<string> Args);

/// <summary>Ziel eines laufenden Auftrags: nur dieser Workspace und Arbeitsordner dürfen geteilt werden (mqtt-v1 §14.7.4, N-1).</summary>
public sealed record SplitTarget(string WorkspaceId, string Workdir);

/// <summary>Was schreibende Herdr-Aufrufe dürfen – abgeleitet aus jobs.yaml (leer = nur lesend).</summary>
public sealed record MutationPolicy(IReadOnlySet<string> Prompts, IReadOnlySet<string> Workdirs, IReadOnlyList<AgentStartSpec> Starts,
    SplitTarget? SplitTarget = null)
{
    public static readonly MutationPolicy ReadOnly = new(new HashSet<string>(), new HashSet<string>(), []);
}
