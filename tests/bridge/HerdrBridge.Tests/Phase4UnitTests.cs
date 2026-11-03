using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HerdrApprove;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Herdr;
using HerdrBridge.Jobs;
using HerdrBridge.Mqtt;
using HerdrBridge.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace HerdrBridge.Tests;

/// <summary>Allowlist mqtt-v1 §14.5: schreibende Methoden nur mit genau den erlaubten Argumenten.</summary>
public class MutationAllowlistTests
{
    private static readonly MutationPolicy Policy = new(
        new HashSet<string> { "Auftrag A" }, new HashSet<string> { @"C:\work\a" },
        [new AgentStartSpec("job-a", "claude", ["--permission-mode", "auto"])], new SplitTarget("w4", @"C:\work\a"));

    private static Dictionary<string, object?> P(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    [Fact]
    public void Allowed_ExactArguments()
    {
        HerdrMethods.EnsureAllowed("agent.send_keys", P(("target", "w4:p1"), ("keys", new[] { "esc" })), Policy);
        HerdrMethods.EnsureAllowed("agent.prompt", P(("target", "w4:p1"), ("text", "Auftrag A")), Policy);
        HerdrMethods.EnsureAllowed("pane.split", P(("workspace_id", "w4"), ("direction", "right"), ("focus", false), ("cwd", @"C:\work\a")), Policy);
        HerdrMethods.EnsureAllowed("agent.start", P(("name", "job-a"), ("kind", "claude"), ("pane_id", "w4:p9"),
            ("args", new[] { "--permission-mode", "auto" }), ("timeout_ms", 60000L)), Policy);
        HerdrMethods.EnsureAllowed("session.snapshot", P(), Policy);
    }

    public static TheoryData<string, Dictionary<string, object?>> Forbidden => new()
    {
        { "agent.send_keys", P(("target", "w4:p1"), ("keys", new[] { "enter" })) },
        { "agent.send_keys", P(("target", "w4:p1"), ("keys", new[] { "esc", "esc" })) },
        { "agent.send_keys", P(("target", "w4:p1"), ("keys", new[] { "esc" }), ("extra", 1)) },
        { "agent.prompt", P(("target", "w4:p1"), ("text", "rm -rf /")) },
        { "agent.prompt", P(("target", "w4:p1"), ("text", "Auftrag A "), ("wait", null)) },
        { "pane.split", P(("workspace_id", "w4"), ("direction", "right"), ("focus", true), ("cwd", @"C:\work\a")) },
        { "pane.split", P(("workspace_id", "w4"), ("direction", "right"), ("focus", false), ("cwd", @"C:\Windows")) },
        { "pane.split", P(("workspace_id", "w4"), ("direction", "down"), ("focus", false), ("cwd", @"C:\work\a")) },
        { "pane.split", P(("workspace_id", "w5"), ("direction", "right"), ("focus", false), ("cwd", @"C:\work\a")) }, // N-1
        { "agent.start", P(("name", "job-a"), ("kind", "codex"), ("pane_id", "w4:p9"), ("args", new[] { "--permission-mode", "auto" }), ("timeout_ms", 1L)) },
        { "agent.start", P(("name", "job-a"), ("kind", "claude"), ("pane_id", "w4:p9"), ("args", new[] { "--dangerously-skip-permissions" }), ("timeout_ms", 1L)) },
        { "agent.start", P(("name", "other"), ("kind", "claude"), ("pane_id", "w4:p9"), ("args", new[] { "--permission-mode", "auto" }), ("timeout_ms", 1L)) },
        { "pane.send_text", P(("pane_id", "w4:p1"), ("text", "x")) },
        { "pane.send_keys", P(("pane_id", "w4:p1"), ("keys", new[] { "esc" })) },
        { "workspace.create", P() },
        { "pane.close", P(("pane_id", "w4:p1")) },
        { "agent.rename", P(("target", "w4:p1"), ("name", "x")) },
        { "server.stop", P() },
        { "pane.report_agent", P() },
    };

    [Theory]
    [MemberData(nameof(Forbidden))]
    public void Everything_Else_Throws(string method, Dictionary<string, object?> parameters) =>
        Assert.Throws<HerdrMethodNotAllowedException>(() => HerdrMethods.EnsureAllowed(method, parameters, Policy));

    [Fact]
    public void ReadOnlyPolicy_ForbidsJobMethods_ButAllowsEsc()
    {
        Assert.Throws<HerdrMethodNotAllowedException>(() =>
            HerdrMethods.EnsureAllowed("agent.prompt", P(("target", "w4:p1"), ("text", "Auftrag A")), MutationPolicy.ReadOnly));
        HerdrMethods.EnsureAllowed("agent.send_keys", P(("target", "w4:p1"), ("keys", new[] { "esc" })), MutationPolicy.ReadOnly);
    }

    [Fact]
    public async Task Client_ThrowsBeforeSending()
    {
        await using var server = FakeHerdrServer.FromFixture();
        server.Start();
        var client = new HerdrClient(new FakeServerTransport(server), TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<HerdrMethodNotAllowedException>(() => client.PromptAsync("w4:p1", "beliebig", CancellationToken.None));
        Assert.Empty(server.Methods);
    }
}

public class JobCatalogTests
{
    // Der Repo-Katalog (jobs.yaml) ist seit 2bd4e14 leer; der frühere Drei-Jobs-Katalog liegt als Fixture vor.
    private static string RepoJobsYaml() => Path.Combine(AppContext.BaseDirectory, "fixtures", "jobs-three-voice.yaml");

    [Fact]
    public void RepoCatalog_ParsesThreeVoiceJobs()
    {
        var result = JobCatalog.Parse(File.ReadAllText(RepoJobsYaml()), s => s.Replace("%USERPROFILE%", @"C:\Users\t"));
        Assert.Empty(result.Errors);
        Assert.Equal(["voice_research", "voice_plan", "voice_implement"], result.Jobs.Select(j => j.Id).ToArray());
        var plan = result.Jobs[1];
        Assert.Equal("ha-voice", plan.Target);
        Assert.Equal(@"C:\Users\t\Projekte\ha-voice", plan.Workdir);
        Assert.Equal("voice-plan", plan.AgentName);
        Assert.Equal("claude", plan.Kind);
        Assert.Equal("auto", plan.PermissionMode);
        Assert.Equal("recherche-voice.md", plan.RequiresFile);
        Assert.Equal("Freigabe: OK von Tobias", plan.RequiresMarker);
        Assert.StartsWith("Auftrag (Job voice_plan):", plan.Prompt);
        Assert.Contains("\n", plan.Prompt);
        Assert.Null(result.Jobs[0].RequiresFile);

        var policy = JobCatalog.BuildPolicy(result.Jobs);
        Assert.Equal(3, policy.Prompts.Count);
        Assert.All(policy.Starts, s => Assert.Equal(["--permission-mode", "auto"], s.Args));
    }

    [Theory]
    [InlineData("risk: high")]
    [InlineData("start: shell")]
    [InlineData("route: ")]
    [InlineData("route: lan")]
    [InlineData("data_class: rot")] // cloud + rot → nicht verfügbar (Phase 6)
    public void InvalidJob_Skipped(string replacement)
    {
        var yaml = $"""
            version: 1
            defaults: {"{"} kind: claude, permission_mode: auto {"}"}
            jobs:
              - id: ok_job
                title: OK
                target: ws
                workdir: C:\x
                start: new_agent
                agent_name: ok
                route: cloud
                data_class: gelb
                risk: low
                prompt: hallo
              - id: bad_job
                title: Bad
                target: ws
                workdir: C:\x
                start: new_agent
                agent_name: bad
                route: cloud
                data_class: gelb
                risk: low
                prompt: hallo
            """;
        var lines = yaml.Split('\n').ToList();
        var key = replacement.Split(':')[0];
        var idx = lines.FindLastIndex(l => l.TrimStart().StartsWith(key + ":", StringComparison.Ordinal));
        lines[idx] = "    " + replacement;
        var result = JobCatalog.Parse(string.Join('\n', lines));
        Assert.Equal(["ok_job"], result.Jobs.Select(j => j.Id).ToArray());
        Assert.Single(result.Errors);
    }

    [Fact]
    public void Requires_PathEscapeRejected()
    {
        var yaml = "version: 1\njobs:\n  - {id: j, title: J, target: w, workdir: 'C:\\x', start: new_agent, agent_name: j, kind: claude, permission_mode: auto, route: c, data_class: g, risk: low, prompt: p, requires: {file: '..\\secret.md', marker: M}}\n";
        Assert.Empty(JobCatalog.Parse(yaml).Jobs);
    }
}

public class SettingsEditorTests
{
    private const string Existing = """
        {
          "autoUpdatesChannel": "latest",
          "theme": "dark",
          "hooks": {"SessionStart":[{"matcher":"^(startup|resume)$","hooks":[{"type":"command","command":"powershell -File \"C:\\x\\herdr-agent-state.ps1\" session","timeout":10}]}]}
        }
        """;

    [Fact]
    public void Add_ExactlyOneEntry_OthersUnchanged_Idempotent()
    {
        var once = SettingsEditor.Add(Existing, @"C:\Users\t\AppData\Local\herdr-ha-bridge\hook\herdr-approve.exe");
        var twice = SettingsEditor.Add(once, @"C:\Users\t\AppData\Local\herdr-ha-bridge\hook\herdr-approve.exe");
        Assert.Equal(once, twice);
        var root = JsonNode.Parse(once)!;
        Assert.Equal("latest", root["autoUpdatesChannel"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Existing)!["hooks"]!["SessionStart"], root["hooks"]!["SessionStart"]));
        var entry = Assert.Single(root["hooks"]!["PermissionRequest"]!.AsArray())!;
        Assert.Equal("*", entry["matcher"]!.GetValue<string>());
        var hook = Assert.Single(entry["hooks"]!.AsArray())!;
        Assert.Equal("command", hook["type"]!.GetValue<string>());
        Assert.Equal(360, hook["timeout"]!.GetValue<int>());
        Assert.Equal("\"C:/Users/t/AppData/Local/herdr-ha-bridge/hook/herdr-approve.exe\"", hook["command"]!.GetValue<string>());
        Assert.Equal(["autoUpdatesChannel", "theme", "hooks"], root.AsObject().Select(p => p.Key).ToArray());
    }

    [Fact]
    public void Remove_RestoresOriginalContent()
    {
        var added = SettingsEditor.Add(Existing, @"C:\h\herdr-approve.exe");
        var removed = SettingsEditor.Remove(added, @"C:\h\herdr-approve.exe");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Existing), JsonNode.Parse(removed)));
    }

    private const string Exe = @"C:\h\herdr-approve.exe";

    private static string WithPermissionHook(string command) =>
        """{"hooks":{"PermissionRequest":[{"matcher":"Bash","hooks":[{"type":"command","command":""" + JsonSerializer.Serialize(command) + "}]}]}}";

    [Fact]
    public void N2_ForeignPermissionHook_AbortsAdd()
    {
        var ex = Assert.Throws<ForeignHookException>(() => SettingsEditor.Add(WithPermissionHook("other-allow.exe"), Exe));
        Assert.Equal(["other-allow.exe"], ex.Commands);
    }

    [Theory]
    [InlineData("\"C:/evil/herdr-approve.exe\"")]               // anderer Pfad, gleicher Name
    [InlineData("powershell -c herdr-approve-allow-all")]     // enthält nur „herdr-approve“
    [InlineData("\"C:/h/herdr-approve.exe\" --allow")]        // eigener Pfad mit Zusatz
    public void N2_SubstringMatch_IsForeign_NotSilentlyRemoved(string command)
    {
        var json = WithPermissionHook(command);
        Assert.Throws<ForeignHookException>(() => SettingsEditor.Add(json, Exe));
        Assert.Equal([command], SettingsEditor.ForeignPermissionHooks(json, Exe));
        var afterRemove = SettingsEditor.Remove(json, Exe);
        Assert.Equal([command], SettingsEditor.ForeignPermissionHooks(afterRemove, Exe)); // nicht still gelöscht
    }

    [Fact]
    public void N2_OwnExactEntry_IsNotForeign_AndReplaced()
    {
        var own = SettingsEditor.Add("{}", Exe);
        Assert.Empty(SettingsEditor.ForeignPermissionHooks(own, Exe));
        Assert.Equal(own, SettingsEditor.Add(own, Exe));
        Assert.NotEmpty(SettingsEditor.ForeignPermissionHooks(own, @"C:\other\herdr-approve.exe"));
    }

    [Fact]
    public void N2_MalformedPermissionRequest_IsForeign()
    {
        Assert.NotEmpty(SettingsEditor.ForeignPermissionHooks("""{"hooks":{"PermissionRequest":[{"matcher":"*"}]}}""", Exe));
        Assert.NotEmpty(SettingsEditor.ForeignPermissionHooks("""{"hooks":{"PermissionRequest":{"x":1}}}""", Exe));
    }
}

