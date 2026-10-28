using System.Globalization;
using HerdrBridge.Core;
using HerdrBridge.Herdr;

namespace HerdrBridge.Agents;

/// <summary>
/// Hält den gespiegelten Herdr-Zustand. Nicht threadsicher: wird nur von <see cref="HerdrMonitor"/> benutzt.
/// </summary>
public sealed class AgentTracker
{
    public const int WorkspaceMaxLength = 64;
    public const int LabelMaxLength = 64;
    public const int AgentMaxLength = 32;
    public const int TitleMaxLength = 120;

    private sealed class PaneRecord
    {
        public required string PaneId { get; init; }
        public string WorkspaceId { get; set; } = "";
        public string TabId { get; set; } = "";
        public string? Label { get; set; }
        public string? Name { get; set; }
        public string? Agent { get; set; }
        public AgentState Status { get; set; } = AgentState.Unknown;
        public string? Title { get; set; }
        public DateTimeOffset Since { get; set; }
        public bool SinceExact { get; set; }

        public bool HasAgent => !string.IsNullOrWhiteSpace(Agent);
    }

    private readonly Dictionary<string, PaneRecord> _panes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _workspaceLabels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _tabNumbers = new(StringComparer.Ordinal);

    /// <summary>Ob schon ein vollständiger Abgleich durchlief (vorher wird nichts veröffentlicht).</summary>
    public bool HasSnapshot { get; private set; }

    /// <summary>Alle bekannten Pane-IDs (auch ohne Agent) – Grundlage für die Abos je Pane.</summary>
    public IReadOnlyCollection<string> PaneIds => _panes.Keys;

    public bool KnowsWorkspace(string workspaceId) => _workspaceLabels.ContainsKey(workspaceId);

    /// <summary>Ersetzt den Zustand vollständig (nicht zusammenführen, Vertrag §5.5).</summary>
    public IReadOnlyList<AgentTransition> ApplySnapshot(SessionSnapshot snapshot, DateTimeOffset now)
    {
        var before = BuildAllViews().ToDictionary(v => v.Id, StringComparer.Ordinal);

        _panes.Clear();
        _workspaceLabels.Clear();
        _tabNumbers.Clear();

        foreach (var ws in snapshot.Workspaces)
        {
            _workspaceLabels[ws.WorkspaceId] = ws.Label;
        }

        foreach (var tab in snapshot.Tabs)
        {
            _tabNumbers[tab.TabId] = tab.Number;
        }

        foreach (var pane in snapshot.Panes)
        {
            var record = new PaneRecord { PaneId = pane.PaneId };
            CopyPane(record, pane);
            _panes[pane.PaneId] = record;
        }

        // agents[] liefert den Agentennamen (Stufe 2); Panes ohne Eintrag in panes[] werden ergänzt.
        foreach (var agent in snapshot.Agents)
        {
            if (!_panes.TryGetValue(agent.PaneId, out var record))
            {
                record = new PaneRecord
                {
                    PaneId = agent.PaneId,
                    WorkspaceId = agent.WorkspaceId,
                    TabId = agent.TabId,
                    Status = AgentStates.Parse(agent.AgentStatus),
                    Title = agent.TerminalTitleStripped,
                };
                _panes[agent.PaneId] = record;
            }

            record.Name = agent.Name;
            if (!record.HasAgent)
            {
                record.Agent = agent.Agent;
            }
        }

        // since/since_exact: über die externe ID mit dem bisherigen Stand abgleichen.
        var transitions = new List<AgentTransition>();
        var ids = ComputeIds();
        foreach (var record in _panes.Values.Where(r => r.HasAgent))
        {
            var (id, _, _) = ids[record.PaneId];
            if (before.TryGetValue(id, out var old) && old.Status == record.Status)
            {
                record.Since = old.Since;
                record.SinceExact = old.SinceExact;
                continue;
            }

            // Zustand beim Abgleich vorgefunden: Zeitpunkt unbekannt → since = jetzt, nicht exakt.
            record.Since = now;
            record.SinceExact = false;
            transitions.Add(new AgentTransition(ToView(record, ids), before.TryGetValue(id, out var prev) ? prev.Status : null,
                TransitionSources.Resync));
        }

        HasSnapshot = true;
        return transitions;
    }

