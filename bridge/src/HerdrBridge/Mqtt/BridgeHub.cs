using HerdrBridge.Agents;
using HerdrBridge.Config;
using HerdrBridge.Core;
using HerdrBridge.Strata;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Mqtt;

/// <summary>Ziel für MQTT-Nachrichten (echter Broker oder Dry-Run). QoS ist immer 1.</summary>
public interface IMqttSink
{
    Task PublishAsync(string topic, string payload, bool retain, CancellationToken ct);
}

/// <summary>Diagnosedaten für <c>herdr/bridge/info</c> (§4.3).</summary>
public sealed record BridgeInfo(
    string? HerdrVersion,
    uint? HerdrProtocol,
    uint HerdrProtocolExpected,
    DateTimeOffset? LastResync,
    string? LastResyncReason)
{
    public string ToJson(string bridgeVersion, DateTimeOffset ts, long? clockSkewSeconds = null) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(ts));
        w.WriteString("bridge_version", bridgeVersion);
        w.WriteNullableString("herdr_version", HerdrVersion);
        w.WriteNullableNumber("herdr_protocol", HerdrProtocol);
        w.WriteNumber("herdr_protocol_expected", HerdrProtocolExpected);
        w.WriteNullableString("last_resync", Iso.Format(LastResync));
        w.WriteNullableString("last_resync_reason", LastResyncReason);
        w.WriteNullableNumber("clock_skew_s", clockSkewSeconds);
        w.WriteEndObject();
    });
}