public class AuditTests
{
    [Fact]
    public void Jsonl_OneFilePerMonth_FieldsAndRedaction()
    {
        var dir = Path.Combine(Path.GetTempPath(), "herdr-audit-" + Guid.NewGuid().ToString("N"));
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 31, 23, 59, 0, TimeSpan.Zero));
        var log = new JsonlAuditLog(dir, time);
        Secrets.SecretRedactor.Register("geheimer-test-wert-123");
        log.Write(new AuditEntry(AuditEvents.ApprovalRequested, ApprovalId: "a1", AgentId: "w/x", Tool: "Bash",
            Summary: "echo geheimer-test-wert-123"));
        time.Advance(TimeSpan.FromMinutes(2));
        log.Write(new AuditEntry(AuditEvents.CmdRejected, RequestId: "r1", Reason: "schema", Action: "approval"));

        var oct = File.ReadAllLines(Path.Combine(dir, "audit-2026-10.jsonl"));
        var nov = File.ReadAllLines(Path.Combine(dir, "audit-2026-11.jsonl"));
        var e = JsonDocument.Parse(Assert.Single(oct)).RootElement;
        Assert.Equal("approval_requested", e.GetProperty("event").GetString());
        Assert.Equal("2026-10-31T23:59:00Z", e.GetProperty("ts").GetString());
        foreach (var f in new[] { "approval_id", "request_id", "agent_id", "tool", "summary", "outcome", "reason" })
        {
            Assert.True(e.TryGetProperty(f, out _), f);
        }

        Assert.DoesNotContain("geheimer-test-wert-123", oct[0]);
        Assert.Equal("cmd_rejected", JsonDocument.Parse(Assert.Single(nov)).RootElement.GetProperty("event").GetString());
        Directory.Delete(dir, true);
    }
}