    /// <summary><c>pane.agent_status_changed</c> aus dem Abonnement.</summary>
    public AgentTransition? ApplyStatusEvent(PaneAgentStatusChangedEvent ev, DateTimeOffset now)
    {
        if (!_panes.TryGetValue(ev.PaneId, out var record))
        {
            return null;
        }

        var status = AgentStates.Parse(ev.AgentStatus);
        if (!record.HasAgent)
        {
            // Pane ohne erkannten Agenten: Zustand merken, aber nicht als Agent führen
            // (Agent-Erkennung kommt über pane_agent_detected / PaneInfo).
            record.Status = status;
            return null;
        }

        return SetStatus(record, status, now, exact: true, TransitionSources.Event);
    }

    /// <summary>PaneInfo aus <c>pane_created</c>, <c>pane_updated</c> oder <c>pane.get</c>.</summary>
    public AgentTransition? ApplyPaneInfo(PaneInfo pane, DateTimeOffset now, string source)
    {
        var exact = source == TransitionSources.Event;
        if (_panes.TryGetValue(pane.PaneId, out var existing) && existing.HasAgent
            && string.Equals(existing.Agent, pane.Agent, StringComparison.Ordinal))
        {
            // Bekannter Agent: Metadaten übernehmen, Status als möglichen Übergang behandeln.
            existing.WorkspaceId = pane.WorkspaceId;
            existing.TabId = pane.TabId;
            existing.Label = pane.Label;
            existing.Title = pane.TerminalTitleStripped;
            return SetStatus(existing, AgentStates.Parse(pane.AgentStatus), now, exact, source);
        }

        var record = existing ?? new PaneRecord { PaneId = pane.PaneId };
        _panes[pane.PaneId] = record;
        CopyPane(record, pane);
        record.Name = null;
        if (!record.HasAgent)
        {
            return null;
        }

        // Neu erkannter (oder ersetzter) Agent.
        record.Since = now;
        record.SinceExact = exact;
        return new AgentTransition(ToView(record, ComputeIds()), null, source);
    }

    /// <summary>Agentenname aus <c>agent.get</c> (Stufe 2 der ID).</summary>
    public void ApplyAgentName(string paneId, string? name)
    {
        if (_panes.TryGetValue(paneId, out var record))
        {
            record.Name = name;
        }
    }

    public void ApplyAgentReleased(string paneId)
    {
        if (_panes.TryGetValue(paneId, out var record))
        {
            record.Agent = null;
            record.Name = null;
        }
    }

    public void ApplyPaneClosed(string paneId) => _panes.Remove(paneId);

    public void ApplyWorkspace(string workspaceId, string label) => _workspaceLabels[workspaceId] = label;

    public void ApplyWorkspaceClosed(string workspaceId)
    {
        _workspaceLabels.Remove(workspaceId);
        foreach (var paneId in _panes.Values.Where(p => p.WorkspaceId == workspaceId).Select(p => p.PaneId).ToList())
        {
            _panes.Remove(paneId);
        }
    }

    public void ApplyTab(string tabId, int number) => _tabNumbers[tabId] = number;

    public void ApplyTabClosed(string tabId)
    {
        _tabNumbers.Remove(tabId);
        foreach (var paneId in _panes.Values.Where(p => p.TabId == tabId).Select(p => p.PaneId).ToList())
        {
            _panes.Remove(paneId);
        }
    }

    /// <summary>Alle erkannten Agenten, sortiert nach §5.4.</summary>
    public IReadOnlyList<AgentView> BuildAllViews()
    {
        var ids = ComputeIds();
        return _panes.Values
            .Where(r => r.HasAgent)
            .Select(r => ToView(r, ids))
            .OrderBy(v => v.Status.SortRank())
            .ThenBy(v => v.Since)
            .ThenBy(v => v.Id, StringComparer.Ordinal)
            .ToList();
    }

