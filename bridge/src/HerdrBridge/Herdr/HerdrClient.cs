using System.Text;
using System.Text.Json;

namespace HerdrBridge.Herdr;

/// <summary>
/// Lesender Herdr-Client (NDJSON über den lokalen Socket). Jede Methode läuft durch
/// <see cref="HerdrMethods.EnsureAllowed"/>; es gibt keinen Weg, eine andere Methode zu senden.
/// </summary>
public sealed class HerdrClient(IHerdrTransport transport, TimeSpan requestTimeout)
{
    private const int MaxLineBytes = 8 * 1024 * 1024;
    private long _nextId;

    public IHerdrTransport Transport => transport;

    private MutationPolicy _policy = MutationPolicy.ReadOnly;

    /// <summary>Erlaubte schreibende Aufrufe (aus jobs.yaml). Standard: nur lesend.</summary>
    public MutationPolicy Policy
    {
        get => Volatile.Read(ref _policy);
        set => Volatile.Write(ref _policy, value);
    }

    private WorkflowPolicy? _workflow;

    /// <summary>Regeln für die Annahme-Sitzungen (workflow-v1 §5.5). null = keine Workflow-Aufrufe erlaubt.</summary>
    public WorkflowPolicy? Workflow
    {
        get => Volatile.Read(ref _workflow);
        set => Volatile.Write(ref _workflow, value);
    }

