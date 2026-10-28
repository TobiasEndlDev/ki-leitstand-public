using System.Text.Json;
using System.Text.Json.Nodes;
using HerdrBridge.Agents;
using HerdrBridge.Config;
using HerdrBridge.Herdr;
using HerdrBridge.Mqtt;
using HerdrBridge.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace HerdrBridge.Tests;

/// <summary>Replay-Integrationstests: echter Herdr-Client und Monitor gegen einen Fake-Herdr über Named Pipe.</summary>
public class HerdrReplayTests : IAsyncLifetime
{
    private readonly FakeHerdrServer _server = FakeHerdrServer.FromFixture();
    private readonly CaptureSink _sink = new();
    private readonly CancellationTokenSource _cts = new();
    private BridgeHub _hub = null!;
    private HerdrMonitor _monitor = null!;
    private Task? _agentsLoop;

    private HerdrConfig Config { get; } = new() { ExpectedProtocol = 22, ResyncIntervalSeconds = 600, RequestTimeoutSeconds = 2, MaxBackoffSeconds = 1 };

    public Task InitializeAsync()
    {
        _server.Start();
        return Task.CompletedTask;
    }

    private async Task StartBridgeAsync()
    {
        var agentsConfig = new AgentsConfig();
        _hub = new BridgeHub(TimeProvider.System, agentsConfig, Config.ExpectedProtocol, "test", NullLogger<BridgeHub>.Instance);
        await _hub.AttachAsync(_sink, CancellationToken.None);
        var client = new HerdrClient(new FakeServerTransport(_server), TimeSpan.FromSeconds(Config.RequestTimeoutSeconds));
        _monitor = new HerdrMonitor(client, new AgentTracker(), _hub, Config, agentsConfig, TimeProvider.System, NullLogger<HerdrMonitor>.Instance);
        _agentsLoop = _hub.RunAgentsLoopAsync(_cts.Token);
        await _monitor.StartAsync(_cts.Token);
    }

    private Task<Published> WaitHerdrOnline(int skip = 0) =>
        _sink.WaitForAsync(m => m.Topic == Topics.HerdrLink && m.Payload == Topics.Online, skip: skip);

    private Task<Published> WaitEvent(string topic, Func<JsonElement, bool> match) =>
        _sink.WaitForAsync(m => m.Topic == topic && match(m.Json));

    private Task<Published> WaitAgents(Func<JsonElement, bool> match) =>
        _sink.WaitForAsync(m => m.Topic == Topics.StateAgents && match(m.Json));

    private static JsonElement AgentById(JsonElement state, string id) =>
        state.GetProperty("agents").EnumerateArray().Single(a => a.GetProperty("id").GetString() == id);

    private int IndexOf(Published p) => _sink.Messages.ToList().FindIndex(m => ReferenceEquals(m, p) || m == p);