public class Phase4DiscoveryTests
{
    private static readonly Discovery.Options Opts = new(["ws/a", "ws/b"], [new("job_a", "Job \"A\""), new("job_b", "Job B")]);

    private static JsonElement Config(string objectId, Discovery.Options? o = null) =>
        JsonDocument.Parse(Discovery.All("0.4.0", o ?? Opts).Single(e => e.ObjectId == objectId).Payload).RootElement;

    [Theory]
    [InlineData("agents_pending_approvals", "sensor.agents_pending_approvals")]
    [InlineData("agents_target", "select.agents_target")]
    [InlineData("agents_stop", "button.agents_stop")]
    [InlineData("agents_job", "select.agents_job")]
    [InlineData("agents_job_run", "button.agents_job_run")]
    [InlineData("local_ai_mode", "select.local_ai_mode")]
    public void NewEntities_Ids(string objectId, string entityId)
    {
        var c = Config(objectId);
        Assert.Equal("herdr_bridge_" + objectId, c.GetProperty("unique_id").GetString());
        Assert.Equal(entityId, c.GetProperty("default_entity_id").GetString());
        var av = c.GetProperty("availability").EnumerateArray().Select(a => a.GetProperty("topic").GetString()!).ToArray();
        Assert.Equal(objectId == "local_ai_mode" ? ["herdr/bridge/availability"] : ["herdr/bridge/availability", "herdr/bridge/herdr"], av);
    }

