using System.Text.Json;
using System.Threading.Channels;
using HerdrBridge.Agents;
using HerdrBridge.Config;
using HerdrBridge.Mqtt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Herdr;

public static class ResyncReasons
{
    public const string Start = "start";
    public const string Reconnect = "reconnect";
    public const string EventsLost = "events_lost";
    public const string HerdrRestart = "herdr_restart";
    public const string Periodic = "periodic";
    public const string ProtocolMismatch = "protocol_mismatch";
}

public sealed class HerdrProtocolMismatchException(uint actual, uint expected)
    : HerdrException($"Herdr-Protokoll {actual}, erwartet {expected}")
{
    public uint Actual { get; } = actual;
}

/// <summary>
/// Spiegelt Herdr nur lesend. Ablauf je Abgleich (Vertrag §5.5, §4.2):
/// herdr offline → Snapshot (Protokoll prüfen, Panes ermitteln) → abonnieren → Snapshot → Zustand ersetzen
/// → agents senden → herdr online. Danach Ereignisse, bis das Abo endet oder der periodische Abgleich fällig ist.
/// </summary>
public sealed class HerdrMonitor : BackgroundService
{
    private static readonly string[] LifecycleSubscriptions =
    [
        "pane.created", "pane.closed", "pane.updated", "pane.moved", "pane.exited", "pane.agent_detected",
        "workspace.created", "workspace.updated", "workspace.renamed", "workspace.closed",
        "tab.created", "tab.closed", "tab.moved",
    ];

    private readonly HerdrClient _client;
    private readonly AgentTracker _tracker;
    private readonly BridgeHub _hub;
    private readonly HerdrConfig _config;
    private readonly TimeProvider _time;
    private readonly ILogger<HerdrMonitor> _logger;
    private readonly EventThrottle _throttle;
    private readonly Channel<QueueItem> _queue = Channel.CreateUnbounded<QueueItem>(new UnboundedChannelOptions { SingleReader = true });

    private long _seq;
    private int _generation;
    private ActiveSubscription? _current;
    private HashSet<string> _subscribedPanes = new(StringComparer.Ordinal);
    private string? _lastMarker;
    private bool _everOnline;
    private DateTimeOffset _lastResync;

    private sealed record QueueItem(long Seq, int Generation, SubscriptionMessage Message);

    private sealed class ActiveSubscription(HerdrSubscription subscription, int generation, CancellationTokenSource cts, Task reader)
    {
        public HerdrSubscription Subscription { get; } = subscription;
        public int Generation { get; } = generation;
        public CancellationTokenSource Cts { get; } = cts;
        public Task Reader { get; } = reader;
    }

    public HerdrMonitor(HerdrClient client, AgentTracker tracker, BridgeHub hub, HerdrConfig config, AgentsConfig agentsConfig,
        TimeProvider time, ILogger<HerdrMonitor> logger)
    {
        _client = client;
        _tracker = tracker;
        _hub = hub;
        _config = config;
        _time = time;
        _logger = logger;
        _throttle = new EventThrottle(time, TimeSpan.FromSeconds(agentsConfig.EventThrottleSeconds));
    }

    /// <summary>Für Tests/Diagnose: Anzahl abgeschlossener Abgleiche und letzter Grund.</summary>
    public int ResyncCount { get; private set; }

    public string? LastResyncReason { get; private set; }

