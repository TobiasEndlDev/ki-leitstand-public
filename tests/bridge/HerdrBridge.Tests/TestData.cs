using HerdrBridge.Herdr;

namespace HerdrBridge.Tests;

/// <summary>Bausteine für Snapshots in Unit-Tests.</summary>
internal static class TestData
{
    public static readonly DateTimeOffset T0 = new(2026, 10, 28, 13, 0, 0, TimeSpan.Zero);

    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    public static SessionSnapshot LoadFixtureSnapshot()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(FixturePath("snapshot-start.json")));
        return HerdrJson.Deserialize<SessionSnapshot>(doc.RootElement);
    }

    public sealed class SnapshotBuilder
    {
        private readonly SessionSnapshot _s = new() { Version = "test", Protocol = 22 };

        public SnapshotBuilder Workspace(string id, string label)
        {
            _s.Workspaces.Add(new WorkspaceInfo { WorkspaceId = id, Label = label, Number = _s.Workspaces.Count + 1 });
            return this;
        }

        public SnapshotBuilder Tab(string id, string workspaceId, int number)
        {
            _s.Tabs.Add(new TabInfo { TabId = id, WorkspaceId = workspaceId, Number = number });
            return this;
        }

        public SnapshotBuilder Pane(string paneId, string? agent, string status, string? label = null, string? name = null, string? title = null)
        {
            var ws = paneId.Split(':')[0];
            var tab = _s.Tabs.FirstOrDefault(t => t.WorkspaceId == ws)?.TabId ?? ws + ":t1";
            return PaneInTab(paneId, tab, agent, status, label, name, title);
        }

        public SnapshotBuilder PaneInTab(string paneId, string tabId, string? agent, string status, string? label = null, string? name = null, string? title = null)
        {
            var ws = paneId.Split(':')[0];
            _s.Panes.Add(new PaneInfo
            {
                PaneId = paneId, WorkspaceId = ws, TabId = tabId, Agent = agent, AgentStatus = status, Label = label,
                TerminalTitleStripped = title,
            });
            if (agent is not null)
            {
                _s.Agents.Add(new AgentInfo
                {
                    PaneId = paneId, WorkspaceId = ws, TabId = tabId, Agent = agent, AgentStatus = status, Name = name,
                    TerminalTitleStripped = title,
                });
            }

            return this;
        }

        public SessionSnapshot Build() => _s;
    }
}