    [Fact]
    public async Task Start_OrderIsOffline_Agents_Online_ThenResyncEvents()
    {
        await StartBridgeAsync();
        var online = await WaitHerdrOnline();
        var messages = _sink.Messages.ToList();
        var onlineIdx = messages.IndexOf(online);
        var agentsIdx = messages.FindIndex(m => m.Topic == Topics.StateAgents);
        var offlineIdx = messages.FindIndex(m => m.Topic == Topics.HerdrLink && m.Payload == Topics.Offline);
        Assert.True(offlineIdx >= 0 && offlineIdx < agentsIdx && agentsIdx < onlineIdx, "offline → agents → online");

        var state = messages[agentsIdx].Json;
        Assert.Equal(3, state.GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal(1, state.GetProperty("counts").GetProperty("blocked").GetInt32());
        var helper = AgentById(state, "leitstand-bau/helper");
        Assert.False(helper.GetProperty("since_exact").GetBoolean());
        Assert.Equal("blocked", state.GetProperty("agents")[0].GetProperty("status").GetString());

        var info = messages.Last(m => m.Topic == Topics.Info && m.Json.GetProperty("last_resync_reason").ValueKind == JsonValueKind.String).Json;
        Assert.Equal("start", info.GetProperty("last_resync_reason").GetString());
        Assert.Equal(22, info.GetProperty("herdr_protocol").GetInt32());

        var ev = await WaitEvent(Topics.EventAgentBlocked, e => e.GetProperty("id").GetString() == "leitstand-bau/helper");
        Assert.Equal(JsonValueKind.Null, ev.Json.GetProperty("previous").ValueKind);
        Assert.Equal("resync", ev.Json.GetProperty("source").GetString());
        Assert.False(ev.Retain);
        Assert.True(messages.IndexOf(online) < IndexOf(ev), "Ereignis nach online");
    }

    [Fact]
    public async Task Replay_LiveEvents_UpdateStateWithinOneSecond_AndEmitTransitions()
    {
        await StartBridgeAsync();
        await WaitHerdrOnline();

        foreach (var line in File.ReadAllLines(TestData.FixturePath("events-live.ndjson")))
        {
            using var doc = JsonDocument.Parse(line);
            var data = doc.RootElement.GetProperty("data");
            var paneId = data.GetProperty("pane_id").GetString()!;
            var status = data.GetProperty("agent_status").GetString()!;
            var sent = DateTime.UtcNow;
            await _server.SetStatusAsync(paneId, status);

            var id = paneId switch { "w4:p1" => "leitstand-bau/lead", "w4:p2" => "leitstand-bau/worker", _ => "leitstand-bau/helper" };
            var update = await WaitAgents(s => AgentById(s, id).GetProperty("status").GetString() == status);
            Assert.True(update.At - sent < TimeSpan.FromSeconds(1), $"Zustand nach {(update.At - sent).TotalMilliseconds} ms");
            Assert.True(AgentById(update.Json, id).GetProperty("since_exact").GetBoolean());
        }

        var blocked = await WaitEvent(Topics.EventAgentBlocked, e => e.GetProperty("id").GetString() == "leitstand-bau/lead");
        Assert.Equal("working", blocked.Json.GetProperty("previous").GetString());
        Assert.Equal("event", blocked.Json.GetProperty("source").GetString());

        var done = await WaitEvent(Topics.EventAgentDone, e => e.GetProperty("id").GetString() == "leitstand-bau/worker");
        Assert.Equal("working", done.Json.GetProperty("previous").GetString());

        var last = _sink.Messages.Last(m => m.Topic == Topics.StateAgents).Json;
        Assert.False(AgentById(last, "leitstand-bau/worker").GetProperty("seen").GetBoolean());
        // Keine Ereignisse für Übergänge nach idle/working
        Assert.DoesNotContain(_sink.Messages, m => m.Topic.StartsWith("herdr/event/", StringComparison.Ordinal)
            && m.Json.GetProperty("status").GetString() is "idle" or "working");
    }

    [Fact]
    public async Task Throttle_SameEventWithin5s_IsSentOnce()
    {
        await StartBridgeAsync();
        await WaitHerdrOnline();
        await _server.SetStatusAsync("w4:p1", "blocked");
        await WaitEvent(Topics.EventAgentBlocked, e => e.GetProperty("id").GetString() == "leitstand-bau/lead");
        await _server.SetStatusAsync("w4:p1", "working");
        await WaitAgents(s => AgentById(s, "leitstand-bau/lead").GetProperty("status").GetString() == "working");
        await _server.SetStatusAsync("w4:p1", "blocked");
        await WaitAgents(s => AgentById(s, "leitstand-bau/lead").GetProperty("status").GetString() == "blocked");
        await Task.Delay(300);
        Assert.Single(_sink.Messages, m => m.Topic == Topics.EventAgentBlocked && m.Json.GetProperty("id").GetString() == "leitstand-bau/lead");
    }

    [Fact]
    public async Task EventsLost_TriggersFullResync_WithResyncSource()
    {
        await StartBridgeAsync();
        await WaitHerdrOnline();

        // Zustandswechsel, dessen Ereignis verloren geht
        await _server.SetStatusAsync("w4:p2", "blocked", emit: false);
        _sink.Clear();
        await _server.SendEventsLostAsync();

        var online = await WaitHerdrOnline();
        var messages = _sink.Messages.ToList();
        var offlineIdx = messages.FindIndex(m => m.Topic == Topics.HerdrLink && m.Payload == Topics.Offline);
        Assert.True(offlineIdx >= 0 && offlineIdx < messages.IndexOf(online), "während des Abgleichs offline");

        var info = await _sink.WaitForAsync(m => m.Topic == Topics.Info && m.Json.GetProperty("last_resync_reason").GetString() == "events_lost");
        Assert.NotNull(info);
        var ev = await WaitEvent(Topics.EventAgentBlocked, e => e.GetProperty("id").GetString() == "leitstand-bau/worker");
        Assert.Equal("resync", ev.Json.GetProperty("source").GetString());
        Assert.Equal("working", ev.Json.GetProperty("previous").GetString());
        var state = messages.Last(m => m.Topic == Topics.StateAgents).Json;
        Assert.False(AgentById(state, "leitstand-bau/worker").GetProperty("since_exact").GetBoolean());
        Assert.Equal(1, _server.SubscriberCount);
    }

    [Fact]
    public async Task HerdrRestart_GoesOffline_ThenResyncsWithReasonHerdrRestart()
    {
        await StartBridgeAsync();
        await WaitHerdrOnline();
        _sink.Clear();

        await _server.StopAsync();
        await _sink.WaitForAsync(m => m.Topic == Topics.HerdrLink && m.Payload == Topics.Offline);
        await Task.Delay(600);
        await _server.RestartAsync(snap =>
        {
            foreach (var key in new[] { "panes", "agents" })
            {
                foreach (var n in snap[key]!.AsArray().Where(n => n!["pane_id"]!.GetValue<string>() == "w4:p1"))
                {
                    n!["agent_status"] = "done";
                }
            }
        });

        await WaitHerdrOnline();
        var info = await _sink.WaitForAsync(m => m.Topic == Topics.Info && m.Json.GetProperty("last_resync_reason").GetString() == "herdr_restart");
        Assert.NotNull(info);
        var ev = await WaitEvent(Topics.EventAgentDone, e => e.GetProperty("id").GetString() == "leitstand-bau/lead");
        Assert.Equal("resync", ev.Json.GetProperty("source").GetString());
        Assert.Equal("idle", ev.Json.GetProperty("previous").GetString());
    }

    [Fact]
    public async Task Reconnect_WithoutRestart_HasReasonReconnect()
    {
        await StartBridgeAsync();
        await WaitHerdrOnline();
        _sink.Clear();

        // Nur die Abo-Verbindung bricht ab, Server-Instanz bleibt gleich.
        await _server.StopAsync();
        await Task.Delay(300);
        _server.Start();

        await _sink.WaitForAsync(m => m.Topic == Topics.Info && m.Json.GetProperty("last_resync_reason").GetString() == "reconnect");
    }

    [Fact]
    public async Task ProtocolMismatch_KeepsHerdrOffline()
    {
        _server.MutateSnapshot(s => s["protocol"] = 23);
        await StartBridgeAsync();

        var info = await _sink.WaitForAsync(m => m.Topic == Topics.Info
            && m.Json.GetProperty("last_resync_reason").ValueKind == JsonValueKind.String
            && m.Json.GetProperty("last_resync_reason").GetString() == "protocol_mismatch");
        Assert.Equal(23, info.Json.GetProperty("herdr_protocol").GetInt32());
        Assert.Equal(22, info.Json.GetProperty("herdr_protocol_expected").GetInt32());
        await Task.Delay(500);
        Assert.DoesNotContain(_sink.Messages, m => m.Topic == Topics.HerdrLink && m.Payload == Topics.Online);
        Assert.DoesNotContain(_sink.Messages, m => m.Topic == Topics.StateAgents);
        Assert.DoesNotContain(_server.Methods, m => m == "events.subscribe");
    }

    [Fact]
    public async Task NewPane_IsSubscribed_AndItsEventsArrive()
    {
        await StartBridgeAsync();
        await WaitHerdrOnline();

        var newPane = new JsonObject
        {
            ["pane_id"] = "w4:p4", ["terminal_id"] = "term_0008", ["workspace_id"] = "w4", ["tab_id"] = "w4:t1", ["focused"] = false,
            ["agent_status"] = "blocked", ["agent"] = "codex", ["label"] = "Neuer Pane", ["revision"] = 0,
        };
        _server.MutateSnapshot(s =>
        {
            s["panes"]!.AsArray().Add(newPane.DeepClone());
            s["agents"]!.AsArray().Add(new JsonObject
            {
                ["pane_id"] = "w4:p4", ["terminal_id"] = "term_0008", ["workspace_id"] = "w4", ["tab_id"] = "w4:t1",
                ["focused"] = false, ["agent_status"] = "blocked", ["agent"] = "codex", ["revision"] = 0,
            });
        });
        await _server.BroadcastAsync(new JsonObject
        {
            ["data"] = new JsonObject { ["pane"] = newPane.DeepClone(), ["type"] = "pane_created" },
            ["event"] = "pane_created",
        }.ToJsonString());

        var ev = await WaitEvent(Topics.EventAgentBlocked, e => e.GetProperty("id").GetString() == "leitstand-bau/neuer-pane");
        Assert.Equal(JsonValueKind.Null, ev.Json.GetProperty("previous").ValueKind);
        Assert.Equal("event", ev.Json.GetProperty("source").GetString());
        Assert.Contains(_server.SubscriptionRequests, r => r.Contains("w4:p4"));

        await _server.SetStatusAsync("w4:p4", "working");
        await WaitAgents(s => s.GetProperty("agents").EnumerateArray()
            .Any(a => a.GetProperty("id").GetString() == "leitstand-bau/neuer-pane" && a.GetProperty("status").GetString() == "working"));
    }

    [Fact]
    public async Task PaneClosed_RemovesAgent()
    {
        await StartBridgeAsync();
        await WaitHerdrOnline();
        _server.MutateSnapshot(s =>
        {
            foreach (var key in new[] { "panes", "agents" })
            {
                var arr = s[key]!.AsArray();
                arr.Remove(arr.First(n => n!["pane_id"]!.GetValue<string>() == "w4:p2"));
            }
        });
        await _server.BroadcastAsync("""{"data":{"pane_id":"w4:p2","type":"pane_closed","workspace_id":"w4"},"event":"pane_closed"}""");
        await WaitAgents(s => s.GetProperty("counts").GetProperty("total").GetInt32() == 2);
    }

    [Fact]
    public async Task PeriodicResync_StaysOnline_KeepsSubscription_ReplacesState()
    {
        Config.ResyncIntervalSeconds = 2;
        await StartBridgeAsync();
        await WaitHerdrOnline();
        var subscriptionsBefore = _server.SubscriptionRequests.Count;
        _sink.Clear();

        // Wechsel ohne Ereignis: nur der periodische Abgleich kann ihn finden.
        await _server.SetStatusAsync("w4:p1", "blocked", emit: false);

        await _sink.WaitForAsync(m => m.Topic == Topics.Info && m.Json.GetProperty("last_resync_reason").GetString() == "periodic",
            TimeSpan.FromSeconds(8));
        var ev = await WaitEvent(Topics.EventAgentBlocked, e => e.GetProperty("id").GetString() == "leitstand-bau/lead");
        Assert.Equal("resync", ev.Json.GetProperty("source").GetString());
        await WaitAgents(s => AgentById(s, "leitstand-bau/lead").GetProperty("status").GetString() == "blocked");

        // Vertrag v1.0.1 §5.5: keine offline-Phase, kein neues Abo, Ereignisse kommen weiter an.
        Assert.DoesNotContain(_sink.Messages, m => m.Topic == Topics.HerdrLink);
        Assert.Equal(subscriptionsBefore, _server.SubscriptionRequests.Count);
        Assert.Equal(1, _server.SubscriberCount);
        await _server.SetStatusAsync("w4:p2", "done");
        await WaitEvent(Topics.EventAgentDone, e => e.GetProperty("id").GetString() == "leitstand-bau/worker");
    }

    [Fact]
    public async Task PeriodicResync_SnapshotFails_FallsBackToOfflineFlow()
    {
        Config.ResyncIntervalSeconds = 2;
        await StartBridgeAsync();
        await WaitHerdrOnline();
        _sink.Clear();

        _server.FailSnapshots = true;
        await _sink.WaitForAsync(m => m.Topic == Topics.HerdrLink && m.Payload == Topics.Offline, TimeSpan.FromSeconds(8));
        _server.FailSnapshots = false;

        await WaitHerdrOnline();
        var messages = _sink.Messages.ToList();
        var offlineIdx = messages.FindIndex(m => m.Topic == Topics.HerdrLink && m.Payload == Topics.Offline);
        var onlineIdx = messages.FindIndex(m => m.Topic == Topics.HerdrLink && m.Payload == Topics.Online);
        Assert.True(offlineIdx < onlineIdx);
    }

    [Fact]
    public async Task OnlyAllowlistedMethodsReachHerdr()
    {
        await StartBridgeAsync();
        await WaitHerdrOnline();
        foreach (var line in File.ReadAllLines(TestData.FixturePath("events-live.ndjson")))
        {
            using var doc = JsonDocument.Parse(line);
            var data = doc.RootElement.GetProperty("data");
            await _server.SetStatusAsync(data.GetProperty("pane_id").GetString()!, data.GetProperty("agent_status").GetString()!);
        }

        await _server.BroadcastAsync("""{"data":{"agent":"claude","pane_id":"w4:p1","type":"pane_agent_detected","workspace_id":"w4"},"event":"pane_agent_detected"}""");
        await _server.SendEventsLostAsync();
        await WaitHerdrOnline(skip: 1);

        Assert.NotEmpty(_server.Methods);
        Assert.All(_server.Methods, m => Assert.Contains(m, HerdrMethods.Allowed));
    }

    public async Task DisposeAsync()
    {
        await _cts.CancelAsync();
        if (_monitor is not null)
        {
            await _monitor.StopAsync(CancellationToken.None);
        }

        if (_agentsLoop is not null)
        {
            try
            {
                await _agentsLoop;
            }
            catch (OperationCanceledException)
            {
            }
        }

        await _server.DisposeAsync();
        _cts.Dispose();
    }
}