    public event Action<string>? ResyncCompleted;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reason = ResyncReasons.Start;
        var backoff = TimeSpan.FromSeconds(1);
        var maxBackoff = TimeSpan.FromSeconds(Math.Max(1, _config.MaxBackoffSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var full = true;
                if (reason == ResyncReasons.Periodic && _current is not null)
                {
                    try
                    {
                        // Vertrag v1.0.1 §5.5: Abo läuft weiter, herdr/bridge/herdr bleibt online.
                        await PeriodicResyncAsync(stoppingToken).ConfigureAwait(false);
                        full = false;
                    }
                    catch (HerdrException ex) when (ex is not HerdrProtocolMismatchException)
                    {
                        _logger.LogWarning("Periodischer Abgleich gescheitert ({Error}) → vollständiger Ablauf mit offline", ex.Message);
                    }
                }

                if (full)
                {
                    await ResyncAsync(reason, stoppingToken).ConfigureAwait(false);
                }

                backoff = TimeSpan.FromSeconds(1);
                reason = await RunLiveAsync(stoppingToken).ConfigureAwait(false);
                _logger.LogInformation("Neuabgleich nötig: {Reason}", reason);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (HerdrProtocolMismatchException ex)
            {
                _logger.LogError("Herdr-Protokoll {Actual} ≠ erwartet {Expected}: herdr/bridge/herdr bleibt offline",
                    ex.Actual, _config.ExpectedProtocol);
                await GoOfflineAsync(stoppingToken).ConfigureAwait(false);
                reason = ResyncReasons.ProtocolMismatch;
                await DelayAsync(maxBackoff, stoppingToken).ConfigureAwait(false);
            }
            catch (HerdrException ex)
            {
                _logger.LogWarning("Herdr nicht verfügbar: {Error}", ex.Message);
                await GoOfflineAsync(stoppingToken).ConfigureAwait(false);
                await DelayAsync(backoff, stoppingToken).ConfigureAwait(false);
                backoff = TimeSpan.FromTicks(Math.Min(maxBackoff.Ticks, backoff.Ticks * 2));
                reason = ReconnectReason(reason);
            }
        }

        await StopSubscriptionAsync().ConfigureAwait(false);
    }

    private string ReconnectReason(string previous)
    {
        if (!_everOnline)
        {
            return previous == ResyncReasons.ProtocolMismatch ? previous : ResyncReasons.Start;
        }

        var marker = _client.Transport.ReadInstanceMarker();
        return marker is not null && _lastMarker is not null && marker != _lastMarker
            ? ResyncReasons.HerdrRestart
            : ResyncReasons.Reconnect;
    }