    private string? _leitstandPane;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Target, string Text), byte> _approvedPrompts = new();

    /// <summary>Pane des Leitstands (mqtt-v1 §15.5 a): dorthin nur Auslöser-Vorlagen (<see cref="Leitstand.TriggerText"/>).</summary>
    public string? LeitstandPane
    {
        get => Volatile.Read(ref _leitstandPane);
        set => Volatile.Write(ref _leitstandPane, value);
    }

    /// <summary>Freigegebener Vorschlag (§15.5 b): genau dieser Text an genau dieses Ziel, einmal.</summary>
    public void ApprovePromptOnce(string target, string text) => _approvedPrompts[(target, text)] = 0;

    /// <summary>
    /// Prompt-Allowlist: Leitstand-Pane nur mit Vorlage; sonst ein einmal freigegebener Vorschlag
    /// oder ein Job-Prompt aus jobs.yaml.
    /// </summary>
    internal bool PromptAllowed(string target, string text)
    {
        if (LeitstandPane is { } leitstand && target == leitstand)
        {
            return Leitstand.TriggerText.IsValid(text);
        }

        return _approvedPrompts.TryRemove((target, text), out _) || Policy.Prompts.Contains(text);
    }

    /// <summary>agent_stop: genau eine Esc-Taste (D11).</summary>
    public Task SendEscAsync(string paneId, CancellationToken ct) =>
        RequestAsync(HerdrMethods.AgentSendKeys, new Dictionary<string, object?> { ["target"] = paneId, ["keys"] = new[] { "esc" } }, ct);

    /// <summary>Workflow-Abbruch (Zeitlimit): Esc nur an eine Pane, die die Policy als eigene Sitzung kennt (N-4). <c>agent_stop</c> bleibt unverändert.</summary>
    public Task SendWorkflowEscAsync(string paneId, CancellationToken ct) =>
        Workflow?.OwnsPane(paneId) == true ? SendEscAsync(paneId, ct) : throw new HerdrMethodNotAllowedException("agent.send_keys (fremde Pane)");

    /// <summary>Neue Pane im Workspace, ohne Fokus, Arbeitsordner = workdir des Jobs. Liefert die neue Pane-ID.</summary>
    public async Task<string> SplitPaneAsync(string workspaceId, string cwd, CancellationToken ct)
    {
        var result = await RequestAsync(HerdrMethods.PaneSplit, new Dictionary<string, object?>
        {
            ["workspace_id"] = workspaceId, ["direction"] = "right", ["focus"] = false, ["cwd"] = cwd,
        }, ct).ConfigureAwait(false);
        return result.TryGetProperty("pane", out var pane) && pane.TryGetProperty("pane_id", out var id) && id.GetString() is { Length: > 0 } s
            ? s
            : throw new HerdrProtocolException("pane.split ohne pane_id");
    }

    /// <summary>workflow-v1 §5.2 Schritt 1: neuer Workspace <c>workflow</c> (ohne Fokus). Liefert die Workspace-ID.</summary>
    public async Task<string> CreateWorkspaceAsync(string label, string cwd, CancellationToken ct)
    {
        var result = await RequestAsync(HerdrMethods.WorkspaceCreate, new Dictionary<string, object?>
        {
            ["label"] = label, ["cwd"] = cwd, ["focus"] = false,
        }, ct).ConfigureAwait(false);
        return result.TryGetProperty("workspace", out var ws) && ws.TryGetProperty("workspace_id", out var id) && id.GetString() is { Length: > 0 } s
            ? s
            : throw new HerdrProtocolException("workspace.create ohne workspace_id");
    }

    /// <summary>workflow-v1 §5.2 Schritt 3: Pane im Workspace <c>workflow</c> mit Umgebung. Liefert die neue Pane-ID.</summary>
    public async Task<string> SplitWorkflowPaneAsync(string workspaceId, string cwd, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        var result = await RequestAsync(HerdrMethods.PaneSplit, new Dictionary<string, object?>
        {
            ["workspace_id"] = workspaceId, ["direction"] = "right", ["focus"] = false, ["cwd"] = cwd, ["env"] = env,
        }, ct).ConfigureAwait(false);
        return result.TryGetProperty("pane", out var pane) && pane.TryGetProperty("pane_id", out var id) && id.GetString() is { Length: > 0 } s
            ? s
            : throw new HerdrProtocolException("pane.split ohne pane_id");
    }

    /// <summary>Nur eigene Workflow-Panes (<see cref="WorkflowPolicy.OwnsPane"/>).</summary>
    public Task ClosePaneAsync(string paneId, CancellationToken ct) =>
        RequestAsync(HerdrMethods.PaneClose, new Dictionary<string, object?> { ["pane_id"] = paneId }, ct);

    public Task StartAgentAsync(string paneId, AgentStartSpec spec, TimeSpan readiness, CancellationToken ct) =>
        RequestAsync(HerdrMethods.AgentStart, new Dictionary<string, object?>
        {
            ["name"] = spec.Name, ["kind"] = spec.Kind, ["pane_id"] = paneId, ["args"] = spec.Args.ToArray(),
            ["timeout_ms"] = (long)readiness.TotalMilliseconds,
        }, ct, readiness + TimeSpan.FromSeconds(10));

    /// <summary>Sichtbarer Bildschirminhalt (≤ 40 Zeilen) – nur zur Erkennung des Vertrauensdialogs, nie geloggt.</summary>
    public async Task<string> ReadVisibleAsync(string target, CancellationToken ct)
    {
        var result = await RequestAsync(HerdrMethods.AgentRead, new Dictionary<string, object?>
        {
            ["target"] = target, ["source"] = "visible", ["lines"] = (long)HerdrMethods.AgentReadMaxLines,
        }, ct).ConfigureAwait(false);
        return result.TryGetProperty("read", out var read) && read.TryGetProperty("text", out var text) && text.GetString() is { } s
            ? s
            : throw new HerdrProtocolException("agent.read ohne text");
    }

    /// <summary>Prompt unverändert senden (ohne Warten).</summary>
    public Task PromptAsync(string target, string text, CancellationToken ct) =>
        RequestAsync(HerdrMethods.AgentPrompt, new Dictionary<string, object?> { ["target"] = target, ["text"] = text }, ct);

    public async Task<SessionSnapshot> GetSnapshotAsync(CancellationToken ct)
    {
        var result = await RequestAsync(HerdrMethods.SessionSnapshot, EmptyParams, ct).ConfigureAwait(false);
        if (!result.TryGetProperty("snapshot", out var snapshot))
        {
            throw new HerdrProtocolException("session.snapshot ohne Feld 'snapshot'");
        }

        return HerdrJson.Deserialize<SessionSnapshot>(snapshot);
    }

    public async Task<PaneInfo?> GetPaneAsync(string paneId, CancellationToken ct)
    {
        try
        {
            var result = await RequestAsync(HerdrMethods.PaneGet, new Dictionary<string, object?> { ["pane_id"] = paneId }, ct)
                .ConfigureAwait(false);
            return result.TryGetProperty("pane", out var pane) ? HerdrJson.Deserialize<PaneInfo>(pane) : null;
        }
        catch (HerdrApiException ex) when (ex.Code == "pane_not_found")
        {
            return null;
        }
    }

    public async Task<AgentInfo?> GetAgentAsync(string paneId, CancellationToken ct)
    {
        try
        {
            var result = await RequestAsync(HerdrMethods.AgentGet, new Dictionary<string, object?> { ["target"] = paneId }, ct)
                .ConfigureAwait(false);
            return result.TryGetProperty("agent", out var agent) ? HerdrJson.Deserialize<AgentInfo>(agent) : null;
        }
        catch (HerdrApiException)
        {
            // Kein Agent (mehr) in dieser Pane – kein Fehler für den Abgleich.
            return null;
        }
    }

    /// <summary>Eine Anfrage, eine Verbindung. Liefert das <c>result</c>-Objekt.</summary>
    public async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken ct, TimeSpan? timeoutOverride = null)
    {
        HerdrMethods.EnsureAllowed(method, parameters, Policy, PromptAllowed, Workflow);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutOverride ?? requestTimeout);
        try
        {
            await using var stream = await transport.ConnectAsync(timeout.Token).ConfigureAwait(false);
            var id = NewId();
            await WriteRequestAsync(stream, id, method, parameters, timeout.Token).ConfigureAwait(false);
            var reader = new LineReader(stream, MaxLineBytes);
            while (true)
            {
                var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false)
                    ?? throw new HerdrUnavailableException($"Herdr hat die Verbindung ohne Antwort geschlossen ({method})");
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("id", out var idElement) || idElement.GetString() != id)
                {
                    continue;
                }

                ThrowIfError(root);
                if (!root.TryGetProperty("result", out var result))
                {
                    throw new HerdrProtocolException($"Antwort ohne 'result' ({method})");
                }

                return result.Clone();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HerdrUnavailableException($"Zeitüberschreitung bei {method}");
        }
        catch (IOException ex)
        {
            throw new HerdrUnavailableException($"Verbindung zu Herdr abgebrochen ({method})", ex);
        }
        catch (JsonException ex)
        {
            throw new HerdrProtocolException($"ungültiges JSON von Herdr ({method})", ex);
        }
    }

    /// <summary>
    /// Startet ein Abonnement. Die Verbindung bleibt offen; Ereignisse kommen über
    /// <see cref="HerdrSubscription.ReadAsync"/>. Fehler im Stream (z. B. <c>events_lost</c>) beenden es.
    /// </summary>
    public async Task<HerdrSubscription> SubscribeAsync(IReadOnlyList<object> subscriptions, CancellationToken ct)
    {
        HerdrMethods.EnsureAllowed(HerdrMethods.EventsSubscribe);

        Stream? stream = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(requestTimeout);
        try
        {
            stream = await transport.ConnectAsync(timeout.Token).ConfigureAwait(false);
            var id = NewId();
            var parameters = new Dictionary<string, object?> { ["subscriptions"] = subscriptions };
            await WriteRequestAsync(stream, id, HerdrMethods.EventsSubscribe, parameters, timeout.Token).ConfigureAwait(false);
            var reader = new LineReader(stream, MaxLineBytes);
            var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false)
                ?? throw new HerdrUnavailableException("Herdr hat das Abonnement ohne Antwort geschlossen");
            using (var doc = JsonDocument.Parse(line))
            {
                ThrowIfError(doc.RootElement);
                if (!doc.RootElement.TryGetProperty("result", out var result)
                    || !result.TryGetProperty("type", out var type)
                    || type.GetString() != "subscription_started")
                {
                    throw new HerdrProtocolException("Abonnement nicht bestätigt");
                }
            }

            var subscription = new HerdrSubscription(stream, reader, id);
            stream = null;
            return subscription;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HerdrUnavailableException("Zeitüberschreitung beim Abonnieren");
        }
        catch (IOException ex)
        {
            throw new HerdrUnavailableException("Verbindung zu Herdr beim Abonnieren abgebrochen", ex);
        }
        catch (JsonException ex)
        {
            throw new HerdrProtocolException("ungültiges JSON beim Abonnieren", ex);
        }
        finally
        {
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static readonly Dictionary<string, object?> EmptyParams = new();

    private string NewId() => "bridge-" + Interlocked.Increment(ref _nextId).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static async Task WriteRequestAsync(Stream stream, string id, string method, object parameters, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        });
        var bytes = Encoding.UTF8.GetBytes(json + "\n");
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static void ThrowIfError(JsonElement root)
    {
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var code = error.TryGetProperty("code", out var c) ? c.GetString() ?? "unknown" : "unknown";
            var message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            throw new HerdrApiException(code, message);
        }
    }
}

