using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HerdrBridge.Herdr;

namespace HerdrBridge.Tests.Fakes;

/// <summary>
/// Herdr-Nachbildung über eine echte Named Pipe (gleiches Protokoll wie Herdr 0.9.4 unter Windows:
/// NDJSON, eine Anfrage je Verbindung, Abo-Verbindungen bleiben offen). Spielt den Snapshot aus
/// den Fixtures ab und protokolliert jede empfangene Methode.
/// </summary>
internal sealed class FakeHerdrServer : IAsyncDisposable
{
    private readonly ConcurrentBag<string> _methods = [];
    private readonly ConcurrentDictionary<Guid, Subscriber> _subscribers = new();
    private readonly Lock _snapshotLock = new();
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private JsonObject _snapshot;

    private sealed record Subscriber(Stream Stream, string RequestId, HashSet<string> StatusPanes, SemaphoreSlim WriteLock);

    public FakeHerdrServer(JsonObject snapshot)
    {
        _snapshot = snapshot;
        PipeName = "herdr-bridge-test-" + Guid.NewGuid().ToString("N");
    }

    public static FakeHerdrServer FromFixture() =>
        new((JsonObject)JsonNode.Parse(File.ReadAllText(TestData.FixturePath("snapshot-start.json")))!);

    public string PipeName { get; }

    public string Marker { get; private set; } = "1000:1";

    public IReadOnlyCollection<string> Methods => _methods.ToArray();

    public int SubscriberCount => _subscribers.Count;

    /// <summary>Abo-Anfragen mit ihrer Pane-Liste (für Prüfungen).</summary>
    public ConcurrentQueue<string[]> SubscriptionRequests { get; } = new();

    public bool Running => _cts is not null;

    /// <summary>Solange true, beantwortet der Server <c>session.snapshot</c> mit einem Fehler (Abos bleiben bestehen).</summary>
    public volatile bool FailSnapshots;

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>Herdr-Server beenden (alle Verbindungen schließen, Pipe weg).</summary>
    public async Task StopAsync()
    {
        if (_cts is null)
        {
            return;
        }

        await _cts.CancelAsync();
        foreach (var (id, sub) in _subscribers)
        {
            await sub.Stream.DisposeAsync();
            _subscribers.TryRemove(id, out _);
        }

        try
        {
            await _acceptLoop!;
        }
        catch (OperationCanceledException)
        {
        }

        _cts.Dispose();
        _cts = null;
    }

    /// <summary>Neustart mit neuer Instanzkennung (wie ein Herdr-Server-Neustart).</summary>
    public async Task RestartAsync(Action<JsonObject>? mutate = null)
    {
        await StopAsync();
        Marker = Random.Shared.Next(2000, 9999) + ":" + DateTime.UtcNow.Ticks;
        lock (_snapshotLock)
        {
            mutate?.Invoke(_snapshot);
        }

        Start();
    }

    public void MutateSnapshot(Action<JsonObject> mutate)
    {
        lock (_snapshotLock)
        {
            mutate(_snapshot);
        }
    }

    /// <summary>Status im Snapshot setzen und optional als Ereignis an Abonnenten der Pane senden.</summary>
    public async Task SetStatusAsync(string paneId, string status, bool emit = true)
    {
        string? agent = null;
        string? workspace = null;
        lock (_snapshotLock)
        {
            foreach (var key in new[] { "panes", "agents" })
            {
                foreach (var node in _snapshot[key]!.AsArray())
                {
                    if (node!["pane_id"]!.GetValue<string>() == paneId)
                    {
                        node["agent_status"] = status;
                        agent ??= node["agent"]?.GetValue<string>();
                        workspace ??= node["workspace_id"]!.GetValue<string>();
                    }
                }
            }
        }

        if (!emit)
        {
            return;
        }

        var line = JsonSerializer.Serialize(new
        {
            data = new { agent, agent_status = status, pane_id = paneId, workspace_id = workspace },
            @event = "pane.agent_status_changed",
        });
        foreach (var sub in _subscribers.Values.Where(s => s.StatusPanes.Contains(paneId)))
        {
            await WriteLineAsync(sub, line);
        }
    }

    /// <summary>Rohe Ereigniszeile an alle Abonnenten (Lebenszyklus-Ereignisse).</summary>
    public async Task BroadcastAsync(string line)
    {
        foreach (var sub in _subscribers.Values)
        {
            await WriteLineAsync(sub, line);
        }
    }

