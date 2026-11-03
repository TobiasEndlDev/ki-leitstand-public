using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using HerdrBridge.Approvals;
using HerdrBridge.Commands;
using HerdrBridge.Config;
using HerdrBridge.Herdr;
using HerdrBridge.Jobs;
using HerdrBridge.Mqtt;
using HerdrBridge.SecretGuard;
using HerdrBridge.Tests.Fakes;
using HerdrBridge.Workflow;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HerdrBridge.Tests;

/// <summary>Herdr-Fake für den Workflow: kennt nur die Methoden der Annahme-Sitzung, protokolliert jeden Aufruf.</summary>
internal sealed class ScriptedHerdr : IHerdrTransport
{
    public ConcurrentQueue<(string Method, string Params)> Calls { get; } = new();
    public List<(string Id, string Label)> Workspaces { get; } = [("w1", "leitstand")];
    public Dictionary<string, string> Agents { get; } = [];
    public Dictionary<string, string> Panes { get; } = []; // pane_id -> workspace_id
    public Dictionary<string, string> Names { get; } = []; // pane_id -> Agentname
    public Dictionary<string, string> Cwds { get; } = []; // pane_id -> cwd
    public string StartStatus { get; set; } = "idle";
    public string VisibleText { get; set; } = "Claude Code";
    private int _next = 10;

    public string Endpoint => "scripted";
    public string? ReadInstanceMarker() => "1";
    public Task<Stream> ConnectAsync(CancellationToken ct) => Task.FromResult<Stream>(new ReplyStream(this));

    public IEnumerable<string> Methods => Calls.Select(c => c.Method);

    public int Count(string method) => Calls.Count(c => c.Method == method);

    internal string Handle(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var id = doc.RootElement.GetProperty("id").GetString();
        var method = doc.RootElement.GetProperty("method").GetString()!;
        var p = doc.RootElement.GetProperty("params");
        Calls.Enqueue((method, p.GetRawText()));
        string Ok(string result) => "{\"id\":\"" + id + "\",\"result\":" + result + "}";
        string Err(string code) => "{\"id\":\"" + id + "\",\"error\":{\"code\":\"" + code + "\",\"message\":\"x\"}}";
        switch (method)
        {
            case "session.snapshot":
                var panes = string.Join(',', Panes.Select(q => $"{{\"pane_id\":\"{q.Key}\",\"workspace_id\":\"{q.Value}\",\"tab_id\":\"t\",\"cwd\":{System.Text.Json.JsonSerializer.Serialize(Cwds.GetValueOrDefault(q.Key))}}}"));
                var agents = string.Join(',', Agents.Select(q => $"{{\"pane_id\":\"{q.Key}\",\"workspace_id\":\"{Panes.GetValueOrDefault(q.Key, "w")}\",\"tab_id\":\"t\",\"name\":\"{Names.GetValueOrDefault(q.Key, "x")}\",\"agent_status\":\"{q.Value}\"}}"));
                var ws = string.Join(',', Workspaces.Select((w, i) => $"{{\"workspace_id\":\"{w.Id}\",\"number\":{i + 1},\"label\":\"{w.Label}\"}}"));
                return Ok("{\"type\":\"session_snapshot\",\"snapshot\":{\"protocol\":22,\"workspaces\":[" + ws + "],\"tabs\":[],\"panes\":[" + panes + "],\"agents\":[" + agents + "]}}");
            case "workspace.create":
                var wid = "w" + _next++;
                Workspaces.Add((wid, p.GetProperty("label").GetString()!));
                return Ok("{\"type\":\"workspace_info\",\"workspace\":{\"workspace_id\":\"" + wid + "\",\"number\":2,\"label\":\"workflow\"}}");
            case "pane.split":
                var pane = p.GetProperty("workspace_id").GetString() + ":p" + _next++;
                Panes[pane] = p.GetProperty("workspace_id").GetString()!;
                Cwds[pane] = p.GetProperty("cwd").GetString()!;
                return Ok("{\"type\":\"pane_info\",\"pane\":{\"pane_id\":\"" + pane + "\",\"workspace_id\":\"w\",\"tab_id\":\"t\"}}");
            case "agent.start":
                Agents[p.GetProperty("pane_id").GetString()!] = StartStatus;
                Names[p.GetProperty("pane_id").GetString()!] = p.GetProperty("name").GetString()!;
                return Ok("{\"type\":\"agent_started\",\"agent\":{\"pane_id\":\"x\",\"workspace_id\":\"w\",\"tab_id\":\"t\"},\"argv\":[]}");
            case "agent.get":
                var t = p.GetProperty("target").GetString()!;
                return Agents.TryGetValue(t, out var st)
                    ? Ok("{\"type\":\"agent_info\",\"agent\":{\"pane_id\":\"" + t + "\",\"workspace_id\":\"w\",\"tab_id\":\"t\",\"agent_status\":\"" + st + "\"}}")
                    : Err("agent_not_found");
            case "pane.get":
                var pid = p.GetProperty("pane_id").GetString()!;
                return Panes.ContainsKey(pid)
                    ? Ok("{\"type\":\"pane_info\",\"pane\":{\"pane_id\":\"" + pid + "\",\"workspace_id\":\"w\",\"tab_id\":\"t\"}}")
                    : Err("pane_not_found");
            case "agent.read":
                return Ok("{\"type\":\"pane_read\",\"read\":{\"text\":" + System.Text.Json.JsonSerializer.Serialize(VisibleText) + "}}");
            case "pane.close":
                var closed = p.GetProperty("pane_id").GetString()!;
                Panes.Remove(closed);
                Names.Remove(closed);
                Agents.Remove(closed);
                return Ok("{\"type\":\"ok\"}");
            default:
                return Ok("{\"type\":\"ok\"}");
        }
    }