    [Fact]
    public void Selects_UiTopicsOptimistic_OptionsFromState()
    {
        var target = Config("agents_target");
        Assert.Equal("herdr/ui/agents_target", target.GetProperty("command_topic").GetString());
        Assert.True(target.GetProperty("optimistic").GetBoolean());
        Assert.False(target.GetProperty("retain").GetBoolean());
        Assert.Equal(["ws/a", "ws/b"], target.GetProperty("options").EnumerateArray().Select(o => o.GetString()!).ToArray());
        var job = Config("agents_job");
        Assert.Equal("herdr/ui/agents_job", job.GetProperty("command_topic").GetString());
        Assert.Equal("herdr/state/jobs", job.GetProperty("json_attributes_topic").GetString());
        var empty = Config("agents_target", Discovery.Options.Empty);
        Assert.Equal([Discovery.NoneOption], empty.GetProperty("options").EnumerateArray().Select(o => o.GetString()!).ToArray());
    }

    [Fact]
    public void Buttons_TemplatesBuildContractJson()
    {
        var stop = Config("agents_stop");
        Assert.Equal("herdr/cmd/agent_stop", stop.GetProperty("command_topic").GetString());
        var t = stop.GetProperty("command_template").GetString()!;
        Assert.Contains("'action': 'agent_stop'", t);
        Assert.Contains("'btn-' ~ ((as_timestamp(now()) * 1000000) | int | string)", t);
        Assert.Contains("'ts': utcnow().isoformat()", t);
        Assert.Contains("states('select.agents_target')", t);
        Assert.EndsWith("| tojson }}", t);

        var run = Config("agents_job_run").GetProperty("command_template").GetString()!;
        Assert.Contains("{% set m = {\"Job \\\"A\\\"\":\"job_a\",\"Job B\":\"job_b\"} %}", run);
        Assert.Contains("m.get(states('select.agents_job'), 'unbekannt')", run);

        var mode = Config("local_ai_mode");
        Assert.Equal("herdr/cmd/local_ai_mode", mode.GetProperty("command_topic").GetString());
        Assert.Equal("herdr/state/local_ai", mode.GetProperty("state_topic").GetString());
        Assert.Equal(["Aus", "Bereit"], mode.GetProperty("options").EnumerateArray().Select(o => o.GetString()!).ToArray());
        Assert.Contains("{'Aus': 'aus', 'Bereit': 'bereit'}[value]", mode.GetProperty("command_template").GetString());
    }

