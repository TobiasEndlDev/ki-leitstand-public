using System.Text.Json;
using HerdrBridge.Agents;
using HerdrBridge.Approvals;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Config;
using HerdrBridge.Herdr;
using HerdrBridge.Leitstand;
using HerdrBridge.Strata;
using HerdrBridge.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace HerdrBridge.Tests;

/// <summary>Phase 5 (mqtt-v1 §15, approval-v1 §12): je Regel ein Test.</summary>
public class Phase5Tests : IAsyncLifetime
{
    private const string LeitstandId = "leitstand/leitstand";
    private const string Worker = "leitstand-bau/worker";
    private const string Helper = "leitstand-bau/helper";

    private Phase4Harness _h = null!;
    private LeitstandService _ls = null!;
    private CommandProcessor _proc = null!;
    private string _dir = null!;

    public async Task InitializeAsync()
    {
        _h = new Phase4Harness();
        await _h.InitAsync();
        _dir = Path.Combine(_h.WorkRoot, "leitstand");
        foreach (var sub in new[] { "outbox", "answers", "reports" })
        {
            Directory.CreateDirectory(Path.Combine(_dir, sub));
        }

        _ls = Create(new LeitstandConfig { Dir = _dir });
        await SetAgentsAsync(AgentState.Idle, AgentState.Idle, AgentState.Idle);
        await SetAiAsync(LocalAiStatus.Ready, "bereit");
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    private LeitstandService Create(LeitstandConfig? config)
    {
        var ls = new LeitstandService(new BridgeConfig { Leitstand = config }, _h.Hub, _h.Approvals, _h.Store, _h.Jobs, _h.Client, _h.Audit,
            _h.Time, NullLogger<LeitstandService>.Instance) { MinFileAge = TimeSpan.Zero };
        _proc = new CommandProcessor(_h.Hub, _h.Approvals, _h.Jobs, _h.Strata, _h.Client, _h.Audit, _h.Time,
            NullLogger<CommandProcessor>.Instance, leitstand: ls);
        return ls;
    }

    /// <summary>Leitstand auf w4:p1, worker auf w4:p2, helper auf w4:p3 (Panes aus dem Fake-Herdr).</summary>
    private Task SetAgentsAsync(AgentState leitstand, AgentState worker, AgentState helper, TimeSpan? helperFor = null, bool withLeitstand = true)
    {
        var now = _h.Time.GetUtcNow();
        var list = new List<AgentView>
        {
            new("w4:p2", Worker, true, "Leitstand Bau", "worker", "claude", worker, now, true, null),
            new("w4:p3", Helper, true, "Leitstand Bau", "helper", "claude", helper, now - (helperFor ?? TimeSpan.Zero), true, null),
        };
        if (withLeitstand)
        {
            list.Add(new("w4:p1", LeitstandId, true, "leitstand", "leitstand", "claude", leitstand, now, true, null));
        }

        return _h.Hub.PublishAgentsNowAsync(list, CancellationToken.None);
    }

    private Task SetAiAsync(string status, string? mode) =>
        _h.Hub.SetLocalAiAsync(new LocalAiState(status, "m", 1, 0, _h.Time.GetUtcNow(), null, mode), CancellationToken.None);

    private Task TickAsync(bool scan = false) => _ls.TickAsync(scan, CancellationToken.None);

    private JsonElement State() => _h.Sink.Messages.Last(m => m.Topic == Topics.StateLeitstand).Json;

    private string[] Prompts() => _h.Herdr.Calls.Where(c => c.Method == "agent.prompt").Select(c => c.Params).ToArray();

    private string Outbox(string id, object? body = null, string? file = null)
    {
        var path = Path.Combine(_dir, "outbox", (file ?? id) + ".json");
        File.WriteAllText(path, body as string ?? JsonSerializer.Serialize(body ?? Proposal(id)));
        return path;
    }

    private static Dictionary<string, object> Proposal(string id, string type = "prompt_agent", string target = Worker, string text = "Bitte Tests laufen lassen",
        string route = "local", string dataClass = "gelb") => new()
    {
        ["id"] = id, ["type"] = type, ["target"] = target, ["text"] = text, ["route"] = route, ["data_class"] = dataClass,
        ["reason"] = "Agent wartet", ["risk"] = "low",
    };

    private Task<CmdOutcome?> AskAsync(string question, string rid) =>
        _proc.HandleAsync(new IncomingCommand(Topics.CommandPrefix + "leitstand_ask",
            System.Text.Encoding.UTF8.GetBytes(_h.Cmd("leitstand_ask", new() { ["question"] = question }, rid)), false), CancellationToken.None);

    private Task<CmdOutcome?> DecideAsync(Approvals.Approval a) =>
        _proc.HandleAsync(new IncomingCommand(Topics.CommandPrefix + "approval",
            System.Text.Encoding.UTF8.GetBytes(_h.Cmd("approval", _h.Decision(a))), false), CancellationToken.None);

    // ---------- 1. Konfiguration ----------

    [Fact]
    public void Config_SectionParsed_WithDefaults()
    {
        var c = BridgeConfig.Parse("leitstand:\n  dir: '%TEMP%\\leitstand'\n").Leitstand!;
        Assert.Equal(("leitstand", "leitstand", 30, 120, 1800, 600, 1800),
            (c.WorkspaceLabel, c.PaneLabel, c.OutboxScanSeconds, c.BlockedAfterSeconds, c.LageIntervalSeconds, c.QuestionTimeoutSeconds, c.ProposalTtlSeconds));
        Assert.DoesNotContain("%", c.ResolvedDir);
        Assert.Null(BridgeConfig.Parse("mqtt:\n  port: 1883\n").Leitstand);
    }

    [Fact]
    public async Task Config_Missing_StatusAus_AskNotEnabled()
    {
        _ls = Create(null);
        await TickAsync();
        Assert.Equal("aus", State().GetProperty("status").GetString());
        Assert.Equal(CmdReasons.NotEnabled, (await AskAsync("Wie steht es?", "ask-00000001"))!.Reason);
    }

    // ---------- 2. Zustand und Bericht ----------

    [Fact]
    public async Task Status_FollowsModeAgentAndStrata()
    {
        await TickAsync();
        Assert.Equal("bereit", State().GetProperty("status").GetString());
        await SetAgentsAsync(AgentState.Working, AgentState.Idle, AgentState.Idle);
        await TickAsync();
        Assert.Equal("arbeitet", State().GetProperty("status").GetString());
        await SetAgentsAsync(AgentState.Idle, AgentState.Idle, AgentState.Idle, withLeitstand: false);
        await TickAsync();
        Assert.Equal("nicht_verbunden", State().GetProperty("status").GetString());
        await SetAiAsync(LocalAiStatus.Off, "aus");
        await TickAsync();
        Assert.Equal("aus", State().GetProperty("status").GetString());
    }

    [Fact]
    public async Task Report_NewestKurzfassung_Truncated600()
    {
        File.WriteAllText(Path.Combine(_dir, "reports", "alt.md"), "# Bericht\n## Kurzfassung\nalt\n");
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "reports", "alt.md"), DateTime.UtcNow.AddHours(-1));
        File.WriteAllText(Path.Combine(_dir, "reports", "neu.md"),
            "# Lage\n\n## Kurzfassung\n\nErster Absatz.\x07\n\n" + new string('x', 700) + "\n\n## Details\ngeheim\n");
        await TickAsync();
        var s = State();
        var summary = s.GetProperty("summary").GetString()!;
        Assert.StartsWith("Erster Absatz.", summary);
        Assert.True(summary.Length <= 600);
        Assert.DoesNotContain("geheim", summary);
        Assert.False(summary.Contains((char)7));
        Assert.Equal("reports/neu.md", s.GetProperty("details_path").GetString());
        Assert.NotEqual(JsonValueKind.Null, s.GetProperty("report_ts").ValueKind);
    }

    // ---------- 3./4. Outbox und Vorschläge ----------

    [Fact]
    public async Task Outbox_ValidPrompt_BecomesApproval_MovedToDone()
    {
        var file = Outbox("vorschlag-0001");
        await TickAsync(scan: true);
        Assert.True(File.Exists(Path.Combine(_dir, "outbox", ".done", "vorschlag-0001.json")));
        Assert.False(File.Exists(file));
        var a = await _h.WaitOpenAsync();
        Assert.Equal(TimeSpan.FromMinutes(30), a.ExpiresAt - a.CreatedAt);
        var e = _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalRequested).Json;
        Assert.Equal(("leitstand", "vorschlag-0001", "prompt_agent", Worker, "local", "gelb", "Agent wartet"),
            (e.GetProperty("source").GetString(), e.GetProperty("proposal_id").GetString(), e.GetProperty("proposal_type").GetString(),
                e.GetProperty("target").GetString(), e.GetProperty("route").GetString(), e.GetProperty("data_class").GetString(),
                e.GetProperty("reason").GetString()));
        Assert.Equal("Vorschlag: Prompt an Agent", e.GetProperty("tool").GetString());
        Assert.Equal("Bitte Tests laufen lassen", e.GetProperty("summary").GetString());
        Assert.Equal("normal", e.GetProperty("risk").GetString());
        Assert.False(string.IsNullOrEmpty(e.GetProperty("nonce").GetString()));
        Assert.Contains(_h.Audit.Entries, x => x.Event == AuditEvents.ProposalReceived);
        Assert.Empty(Prompts()); // nie ohne „Einmal erlauben“
    }

    public static TheoryData<string, object, string> Invalid => new()
    {
        { "extra-feld-01", new Dictionary<string, object>(Proposal("extra-feld-01")) { ["x"] = "y" }, ProposalValidator.Schema },
        { "risk-hoch-001", new Dictionary<string, object>(Proposal("risk-hoch-001")) { ["risk"] = "high" }, ProposalValidator.Schema },
        { "cloud-rot-001", Proposal("cloud-rot-001", route: "cloud", dataClass: "rot"), ProposalValidator.Schema },
        { "note-ziel-001", Proposal("note-ziel-001", type: "note", target: Worker), ProposalValidator.Schema },
        { "anderer-name", Proposal("ganz-anders-1"), ProposalValidator.FileName },
        { "ziel-leit-001", Proposal("ziel-leit-001", target: LeitstandId), ProposalValidator.UnknownTarget },
        { "ziel-fremd-01", Proposal("ziel-fremd-01", target: "x/y"), ProposalValidator.UnknownTarget },
        { "steuer-zei-01", Proposal("steuer-zei-01", text: "a\rb"), ProposalValidator.BadText },
        { "job-fremd-001", Proposal("job-fremd-001", type: "run_job", target: "gibt_es_nicht"), ProposalValidator.UnknownJob },
        { "zu-gross-0001", JsonSerializer.Serialize(Proposal("zu-gross-0001")) + new string(' ', 4100),
            ProposalValidator.TooLarge },
        { "kaputt-json01", "{\"id\":", ProposalValidator.BadJson },
        { "prompt-201-01", Proposal("prompt-201-01", text: new string('a', 201)), ProposalValidator.Schema }, // M-1 (§15.9 Nr. 1)
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Outbox_Invalid_Rejected_WithReasonInAudit(string file, object body, string reason)
    {
        Outbox(file, body, file);
        await TickAsync(scan: true);
        Assert.True(File.Exists(Path.Combine(_dir, "outbox", ".rejected", file + ".json")));
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.ProposalRejected && e.Reason == reason);
        Assert.Empty(_h.Store.OpenNormal());
    }

    [Fact]
    public async Task Outbox_Duplicate_And_TooMany()
    {
        Outbox("vorschlag-0001");
        await TickAsync(scan: true);
        Outbox("vorschlag-0001");
        Outbox("vorschlag-0002");
        Outbox("vorschlag-0003");
        Outbox("vorschlag-0004");
        await TickAsync(scan: true);
        Assert.Equal(3, _h.Store.OpenProposalCount());
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.ProposalRejected && e.Reason == ProposalValidator.Duplicate);
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.ProposalRejected && e.Reason == ProposalValidator.TooMany);
    }

    [Fact]
    public async Task Outbox_Note_InStateNotes_NoApproval()
    {
        for (var i = 1; i <= 4; i++)
        {
            Outbox($"notiz-000{i}", Proposal($"notiz-000{i}", type: "note", target: "tobias", text: $"Notiz {i}\u0007"));
            await TickAsync(scan: true);
        }

        var notes = State().GetProperty("notes");
        Assert.Equal(3, notes.GetArrayLength()); // §15.7: höchstens 3, neueste zuerst
        Assert.Equal("notiz-0004", notes[0].GetProperty("id").GetString());
        Assert.Equal("Notiz 4", notes[0].GetProperty("text").GetString());
        Assert.Empty(_h.Store.OpenNormal());
    }

    [Fact]
    public async Task Allowed_PromptAgent_SendsExactText_OnceOnly()
    {
        Outbox("vorschlag-0001", Proposal("vorschlag-0001", text: "Zeile 1\nZeile 2"));
        await TickAsync(scan: true);
        var a = await _h.WaitOpenAsync();
        Assert.Equal("ok", (await DecideAsync(a))!.Result);
        var p = JsonDocument.Parse(Assert.Single(Prompts())).RootElement;
        Assert.Equal(("w4:p2", "Zeile 1\nZeile 2"), (p.GetProperty("target").GetString(), p.GetProperty("text").GetString()));
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.ProposalExecuted && e.Outcome == "ok");
        // Freigabe war einmalig: derselbe Text erneut → Allowlist wirft.
        await Assert.ThrowsAsync<HerdrMethodNotAllowedException>(() => _h.Client.PromptAsync("w4:p2", "Zeile 1\nZeile 2", CancellationToken.None));
    }

    [Fact]
    public async Task Allowed_PromptAgent_TargetBusy_Rejected()
    {
        Outbox("vorschlag-0001");
        await TickAsync(scan: true);
        var a = await _h.WaitOpenAsync();
        await SetAgentsAsync(AgentState.Idle, AgentState.Working, AgentState.Idle);
        var outcome = await DecideAsync(a);
        Assert.Equal(("rejected", CmdReasons.TargetBusy), (outcome!.Result, outcome.Reason));
        Assert.Empty(Prompts());
        Assert.Equal("allowed", _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalResolved).Json.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Allowed_RunJob_UsesJobPath()
    {
        Outbox("auftrag-00001", Proposal("auftrag-00001", type: "run_job", target: "job_a", text: "Weil fertig"));
        await TickAsync(scan: true);
        var a = await _h.WaitOpenAsync();
        Assert.Equal("Vorschlag: Auftrag starten", a.Tool);
        Assert.Equal("ok", (await DecideAsync(a))!.Result);
        Assert.Contains(_h.Herdr.Calls, c => c.Method == "pane.split");
        Assert.Contains(Prompts(), p => p.Contains("Auftrag A"));
    }

    // ---------- 7. Allowlist §15.5 ----------

    [Fact]
    public async Task Allowlist_LeitstandPane_OnlyTemplates()
    {
        await TickAsync(); // setzt die Leitstand-Pane
        var template = TriggerText.WithState("[LAGE]", [], _h.Time.GetUtcNow());
        await _h.Client.PromptAsync("w4:p1", template, CancellationToken.None);
        await Assert.ThrowsAsync<HerdrMethodNotAllowedException>(() => _h.Client.PromptAsync("w4:p1", "rm -rf /", CancellationToken.None));
        await Assert.ThrowsAsync<HerdrMethodNotAllowedException>(() => _h.Client.PromptAsync("w4:p1", "Auftrag A\nZeile 2", CancellationToken.None));
        await Assert.ThrowsAsync<HerdrMethodNotAllowedException>(() => _h.Client.PromptAsync("w4:p2", template, CancellationToken.None));
        Assert.False(TriggerText.IsValid("[LAGE]\n\nStand 2026-10-30T10:00:00Z:\nx · idle · seit 2026-10-30T10:00:00Z\nmehr"));
    }

    // ---------- 5./6. Auslöser, Frage, Antwort ----------

    [Fact]
    public async Task Ask_SendsFrageWithState_AnswerPublished()
    {
        Assert.Equal("ok", (await AskAsync("Was macht\nworker?", "ask-00000001"))!.Result);
        await TickAsync();
        var text = JsonDocument.Parse(Assert.Single(Prompts())).RootElement.GetProperty("text").GetString()!;
        Assert.StartsWith("[FRAGE ask-00000001] Was macht worker?\n\nStand ", text);
        Assert.Contains("\n" + Worker + " · idle · seit ", text);
        Assert.Contains("frage", State().GetProperty("pending").EnumerateArray().Select(x => x.GetString()));

        File.WriteAllText(Path.Combine(_dir, "answers", "ask-00000001.md"), "Worker ist idle.\u001b[31m" + new string('y', 1200));
        await TickAsync();
        var evt = _h.Sink.Messages.Last(m => m.Topic == Topics.EventLeitstandAnswer);
        Assert.False(evt.Retain);
        Assert.Equal("ask-00000001", evt.Json.GetProperty("request_id").GetString());
        Assert.Equal("Was macht worker?", evt.Json.GetProperty("question").GetString());
        var answer = State().GetProperty("last_answer").GetString()!;
        Assert.StartsWith("Worker ist idle.", answer);
        Assert.True(answer.Length <= 1000);
        Assert.False(answer.Contains((char)27));
        Assert.Empty(State().GetProperty("pending").EnumerateArray());
        // §15.6: keine Frage-/Antworttexte im Audit
        Assert.DoesNotContain(_h.Audit.Entries, e => $"{e.Summary}{e.Reason}{e.Tool}".Contains("worker?") || $"{e.Summary}".Contains("Worker ist"));
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.TriggerSent && e.Action == "frage" && e.RequestId == "ask-00000001");
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.AnswerPublished && e.RequestId == "ask-00000001");
    }

    [Fact]
    public async Task Ask_Timeout10Min_KeineAntwort()
    {
        await AskAsync("Frage?", "ask-00000002");
        _h.Time.Advance(TimeSpan.FromMinutes(10));
        await TickAsync();
        Assert.Equal(LeitstandService.TimeoutAnswer, State().GetProperty("last_answer").GetString());
        Assert.Equal("ok", (await AskAsync("Nächste?", "ask-00000003"))!.Result);
    }

    [Fact]
    public async Task Ask_ModeAus_Rejected()
    {
        await SetAiAsync(LocalAiStatus.Off, "aus");
        Assert.Equal(CmdReasons.NotEnabled, (await AskAsync("Frage?", "ask-00000004"))!.Reason);
    }

    [Fact]
    public async Task Ereignis_BlockedOver2Min_OnlyWithoutOpenApproval()
    {
        var hook = _h.RequestApprovalAsync("w4:p3");
        await _h.WaitOpenAsync();
        await SetAgentsAsync(AgentState.Idle, AgentState.Idle, AgentState.Blocked, TimeSpan.FromMinutes(3));
        await TickAsync();
        Assert.Empty(Prompts()); // offene Freigabe-Anfrage → kein Ereignis

        _h.Time.Advance(TimeSpan.FromMinutes(6)); // Freigabe abgelaufen (300 s)
        await _h.Approvals.ExpireOnceAsync(CancellationToken.None);
        await TickAsync();
        var text = JsonDocument.Parse(Assert.Single(Prompts())).RootElement.GetProperty("text").GetString()!;
        Assert.StartsWith($"[EREIGNIS] {Helper} wartet seit 9 min\n\nStand ", text);
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.TriggerSent && e.Action == "ereignis");
        await hook;
    }

    [Fact]
    public async Task Ereignis_Done_CombinedIntoOneMessage()
    {
        await SetAgentsAsync(AgentState.Working, AgentState.Working, AgentState.Working); // Leitstand beschäftigt
        await SetAgentsAsync(AgentState.Working, AgentState.Done, AgentState.Done);
        await TickAsync();
        Assert.Empty(Prompts());
        Assert.Equal(["ereignis"], State().GetProperty("pending").EnumerateArray().Select(x => x.GetString()!).ToArray());
        await SetAgentsAsync(AgentState.Idle, AgentState.Done, AgentState.Done);
        await TickAsync();
        var text = JsonDocument.Parse(Assert.Single(Prompts())).RootElement.GetProperty("text").GetString()!;
        Assert.StartsWith($"[EREIGNIS] {Helper} ist fertig\n[EREIGNIS] {Worker} ist fertig\n\nStand ", text);
    }

    [Fact]
    public async Task Lage_Every30Min_WhileAgentWorking()
    {
        await SetAgentsAsync(AgentState.Idle, AgentState.Working, AgentState.Idle);
        await TickAsync();
        _h.Time.Advance(TimeSpan.FromMinutes(29));
        await TickAsync();
        Assert.Empty(Prompts());
        _h.Time.Advance(TimeSpan.FromMinutes(1));
        await TickAsync();
        Assert.StartsWith("[LAGE]\n\nStand ", JsonDocument.Parse(Assert.Single(Prompts())).RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Trigger_StrataBusy_StaysPending_WartetAufKi()
    {
        await SetAiAsync(LocalAiStatus.Busy, "bereit");
        await AskAsync("Frage?", "ask-00000005");
        await TickAsync();
        Assert.Empty(Prompts());
        Assert.Equal("wartet_auf_ki", State().GetProperty("status").GetString());
        await SetAiAsync(LocalAiStatus.Resting, "bereit");
        await TickAsync();
        Assert.Single(Prompts());
    }

    // ---------- Review Phase 5 (mqtt-v1 §15.9) ----------

    [Fact]
    public async Task N1_TargetOnOtherPane_TargetNotRunning()
    {
        Outbox("vorschlag-0001");
        await TickAsync(scan: true);
        var a = await _h.WaitOpenAsync();
        var now = _h.Time.GetUtcNow();
        // worker geschlossen, neue Pane mit gleichem Label (w4:p3)
        await _h.Hub.PublishAgentsNowAsync(
        [
            new("w4:p3", Worker, true, "Leitstand Bau", "worker", "claude", AgentState.Idle, now, true, null),
            new("w4:p1", LeitstandId, true, "leitstand", "leitstand", "claude", AgentState.Idle, now, true, null),
        ], CancellationToken.None);
        var outcome = await DecideAsync(a);
        Assert.Equal(("rejected", CmdReasons.TargetNotRunning), (outcome!.Result, outcome.Reason));
        Assert.Empty(Prompts());
    }

    [Fact]
    public async Task N2_ReparsePoint_RejectedAsSchema()
    {
        var target = Path.Combine(_h.WorkRoot, "ziel.json");
        File.WriteAllText(target, JsonSerializer.Serialize(Proposal("link-0000001")));
        try
        {
            File.CreateSymbolicLink(Path.Combine(_dir, "outbox", "link-0000001.json"), target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // ohne Symlink-Recht (kein Entwicklermodus) nicht prüfbar
        }

        await TickAsync(scan: true);
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.ProposalRejected && e.Reason == ProposalValidator.Schema);
        Assert.Empty(_h.Store.OpenNormal());
    }

    [Fact]
    public async Task N3_MoveFails_NoApproval()
    {
        File.WriteAllText(Path.Combine(_dir, "outbox", ".done"), "kein Ordner"); // Verschieben nach .done/ scheitert
        var file = Outbox("vorschlag-0001");
        await TickAsync(scan: true);
        Assert.Empty(_h.Store.OpenNormal());
        Assert.True(File.Exists(file));
        Assert.DoesNotContain(_h.Sink.Messages, m => m.Topic == Topics.EventApprovalRequested);
    }
}