    private async Task GoOfflineAsync(CancellationToken ct)
    {
        await StopSubscriptionAsync().ConfigureAwait(false);
        try
        {
            await _hub.SetHerdrOnlineAsync(false, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Beenden
        }
    }

    private async Task ResyncAsync(string reason, CancellationToken ct)
    {
        await _hub.SetHerdrOnlineAsync(false, ct).ConfigureAwait(false);
        await StopSubscriptionAsync().ConfigureAwait(false);

        var marker = _client.Transport.ReadInstanceMarker();
        var first = await _client.GetSnapshotAsync(ct).ConfigureAwait(false);
        await CheckProtocolAsync(first, ct).ConfigureAwait(false);

        // Abo zuerst, dann der maßgebliche Snapshot (§4.2).
        var (snapshot, cutoff) = await SubscribeAndSnapshotAsync(first, ct).ConfigureAwait(false);
        await FinishResyncAsync(snapshot, cutoff, marker, reason, goOnline: true, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Periodischer Abgleich (Vertrag v1.0.1 §5.5): Abo bleibt bestehen, kein offline. Fehlt einer neuen Pane
    /// das Abo, wird überlappend neu abonniert. Jeder Fehler fällt auf den vollständigen Ablauf zurück.
    /// </summary>
    private async Task PeriodicResyncAsync(CancellationToken ct)
    {
        var marker = _client.Transport.ReadInstanceMarker();
        var snapshot = await _client.GetSnapshotAsync(ct).ConfigureAwait(false);
        var cutoff = Interlocked.Read(ref _seq);
        await CheckProtocolAsync(snapshot, ct).ConfigureAwait(false);
        if (!snapshot.Panes.All(p => _subscribedPanes.Contains(p.PaneId)))
        {
            (snapshot, cutoff) = await SubscribeAndSnapshotAsync(snapshot, ct).ConfigureAwait(false);
        }

        await FinishResyncAsync(snapshot, cutoff, marker, ResyncReasons.Periodic, goOnline: false, ct).ConfigureAwait(false);
    }

    /// <summary>Abo für alle Panes des Snapshots, dann maßgeblicher Snapshot; kommt eine neue Pane dazwischen, wiederholen.</summary>
    private async Task<(SessionSnapshot Snapshot, long Cutoff)> SubscribeAndSnapshotAsync(SessionSnapshot snapshot, CancellationToken ct)
    {
        long cutoff = 0;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await StartSubscriptionAsync(snapshot.Panes.Select(p => p.PaneId), ct).ConfigureAwait(false);
            snapshot = await _client.GetSnapshotAsync(ct).ConfigureAwait(false);
            cutoff = Interlocked.Read(ref _seq);
            await CheckProtocolAsync(snapshot, ct).ConfigureAwait(false);
            if (snapshot.Panes.All(p => _subscribedPanes.Contains(p.PaneId)))
            {
                break;
            }
        }

        return (snapshot, cutoff);
    }

    private async Task FinishResyncAsync(SessionSnapshot snapshot, long cutoff, string? marker, string reason, bool goOnline,
        CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var transitions = new List<AgentTransition>(_tracker.ApplySnapshot(snapshot, now));

        // Ereignisse, die vor der Snapshot-Antwort ankamen, sind zeitlich nicht eindeutig einzuordnen:
        // betroffene Panes einzeln nachfragen (pane.get liefert den aktuellen Stand).
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        while (_queue.Reader.TryPeek(out var item) && item.Seq <= cutoff)
        {
            _queue.Reader.TryRead(out _);
            switch (item.Message)
            {
                case SubscriptionEnded ended when item.Generation == _generation:
                    throw new HerdrUnavailableException($"Abonnement während des Abgleichs beendet ({ended.ErrorCode ?? "eof"})");
                case SubscriptionEvent ev when TryGetPaneId(ev.Data, out var paneId):
                    ambiguous.Add(paneId);
                    break;
            }
        }

        foreach (var paneId in ambiguous)
        {
            if (await RefreshPaneAsync(paneId, ct).ConfigureAwait(false) is { } t)
            {
                transitions.Add(t);
            }
        }

        var views = _tracker.BuildAllViews();
        await _hub.PublishAgentsNowAsync(views, ct).ConfigureAwait(false);
        _lastResync = now;
        _lastMarker = marker;
        await _hub.SetInfoAsync(new BridgeInfo(snapshot.Version, snapshot.Protocol, _config.ExpectedProtocol, now, reason), ct)
            .ConfigureAwait(false);
        if (goOnline)
        {
            await _hub.SetHerdrOnlineAsync(true, ct).ConfigureAwait(false);
        }

        _everOnline = true;

        foreach (var t in transitions)
        {
            await EmitAsync(t, ct).ConfigureAwait(false);
        }

        ResyncCount++;
        LastResyncReason = reason;
        _logger.LogInformation("Abgleich abgeschlossen: Grund {Reason}, {Agents} Agenten, {Panes} Panes", reason, views.Count, snapshot.Panes.Count);
        ResyncCompleted?.Invoke(reason);
    }

    private async Task CheckProtocolAsync(SessionSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.Protocol == _config.ExpectedProtocol)
        {
            return;
        }

        await _hub.SetInfoAsync(new BridgeInfo(snapshot.Version, snapshot.Protocol, _config.ExpectedProtocol, _time.GetUtcNow(),
            ResyncReasons.ProtocolMismatch), ct).ConfigureAwait(false);
        throw new HerdrProtocolMismatchException(snapshot.Protocol, _config.ExpectedProtocol);
    }

    /// <returns>Grund für den nächsten Abgleich</returns>
    private async Task<string> RunLiveAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(_config.ResyncIntervalSeconds);
        while (true)
        {
            var remaining = _lastResync + interval - _time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                return ResyncReasons.Periodic;
            }

            QueueItem item;
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                wait.CancelAfter(ToRealTimeout(remaining));
                try
                {
                    item = await _queue.Reader.ReadAsync(wait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;
                }
            }

            switch (item.Message)
            {
                case SubscriptionEnded ended when item.Generation == _generation:
                    _logger.LogWarning("Herdr-Abonnement beendet: {Code}", ended.ErrorCode ?? "eof");
                    if (ended.ErrorCode == "events_lost")
                    {
                        return ResyncReasons.EventsLost;
                    }

                    // EOF/Fehler: Herdr weg oder neu gestartet → erst warten, bis der Socket wieder da ist.
                    throw new HerdrUnavailableException($"Abonnement beendet ({ended.ErrorCode ?? "eof"})");
                case SubscriptionEnded:
                    break; // altes Abo nach Umschalten
                case SubscriptionEvent ev:
                    try
                    {
                        await HandleEventAsync(ev, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is JsonException or HerdrProtocolException)
                    {
                        // Unerwartete Ereignisform: nicht raten, sondern komplett abgleichen.
                        _logger.LogWarning("Herdr-Ereignis {Event} nicht lesbar ({Error}) → Abgleich", ev.Event, ex.GetType().Name);
                        return ResyncReasons.Reconnect;
                    }

                    break;
            }
        }
    }