/// <summary>
/// Hält den zuletzt bekannten Stand aller Bridge-Topics und veröffentlicht ihn in der Vertragsreihenfolge (§2).
/// Ohne verbundenen Broker werden Zustände nur gemerkt (beim Verbinden komplett gesendet); Ereignisse verfallen.
/// </summary>
public sealed class BridgeHub
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _agentsSignal = new(0, int.MaxValue);
    private readonly TimeProvider _time;
    private readonly AgentsConfig _config;
    private readonly ILogger<BridgeHub> _logger;

    private IMqttSink? _sink;
    private bool _herdrOnline;
    private BridgeInfo _info;
    private LocalAiState _localAi = LocalAiState.Pending;
    private IReadOnlyList<AgentView>? _agents;
    private bool _agentsDirty;
    private string? _agentsFingerprint;
    private DateTimeOffset _agentsLastPublish = DateTimeOffset.MinValue;

    // Phase 4
    private long? _clockSkew;
    private readonly Dictionary<string, string> _retainedStates = new(StringComparer.Ordinal);
    private readonly List<string> _retainedOrder = [];
    private readonly Dictionary<string, string> _publishedDiscovery = new(StringComparer.Ordinal);
    private IReadOnlyList<Discovery.JobOption> _jobOptions = [];
    private bool _powerDiscovery;
    private bool _workflowDiscovery;

    public BridgeHub(TimeProvider time, AgentsConfig config, uint expectedProtocol, string bridgeVersion, ILogger<BridgeHub> logger)
    {
        _time = time;
        _config = config;
        _logger = logger;
        BridgeVersion = bridgeVersion;
        _info = new BridgeInfo(null, null, expectedProtocol, null, null);
    }

    public string BridgeVersion { get; }

    public bool HerdrOnline => _herdrOnline;

    /// <summary>Neue Verbindung: Reihenfolge nach §2 (LWT ist beim Verbinden schon gesetzt).</summary>
    public async Task AttachAsync(IMqttSink sink, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _sink = sink;
            await PublishAllLockedAsync(sink, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Detach(IMqttSink sink)
    {
        if (ReferenceEquals(Volatile.Read(ref _sink), sink))
        {
            Volatile.Write(ref _sink, null);
        }
    }

    /// <summary><c>homeassistant/status = online</c>: Discovery und alle Zustände erneut.</summary>
    public async Task RepublishAllAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_sink is { } sink)
            {
                await PublishAllLockedAsync(sink, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetHerdrOnlineAsync(bool online, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_herdrOnline == online)
            {
                return;
            }

            _herdrOnline = online;
            await TryPublishLockedAsync(Topics.HerdrLink, online ? Topics.Online : Topics.Offline, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetInfoAsync(BridgeInfo info, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_info == info)
            {
                return;
            }

            _info = info;
            await TryPublishLockedAsync(Topics.Info, info.ToJson(BridgeVersion, _time.GetUtcNow(), _clockSkew), true, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public BridgeInfo Info => _info;

    /// <summary>Zuletzt veröffentlichter Strata-Zustand (Phase 5: Auslöser, Leitstand-Status).</summary>
    public LocalAiState LocalAi => Volatile.Read(ref _localAi);

    /// <summary>Nach jeder Strata-Abfrage (alle 30 s) – also „alle 30 s und bei Änderung“.</summary>
    public async Task SetLocalAiAsync(LocalAiState state, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _localAi = state;
            await TryPublishLockedAsync(Topics.StateLocalAi, state.ToJson(_time.GetUtcNow()), true, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Zustand geändert (aus Ereignissen) – wird zusammengefasst höchstens alle 250 ms gesendet.</summary>
    public void UpdateAgents(IReadOnlyList<AgentView> agents)
    {
        Volatile.Write(ref _agents, agents);
        Volatile.Write(ref _agentsDirty, true);
        _agentsSignal.Release();
        AgentsChanged?.Invoke(agents);
    }

    /// <summary>Zuletzt bekannter Agenten-Stand (mit Herdr-Pane-ID) oder null vor dem ersten Abgleich.</summary>
    public IReadOnlyList<AgentView>? CurrentAgents => Volatile.Read(ref _agents);

    /// <summary>Jede Änderung des Agenten-Stands (aus Ereignissen oder Abgleich). Nicht blockieren.</summary>
    public event Action<IReadOnlyList<AgentView>>? AgentsChanged;

    /// <summary>
    /// Weiterer retained Zustand (Phase 4: <c>herdr/state/approvals</c>, <c>herdr/state/jobs</c>). Wird bei jedem
    /// Verbinden mit veröffentlicht. <paramref name="onlyIfChanged"/>: gleiche Nutzlast nicht erneut senden.
    /// </summary>
    public async Task SetRetainedStateAsync(string topic, string payload, CancellationToken ct, bool onlyIfChanged = false)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (onlyIfChanged && _retainedStates.TryGetValue(topic, out var old) && old == payload)
            {
                return;
            }

            if (!_retainedStates.ContainsKey(topic))
            {
                _retainedOrder.Add(topic);
            }

            _retainedStates[topic] = payload;
            await TryPublishLockedAsync(topic, payload, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Nicht-retained Nachricht ohne Agenten-Vorlauf (z. B. <c>herdr/cmd_result/…</c>).</summary>
    public async Task PublishTransientAsync(string topic, string payload, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!await TryPublishLockedAsync(topic, payload, false, ct).ConfigureAwait(false))
            {
                _logger.LogInformation("Nachricht {Topic} verworfen: kein Broker verbunden", topic);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Job-Optionen für <c>select.agents_job</c>/<c>button.agents_job_run</c>; Discovery bei Änderung neu.</summary>
    public async Task SetJobOptionsAsync(IReadOnlyList<Discovery.JobOption> jobs, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _jobOptions = jobs;
            if (_sink is { } sink)
            {
                await PublishDiscoveryLockedAsync(sink, onlyChanged: true, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>power-v1 §4: <c>sensor.pc_standby_status</c> in die Discovery aufnehmen (gesetzt vom Power-Dienst).</summary>
    public async Task SetPowerDiscoveryAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _powerDiscovery = true;
            if (_sink is { } sink)
            {
                await PublishDiscoveryLockedAsync(sink, onlyChanged: true, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>workflow-v1 §7.1: <c>sensor.workflow_briefings</c> in die Discovery aufnehmen (gesetzt vom Workflow-Dienst).</summary>
    public async Task SetWorkflowDiscoveryAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _workflowDiscovery = true;
            if (_sink is { } sink)
            {
                await PublishDiscoveryLockedAsync(sink, onlyChanged: true, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Uhrenversatz Bridge − HA (§14.2); <c>herdr/bridge/info</c> nur bei Änderung neu.</summary>
    public async Task SetClockSkewAsync(long seconds, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_clockSkew == seconds)
            {
                return;
            }

            var crossed = _clockSkew is null || (Math.Abs(_clockSkew.Value) > 30) != (Math.Abs(seconds) > 30);
            _clockSkew = seconds;
            if (Math.Abs(seconds) > 30 && crossed)
            {
                _logger.LogWarning("Uhrenversatz zu HA {Seconds} s (> 30 s): Zeitdienst auf PC bzw. HA prüfen", seconds);
            }

            await TryPublishLockedAsync(Topics.Info, _info.ToJson(BridgeVersion, _time.GetUtcNow(), _clockSkew), true, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public long? ClockSkew => _clockSkew;

    private async Task PublishDiscoveryLockedAsync(IMqttSink sink, bool onlyChanged, CancellationToken ct)
    {
        var agentIds = (_agents ?? []).Select(a => a.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        foreach (var entity in Discovery.All(BridgeVersion, new Discovery.Options(agentIds, _jobOptions, _powerDiscovery, _workflowDiscovery)))
        {
            if (onlyChanged && _publishedDiscovery.TryGetValue(entity.Topic, out var old) && old == entity.Payload)
            {
                continue;
            }

            await sink.PublishAsync(entity.Topic, entity.Payload, true, ct).ConfigureAwait(false);
            _publishedDiscovery[entity.Topic] = entity.Payload;
        }
    }

    /// <summary>Sofort senden (Abgleich: vor <c>herdr/bridge/herdr = online</c>).</summary>
    public async Task PublishAgentsNowAsync(IReadOnlyList<AgentView> agents, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _agents = agents;
            await PublishAgentsLockedAsync(force: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        AgentsChanged?.Invoke(agents);
    }

    /// <summary>Nicht-retained Ereignis. Ohne Verbindung verfällt es (Zustand bleibt maßgeblich).</summary>
    public async Task PublishEventAsync(string topic, string payload, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Ausstehende Zustandsänderung zuerst, damit HA beim Ereignis den passenden Zustand kennt.
            if (_agentsDirty)
            {
                await PublishAgentsLockedAsync(force: false, ct).ConfigureAwait(false);
            }

            if (_sink is null)
            {
                _logger.LogInformation("Ereignis {Topic} verworfen: kein Broker verbunden", topic);
                return;
            }

            await TryPublishLockedAsync(topic, payload, false, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Zusammenfassen (≥ 250 ms Abstand) und alle 5 min unverändert neu senden.</summary>
    public async Task RunAgentsLoopAsync(CancellationToken ct)
    {
        var coalesce = TimeSpan.FromMilliseconds(_config.CoalesceMilliseconds);
        var republish = TimeSpan.FromSeconds(_config.RepublishIntervalSeconds);
        while (!ct.IsCancellationRequested)
        {
            var now = _time.GetUtcNow();
            var untilRepublish = _agentsLastPublish == DateTimeOffset.MinValue
                ? republish
                : _agentsLastPublish + republish - now;
            if (untilRepublish < TimeSpan.Zero)
            {
                untilRepublish = TimeSpan.Zero;
            }

            var signaled = await WaitSignalAsync(untilRepublish, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                break;
            }

            if (signaled)
            {
                // weitere Signale in diesem Fenster einsammeln
                var sinceLast = _time.GetUtcNow() - _agentsLastPublish;
                if (sinceLast < coalesce)
                {
                    await Task.Delay(coalesce - sinceLast, _time, ct).ConfigureAwait(false);
                }

                while (_agentsSignal.CurrentCount > 0)
                {
                    await _agentsSignal.WaitAsync(ct).ConfigureAwait(false);
                }
            }

            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var due = _time.GetUtcNow() - _agentsLastPublish >= republish;
                if (_agentsDirty || due)
                {
                    await PublishAgentsLockedAsync(force: due, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>Geordnetes Beenden: <c>offline</c> retained, danach trennt der Aufrufer.</summary>
    public async Task PublishShutdownAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await TryPublishLockedAsync(Topics.Availability, Topics.Offline, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> WaitSignalAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(timeout, _time, cts.Token);
        var signal = _agentsSignal.WaitAsync(cts.Token);
        var first = await Task.WhenAny(delay, signal).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(delay, signal).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // erwartet
        }

        return first == signal && signal.IsCompletedSuccessfully;
    }

    private async Task PublishAllLockedAsync(IMqttSink sink, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        await PublishDiscoveryLockedAsync(sink, onlyChanged: false, ct).ConfigureAwait(false);

        await sink.PublishAsync(Topics.HerdrLink, _herdrOnline ? Topics.Online : Topics.Offline, true, ct).ConfigureAwait(false);
        await sink.PublishAsync(Topics.Info, _info.ToJson(BridgeVersion, now, _clockSkew), true, ct).ConfigureAwait(false);
        await sink.PublishAsync(Topics.StateLocalAi, _localAi.ToJson(now), true, ct).ConfigureAwait(false);
        if (_agents is { } agents)
        {
            var payload = AgentPayloads.BuildState(agents, _config.MaxAgents, now);
            await sink.PublishAsync(Topics.StateAgents, payload, true, ct).ConfigureAwait(false);
            _agentsFingerprint = AgentPayloads.BuildState(agents, _config.MaxAgents, DateTimeOffset.UnixEpoch);
            _agentsLastPublish = now;
            _agentsDirty = false;
        }

        foreach (var topic in _retainedOrder)
        {
            await sink.PublishAsync(topic, _retainedStates[topic], true, ct).ConfigureAwait(false);
        }

        await sink.PublishAsync(Topics.Availability, Topics.Online, true, ct).ConfigureAwait(false);
    }

    private async Task PublishAgentsLockedAsync(bool force, CancellationToken ct)
    {
        if (_agents is not { } agents)
        {
            // Noch kein Abgleich: nichts senden (nie leere Zählwerte als 0 ausgeben).
            _agentsLastPublish = _time.GetUtcNow();
            return;
        }

        if (_sink is { } discoverySink)
        {
            // Agenten-Optionen von select.agents_target: Discovery nur bei Änderung neu (§14.3).
            await PublishDiscoveryLockedAsync(discoverySink, onlyChanged: true, ct).ConfigureAwait(false);
        }

        _agentsDirty = false;
        var fingerprint = AgentPayloads.BuildState(agents, _config.MaxAgents, DateTimeOffset.UnixEpoch);
        if (!force && fingerprint == _agentsFingerprint)
        {
            return;
        }

        var now = _time.GetUtcNow();

        // Auch ein Fehlversuch zählt als „gesendet“ für den Takt: nach dem Wiederverbinden wird ohnehin alles neu gesendet.
        _agentsLastPublish = now;
        if (await TryPublishLockedAsync(Topics.StateAgents, AgentPayloads.BuildState(agents, _config.MaxAgents, now), true, ct).ConfigureAwait(false))
        {
            _agentsFingerprint = fingerprint;
        }
    }

    private async Task<bool> TryPublishLockedAsync(string topic, string payload, bool retain, CancellationToken ct)
    {
        if (_sink is not { } sink)
        {
            return false;
        }

        try
        {
            await sink.PublishAsync(topic, payload, retain, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Verbindung weg: Die Verbindungsschleife verbindet neu und sendet dann alles.
            _logger.LogWarning("Senden auf {Topic} fehlgeschlagen: {Error}", topic, ex.GetType().Name);
            return false;
        }
    }
}