    private AgentTransition? SetStatus(PaneRecord record, AgentState status, DateTimeOffset now, bool exact, string source)
    {
        if (record.Status == status)
        {
            return null;
        }

        var previous = record.Status;
        record.Status = status;
        record.Since = now;
        record.SinceExact = exact;
        return new AgentTransition(ToView(record, ComputeIds()), previous, source);
    }

    private static void CopyPane(PaneRecord record, PaneInfo pane)
    {
        record.WorkspaceId = pane.WorkspaceId;
        record.TabId = pane.TabId;
        record.Label = pane.Label;
        record.Agent = pane.Agent;
        record.Status = AgentStates.Parse(pane.AgentStatus);
        record.Title = pane.TerminalTitleStripped;
    }

    private AgentView ToView(PaneRecord record, IReadOnlyDictionary<string, (string Id, bool Stable, string Display)> ids)
    {
        var (id, stable, display) = ids[record.PaneId];
        var workspace = _workspaceLabels.TryGetValue(record.WorkspaceId, out var wsLabel) ? wsLabel : null;
        return new AgentView(
            record.PaneId,
            id,
            stable,
            ForeignText.Clean(workspace, WorkspaceMaxLength) ?? IdNormalizer.EmptyPart,
            ForeignText.Clean(display, LabelMaxLength) ?? IdNormalizer.EmptyPart,
            ForeignText.Clean(record.Agent, AgentMaxLength),
            record.Status,
            record.Since,
            record.SinceExact,
            ForeignText.Clean(record.Title, TitleMaxLength));
    }

    /// <summary>Stabile IDs nach §5.2 inkl. Kollisionsauflösung mit <c>~2</c>, <c>~3</c> …</summary>
    private Dictionary<string, (string Id, bool Stable, string Display)> ComputeIds()
    {
        var candidates = new List<(PaneRecord Record, string BaseId, bool Stable, string Display, int Tab, int Pane)>();
        foreach (var record in _panes.Values.Where(r => r.HasAgent))
        {
            var workspace = _workspaceLabels.TryGetValue(record.WorkspaceId, out var wsLabel) ? wsLabel : null;
            var tab = TabNumber(record.TabId);
            string display;
            bool stable;
            if (!string.IsNullOrWhiteSpace(record.Label))
            {
                display = record.Label!;
                stable = true;
            }
            else if (!string.IsNullOrWhiteSpace(record.Name))
            {
                display = record.Name!;
                stable = true;
            }
            else
            {
                display = $"{record.Agent}-t{tab.ToString(CultureInfo.InvariantCulture)}";
                stable = false;
            }

            var baseId = IdNormalizer.Normalize(workspace) + "/" + IdNormalizer.Normalize(display);
            candidates.Add((record, baseId, stable, display, tab, PaneNumber(record.PaneId)));
        }

        var result = new Dictionary<string, (string, bool, string)>(StringComparer.Ordinal);
        foreach (var group in candidates.GroupBy(c => c.BaseId, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderBy(c => c.Tab)
                .ThenBy(c => c.Pane)
                .ThenBy(c => c.Record.PaneId, StringComparer.Ordinal)
                .ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var c = ordered[i];
                result[c.Record.PaneId] = i == 0
                    ? (c.BaseId, c.Stable, c.Display)
                    : ($"{c.BaseId}~{(i + 1).ToString(CultureInfo.InvariantCulture)}", false, c.Display);
            }
        }

        return result;
    }

    private int TabNumber(string tabId)
    {
        if (_tabNumbers.TryGetValue(tabId, out var number))
        {
            return number;
        }

        return ParseSuffixNumber(tabId, ":t");
    }

    private static int PaneNumber(string paneId) => ParseSuffixNumber(paneId, ":p");

    private static int ParseSuffixNumber(string id, string marker)
    {
        var idx = id.LastIndexOf(marker, StringComparison.Ordinal);
        if (idx >= 0 && int.TryParse(id.AsSpan(idx + marker.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            return n;
        }

        return int.MaxValue;
    }
}