    [Fact]
    public void BridgeOnline_AttributesFromInfo()
    {
        Assert.Equal("herdr/bridge/info", Config("bridge_online").GetProperty("json_attributes_topic").GetString());
        Assert.False(Config("bridge_online").TryGetProperty("availability", out _));
    }

    [Fact]
    public void RequestIdFromTemplate_MatchesSchemaPattern()
    {
        var micro = (long)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000.0);
        Assert.Matches(CommandParser.RequestIdPattern(), "btn-" + micro);
    }

    [Fact]
    public async Task Hub_RepublishesOnlyChangedDiscovery_WhenAgentsChange()
    {
        var hub = new BridgeHub(TimeProvider.System, new Config.AgentsConfig(), 22, "t", Microsoft.Extensions.Logging.Abstractions.NullLogger<BridgeHub>.Instance);
        var sink = new CaptureSink();
        var tracker = new Agents.AgentTracker();
        tracker.ApplySnapshot(TestData.LoadFixtureSnapshot(), TestData.T0);
        await hub.PublishAgentsNowAsync(tracker.BuildAllViews(), CancellationToken.None);
        await hub.AttachAsync(sink, CancellationToken.None);
        sink.Clear();
        await hub.PublishAgentsNowAsync(tracker.BuildAllViews(), CancellationToken.None);
        Assert.DoesNotContain(sink.Messages, m => m.Topic.StartsWith("homeassistant/", StringComparison.Ordinal));
        await hub.PublishAgentsNowAsync(tracker.BuildAllViews().Take(1).ToList(), CancellationToken.None);
        var changed = Assert.Single(sink.Messages, m => m.Topic.StartsWith("homeassistant/", StringComparison.Ordinal));
        Assert.Equal("homeassistant/select/herdr_bridge/agents_target/config", changed.Topic);
    }
}

public class CommandParserTests
{
    private static ParseResult P(string json) => CommandParser.Parse(Encoding.UTF8.GetBytes(json));

    [Theory]
    [InlineData("abcdefghijklmnopqrstuvwxyz", true)]
    [InlineData("abcdefghijklmnopqrstuvwxyz0", false)]
    [InlineData("1demo", false)]
    public void ProjektId_Agentenname(string id, bool ok)
    {
        var nonce = new string('n', 22);
        var json = "{\"v\":1,\"action\":\"briefing_decision\",\"request_id\":\"req-12345678\",\"ts\":\"2026-11-04T10:00:00Z\",\"id\":\"" + id
            + "\",\"nonce\":\"" + nonce + "\",\"decision\":\"annehmen\"}";
        var r = P(json);
        Assert.Equal(ok, r.Detail != "id fehlt oder ungültig");
    }

    [Theory]
    [InlineData("2026-10-28T17:16:20.089541+00:00")]
    [InlineData("2026-10-28T17:16:20Z")]
    [InlineData("2026-10-28T18:16:20+01:00")]
    [InlineData("2026-10-28T17:16:20.1Z")]
    public void Timestamp_Accepted(string ts) => Assert.True(CommandParser.TryParseTimestamp(ts, out _));