    // TimeProvider-Zeit kann in Tests springen; reale Wartezeit begrenzen, damit die Schleife die Fristen neu prüft.
    private static TimeSpan ToRealTimeout(TimeSpan remaining) =>
        remaining > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : remaining;

    private async Task HandleEventAsync(SubscriptionEvent ev, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var name = ev.Event.Replace('.', '_');
        AgentTransition? transition = null;
        var data = ev.Data;
        switch (name)
        {
            case "pane_agent_status_changed":
                transition = _tracker.ApplyStatusEvent(HerdrJson.Deserialize<PaneAgentStatusChangedEvent>(data), now);
                break;

            case "pane_created":
            case "pane_updated":
                if (data.TryGetProperty("pane", out var paneEl))
                {
                    var pane = HerdrJson.Deserialize<PaneInfo>(paneEl);
                    transition = _tracker.ApplyPaneInfo(pane, now, TransitionSources.Event);
                    if (!_subscribedPanes.Contains(pane.PaneId))
                    {
                        transition = await SubscribeNewPaneAsync(pane.PaneId, ct).ConfigureAwait(false) ?? transition;
                    }
                }

                break;

            case "pane_moved":
                if (data.TryGetProperty("previous_pane_id", out var prev) && prev.ValueKind == JsonValueKind.String)
                {
                    _tracker.ApplyPaneClosed(prev.GetString()!);
                }

                if (data.TryGetProperty("pane", out var movedEl))
                {
                    var moved = HerdrJson.Deserialize<PaneInfo>(movedEl);
                    transition = _tracker.ApplyPaneInfo(moved, now, TransitionSources.Event);
                    if (!_subscribedPanes.Contains(moved.PaneId))
                    {
                        transition = await SubscribeNewPaneAsync(moved.PaneId, ct).ConfigureAwait(false) ?? transition;
                    }
                }

                break;

            case "pane_closed":
                if (TryGetPaneId(data, out var closedId))
                {
                    _tracker.ApplyPaneClosed(closedId);
                }

                break;

            case "pane_exited":
                if (TryGetPaneId(data, out var exitedId))
                {
                    transition = await RefreshPaneAsync(exitedId, ct).ConfigureAwait(false);
                }

                break;

            case "pane_agent_detected":
                var detected = HerdrJson.Deserialize<PaneAgentDetectedEvent>(data);
                if (detected.Released)
                {
                    _tracker.ApplyAgentReleased(detected.PaneId);
                }
                else if (!_subscribedPanes.Contains(detected.PaneId))
                {
                    transition = await SubscribeNewPaneAsync(detected.PaneId, ct).ConfigureAwait(false);
                }
                else
                {
                    transition = await RefreshPaneAsync(detected.PaneId, ct).ConfigureAwait(false);
                }

                break;

            case "workspace_created":
            case "workspace_updated":
                if (data.TryGetProperty("workspace", out var wsEl) && wsEl.ValueKind == JsonValueKind.Object)
                {
                    var ws = HerdrJson.Deserialize<WorkspaceInfo>(wsEl);
                    _tracker.ApplyWorkspace(ws.WorkspaceId, ws.Label);
                }

                break;

            case "workspace_renamed":
                if (data.TryGetProperty("workspace_id", out var wid) && data.TryGetProperty("label", out var wl)
                    && wid.ValueKind == JsonValueKind.String && wl.ValueKind == JsonValueKind.String)
                {
                    _tracker.ApplyWorkspace(wid.GetString()!, wl.GetString()!);
                }

                break;

            case "workspace_closed":
                if (data.TryGetProperty("workspace_id", out var cwid) && cwid.ValueKind == JsonValueKind.String)
                {
                    _tracker.ApplyWorkspaceClosed(cwid.GetString()!);
                }

                break;

            case "tab_created":
                if (data.TryGetProperty("tab", out var tabEl))
                {
                    var tab = HerdrJson.Deserialize<TabInfo>(tabEl);
                    _tracker.ApplyTab(tab.TabId, tab.Number);
                }

                break;

            case "tab_moved":
                if (data.TryGetProperty("tabs", out var tabsEl) && tabsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var t in tabsEl.EnumerateArray())
                    {
                        var tab = HerdrJson.Deserialize<TabInfo>(t);
                        _tracker.ApplyTab(tab.TabId, tab.Number);
                    }
                }

                break;

            case "tab_closed":
                if (data.TryGetProperty("tab_id", out var tid) && tid.ValueKind == JsonValueKind.String)
                {
                    _tracker.ApplyTabClosed(tid.GetString()!);
                }

                break;

            default:
                return;
        }

