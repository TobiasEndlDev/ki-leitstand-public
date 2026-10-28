using System.Text.Json;
using HerdrApprove;
using HerdrBridge.Approval;
using HerdrBridge.Commands;
using HerdrBridge.Herdr;
using HerdrBridge.Jobs;
using HerdrBridge.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace HerdrBridge.Tests;

/// <summary>approval-v1 v1.0.1 §10 (bridge-phase4-answers-2): Q-1, Q-2, Q-3, Q-7, Q-8, --config.</summary>
public class Phase4Nachtrag2Tests
{
    private static string Rid() => "rid-" + Guid.NewGuid().ToString("N")[..20];

    // ---- Q-1 Vertrauensdialog ----

    // Bildschirm aus dem Live-Befund (Test-Pane, jedes Wort umgebrochen).
    private const string LiveTrustScreen =
        " Claude\n Code'll be\n able to\n read,\n edit, and\n execute\n files\n here.\n\n Security\n guide\n\n ❯ No, exit\n   Yes, I\n   trust\n   this\n   folder\n Enter to\n confirm ·\n Esc to\n cancel";

    [Theory]
    [InlineData(LiveTrustScreen, true)]
    [InlineData("Do you trust the files in this folder?\n❯ 1. Yes, proceed\n  2. No, exit", true)]
    [InlineData("╭───╮\n│ ✻ Welcome to Claude Code │\n> \n? for shortcuts", false)]
    [InlineData("", false)]
    public void TrustDialog_Detected(string screen, bool expected) => Assert.Equal(expected, JobService.IsTrustDialog(screen));

    [Fact]
    public async Task Job_TrustDialog_RejectedPreconditionAndNoPrompt()
    {
        await using var h = new Phase4Harness();
        await h.InitAsync();
        h.Herdr.VisibleText = LiveTrustScreen;
        var rid = Rid();
        var outcome = await h.SendAsync(h.Cmd("job_run", new() { ["job_id"] = "job_a" }, rid));
        Assert.Equal("rejected", outcome!.Result);
        Assert.Equal(CmdReasons.JobPrecondition, outcome.Reason);
        Assert.Equal("Ordner nicht vertraut", h.Result(rid).GetProperty("detail").GetString());
        Assert.DoesNotContain(h.Herdr.Calls, c => c.Method == "agent.prompt");
        var read = JsonDocument.Parse(h.Herdr.Calls.Single(c => c.Method == "agent.read").Params).RootElement;
        Assert.Equal("visible", read.GetProperty("source").GetString());
        Assert.Equal(40, read.GetProperty("lines").GetInt32());
    }

    [Fact]
    public void Allowlist_AgentRead_OnlyVisibleUpTo40Lines()
    {
        var policy = MutationPolicy.ReadOnly;
        HerdrMethods.EnsureAllowed("agent.read", new Dictionary<string, object?> { ["target"] = "w1:p1", ["source"] = "visible", ["lines"] = 40L }, policy);
        foreach (var p in new[]
        {
            new Dictionary<string, object?> { ["target"] = "w1:p1", ["source"] = "recent", ["lines"] = 40L },
            new Dictionary<string, object?> { ["target"] = "w1:p1", ["source"] = "visible", ["lines"] = 41L },
            new Dictionary<string, object?> { ["target"] = "w1:p1", ["source"] = "visible", ["lines"] = 0L },
            new Dictionary<string, object?> { ["target"] = "w1:p1", ["source"] = "visible" },
            new Dictionary<string, object?> { ["target"] = "w1:p1", ["source"] = "visible", ["lines"] = 10L, ["format"] = "ansi" },
        })
        {
            Assert.Throws<HerdrMethodNotAllowedException>(() => HerdrMethods.EnsureAllowed("agent.read", p, policy));
        }

        Assert.DoesNotContain("agent.read", HerdrMethods.Allowed); // nicht im ungeprüften Lese-Pfad
    }

    // ---- Q-2 terminal bei working ----