    /// <summary>Wie Herdr bei Überlauf: Fehlerzeile mit der Abo-ID, dann Stream schließen.</summary>
    public async Task SendEventsLostAsync()
    {
        var template = File.ReadAllText(TestData.FixturePath("events-lost.ndjson")).Trim();
        foreach (var (id, sub) in _subscribers)
        {
            await WriteLineAsync(sub, template.Replace("$ID", sub.RequestId));
            await sub.Stream.DisposeAsync();
            _subscribers.TryRemove(id, out _);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try
            {
                await pipe.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync();
                return;
            }

            _ = Task.Run(() => HandleConnectionAsync(pipe, ct), CancellationToken.None);
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var keepOpen = false;
        try
        {
            var line = await ReadLineAsync(pipe, ct);
            if (line is null)
            {
                return;
            }

            using var doc = JsonDocument.Parse(line);
            var id = doc.RootElement.GetProperty("id").GetString()!;
            var method = doc.RootElement.GetProperty("method").GetString()!;
            var parameters = doc.RootElement.GetProperty("params");
            _methods.Add(method);

            string response;
            switch (method)
            {
                case "session.snapshot" when FailSnapshots:
                    response = Error(id, "internal", "snapshot failed (test)");
                    break;

                case "session.snapshot":
                    string snap;
                    lock (_snapshotLock)
                    {
                        snap = _snapshot.ToJsonString();
                    }

                    response = "{\"id\":\"" + id + "\",\"result\":{\"type\":\"session_snapshot\",\"snapshot\":" + snap + "}}";
                    break;

                case "pane.get":
                    var paneId = parameters.GetProperty("pane_id").GetString()!;
                    var pane = Find("panes", paneId);
                    response = pane is null
                        ? Error(id, "pane_not_found", $"pane {paneId} not found")
                        : "{\"id\":\"" + id + "\",\"result\":{\"type\":\"pane_info\",\"pane\":" + pane + "}}";
                    break;

                case "agent.get":
                    var target = parameters.GetProperty("target").GetString()!;
                    var agent = Find("agents", target);
                    response = agent is null
                        ? Error(id, "agent_not_found", "no agent")
                        : "{\"id\":\"" + id + "\",\"result\":{\"type\":\"agent_info\",\"agent\":" + agent + "}}";
                    break;

                case "events.subscribe":
                    var statusPanes = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var s in parameters.GetProperty("subscriptions").EnumerateArray())
                    {
                        if (s.GetProperty("type").GetString() == "pane.agent_status_changed")
                        {
                            statusPanes.Add(s.GetProperty("pane_id").GetString()!);
                        }
                    }

                    SubscriptionRequests.Enqueue(statusPanes.Order().ToArray());
                    var missing = statusPanes.FirstOrDefault(p => Find("panes", p) is null);
                    if (missing is not null)
                    {
                        response = Error(id, "pane_not_found", $"pane {missing} not found");
                        break;
                    }

                    var sub = new Subscriber(pipe, id, statusPanes, new SemaphoreSlim(1, 1));
                    await WriteLineAsync(sub, "{\"id\":\"" + id + "\",\"result\":{\"type\":\"subscription_started\"}}");
                    _subscribers[Guid.NewGuid()] = sub;
                    keepOpen = true;
                    return;

                case "agent.send_keys" or "agent.prompt" or "pane.split" or "agent.start" or "agent.read":
                    Calls.Enqueue((method, parameters.GetRawText()));
                    response = HandleMutation(id, method, parameters);
                    break;

                default:
                    response = Error(id, "invalid_request", $"unknown variant `{method}`");
                    break;
            }

            var bytes = Encoding.UTF8.GetBytes(response + "\n");
            await pipe.WriteAsync(bytes, ct);
            await pipe.FlushAsync(ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            if (!keepOpen)
            {
                await pipe.DisposeAsync();
            }
        }
    }

    /// <summary>Schreibende Aufrufe mit Parametern (Phase 4).</summary>
    public ConcurrentQueue<(string Method, string Params)> Calls { get; } = new();

    /// <summary>Antwort auf agent.read (sichtbarer Bildschirm).</summary>
    public string VisibleText { get; set; } = "Claude Code\n> \n? for shortcuts";

    /// <summary>Status, den ein per agent.start gestarteter Agent bekommt.</summary>
    public string StartedAgentStatus { get; set; } = "idle";

    private int _nextPane = 50;

    private string HandleMutation(string id, string method, JsonElement p)
    {
        lock (_snapshotLock)
        {
            switch (method)
            {
                case "agent.send_keys":
                {
                    var target = p.GetProperty("target").GetString()!;
                    return Find("agents", target) is null
                        ? Error(id, "agent_not_found", $"agent target {target} not found")
                        : "{\"id\":\"" + id + "\",\"result\":{\"type\":\"ok\"}}";
                }

                case "pane.split":
                {
                    var ws = p.GetProperty("workspace_id").GetString()!;
                    var paneId = ws + ":p" + Interlocked.Increment(ref _nextPane);
                    var pane = new JsonObject
                    {
                        ["pane_id"] = paneId, ["workspace_id"] = ws, ["tab_id"] = ws + ":t1", ["agent_status"] = "unknown",
                        ["cwd"] = p.GetProperty("cwd").GetString(),
                    };
                    _snapshot["panes"]!.AsArray().Add(pane);
                    return "{\"id\":\"" + id + "\",\"result\":{\"type\":\"pane_info\",\"pane\":" + pane.ToJsonString() + "}}";
                }

                case "agent.start":
                {
                    var paneId = p.GetProperty("pane_id").GetString()!;
                    var agent = new JsonObject
                    {
                        ["pane_id"] = paneId, ["workspace_id"] = paneId.Split(':')[0], ["tab_id"] = paneId.Split(':')[0] + ":t1",
                        ["name"] = p.GetProperty("name").GetString(), ["agent"] = p.GetProperty("kind").GetString(),
                        ["agent_status"] = StartedAgentStatus,
                    };
                    _snapshot["agents"]!.AsArray().Add(agent);
                    return "{\"id\":\"" + id + "\",\"result\":{\"type\":\"agent_started\",\"agent\":" + agent.ToJsonString() + ",\"argv\":[]}}";
                }

                case "agent.read":
                    return "{\"id\":\"" + id + "\",\"result\":{\"type\":\"pane_read\",\"read\":" + JsonSerializer.Serialize(new
                    {
                        pane_id = p.GetProperty("target").GetString(), source = "visible", format = "text", text = VisibleText, truncated = false,
                    }) + "}}";

                default: // agent.prompt
                {
                    var target = p.GetProperty("target").GetString()!;
                    var agent = Find("agents", target);
                    return agent is null
                        ? Error(id, "agent_not_found", "no agent")
                        : "{\"id\":\"" + id + "\",\"result\":{\"type\":\"agent_prompted\",\"agent\":" + agent + "}}";
                }
            }
        }
    }

    private string? Find(string collection, string paneId)
    {
        lock (_snapshotLock)
        {
            return _snapshot[collection]!.AsArray()
                .FirstOrDefault(n => n!["pane_id"]!.GetValue<string>() == paneId)?.ToJsonString();
        }
    }

    private static string Error(string id, string code, string message) =>
        JsonSerializer.Serialize(new { id, error = new { code, message } });

    private async Task WriteLineAsync(Subscriber sub, string line)
    {
        await sub.WriteLock.WaitAsync();
        try
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            await sub.Stream.WriteAsync(bytes);
            await sub.Stream.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            foreach (var (id, s) in _subscribers)
            {
                if (ReferenceEquals(s, sub))
                {
                    _subscribers.TryRemove(id, out _);
                }
            }
        }
        finally
        {
            sub.WriteLock.Release();
        }
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(one, ct);
            if (n == 0)
            {
                return buffer.Count > 0 ? Encoding.UTF8.GetString(buffer.ToArray()) : null;
            }

            if (one[0] == (byte)'\n')
            {
                return Encoding.UTF8.GetString(buffer.ToArray());
            }

            buffer.Add(one[0]);
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}

/// <summary>Transport auf die Pipe des Fake-Servers, Instanzkennung vom Fake.</summary>
internal sealed class FakeServerTransport(FakeHerdrServer server) : IHerdrTransport
{
    private readonly NamedPipeHerdrTransport _inner = new(server.PipeName, TimeSpan.FromMilliseconds(500));

    public string Endpoint => server.PipeName;

    public Task<Stream> ConnectAsync(CancellationToken ct) => _inner.ConnectAsync(ct);

    public string? ReadInstanceMarker() => server.Running ? server.Marker : null;
}
