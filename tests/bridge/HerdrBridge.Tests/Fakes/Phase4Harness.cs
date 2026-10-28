using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using HerdrBridge.Agents;
using HerdrBridge.Approvals;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Config;
using HerdrBridge.Herdr;
using HerdrBridge.Jobs;
using HerdrBridge.Mqtt;
using HerdrBridge.Strata;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HerdrBridge.Tests.Fakes;

internal sealed class MemoryAudit : IAuditLog
{
    public ConcurrentQueue<AuditEntry> Entries { get; } = new();

    public void Write(AuditEntry entry) => Entries.Enqueue(entry);
}

internal sealed class StaticJobSource(IReadOnlyList<JobDefinition> jobs) : IJobSource
{
    public IReadOnlyList<JobDefinition> Current() => jobs;
}

internal sealed class FakeStrataControl : IStrataControl
{
    public ConcurrentQueue<string> Modes { get; } = new();
    public int ExitCode { get; set; }

    public Task<CommandProbeResult> SetModeAsync(string mode, CancellationToken ct)
    {
        Modes.Enqueue(mode);
        return Task.FromResult(new CommandProbeResult(ProbeOutcome.Ok, ExitCode, null));
    }
}

/// <summary>Bridge-Kern für Phase-4-Tests: Hub + CaptureSink, Fake-Herdr, Freigaben, Jobs, Fake-Strata, FakeTimeProvider.</summary>
internal sealed class Phase4Harness : IAsyncDisposable
{
    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
    public CaptureSink Sink { get; } = new();
    public MemoryAudit Audit { get; } = new();
    public FakeStrataControl Strata { get; } = new();
    public FakeHerdrServer Herdr { get; } = FakeHerdrServer.FromFixture();
    public BridgeHub Hub { get; }
    public HerdrClient Client { get; }
    public ApprovalStore Store { get; }
    public ApprovalService Approvals { get; }
    public JobService Jobs { get; }
    public CommandProcessor Processor { get; }
    public string WorkRoot { get; }
    public string PipeName { get; } = "herdr-approve-test-" + Guid.NewGuid().ToString("N");

    public Phase4Harness(Func<string, IReadOnlyList<JobDefinition>>? jobs = null, string? herdrSocketPath = null)
    {
        WorkRoot = Path.Combine(Path.GetTempPath(), "herdr-p4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(WorkRoot);
        Herdr.Start();
        Hub = new BridgeHub(Time, new AgentsConfig(), 22, "0.4.0-test", NullLogger<BridgeHub>.Instance);
        Client = new HerdrClient(new FakeServerTransport(Herdr), TimeSpan.FromSeconds(5));
        Store = new ApprovalStore(Time);
        Approvals = new ApprovalService(Store, Hub, Audit, Time, NullLogger<ApprovalService>.Instance, PipeName, herdrSocketPath: herdrSocketPath);
        Jobs = new JobService(new StaticJobSource(jobs?.Invoke(WorkRoot) ?? DefaultJobs(WorkRoot)), Client, Hub, Time,
            NullLogger<JobService>.Instance) { PollInterval = TimeSpan.Zero };
        Processor = new CommandProcessor(Hub, Approvals, Jobs, Strata, Client, Audit, Time, NullLogger<CommandProcessor>.Instance);
    }

    public static IReadOnlyList<JobDefinition> DefaultJobs(string root) =>
    [
        new("job_a", "Job A", "Leitstand Bau", Path.Combine(root, "a"), JobDefinition.NewAgent, "job-a", "claude", "auto", null, null, "low",
            "Auftrag A\nZeile 2"),
        new("job_b", "Job B", "Leitstand Bau", Path.Combine(root, "a"), JobDefinition.NewAgent, "job-b", "claude", "auto", "plan.md",
            "Freigabe: OK von Tobias", "low", "Auftrag B"),
        new("job_ws", "Job WS", "Gibt es nicht", Path.Combine(root, "a"), JobDefinition.NewAgent, "job-ws", "claude", "auto", null, null,
            "low", "Auftrag WS"),
        new("job_lead", "Job Lead", "Leitstand Bau", Path.Combine(root, "a"), JobDefinition.NewAgent, "worker", "claude", "auto", null, null,
            "low", "Auftrag Lead"),
    ];

    public async Task InitAsync()
    {
        Directory.CreateDirectory(Path.Combine(WorkRoot, "a"));
        await Hub.AttachAsync(Sink, CancellationToken.None);
        await Hub.SetHerdrOnlineAsync(true, CancellationToken.None);
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(TestData.LoadFixtureSnapshot(), Time.GetUtcNow());
        await Hub.PublishAgentsNowAsync(tracker.BuildAllViews(), CancellationToken.None);
        Client.Policy = JobCatalog.BuildPolicy(Jobs.Jobs);
    }

    /// <summary>Gültiges Kommando als JSON (Felder überschreibbar, null = weglassen).</summary>
    public string Cmd(string action, Dictionary<string, object?>? fields = null, string? requestId = null, DateTimeOffset? ts = null)
    {
        var o = new Dictionary<string, object?>
        {
            ["v"] = 1, ["action"] = action, ["request_id"] = requestId ?? "req-" + Guid.NewGuid().ToString("N")[..16],
            ["ts"] = (ts ?? Time.GetUtcNow()).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", System.Globalization.CultureInfo.InvariantCulture),
        };
        foreach (var (k, v) in fields ?? [])
        {
            if (v is null)
            {
                o.Remove(k);
            }
            else
            {
                o[k] = v;
            }
        }

        return JsonSerializer.Serialize(o);
    }

    public Task<CmdOutcome?> SendAsync(string json, string? topic = null, bool retained = false)
    {
        string action;
        try
        {
            action = JsonDocument.Parse(json).RootElement.GetProperty("action").GetString() ?? "x";
        }
        catch (Exception)
        {
            action = "approval";
        }

        return Processor.HandleAsync(new IncomingCommand(topic ?? Topics.CommandPrefix + action, Encoding.UTF8.GetBytes(json), retained),
            CancellationToken.None);
    }

    /// <summary>Hook-Anfrage direkt an den Dienst (ohne Pipe); Task endet mit der Antwortzeile.</summary>
    public Task<string> RequestApprovalAsync(string paneId = "w4:p1", string command = "npm test", Task? hookGone = null, string? socketPath = null)
    {
        var line = HerdrBridge.Approval.ApprovalProtocol.BuildRequest("approval", paneId, "w4", "s", "t", "Bash",
            System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new { command })), WorkRoot, socketPath);
        return Approvals.HandleRequestAsync(line, hookGone ?? new TaskCompletionSource().Task, CancellationToken.None);
    }

    public async Task<Approvals.Approval> WaitOpenAsync(int count = 1)
    {
        for (var i = 0; i < 200; i++)
        {
            var open = Store.OpenNormal();
            if (open.Count >= count)
            {
                return open[count - 1];
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("keine offene Freigabe");
    }

    public Dictionary<string, object?> Decision(Approvals.Approval a, string decision = "allow", string? nonce = null) => new()
    {
        ["approval_id"] = a.Id, ["nonce"] = nonce ?? a.Nonce, ["decision"] = decision,
    };

    public JsonElement Result(string requestId) =>
        Sink.Messages.Last(m => m.Topic == Topics.CommandResultPrefix + requestId).Json;

    public async ValueTask DisposeAsync()
    {
        await Herdr.DisposeAsync();
        try
        {
            Directory.Delete(WorkRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