/// <summary>Nachricht aus einem Abonnement.</summary>
public abstract record SubscriptionMessage;

/// <summary>Ein Ereignis (<c>{"event": …, "data": …}</c>).</summary>
public sealed record SubscriptionEvent(string Event, JsonElement Data) : SubscriptionMessage;

/// <summary>
/// Ende des Abonnements: <paramref name="ErrorCode"/> ist der Herdr-Fehlercode (z. B. <c>events_lost</c>)
/// oder null bei EOF/Abbruch.
/// </summary>
public sealed record SubscriptionEnded(string? ErrorCode) : SubscriptionMessage;

public sealed class HerdrSubscription : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly LineReader _reader;

    internal HerdrSubscription(Stream stream, LineReader reader, string requestId)
    {
        _stream = stream;
        _reader = reader;
        RequestId = requestId;
    }

    public string RequestId { get; }

    /// <summary>Liest die nächste Nachricht. Nach <see cref="SubscriptionEnded"/> nicht weiter aufrufen.</summary>
    public async Task<SubscriptionMessage> ReadAsync(CancellationToken ct)
    {
        while (true)
        {
            string? line;
            try
            {
                line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return new SubscriptionEnded(null);
            }
            catch (ObjectDisposedException)
            {
                return new SubscriptionEnded(null);
            }
            catch (HerdrProtocolException)
            {
                return new SubscriptionEnded("bridge_line_too_long");
            }

            if (line is null)
            {
                return new SubscriptionEnded(null);
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;

                // Fehler auf dem Stream: {"id": <abo-id>, "error": {"code": "events_lost", …}} – danach schließt Herdr.
                if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                {
                    var code = error.TryGetProperty("code", out var c) ? c.GetString() : null;
                    return new SubscriptionEnded(code ?? "unknown_error");
                }

                if (root.TryGetProperty("event", out var ev) && ev.ValueKind == JsonValueKind.String
                    && root.TryGetProperty("data", out var data))
                {
                    return new SubscriptionEvent(ev.GetString()!, data.Clone());
                }

                // Unbekannte Zeile: ignorieren (vorwärtskompatibel), aber nicht interpretieren.
            }
            catch (JsonException)
            {
                return new SubscriptionEnded("bridge_bad_json");
            }
        }
    }

    public ValueTask DisposeAsync() => _stream.DisposeAsync();
}