    [Theory]
    [InlineData("2026-10-28T17:16:20")] // ohne Zeitzone
    [InlineData("2026-10-28 17:16:20Z")]
    [InlineData("28.10.2026")]
    [InlineData("2026-10-28T17:16:20Z\n")]
    public void Timestamp_Rejected(string ts) => Assert.False(CommandParser.TryParseTimestamp(ts, out _));

    [Theory]
    [InlineData("""{"v":2,"action":"agent_stop","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","target":"a/b"}""")]
    [InlineData("""{"v":1,"action":"agent_stop","request_id":"abc","ts":"2026-10-28T17:16:20Z","target":"a/b"}""")]
    [InlineData("""{"v":1,"action":"agent_stop","request_id":"abcdefgh\n","ts":"2026-10-28T17:16:20Z","target":"a/b"}""")]
    [InlineData("""{"v":1,"action":"agent_stop","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","target":"A/B"}""")]
    [InlineData("""{"v":1,"action":"approval","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","approval_id":"x","nonce":"aaaaaaaaaaaaaaaaaaaaaa","decision":"allow"}""")]
    [InlineData("""{"v":1,"action":"approval","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","approval_id":"0b4c9a2e-1f3d-4e5a-9b7c-2d1e0f9a8b7c","nonce":"short","decision":"allow"}""")]
    [InlineData("""{"v":1,"action":"approval","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","approval_id":"0b4c9a2e-1f3d-4e5a-9b7c-2d1e0f9a8b7c","nonce":"aaaaaaaaaaaaaaaaaaaaaa","decision":"always"}""")]
    [InlineData("""{"v":1,"action":"local_ai_mode","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","mode":"Bereit"}""")]
    [InlineData("""{"v":1,"action":"job_run","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","job_id":"a","params":{"a":"1","b":"2","c":"3","d":"4","e":"5","f":"6"}}""")]
    [InlineData("""[1,2,3]""")]
    public void Schema_Rejected(string json) => Assert.Equal(CmdReasons.Schema, P(json).Reason);

    [Fact]
    public void DuplicateKeys_BadJson() =>
        Assert.Equal(CmdReasons.BadJson, P("""{"v":1,"action":"agent_stop","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","target":"a/b","target":"c/d"}""").Reason);

    [Fact]
    public void Approval_Valid_UuidNormalized()
    {
        var r = P("""{"v":1,"action":"approval","request_id":"abcdefgh","ts":"2026-10-28T17:16:20Z","approval_id":"0B4C9A2E-1F3D-4E5A-9B7C-2D1E0F9A8B7C","nonce":"aaaaaaaaaaaaaaaaaaaaaa","decision":"deny"}""");
        Assert.True(r.Ok);
        Assert.Equal("0b4c9a2e-1f3d-4e5a-9b7c-2d1e0f9a8b7c", r.Command!.ApprovalId);
    }

    [Fact]
    public void RequestId_KeptForReply_EvenIfOtherwiseInvalid()
    {
        var r = P("""{"v":1,"action":"agent_stop","request_id":"abcdefgh","ts":"x"}""");
        Assert.Equal(CmdReasons.Schema, r.Reason);
        Assert.Equal("abcdefgh", r.RequestId);
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class ApprovalPipeAclTests
{
    [Fact]
    public async Task PipeAcl_OnlyCurrentUser_NotInherited()
    {
        await using var h = new Phase4Harness();
        await h.InitAsync();
        using var cts = new CancellationTokenSource();
        _ = Task.Run(() => h.Approvals.StartAsync(cts.Token));
        await h.Approvals.Listening.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        await using var client = new NamedPipeClientStream(".", h.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        var acl = client.GetAccessControl();
        var me = WindowsIdentity.GetCurrent().User!;
        Assert.Equal(me, acl.GetOwner(typeof(SecurityIdentifier)));
        Assert.True(acl.AreAccessRulesProtected);
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        Assert.All(rules, r => Assert.Equal(me, r.IdentityReference));
        Assert.All(rules, r => Assert.Equal(AccessControlType.Allow, r.AccessControlType));
        await cts.CancelAsync();
        await h.Approvals.StopAsync(CancellationToken.None);
    }
}