    private sealed class ReplyStream(ScriptedHerdr owner) : Stream
    {
        private byte[] _reply = [];
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            _reply = Encoding.UTF8.GetBytes(owner.Handle(Encoding.UTF8.GetString(buffer.Span).Trim()) + "\n");
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var n = Math.Min(buffer.Length, _reply.Length - _pos);
            _reply.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return ValueTask.FromResult(n);
        }
    }
}

internal sealed class WorkflowHarness : IAsyncDisposable
{
    public const string PromptTemplate = "Prüfe das Briefing {{id}}. Schreibe session-done.json für {{id}}.";
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero));
    public CaptureSink Sink { get; } = new();
    public MemoryAudit Audit { get; } = new();
    public ScriptedHerdr Herdr { get; } = new();
    public BridgeHub Hub { get; }
    public HerdrClient Client { get; }
    public WorkflowService Service { get; }
    public CommandProcessor Processor { get; }
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "herdr-wf-" + Guid.NewGuid().ToString("N"));
    public string Root => Path.Combine(Dir, "ki-workflow");
    public string Downloads => Path.Combine(Dir, "Downloads");
    public string Data => Path.Combine(Dir, "data");
    public WorkflowConfig Config { get; }
    private int _req;

    /// <summary>Nach dem Start melden die Agenten <c>working</c> (die Sitzung ist bereit, arbeitet aber noch).</summary>
    public bool Working { get; set; }

    public WorkflowHarness(bool enabled = true, string? register = "v: 0\n")
    {
        Directory.CreateDirectory(Downloads);
        Directory.CreateDirectory(Path.Combine(Data, "prompts"));
        Directory.CreateDirectory(Path.Combine(Root, "config"));
        File.WriteAllText(Path.Combine(Data, "prompts", "briefing_neu.md"), PromptTemplate);
        File.WriteAllText(Path.Combine(Data, "briefing-checkliste.md"), "# Checkliste\n");
        if (register is not null)
        {
            File.WriteAllText(Path.Combine(Root, "projects.yaml"), register);
        }

        Config = new WorkflowConfig { Enabled = enabled, Root = Root, Downloads = Downloads, DataDir = Data };
        Hub = new BridgeHub(Time, new AgentsConfig(), 22, "test", NullLogger<BridgeHub>.Instance);
        Client = new HerdrClient(Herdr, TimeSpan.FromSeconds(5));
        Service = new WorkflowService(Config, Client, Hub, Audit, Time, NullLogger<WorkflowService>.Instance, SecretPatterns.Defaults)
        {
            PollInterval = TimeSpan.Zero,
        };
        var approvals = new ApprovalService(new ApprovalStore(Time), Hub, Audit, Time, NullLogger<ApprovalService>.Instance, "x-" + Guid.NewGuid().ToString("N"));
        var jobs = new JobService(new Fakes.StaticJobSource([]), Client, Hub, Time, NullLogger<JobService>.Instance) { PollInterval = TimeSpan.Zero };
        Processor = new CommandProcessor(Hub, approvals, jobs, new FakeStrataControl(), Client, Audit, Time, NullLogger<CommandProcessor>.Instance,
            workflow: Service);
    }

    public async Task InitAsync()
    {
        await Hub.AttachAsync(Sink, CancellationToken.None);
        await Hub.SetHerdrOnlineAsync(true, CancellationToken.None);
        await Service.InitializeAsync(CancellationToken.None);
    }

    /// <summary>Briefing aus der Fixture mit anderer id (und optionaler Änderung).</summary>
    public static string Briefing(string id, Func<string, string>? edit = null)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "workflow", "briefing-workflow.md"))
            .Replace("\r\n", "\n", StringComparison.Ordinal).Replace("id: briefing-workflow", "id: " + id, StringComparison.Ordinal);
        return edit is null ? text : edit(text);
    }

    public string ProjectDir(string id) => Path.Combine(Root, "projects", id);

    /// <summary>Datei ablegen und zweimal im Abstand von 6 s abgleichen (Stabilitätsprüfung).</summary>
    public async Task DropAsync(string fileName, string content) => await DropAsync(fileName, Encoding.UTF8.GetBytes(content));

    public async Task DropAsync(string fileName, byte[] content)
    {
        await File.WriteAllBytesAsync(Path.Combine(Downloads, fileName), content);
        await Service.ScanAsync(CancellationToken.None);
        Time.Advance(TimeSpan.FromSeconds(6));
        await Service.ScanAsync(CancellationToken.None);
    }

    public BriefingEntry? Entry(string id) => Service.Snapshot().FirstOrDefault(e => e.Id == id);

    public async Task TickAsync() => await Service.TickAsync(CancellationToken.None);

    /// <summary>Entprellung abwarten und die Sitzung starten.</summary>
    public async Task StartAsync(string id)
    {
        await DropAsync($"briefing-{id}.md", Briefing(id));
        Time.Advance(TimeSpan.FromMinutes(3));
        await TickAsync();
        if (Working)
        {
            foreach (var pane in Herdr.Agents.Keys.ToList())
            {
                Herdr.Agents[pane] = "working";
            }
        }
    }

    public string PaneOf(string id) => Entry(id)!.PaneId!;

    public async Task WriteDoneAsync(string id, string ergebnis = "fertig", string ampel = "gruen", string? raw = null)
    {
        var json = raw ?? JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["v"] = 1, ["ereignis"] = "briefing_neu", ["id"] = id, ["ergebnis"] = ergebnis, ["ampel"] = ampel,
            ["push_text"] = "Demo · " + ampel, ["befunde"] = new[] { "Befund 1" }, ["plan"] = true, ["ts"] = "2026-11-03T12:10:00Z",
        });
        await File.WriteAllTextAsync(Path.Combine(ProjectDir(id), "session-done.json"), json);
    }

    /// <summary>Sitzung starten, session-done.json schreiben, beenden → <c>zur_entscheidung</c>; liefert die Nonce aus briefing_ready.</summary>
    public async Task<string> ReadyAsync(string id, string ergebnis = "fertig", string ampel = "gruen")
    {
        await StartAsync(id);
        await WriteDoneAsync(id, ergebnis, ampel);
        await TickAsync();
        return Nonce(id);
    }

    public string Nonce(string id) => Sink.Messages.Last(m => m.Topic == Topics.EventBriefingReady && m.Json.GetProperty("id").GetString() == id)
        .Json.GetProperty("nonce").GetString()!;

    public JsonElement State() => Sink.Messages.Last(m => m.Topic == Topics.StateWorkflow).Json;

    public IEnumerable<JsonElement> Events(string topic) => Sink.Messages.Where(m => m.Topic == topic).Select(m => m.Json);

    public async Task<CmdOutcome?> CommandAsync(string action, Dictionary<string, object?> fields)
    {
        Time.Advance(TimeSpan.FromSeconds(2)); // Rate-Limit 1/s
        var o = new Dictionary<string, object?>
        {
            ["v"] = 1, ["action"] = action, ["request_id"] = "req-" + (++_req).ToString("D8"),
            ["ts"] = Time.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
        };
        foreach (var (k, v) in fields)
        {
            o[k] = v;
        }

        return await Processor.HandleAsync(new IncomingCommand(Topics.CommandPrefix + action, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o)), false),
            CancellationToken.None);
    }

    public Task<CmdOutcome?> DecideAsync(string id, string nonce, string decision) =>
        CommandAsync("briefing_decision", new() { ["id"] = id, ["nonce"] = nonce, ["decision"] = decision });

    public async ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
