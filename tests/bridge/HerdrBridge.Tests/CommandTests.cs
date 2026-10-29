using System.Text.Json;
using HerdrBridge.Approvals;
using Approval = HerdrBridge.Approvals.Approval;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Tests.Fakes;

namespace HerdrBridge.Tests;

/// <summary>Testmatrix bridge-phase4 §2: Kommandos, Freigaben, Stopp, Jobs, Modus (je ein automatisierter Test).</summary>
public class CommandTests : IAsyncLifetime
{
    private Phase4Harness _h = null!;

    public async Task InitializeAsync()
    {
        _h = new Phase4Harness();
        await _h.InitAsync();
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    private static string Rid() => "rid-" + Guid.NewGuid().ToString("N")[..20];

    private void AssertRejected(string requestId, string reason)
    {
        var r = _h.Result(requestId);
        Assert.Equal("rejected", r.GetProperty("result").GetString());
        Assert.Equal(reason, r.GetProperty("reason").GetString());
        Assert.Contains(_h.Audit.Entries, e => e.RequestId == requestId && e.Event is AuditEvents.CmdRejected or AuditEvents.DecisionRejected
            && e.Reason == reason);
    }

    // ---------- Freigaben ----------

    [Fact]
    public async Task Approval_Allow_AnswersHook_PublishesResolved_RemovesFromState()
    {
        var hook = _h.RequestApprovalAsync();
        var a = await _h.WaitOpenAsync();
        var state = _h.Sink.Messages.Last(m => m.Topic == Topics.StateApprovals).Json;
        Assert.Equal(1, state.GetProperty("count").GetInt32());
        var entry = state.GetProperty("approvals")[0];
        Assert.False(entry.TryGetProperty("nonce", out _)); // approval-v1 §11.1 (H-1)
        Assert.DoesNotContain(a.Nonce!, _h.Sink.Messages.Last(m => m.Topic == Topics.StateApprovals).Payload);
        Assert.Equal("leitstand-bau/lead", entry.GetProperty("id").GetString());
        Assert.Equal("npm test", entry.GetProperty("summary").GetString());
        var requestedMsg = _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalRequested);
        Assert.False(requestedMsg.Retain);
        var requested = requestedMsg.Json;
        Assert.Equal("normal", requested.GetProperty("risk").GetString());
        Assert.Equal(a.Nonce, requested.GetProperty("nonce").GetString()); // nur im nicht-retained Ereignis
        Assert.Equal("w4:p1", requested.GetProperty("pane_id").GetString()); // §14.7.4 (N-4)

        var rid = Rid();
        var outcome = await _h.SendAsync(_h.Cmd("approval", _h.Decision(a), rid));
        Assert.Equal("ok", outcome!.Result);

        var response = JsonDocument.Parse(await hook.WaitAsync(TimeSpan.FromSeconds(5))).RootElement;
        Assert.Equal("allow", response.GetProperty("decision").GetString());
        Assert.Equal(a.Id, response.GetProperty("approval_id").GetString());

        var resolved = _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalResolved).Json;
        Assert.Equal("allowed", resolved.GetProperty("outcome").GetString());
        Assert.Equal("leitstand-bau/lead", resolved.GetProperty("id").GetString());
        Assert.Equal("Bash", resolved.GetProperty("tool").GetString());
        Assert.Equal("normal", resolved.GetProperty("risk").GetString());
        Assert.Equal(0, _h.Sink.Messages.Last(m => m.Topic == Topics.StateApprovals).Json.GetProperty("count").GetInt32());
        Assert.Equal("ok", _h.Result(rid).GetProperty("result").GetString());
        Assert.False(_h.Sink.Messages.Single(m => m.Topic == Topics.CommandResultPrefix + rid).Retain);
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.DecisionReceived && e.ApprovalId == a.Id);
    }

    [Fact]
    public async Task Approval_Deny_AnswersHookDeny()
    {
        var hook = _h.RequestApprovalAsync();
        var a = await _h.WaitOpenAsync();
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a, "deny")));
        var response = JsonDocument.Parse(await hook.WaitAsync(TimeSpan.FromSeconds(5))).RootElement;
        Assert.Equal("deny", response.GetProperty("decision").GetString());
        Assert.Equal("denied", _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalResolved).Json.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Approval_Expired_After300s_NoDecision_AndLateCommandExpired()
    {
        var hook = _h.RequestApprovalAsync();
        var a = await _h.WaitOpenAsync();
        _h.Time.Advance(TimeSpan.FromSeconds(301));
        await _h.Approvals.ExpireOnceAsync(CancellationToken.None);
        var response = JsonDocument.Parse(await hook.WaitAsync(TimeSpan.FromSeconds(5))).RootElement;
        Assert.Equal("no_decision", response.GetProperty("decision").GetString());
        Assert.Equal("expired", _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalResolved).Json.GetProperty("outcome").GetString());
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.Expired && e.ApprovalId == a.Id);

        var rid = Rid();
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a), rid));
        AssertRejected(rid, CmdReasons.Expired);
    }

    [Fact]
    public async Task Approval_ExpiredBeforeLoopRan_RejectedExpired()
    {
        _ = _h.RequestApprovalAsync();
        var a = await _h.WaitOpenAsync();
        _h.Time.Advance(TimeSpan.FromSeconds(300));
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a), rid));
        AssertRejected(rid, CmdReasons.Expired);
    }

    [Fact]
    public async Task Replay_SameRequestId_Duplicate()
    {
        _ = _h.RequestApprovalAsync();
        var a = await _h.WaitOpenAsync();
        var rid = Rid();
        var json = _h.Cmd("approval", _h.Decision(a, "deny", nonce: new string('x', 22)), rid);
        await _h.SendAsync(json);
        AssertRejected(rid, CmdReasons.NonceMismatch);
        await _h.SendAsync(json);
        AssertRejected(rid, CmdReasons.DuplicateRequest);
        Assert.True(a.IsOpen); // nichts entschieden
    }

    [Fact]
    public async Task WrongNonce_Rejected_ApprovalStaysOpen()
    {
        _ = _h.RequestApprovalAsync();
        var a = await _h.WaitOpenAsync();
        var rid = Rid();
        var wrong = a.Nonce![..^1] + (a.Nonce[^1] == 'A' ? 'B' : 'A');
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a, nonce: wrong), rid));
        AssertRejected(rid, CmdReasons.NonceMismatch);
        Assert.True(a.IsOpen);
    }

    [Fact]
    public async Task AlreadyResolved_SecondDecisionRejected()
    {
        _ = _h.RequestApprovalAsync();
        var a = await _h.WaitOpenAsync();
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a)));
        _h.Time.Advance(TimeSpan.FromSeconds(2));
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a, "deny"), rid));
        AssertRejected(rid, CmdReasons.AlreadyResolved);
        Assert.Equal(ApprovalOutcomes.Allowed, a.Outcome);
    }

    [Fact]
    public async Task UnknownApproval_Rejected()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("approval", new() { ["approval_id"] = Guid.NewGuid().ToString(), ["nonce"] = new string('a', 22), ["decision"] = "allow" }, rid));
        AssertRejected(rid, CmdReasons.UnknownApproval);
    }

    [Fact]
    public async Task RateLimit_TwoDecisionsWithinOneSecond()
    {
        _ = _h.RequestApprovalAsync("w4:p1", "npm test");
        _ = _h.RequestApprovalAsync("w4:p2", "npm run build");
        var a1 = await _h.WaitOpenAsync(1);
        var a2 = await _h.WaitOpenAsync(2);
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a1)));
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a2), rid));
        AssertRejected(rid, CmdReasons.RateLimited);
        Assert.True(a2.IsOpen);
        _h.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("ok", (await _h.SendAsync(_h.Cmd("approval", _h.Decision(a2))))!.Result);
    }

    [Fact]
    public async Task HookGone_Cancelled()
    {
        var gone = new TaskCompletionSource();
        var hook = _h.RequestApprovalAsync(hookGone: gone.Task);
        var a = await _h.WaitOpenAsync();
        gone.SetResult();
        await hook.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ApprovalOutcomes.Cancelled, a.Outcome);
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("approval", _h.Decision(a), rid));
        AssertRejected(rid, CmdReasons.AlreadyResolved);
    }

    [Fact]
    public async Task Bridge_OwnHighRiskCheck_NoDecision_HintWithoutNonce()
    {
        var response = JsonDocument.Parse(await _h.RequestApprovalAsync(command: "git push --force")).RootElement;
        Assert.Equal("no_decision", response.GetProperty("decision").GetString());
        Assert.Empty(_h.Store.OpenNormal());
        var ev = _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalRequested).Json;
        Assert.Equal("high", ev.GetProperty("risk").GetString());
        Assert.False(ev.TryGetProperty("nonce", out _));
        Assert.True(Guid.TryParse(ev.GetProperty("approval_id").GetString(), out _));
        Assert.DoesNotContain(_h.Sink.Messages, m => m.Topic == Topics.StateApprovals && m.Payload.Contains(ev.GetProperty("approval_id").GetString()!));
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.HighRisk && e.Reason == "history_rewrite");
    }

    [Fact]
    public async Task HighRiskHint_ResolvedTerminal_WhenAgentLeavesBlocked()
    {
        // w4:p3 (helper) ist im Fixture blocked.
        await _h.RequestApprovalAsync("w4:p3", "rm -rf C:/x");
        var hintId = _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalRequested).Json.GetProperty("approval_id").GetString();
        var tracker = new Agents.AgentTracker();
        var snap = TestData.LoadFixtureSnapshot();
        tracker.ApplySnapshot(snap, _h.Time.GetUtcNow());
        _h.Hub.UpdateAgents(tracker.BuildAllViews()); // noch blocked → offen
        Assert.DoesNotContain(_h.Sink.Messages, m => m.Topic == Topics.EventApprovalResolved);

        snap.Panes.Single(p => p.PaneId == "w4:p3").AgentStatus = "working";
        snap.Agents.Single(p => p.PaneId == "w4:p3").AgentStatus = "working";
        tracker.ApplySnapshot(snap, _h.Time.GetUtcNow());
        _h.Hub.UpdateAgents(tracker.BuildAllViews());
        var resolved = await _h.Sink.WaitForAsync(m => m.Topic == Topics.EventApprovalResolved);
        Assert.Equal("terminal", resolved.Json.GetProperty("outcome").GetString());
        Assert.Equal(hintId, resolved.Json.GetProperty("approval_id").GetString());
        Assert.Equal("high", resolved.Json.GetProperty("risk").GetString());
    }

    [Fact]
    public async Task HighRiskHint_ExpiresAfter30Minutes()
    {
        await _h.RequestApprovalAsync("w4:p3", "netsh x");
        _h.Time.Advance(TimeSpan.FromMinutes(30));
        await _h.Approvals.ExpireOnceAsync(CancellationToken.None);
        var resolved = _h.Sink.Messages.Last(m => m.Topic == Topics.EventApprovalResolved).Json;
        Assert.Equal("expired", resolved.GetProperty("outcome").GetString());
        Assert.Equal("high", resolved.GetProperty("risk").GetString());
    }

    [Fact]
    public async Task Approval_UnknownPane_NoDecision()
    {
        var response = JsonDocument.Parse(await _h.RequestApprovalAsync("w9:p9")).RootElement;
        Assert.Equal("no_decision", response.GetProperty("decision").GetString());
        Assert.Empty(_h.Store.OpenNormal());
    }

    [Fact]
    public async Task Limits_MaxTenOpen_Then30PerAgentPerHour()
    {
        for (var i = 0; i < 10; i++)
        {
            _ = _h.RequestApprovalAsync("w4:p1", "echo " + i);
        }

        await _h.WaitOpenAsync(10);
        var eleventh = JsonDocument.Parse(await _h.RequestApprovalAsync("w4:p2", "echo 11")).RootElement;
        Assert.Equal("no_decision", eleventh.GetProperty("decision").GetString());
        Assert.Equal("zu viele offene Freigaben", eleventh.GetProperty("reason").GetString());

        var store = new ApprovalStore(_h.Time);
        var agent = _h.Hub.CurrentAgents!.First();
        for (var i = 0; i < 10; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                Assert.Equal(CreateStatus.Created, store.TryCreate(agent, "Bash", "x").Status);
            }

            foreach (var a in store.OpenNormal())
            {
                store.TryResolve(a, ApprovalOutcomes.Denied);
            }
        }

        Assert.Equal(CreateStatus.AgentLimit, store.TryCreate(agent, "Bash", "x").Status);
        _h.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(CreateStatus.Created, store.TryCreate(agent, "Bash", "x").Status);
    }

    [Fact]
    public void Nonce_128Bit_Base64Url_ConstantTimeCompare()
    {
        var n = ApprovalStore.NewNonce();
        Assert.Matches("^[A-Za-z0-9_-]{22}$", n);
        Assert.NotEqual(n, ApprovalStore.NewNonce());
        Assert.True(ApprovalStore.NonceEquals(n, n));
        Assert.False(ApprovalStore.NonceEquals(n, n + "x"));
    }

    // ---------- Allgemeine Prüfkette ----------

    [Fact]
    public async Task UnknownAction_Rejected()
    {
        var rid = Rid();
        await _h.SendAsync(JsonSerializer.Serialize(new { v = 1, action = "shell_exec", request_id = rid, ts = _h.Time.GetUtcNow().ToString("O") }),
            Topics.CommandPrefix + "shell_exec");
        AssertRejected(rid, CmdReasons.UnknownAction);
        Assert.Equal("shell_exec", _h.Result(rid).GetProperty("action").GetString());
    }

    [Fact]
    public async Task BrokenJson_OnlyAudit_NoResult()
    {
        var before = _h.Sink.Messages.Count;
        var outcome = await _h.SendAsync("{\"v\":1,\"action\":", Topics.CommandPrefix + "approval");
        Assert.Equal(CmdReasons.BadJson, outcome!.Reason);
        Assert.DoesNotContain(_h.Sink.Messages.Skip(before), m => m.Topic.StartsWith(Topics.CommandResultPrefix, StringComparison.Ordinal));
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.CmdRejected && e.Reason == CmdReasons.BadJson);
    }

    [Fact]
    public async Task TopicMismatch_Rejected()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("local_ai_mode", new() { ["mode"] = "aus" }, rid), Topics.CommandPrefix + "agent_stop");
        AssertRejected(rid, CmdReasons.TopicMismatch);
        Assert.Empty(_h.Strata.Modes);
    }

    [Theory]
    [InlineData(-301, CmdReasons.StaleTs)]
    [InlineData(61, CmdReasons.FutureTs)]
    public async Task Timestamp_TooOldOrTooNew(int offsetSeconds, string reason)
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("local_ai_mode", new() { ["mode"] = "aus" }, rid, _h.Time.GetUtcNow().AddSeconds(offsetSeconds)));
        AssertRejected(rid, reason);
        Assert.Empty(_h.Strata.Modes);
        Assert.Equal(-offsetSeconds, _h.Hub.ClockSkew);
    }

    [Fact]
    public async Task Timestamp_HaFormatWithMicrosecondsAndOffset_Accepted()
    {
        var rid = Rid();
        var ts = _h.Time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", System.Globalization.CultureInfo.InvariantCulture) + "+00:00";
        Assert.Equal(32, ts.Length); // wie 2026-10-28T17:16:20.089541+00:00
        var outcome = await _h.SendAsync(_h.Cmd("local_ai_mode", new() { ["mode"] = "bereit", ["ts"] = ts }, rid));
        Assert.Equal("ok", outcome!.Result);
        Assert.Equal(["bereit"], _h.Strata.Modes);
    }

    [Fact]
    public async Task RetainedCommand_Discarded()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("local_ai_mode", new() { ["mode"] = "aus" }, rid), retained: true);
        AssertRejected(rid, CmdReasons.Schema);
        Assert.Equal("retained", _h.Result(rid).GetProperty("detail").GetString());
        Assert.Empty(_h.Strata.Modes);
    }

    [Fact]
    public async Task RateLimit_AgentStopTwiceWithinOneSecond()
    {
        await _h.SendAsync(_h.Cmd("agent_stop", new() { ["target"] = "leitstand-bau/lead" }));
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("agent_stop", new() { ["target"] = "leitstand-bau/lead" }, rid));
        AssertRejected(rid, CmdReasons.RateLimited);
        Assert.Single(_h.Herdr.Calls, c => c.Method == "agent.send_keys");
    }

    [Fact]
    public async Task LeitstandAsk_NotEnabled()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("leitstand_ask", new() { ["question"] = "Was läuft?" }, rid));
        AssertRejected(rid, CmdReasons.NotEnabled);
    }

    [Theory]
    [InlineData("leitstand_ask", "question", 501)]
    [InlineData("agent_stop", "target", 81)]
    [InlineData("job_run", "job_id", 41)]
    public async Task TooLongFields_Schema(string action, string field, int length)
    {
        var rid = Rid();
        var value = field == "target" ? new string('a', 40) + "/" + new string('b', length - 41) : "a" + new string('x', length - 1);
        await _h.SendAsync(_h.Cmd(action, new() { [field] = value }, rid));
        AssertRejected(rid, CmdReasons.Schema);
    }

    [Fact]
    public async Task TooLongParamValue_And_ExtraField_Schema()
    {
        var rid1 = Rid();
        await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_a", ["params"] = new Dictionary<string, string> { ["x"] = new('y', 201) } }, rid1));
        AssertRejected(rid1, CmdReasons.Schema);
        var rid2 = Rid();
        await _h.SendAsync(_h.Cmd("agent_stop", new() { ["target"] = "leitstand-bau/lead", ["extra"] = 1 }, rid2));
        AssertRejected(rid2, CmdReasons.Schema);
    }

    // ---------- agent_stop ----------

    [Fact]
    public async Task Stop_SendsExactlyOneEsc_ToPaneOfAgent()
    {
        var rid = Rid();
        var outcome = await _h.SendAsync(_h.Cmd("agent_stop", new() { ["target"] = "leitstand-bau/worker" }, rid));
        Assert.Equal("ok", outcome!.Result);
        var call = Assert.Single(_h.Herdr.Calls);
        Assert.Equal("agent.send_keys", call.Method);
        var p = JsonDocument.Parse(call.Params).RootElement;
        Assert.Equal("w4:p2", p.GetProperty("target").GetString());
        Assert.Equal(["esc"], p.GetProperty("keys").EnumerateArray().Select(k => k.GetString()!).ToArray());
        Assert.Contains(_h.Audit.Entries, e => e.Event == AuditEvents.CmdExecuted && e.RequestId == rid);
    }

    [Fact]
    public async Task Stop_UnknownTarget()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("agent_stop", new() { ["target"] = "leitstand-bau/gibts-nicht" }, rid));
        AssertRejected(rid, CmdReasons.UnknownTarget);
        Assert.Empty(_h.Herdr.Calls);
    }

    // ---------- job_run ----------

    [Fact]
    public async Task Job_Ok_SplitStartPrompt_PromptUnchanged()
    {
        var rid = Rid();
        var outcome = await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_a" }, rid));
        Assert.Equal("ok", outcome!.Result);
        var calls = _h.Herdr.Calls.ToArray();
        Assert.Equal(["pane.split", "agent.start", "agent.read", "agent.prompt"], calls.Select(c => c.Method).ToArray());
        var split = JsonDocument.Parse(calls[0].Params).RootElement;
        Assert.Equal("w4", split.GetProperty("workspace_id").GetString());
        Assert.False(split.GetProperty("focus").GetBoolean());
        Assert.Equal(Path.Combine(_h.WorkRoot, "a"), split.GetProperty("cwd").GetString());
        var start = JsonDocument.Parse(calls[1].Params).RootElement;
        Assert.Equal("job-a", start.GetProperty("name").GetString());
        Assert.Equal("claude", start.GetProperty("kind").GetString());
        Assert.Equal(["--permission-mode", "auto"], start.GetProperty("args").EnumerateArray().Select(a => a.GetString()!).ToArray());
        Assert.Equal("Auftrag A\nZeile 2", JsonDocument.Parse(calls[3].Params).RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Job_AgentNotIdleAfterStart_PromptNotSent()
    {
        _h.Herdr.StartedAgentStatus = "blocked";
        var outcome = await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_a" }));
        Assert.Equal("error", outcome!.Result);
        Assert.DoesNotContain(_h.Herdr.Calls, c => c.Method == "agent.prompt");
    }

    [Fact]
    public async Task Job_RequiresMissing_ThenMarkerPresent()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_b" }, rid));
        AssertRejected(rid, CmdReasons.JobPrecondition);
        File.WriteAllText(Path.Combine(_h.WorkRoot, "a", "plan.md"), "# Plan\n  Freigabe: OK von Tobias (eingerückt zählt nicht)\n");
        _h.Time.Advance(TimeSpan.FromSeconds(2));
        var rid2 = Rid();
        await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_b" }, rid2));
        AssertRejected(rid2, CmdReasons.JobPrecondition);
        File.AppendAllText(Path.Combine(_h.WorkRoot, "a", "plan.md"), "Freigabe: OK von Tobias am 28.10.2026\n");
        _h.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("ok", (await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_b" })))!.Result);
        Assert.Empty(_h.Herdr.Calls.Where(c => c.Method == "pane.split").Skip(1));
    }

    [Fact]
    public async Task Job_WorkspaceMissing()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_ws" }, rid));
        AssertRejected(rid, CmdReasons.JobPrecondition);
        Assert.Equal("Workspace fehlt", _h.Result(rid).GetProperty("detail").GetString());
        Assert.Empty(_h.Herdr.Calls);
    }

    [Fact]
    public async Task Job_AgentAlreadyRunning()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_lead" }, rid));
        AssertRejected(rid, CmdReasons.JobPrecondition);
        Assert.Equal("Agent läuft schon", _h.Result(rid).GetProperty("detail").GetString());
        Assert.Empty(_h.Herdr.Calls);
    }

    [Fact]
    public async Task Job_UnknownJob_And_UnknownParam()
    {
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "unbekannt" }, rid));
        AssertRejected(rid, CmdReasons.UnknownJob);
        var rid2 = Rid();
        await _h.SendAsync(_h.Cmd("job_run", new() { ["job_id"] = "job_a", ["params"] = new Dictionary<string, string> { ["x"] = "y" } }, rid2));
        AssertRejected(rid2, CmdReasons.UnknownParam);
    }

    [Fact]
    public async Task JobsState_AvailableAndReasons()
    {
        await _h.Jobs.PublishStateAsync(CancellationToken.None);
        var state = _h.Sink.Messages.Last(m => m.Topic == Topics.StateJobs);
        Assert.True(state.Retain);
        var jobs = state.Json.GetProperty("jobs").EnumerateArray().ToDictionary(j => j.GetProperty("id").GetString()!);
        Assert.True(jobs["job_a"].GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, jobs["job_a"].GetProperty("reason").ValueKind);
        Assert.False(jobs["job_b"].GetProperty("available").GetBoolean());
        Assert.Equal("job_precondition", jobs["job_b"].GetProperty("reason").GetString());
        Assert.Equal("Job A", jobs["job_a"].GetProperty("title").GetString());
        Assert.Equal("low", jobs["job_a"].GetProperty("risk").GetString());

        var select = _h.Sink.Messages.Last(m => m.Topic == "homeassistant/select/herdr_bridge/agents_job/config").Json;
        Assert.Equal(["Job A", "Job B", "Job WS", "Job Lead"], select.GetProperty("options").EnumerateArray().Select(o => o.GetString()!).ToArray());
    }

    // ---------- local_ai_mode ----------

    [Theory]
    [InlineData("bereit")]
    [InlineData("aus")]
    public async Task LocalAiMode_CallsCli(string mode)
    {
        var refreshed = 0;
        _h.Processor.RefreshLocalAi = _ => { refreshed++; return Task.CompletedTask; };
        var outcome = await _h.SendAsync(_h.Cmd("local_ai_mode", new() { ["mode"] = mode }));
        Assert.Equal("ok", outcome!.Result);
        Assert.Equal([mode], _h.Strata.Modes);
        Assert.Equal(1, refreshed);
    }

    [Fact]
    public async Task LocalAiMode_CliFails_StrataCliFailed()
    {
        _h.Strata.ExitCode = 1;
        var rid = Rid();
        await _h.SendAsync(_h.Cmd("local_ai_mode", new() { ["mode"] = "bereit" }, rid));
        var r = _h.Result(rid);
        Assert.Equal("error", r.GetProperty("result").GetString());
        Assert.Equal(CmdReasons.StrataCliFailed, r.GetProperty("reason").GetString());
    }

    [Fact]
    public void StrataControl_ArgumentArrays()
    {
        Assert.Equal(["launch", "--preset", "IQ2_XS 64K", "--yes", "--no-tui"], Strata.StrataControl.Arguments("bereit", "IQ2_XS 64K"));
        Assert.Equal(["launch", "--stop", "--preset", "IQ2_XS 64K"], Strata.StrataControl.Arguments("aus", "IQ2_XS 64K"));
    }

    [Fact]
    public async Task ClockSkew_InBridgeInfo()
    {
        await _h.SendAsync(_h.Cmd("leitstand_ask", new() { ["question"] = "x" }, ts: _h.Time.GetUtcNow().AddSeconds(-42)));
        var info = _h.Sink.Messages.Last(m => m.Topic == Topics.Info).Json;
        Assert.Equal(42, info.GetProperty("clock_skew_s").GetInt64());
    }
}