    [Fact]
    public async Task HighRiskHint_Terminal_WhenAgentReportsWorkingAfterHint()
    {
        await using var h = new Phase4Harness();
        await h.InitAsync();
        await h.RequestApprovalAsync("w4:p1", "git push --force"); // w4:p1 (lead) ist idle, nie blocked
        h.Time.Advance(TimeSpan.FromSeconds(5));
        var tracker = new Agents.AgentTracker();
        var snap = TestData.LoadFixtureSnapshot();
        tracker.ApplySnapshot(snap, h.Time.GetUtcNow() - TimeSpan.FromSeconds(10));
        var ev = new PaneAgentStatusChangedEvent { PaneId = "w4:p1", WorkspaceId = "w4", Agent = "claude", AgentStatus = "working" };
        Assert.NotNull(tracker.ApplyStatusEvent(ev, h.Time.GetUtcNow()));
        h.Hub.UpdateAgents(tracker.BuildAllViews());
        var resolved = await h.Sink.WaitForAsync(m => m.Topic == Topics.EventApprovalResolved);
        Assert.Equal("terminal", resolved.Json.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task HighRiskHint_NotTerminal_WhenWorkingSinceBeforeHint()
    {
        await using var h = new Phase4Harness();
        await h.InitAsync();
        // w4:p2 (worker) ist schon vor dem Hinweis working (since_exact false aus dem Abgleich) → bleibt offen
        await h.RequestApprovalAsync("w4:p2", "git push --force");
        var tracker = new Agents.AgentTracker();
        tracker.ApplySnapshot(TestData.LoadFixtureSnapshot(), h.Time.GetUtcNow());
        h.Hub.UpdateAgents(tracker.BuildAllViews());
        await Task.Delay(100);
        Assert.DoesNotContain(h.Sink.Messages, m => m.Topic == Topics.EventApprovalResolved);
    }

    // ---- Q-3 local_ai_mode 1 je 30 s ----

    [Fact]
    public async Task LocalAiMode_AtMostOncePer30s()
    {
        await using var h = new Phase4Harness();
        await h.InitAsync();
        Assert.Equal("ok", (await h.SendAsync(h.Cmd("local_ai_mode", new() { ["mode"] = "bereit" })))!.Result);
        h.Time.Advance(TimeSpan.FromSeconds(5));
        var rid = Rid();
        await h.SendAsync(h.Cmd("local_ai_mode", new() { ["mode"] = "aus" }, rid));
        Assert.Equal(CmdReasons.RateLimited, h.Result(rid).GetProperty("reason").GetString());
        h.Time.Advance(TimeSpan.FromSeconds(25));
        Assert.Equal("ok", (await h.SendAsync(h.Cmd("local_ai_mode", new() { ["mode"] = "aus" })))!.Result);
        Assert.Equal(["bereit", "aus"], h.Strata.Modes);
    }

    // ---- Q-7 Herdr-Session ----

    private const string BridgeSocket = @"C:\Users\t\AppData\Roaming\herdr\herdr.sock";

    [Fact]
    public async Task OtherSession_NoDecision()
    {
        await using var h = new Phase4Harness(herdrSocketPath: BridgeSocket);
        await h.InitAsync();
        var r = JsonDocument.Parse(await h.RequestApprovalAsync(socketPath: @"C:\Users\t\AppData\Roaming\herdr\sessions\test\herdr.sock")).RootElement;
        Assert.Equal("no_decision", r.GetProperty("decision").GetString());
        Assert.Equal("other_session", r.GetProperty("reason").GetString());
        var missing = JsonDocument.Parse(await h.RequestApprovalAsync(socketPath: null)).RootElement;
        Assert.Equal("no_decision", missing.GetProperty("decision").GetString());
        Assert.Empty(h.Store.OpenNormal());
    }

    [Fact]
    public async Task SameSession_DifferentSpelling_Accepted()
    {
        await using var h = new Phase4Harness(herdrSocketPath: BridgeSocket);
        await h.InitAsync();
        _ = h.RequestApprovalAsync(socketPath: "c:/users/t/appdata/roaming/herdr/herdr.sock");
        var a = await h.WaitOpenAsync();
        Assert.Equal("leitstand-bau/lead", a.AgentId);
    }

    [Fact]
    public async Task HighRisk_OtherSession_HintWithoutAgent()
    {
        await using var h = new Phase4Harness(herdrSocketPath: BridgeSocket);
        await h.InitAsync();
        await h.RequestApprovalAsync("w4:p1", "git push -f", socketPath: @"C:\other\herdr.sock");
        var ev = h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalRequested).Json;
        Assert.Equal("high", ev.GetProperty("risk").GetString());
        Assert.Equal(JsonValueKind.Null, ev.GetProperty("id").ValueKind);
    }

    [Fact]
    public async Task Hook_SendsHerdrSocketPath()
    {
        var name = "herdr-approve-sock-" + Guid.NewGuid().ToString("N");
        string? sent = null;
        using var cts = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            await using var pipe = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1,
                System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync(cts.Token);
            var line = await ApprovalProtocol.ReadLineAsync(pipe, ApprovalProtocol.MaxLineBytes, cts.Token);
            sent = JsonDocument.Parse(line!).RootElement.GetProperty("herdr_socket_path").GetString();
            await ApprovalProtocol.WriteLineAsync(pipe, ApprovalProtocol.BuildResponse("no_decision", null, null), cts.Token);
        });
        var env = new Dictionary<string, string?> { ["HERDR_ENV"] = "1", ["HERDR_PANE_ID"] = "w1:p1", ["HERDR_SOCKET_PATH"] = BridgeSocket };
        var stdin = JsonSerializer.Serialize(new { hook_event_name = "PermissionRequest", tool_name = "Bash", tool_input = new { command = "ls" }, cwd = @"C:\repo" });
        await HookRunner.RunAsync(stdin, new HookOptions { PipeName = name, GetEnv = n => env.GetValueOrDefault(n), Total = TimeSpan.FromSeconds(5) },
            CancellationToken.None);
        await server.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(BridgeSocket, sent);
    }

    // ---- Q-8 request_ids dauerhaft ----

    [Fact]
    public void RequestIds_PersistAcrossRestart_24h_IgnoresGarbage()
    {
        var dir = Path.Combine(Path.GetTempPath(), "herdr-rid-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(dir, "state", "request-ids.txt");
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero));
        var store = new RequestIdStore(time, file: file);
        Assert.Equal(RequestIdStore.Outcome.New, store.TryAdd("old-request-1"));
        time.Advance(TimeSpan.FromHours(23));
        Assert.Equal(RequestIdStore.Outcome.New, store.TryAdd("new-request-2"));
        File.AppendAllText(file, "kaputt\n123 bad id mit leerzeichen\n");

        // „Neustart“
        var restarted = new RequestIdStore(time, file: file);
        Assert.Equal(2, restarted.Count);
        Assert.Equal(RequestIdStore.Outcome.Duplicate, restarted.TryAdd("old-request-1"));
        Assert.Equal(RequestIdStore.Outcome.Duplicate, restarted.TryAdd("new-request-2"));
        Assert.DoesNotContain("kaputt", File.ReadAllText(file)); // beim Laden verdichtet

        time.Advance(TimeSpan.FromHours(2)); // old ist jetzt 25 h alt
        var later = new RequestIdStore(time, file: file);
        Assert.Equal(RequestIdStore.Outcome.New, later.TryAdd("old-request-1"));
        Assert.Equal(RequestIdStore.Outcome.Duplicate, later.TryAdd("new-request-2"));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void RequestIds_DefaultFile_UnderLocalAppDataState()
    {
        Assert.EndsWith(Path.Combine("herdr-ha-bridge", "state", "request-ids.txt"), RequestIdStore.DefaultFile);
        Assert.Equal(RequestIdStore.DefaultFile, new Config.StateConfig().RequestIdsFile);
    }

    // ---- --config fehlt → startet nicht ----

    [Fact]
    public async Task MissingConfigFile_ExitCode2_NoStart()
    {
        var code = await Program.Main(["--dry-run", "--config", Path.Combine(Path.GetTempPath(), "gibt-es-nicht-" + Guid.NewGuid().ToString("N") + ".yaml")]);
        Assert.Equal(2, code);
    }

    [Fact]
    public async Task CommandFile_WithoutExplicitSocket_ExitCode2()
    {
        var cfg = Path.Combine(Path.GetTempPath(), "herdr-cfg-" + Guid.NewGuid().ToString("N") + ".yaml");
        File.WriteAllText(cfg, "logging:\n  level: Warning\n");
        try
        {
            Assert.Equal(2, await Program.Main(["--dry-run", "--config", cfg, "--command-file", cfg + ".cmds"]));
        }
        finally
        {
            File.Delete(cfg);
        }
    }
}