        _hub.UpdateAgents(_tracker.BuildAllViews());
        if (transition is not null)
        {
            await EmitAsync(transition, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Neue Pane: Abo mit erweiterter Pane-Liste neu aufbauen (überlappend), dann aktuellen Stand nachfragen.</summary>
    private async Task<AgentTransition?> SubscribeNewPaneAsync(string paneId, CancellationToken ct)
    {
        var panes = new HashSet<string>(_tracker.PaneIds, StringComparer.Ordinal) { paneId };
        await StartSubscriptionAsync(panes, ct).ConfigureAwait(false);
        return await RefreshPaneAsync(paneId, ct).ConfigureAwait(false);
    }

    /// <summary>Aktueller Stand einer Pane per pane.get (+ agent.get für den Namen).</summary>
    private async Task<AgentTransition?> RefreshPaneAsync(string paneId, CancellationToken ct)
    {
        var pane = await _client.GetPaneAsync(paneId, ct).ConfigureAwait(false);
        if (pane is null)
        {
            _tracker.ApplyPaneClosed(paneId);
            return null;
        }

        var transition = _tracker.ApplyPaneInfo(pane, _time.GetUtcNow(), TransitionSources.Event);
        if (!string.IsNullOrWhiteSpace(pane.Agent))
        {
            var agent = await _client.GetAgentAsync(paneId, ct).ConfigureAwait(false);
            _tracker.ApplyAgentName(paneId, agent?.Name);
            if (transition is not null)
            {
                // Name kann die ID ändern → Ansicht für das Ereignis neu bestimmen.
                var view = _tracker.BuildAllViews().FirstOrDefault(v => v.PaneId == paneId);
                if (view is not null)
                {
                    transition = transition with { Agent = view };
                }
            }
        }

        return transition;
    }

    private async Task EmitAsync(AgentTransition transition, CancellationToken ct)
    {
        var topic = AgentPayloads.EventTopic(transition);
        if (topic is null)
        {
            return;
        }

        if (!_throttle.TryAcquire(transition.Agent.Id, topic))
        {
            _logger.LogInformation("Ereignis {Topic} für {Agent} gedrosselt (5 s)", topic, transition.Agent.Id);
            return;
        }

        await _hub.PublishEventAsync(topic, AgentPayloads.BuildEvent(transition, _time.GetUtcNow()), ct).ConfigureAwait(false);
    }

    private async Task StartSubscriptionAsync(IEnumerable<string> paneIds, CancellationToken ct)
    {
        var panes = new HashSet<string>(paneIds, StringComparer.Ordinal);
        var subscriptions = new List<object>();
        foreach (var type in LifecycleSubscriptions)
        {
            subscriptions.Add(new Dictionary<string, object?> { ["type"] = type });
        }

        foreach (var paneId in panes.Order(StringComparer.Ordinal))
        {
            subscriptions.Add(new Dictionary<string, object?> { ["type"] = "pane.agent_status_changed", ["pane_id"] = paneId });
        }

        HerdrSubscription subscription;
        try
        {
            subscription = await _client.SubscribeAsync(subscriptions, ct).ConfigureAwait(false);
        }
        catch (HerdrApiException ex) when (ex.Code == "pane_not_found")
        {
            // Pane verschwand zwischen Snapshot und Abo → kompletter Neuabgleich.
            throw new HerdrUnavailableException("Pane verschwand während des Abonnierens", ex);
        }

        var old = _current;
        var generation = Interlocked.Increment(ref _generation);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reader = Task.Run(() => ReadLoopAsync(subscription, generation, cts.Token), CancellationToken.None);
        _current = new ActiveSubscription(subscription, generation, cts, reader);
        _subscribedPanes = panes;

        if (old is not null)
        {
            await DisposeSubscriptionAsync(old).ConfigureAwait(false);
        }
    }

    private async Task ReadLoopAsync(HerdrSubscription subscription, int generation, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var message = await subscription.ReadAsync(ct).ConfigureAwait(false);
                var seq = Interlocked.Increment(ref _seq);
                await _queue.Writer.WriteAsync(new QueueItem(seq, generation, message), CancellationToken.None).ConfigureAwait(false);
                if (message is SubscriptionEnded)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Abo wird ersetzt oder Bridge beendet
        }
    }

    private async Task StopSubscriptionAsync()
    {
        var current = _current;
        _current = null;
        _subscribedPanes = new HashSet<string>(StringComparer.Ordinal);
        if (current is not null)
        {
            Interlocked.Increment(ref _generation);
            await DisposeSubscriptionAsync(current).ConfigureAwait(false);
        }

        // Alte Nachrichten verwerfen: der folgende Abgleich ersetzt den Zustand ohnehin.
        while (_queue.Reader.TryRead(out _))
        {
        }
    }

    private static async Task DisposeSubscriptionAsync(ActiveSubscription sub)
    {
        await sub.Cts.CancelAsync().ConfigureAwait(false);
        await sub.Subscription.DisposeAsync().ConfigureAwait(false);
        try
        {
            await sub.Reader.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Leser endet mit Abbruch
        }

        sub.Cts.Dispose();
    }

    private static bool TryGetPaneId(JsonElement data, out string paneId)
    {
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("pane_id", out var p) && p.ValueKind == JsonValueKind.String)
        {
            paneId = p.GetString()!;
            return true;
        }

        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("pane", out var pane) && pane.ValueKind == JsonValueKind.Object
            && pane.TryGetProperty("pane_id", out var pp) && pp.ValueKind == JsonValueKind.String)
        {
            paneId = pp.GetString()!;
            return true;
        }

        paneId = "";
        return false;
    }

    private async Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, _time, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Beenden
        }
    }
}
