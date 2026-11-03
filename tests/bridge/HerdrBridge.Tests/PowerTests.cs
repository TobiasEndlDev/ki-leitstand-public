using System.Text;
using System.Text.Json;
using HerdrBridge.Agents;
using HerdrBridge.Approvals;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Config;
using HerdrBridge.Mqtt;
using HerdrBridge.Power;
using HerdrBridge.Strata;
using HerdrBridge.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HerdrBridge.Tests;

internal sealed class FakePowerPlatform(FakeTimeProvider time) : IPowerPlatform
{
    public DateTimeOffset? LastInputAt { get; set; } = time.GetUtcNow() - TimeSpan.FromHours(1);
    public SessionSnapshot? Sess { get; set; } = new(false, TimeSpan.FromMinutes(2));
    public TimeSpan Up { get; set; } = TimeSpan.FromMinutes(3);
    public bool? Whisper { get; set; } = false;
    public bool LockOk { get; set; } = true;
    public bool SuspendOk { get; set; } = true;
    public int Locks { get; private set; }
    public int Suspends { get; private set; }

    public TimeSpan? LastInputAge() => LastInputAt is { } t ? time.GetUtcNow() - t : null;

    public SessionSnapshot? Session() => Sess;

    public TimeSpan Uptime() => Up;

    public bool? HasEstablishedConnection(int localPort) => Whisper;

    public bool Lock()
    {
        Locks++;
        return LockOk;
    }

    public bool Suspend()
    {
        Suspends++;
        return SuspendOk;
    }
}

internal sealed class FakePowerReader : IPowerSystemReader
{
    public string? WakeArmed { get; set; }
    public string? StandbyIdle { get; set; }
    public string? ConsoleLock { get; set; }
    public int? Hibernate { get; set; }
    public bool AutoAdminLogon { get; set; } = true;
    public bool ThrowOnPowercfg { get; set; }

    public Task<string?> PowercfgAsync(IReadOnlyList<string> args, CancellationToken ct) =>
        ThrowOnPowercfg ? throw new InvalidOperationException("boom") :
        Task.FromResult(args[0] == "/devicequery" ? WakeArmed : args[3] == "29f6c1db-86da-48c5-9fdb-f2b67b1f44da" ? StandbyIdle : ConsoleLock);

    public int? HibernateEnabled() => Hibernate;

    public bool AutoAdminLogonEnabled() => AutoAdminLogon;
}

/// <summary>PowerService auf dem Phase-4-Kern: Hub + CaptureSink, FakeTimeProvider, alle Quellen ersetzt. Ruhe ist der Ausgangszustand.</summary>
internal sealed class PowerHarness : IAsyncDisposable
{
    public Phase4Harness H { get; } = new();
    public FakePowerPlatform Platform { get; }
    public FakePowerReader Reader { get; } = new();
    public PowerService Service { get; private set; } = null!;
    public CommandProcessor Processor { get; private set; } = null!;
    public FakeTimeProvider Time => H.Time;

    private PowerHarness() => Platform = new FakePowerPlatform(H.Time);

    public static async Task<PowerHarness> CreateAsync(bool enabled = true, bool suspend = false)
    {
        var p = new PowerHarness();
        await p.H.InitAsync();
        var config = new BridgeConfig { Power = new PowerConfig { Enabled = enabled, Suspend = suspend, WhisperPort = 10300, NicName = "Test-NIC" } };
        p.Service = new PowerService(config, p.H.Hub, p.H.Store, p.H.Audit, p.H.Time, p.Platform, p.Reader, NullLogger<PowerService>.Instance)
        {
            LeitstandAgentId = "leitstand/leitstand",
            SuspendDelay = TimeSpan.Zero,
        };
        p.Processor = new CommandProcessor(p.H.Hub, p.H.Approvals, p.H.Jobs, p.H.Strata, p.H.Client, p.H.Audit, p.H.Time,
            NullLogger<CommandProcessor>.Instance, power: p.Service);
        await p.SetAgentsAsync();
        await p.H.Hub.SetLocalAiAsync(new LocalAiState(LocalAiStatus.Off, null, null, null, p.Time.GetUtcNow(), null), CancellationToken.None);
        return p;
    }

    public Task SetAgentsAsync(params (string Id, AgentState State)[] agents)
    {
        H.Hub.UpdateAgents(agents.Select(a => new AgentView("w1:" + a.Id, a.Id, true, "ws", a.Id, "claude", a.State, Time.GetUtcNow(), true, null))
            .ToList());
        return Task.CompletedTask;
    }

    public Task SetStrataAsync(string status) =>
        H.Hub.SetLocalAiAsync(new LocalAiState(status, null, null, null, Time.GetUtcNow(), null), CancellationToken.None);

    public void Rule(string policy = "schlafen_erlaubt", int idle = 30, string gruende = "[\"leerlauf\"]")
    {
        var ts = Time.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        Service.OnConfigMessage(Encoding.UTF8.GetBytes(
            $"{{\"v\":1,\"policy\":\"{policy}\",\"idle_min\":{idle},\"gruende\":{gruende},\"ts\":\"{ts}\"}}"));
    }

    public async Task<PowerSnapshot> TickAsync() => await Service.TickAsync(CancellationToken.None);

    public async Task<PowerSnapshot> AdvanceAsync(TimeSpan by)
    {
        Time.Advance(by);
        return await TickAsync();
    }

    public JsonElement LastState() => H.Sink.Messages.Last(m => m.Topic == Topics.StatePower).Json;

    public string LastStatus() => LastState().GetProperty("status").GetString()!;

    public IEnumerable<AuditEntry> Audit(string ev) => H.Audit.Entries.Where(e => e.Event == ev);

    public async Task<CmdOutcome?> HoldAsync(object minutes, string? requestId = null, DateTimeOffset? ts = null, string? topic = null,
        bool retained = false)
    {
        var json = H.Cmd("power_hold", new Dictionary<string, object?> { ["minutes"] = minutes }, requestId, ts);
        return await Processor.HandleAsync(
            new IncomingCommand(topic ?? Topics.CommandPrefix + "power_hold", Encoding.UTF8.GetBytes(json), retained), CancellationToken.None);
    }

    public ValueTask DisposeAsync() => H.DisposeAsync();
}

/// <summary>briefing-workflow P1: Blocker (power-v1 §5), Ablauf (§6), Halt (§7), Selbstprüfung (§8), Sperre (§9), Zustand (§4).</summary>
public class PowerTests
{
    // ---- Blocker-Tabelle §5: je Zeile ein Test

    [Fact]
    public async Task Blocker_Eingabe_WithinSixtySeconds_NotAfter_UnreadableIsBlocker()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        Assert.Empty((await p.TickAsync()).Blocker);

        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromSeconds(59);
        Assert.Equal(["eingabe"], (await p.TickAsync()).Blocker);

        p.Time.Advance(TimeSpan.FromSeconds(2)); // jetzt 61 s
        Assert.Empty((await p.TickAsync()).Blocker);

        p.Platform.LastInputAt = null; // Quelle fehlt
        Assert.Equal(["eingabe"], (await p.TickAsync()).Blocker);
    }

    [Fact]
    public async Task Blocker_Agent_CountsWorkingAndBlocked_ExcludesLeitstand_IdleAndDone()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        await p.SetAgentsAsync(("a/one", AgentState.Working), ("a/two", AgentState.Blocked), ("a/three", AgentState.Idle),
            ("a/four", AgentState.Done), ("leitstand/leitstand", AgentState.Working));
        var s = await p.TickAsync();
        Assert.Equal(["agent:2"], s.Blocker);
        Assert.Equal("aktiv", s.Status);

        await p.SetAgentsAsync(("leitstand/leitstand", AgentState.Working), ("a/three", AgentState.Idle));
        Assert.Empty((await p.TickAsync()).Blocker);
    }

    [Fact]
    public async Task Blocker_Agent_HerdrOffline_MissingSourceIsBlocker()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        await p.SetAgentsAsync();
        await p.H.Hub.SetHerdrOnlineAsync(false, CancellationToken.None);
        var s = await p.TickAsync();
        Assert.Equal(["agent:unbekannt"], s.Blocker);
        Assert.Equal("aktiv", s.Status);
    }

    [Fact]
    public async Task Blocker_FreigabeOffen()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        var agent = new AgentView("w1:p9", "a/one", true, "ws", "one", "claude", AgentState.Idle, p.Time.GetUtcNow(), true, null);
        var (status, approval) = p.H.Store.TryCreate(agent, "Bash", "npm test");
        Assert.Equal(CreateStatus.Created, status);
        Assert.Equal(["freigabe_offen"], (await p.TickAsync()).Blocker);

        p.H.Store.TryResolve(approval!, "allowed");
        Assert.Empty((await p.TickAsync()).Blocker);
    }

    [Fact]
    public async Task Blocker_KiAnfrage_StrataBusy_WithNachlauf()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        await p.SetStrataAsync(LocalAiStatus.Busy);
        Assert.Equal(["ki_anfrage"], (await p.TickAsync()).Blocker);

        await p.SetStrataAsync(LocalAiStatus.Ready);
        Assert.Equal(["ki_anfrage"], (await p.AdvanceAsync(TimeSpan.FromMinutes(4))).Blocker); // Nachlauf 5 min
        Assert.Empty((await p.AdvanceAsync(TimeSpan.FromMinutes(2))).Blocker);
    }

    [Fact]
    public async Task Blocker_KiAnfrage_WhisperConnection_WithNachlauf_AndUnreadableTable()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        p.Platform.Whisper = true;
        Assert.Equal(["ki_anfrage"], (await p.TickAsync()).Blocker);

        p.Platform.Whisper = false;
        Assert.Equal(["ki_anfrage"], (await p.AdvanceAsync(TimeSpan.FromMinutes(4))).Blocker);
        Assert.Empty((await p.AdvanceAsync(TimeSpan.FromMinutes(2))).Blocker);

        p.Platform.Whisper = null; // TCP-Tabelle nicht lesbar = fehlende Quelle
        Assert.Equal(["ki_anfrage"], (await p.TickAsync()).Blocker);
    }

    [Fact]
    public async Task Blocker_KiAnfrage_StrataUnknown_MissingSourceIsBlocker()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        await p.SetStrataAsync(LocalAiStatus.Unknown);
        Assert.Equal(["ki_anfrage"], (await p.TickAsync()).Blocker);
    }

    [Fact]
    public async Task Blocker_Hold_UntilExpiry()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        await p.Service.HoldAsync(30, CancellationToken.None);
        var s = await p.TickAsync();
        Assert.Equal(["hold"], s.Blocker);
        Assert.Equal("aktiv", s.Status);
        Assert.NotNull(s.HoldBis);

        s = await p.AdvanceAsync(TimeSpan.FromMinutes(31));
        Assert.Empty(s.Blocker);
        Assert.Null(s.HoldBis);
    }

    // ---- Regel fehlt / ungültig

    [Fact]
    public async Task NoRule_IsKeepAwake_RegelFehlt()
    {
        await using var p = await PowerHarness.CreateAsync();
        var s = await p.AdvanceAsync(TimeSpan.FromHours(3));
        Assert.Equal("wach_regel", s.Status);
        Assert.Equal("fehlt", s.Regel);
        Assert.Null(s.LeerlaufS);
        Assert.Empty(p.Audit(AuditEvents.PowerSuspendSimulated));
    }

    [Fact]
    public async Task InvalidRule_DiscardsLastValidRule_WachRegel_AuditsOnlyCode()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule(idle: 30);
        Assert.Equal("leerlauf", (await p.TickAsync()).Status);

        p.Service.OnConfigMessage("{\"v\":1,\"policy\":\"schlafen_erlaubt\",\"idle_min\":9,\"gruende\":[\"leerlauf\"],\"ts\":\"2026-11-03T10:00:00Z\",\"geheim\":\"xyz\"}"u8);
        var s = await p.TickAsync();
        Assert.Equal("wach_regel", s.Status);
        Assert.Equal("ungueltig", s.Regel);
        var entry = Assert.Single(p.Audit(AuditEvents.PowerPolicyRejected));
        Assert.Equal("extra_field", entry.Reason);
        Assert.DoesNotContain("xyz", AuditLogText(entry));

        p.Rule(); // gültig stellt wieder her
        Assert.Equal("ok", (await p.TickAsync()).Regel);
    }

    private static string AuditLogText(AuditEntry e) => JsonlAuditLog.Format(e, DateTimeOffset.UnixEpoch);

    // ---- Ablauf §6

    [Fact]
    public async Task Flow_Announce_ThenSimulatedStandby_DefaultDoesNotSuspend()
    {
        await using var p = await PowerHarness.CreateAsync(suspend: false);
        p.Rule(idle: 30);
        Assert.Equal("leerlauf", (await p.TickAsync()).Status);
        Assert.Equal("leerlauf", (await p.AdvanceAsync(TimeSpan.FromSeconds(1199))).Status);

        var s = await p.AdvanceAsync(TimeSpan.FromSeconds(1)); // (30 − 10) · 60 s
        Assert.Equal("standby_angekuendigt", s.Status);
        Assert.Equal(p.Time.GetUtcNow().AddMinutes(10), s.StandbyUm);
        Assert.Equal("standby_angekuendigt", p.LastStatus());

        s = await p.AdvanceAsync(TimeSpan.FromMinutes(10));
        Assert.Equal(0, p.Platform.Suspends);
        Assert.Single(p.Audit(AuditEvents.PowerSuspendSimulated));
        Assert.Contains(p.H.Sink.Messages, m => m.Topic == Topics.StatePower && m.Json.GetProperty("status").GetString() == "standby");
        Assert.Equal("leerlauf", s.Status);
        Assert.Equal(0, s.LeerlaufS); // §6 Schritt 4: beginnt bei 0
    }

    [Fact]
    public async Task Flow_WithSuspendTrue_CallsSuspendOnce_AfterPublishingStandby()
    {
        await using var p = await PowerHarness.CreateAsync(suspend: true);
        p.Rule(idle: 10); // Ankündigung sofort bei Ruhe
        Assert.Equal("standby_angekuendigt", (await p.TickAsync()).Status);
        await p.AdvanceAsync(TimeSpan.FromMinutes(10));
        Assert.Equal(1, p.Platform.Suspends);
        Assert.Single(p.Audit(AuditEvents.PowerSuspend));
        Assert.Empty(p.Audit(AuditEvents.PowerSuspendSimulated));
        Assert.Contains(p.H.Sink.Messages, m => m.Topic == Topics.StatePower && m.Json.GetProperty("status").GetString() == "standby");
    }

    [Fact]
    public async Task Flow_SuspendFails_IsAudited_NoCrash()
    {
        await using var p = await PowerHarness.CreateAsync(suspend: true);
        p.Platform.SuspendOk = false;
        p.Rule(idle: 10);
        await p.TickAsync();
        await p.AdvanceAsync(TimeSpan.FromMinutes(10));
        Assert.Single(p.Audit(AuditEvents.PowerSuspendFailed));
    }

    [Fact]
    public async Task Cancel_ByInput_DuringAnnouncement()
    {
        await using var p = await PowerHarness.CreateAsync(suspend: true);
        p.Rule(idle: 10);
        Assert.Equal("standby_angekuendigt", (await p.TickAsync()).Status);

        p.Time.Advance(TimeSpan.FromMinutes(5));
        p.Platform.LastInputAt = p.Time.GetUtcNow();
        var s = await p.TickAsync();
        Assert.Equal("aktiv", s.Status);
        Assert.Null(s.StandbyUm);
        Assert.Single(p.Audit(AuditEvents.PowerStandbyCancelled));

        await p.AdvanceAsync(TimeSpan.FromMinutes(10)); // alte standby_um verstrichen: nichts passiert
        Assert.Equal(0, p.Platform.Suspends);
    }

    [Fact]
    public async Task Cancel_ByRuleChangeToKeepAwake_DuringAnnouncement()
    {
        await using var p = await PowerHarness.CreateAsync(suspend: true);
        p.Rule(idle: 10);
        Assert.Equal("standby_angekuendigt", (await p.TickAsync()).Status);

        p.Rule(policy: "wach_halten", gruende: "[\"pc_immer\"]");
        var s = await p.AdvanceAsync(TimeSpan.FromMinutes(1));
        Assert.Equal("wach_regel", s.Status);
        Assert.Single(p.Audit(AuditEvents.PowerStandbyCancelled));

        await p.AdvanceAsync(TimeSpan.FromMinutes(15));
        Assert.Equal(0, p.Platform.Suspends);
    }

    [Fact]
    public async Task Cancel_ByInvalidRule_DuringAnnouncement()
    {
        await using var p = await PowerHarness.CreateAsync(suspend: true);
        p.Rule(idle: 10);
        await p.TickAsync();
        p.Service.OnConfigMessage("kaputt"u8);
        var s = await p.AdvanceAsync(TimeSpan.FromMinutes(11));
        Assert.Equal("wach_regel", s.Status);
        Assert.Equal("ungueltig", s.Regel);
        Assert.Equal(0, p.Platform.Suspends);
    }

    [Fact]
    public async Task RuleChangeToKeepAwake_BetweenStandbyPublishAndSuspend_StillAborts()
    {
        await using var p = await PowerHarness.CreateAsync(suspend: true);
        p.Rule(idle: 10);
        await p.TickAsync();
        // Eingabe genau in der Wartezeit zwischen "standby" und S3 (≥ 2 s): zweite Prüfung bricht ab.
        p.Service.SuspendDelay = TimeSpan.FromSeconds(2);
        p.Time.Advance(TimeSpan.FromMinutes(10));
        var tick = p.TickAsync();
        while (!tick.IsCompleted)
        {
            p.Platform.LastInputAt = p.Time.GetUtcNow();
            p.Time.Advance(TimeSpan.FromSeconds(3));
            await Task.Delay(10);
        }

        var s = await tick;
        Assert.Equal(0, p.Platform.Suspends);
        Assert.Equal("aktiv", s.Status);
    }

    [Fact]
    public async Task Hold_CancelsAnnouncement_AndHoldZeroReleases()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule(idle: 10);
        Assert.Equal("standby_angekuendigt", (await p.TickAsync()).Status);

        var res = await p.HoldAsync(60);
        Assert.Equal("ok", res!.Result);
        Assert.Equal("aktiv", p.LastStatus());
        Assert.Equal(["hold"], p.LastState().GetProperty("blocker").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.NotEqual(JsonValueKind.Null, p.LastState().GetProperty("hold_bis").ValueKind);

        p.Time.Advance(TimeSpan.FromSeconds(31)); // Rate-Limit 30 s
        res = await p.HoldAsync(0);
        Assert.Equal("ok", res!.Result);
        Assert.Equal(JsonValueKind.Null, p.LastState().GetProperty("hold_bis").ValueKind);
    }

    // ---- Kommando power_hold

    [Fact]
    public async Task PowerHold_InvalidMinutes_AreRejectedBySchema()
    {
        await using var p = await PowerHarness.CreateAsync();
        foreach (var bad in new object[] { 45, -1, "60" })
        {
            var res = await p.HoldAsync(bad);
            Assert.Equal("rejected", res!.Result);
            Assert.Equal("schema", res.Reason);
        }
    }

    [Fact]
    public async Task PowerHold_Disabled_IsNotEnabled()
    {
        await using var p = await PowerHarness.CreateAsync(enabled: false);
        var res = await p.HoldAsync(30);
        Assert.Equal("not_enabled", res!.Reason);
    }

    [Fact]
    public async Task PowerHold_RateLimited_LikeLocalAiMode()
    {
        await using var p = await PowerHarness.CreateAsync();
        Assert.Equal("ok", (await p.HoldAsync(30))!.Result);
        p.Time.Advance(TimeSpan.FromSeconds(5));
        var second = await p.HoldAsync(60);
        Assert.Equal("rate_limited", second!.Reason);
    }

    [Fact]
    public async Task PowerHold_Result_GoesToCmdResult()
    {
        await using var p = await PowerHarness.CreateAsync();
        await p.HoldAsync(30, "hold-req-0001");
        Assert.Equal("ok", p.H.Result("hold-req-0001").GetProperty("result").GetString());
        Assert.Equal("power_hold", p.H.Result("hold-req-0001").GetProperty("action").GetString());
    }

    // ---- Zustand §4, aus, Discovery

    [Fact]
    public async Task State_Json_HasContractFields()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule(idle: 45, gruende: "[\"leerlauf\"]");
        await p.TickAsync();
        var j = p.LastState();
        Assert.Equal(1, j.GetProperty("v").GetInt32());
        Assert.Equal("leerlauf", j.GetProperty("status").GetString());
        Assert.Equal(45, j.GetProperty("idle_min").GetInt32());
        Assert.Equal("ok", j.GetProperty("regel").GetString());
        Assert.Equal("leerlauf", j.GetProperty("regel_gruende")[0].GetString());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("standby_um").ValueKind);
        Assert.False(j.GetProperty("sperre_nachgeholt").GetBoolean());
        var sp = j.GetProperty("selbstpruefung");
        Assert.Equal("unbekannt", sp.GetProperty("nic_wecken").GetString());
        Assert.Equal("unbekannt", sp.GetProperty("anmeldung_nach_reaktivierung").GetString());
        Assert.True(p.H.Sink.Messages.Last(m => m.Topic == Topics.StatePower).Retain);
    }

    [Fact]
    public async Task State_IsRepublishedEvery60s_AndOnChange_NotOtherwise()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Rule();
        await p.TickAsync();
        var count = p.H.Sink.Messages.Count(m => m.Topic == Topics.StatePower);
        await p.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(count, p.H.Sink.Messages.Count(m => m.Topic == Topics.StatePower));
        await p.AdvanceAsync(TimeSpan.FromSeconds(55));
        Assert.Equal(count + 1, p.H.Sink.Messages.Count(m => m.Topic == Topics.StatePower));
    }

    [Fact]
    public async Task Disabled_PublishesStatusAus_Once_AndIgnoresRule()
    {
        await using var p = await PowerHarness.CreateAsync(enabled: false);
        p.Rule();
        await p.TickAsync();
        await p.AdvanceAsync(TimeSpan.FromMinutes(5));
        var states = p.H.Sink.Messages.Where(m => m.Topic == Topics.StatePower).ToList();
        Assert.Single(states);
        Assert.Equal("aus", states[0].Json.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, states[0].Json.GetProperty("leerlauf_s").ValueKind);
    }

    [Fact]
    public async Task Discovery_PowerSensor_OnlyWhenRequested_WithStatusOptions()
    {
        Assert.DoesNotContain(Discovery.All("0.5.0"), e => e.ObjectId == "pc_standby_status");
        var with = Discovery.All("0.5.0", new Discovery.Options([], [], Power: true)).Single(e => e.ObjectId == "pc_standby_status");
        Assert.Equal("homeassistant/sensor/herdr_bridge/pc_standby_status/config", with.Topic);
        var j = JsonDocument.Parse(with.Payload).RootElement;
        Assert.Equal("sensor.pc_standby_status", j.GetProperty("default_entity_id").GetString());
        Assert.Equal("enum", j.GetProperty("device_class").GetString());
        Assert.Equal(Topics.StatePower, j.GetProperty("state_topic").GetString());
        Assert.Equal(PowerStatus.All, j.GetProperty("options").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(Topics.Availability, j.GetProperty("availability")[0].GetProperty("topic").GetString());
        Assert.Equal(1, j.GetProperty("availability").GetArrayLength()); // wie sensor.local_ai_status: nur Bridge

        await using var p = await PowerHarness.CreateAsync();
        p.H.Sink.Clear();
        await p.H.Hub.SetPowerDiscoveryAsync(CancellationToken.None);
        Assert.Contains(p.H.Sink.Messages, m => m.Topic == with.Topic);
    }

    // ---- Sperre nach Autologon §9: drei Bedingungen einzeln negativ

    [Fact]
    public async Task AutologonLock_AllThreeConditions_Locks()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Platform.Up = TimeSpan.FromMinutes(3);
        p.Platform.Sess = new SessionSnapshot(false, TimeSpan.FromMinutes(2));
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromMinutes(2); // keine Eingabe seit Anmeldung
        Assert.True(await p.Service.TryAutologonLockAsync());
        Assert.Equal(1, p.Platform.Locks);
        Assert.Single(p.Audit(AuditEvents.AutologonLock));
        await p.TickAsync();
        Assert.True(p.LastState().GetProperty("sperre_nachgeholt").GetBoolean());
    }

    [Fact]
    public async Task AutologonLock_NotAfterTenMinutesUptime()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Platform.Up = TimeSpan.FromMinutes(10);
        p.Platform.Sess = new SessionSnapshot(false, TimeSpan.FromMinutes(10));
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromMinutes(10);
        Assert.False(await p.Service.TryAutologonLockAsync());
        Assert.Equal(0, p.Platform.Locks);
    }

    [Fact]
    public async Task AutologonLock_NotWhenSessionAlreadyLocked()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Platform.Sess = new SessionSnapshot(true, TimeSpan.FromMinutes(2));
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromMinutes(2);
        Assert.False(await p.Service.TryAutologonLockAsync());
        Assert.Equal(0, p.Platform.Locks);
    }

    [Fact]
    public async Task AutologonLock_UnreadableSession_Locks_FailSafe()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Platform.Sess = null;
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromMinutes(2);
        Assert.True(await p.Service.TryAutologonLockAsync());
        Assert.Equal(1, p.Platform.Locks);
    }

    [Fact]
    public async Task AutologonLock_UnreadableInput_Locks_FailSafe()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Platform.Sess = new SessionSnapshot(false, TimeSpan.FromMinutes(2));
        p.Platform.LastInputAt = null;
        Assert.True(await p.Service.TryAutologonLockAsync());
        Assert.Equal(1, p.Platform.Locks);
    }

    [Fact]
    public async Task AutologonLock_NotWhenInputSinceLogon()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Platform.Sess = new SessionSnapshot(false, TimeSpan.FromMinutes(2));
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromSeconds(30); // jemand hat getippt
        Assert.False(await p.Service.TryAutologonLockAsync());
        Assert.Equal(0, p.Platform.Locks);
        Assert.Empty(p.Audit(AuditEvents.AutologonLock));
    }

    [Fact]
    public async Task AutologonLock_NotWithoutAutoAdminLogon_OrWhenUnreadable()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Reader.AutoAdminLogon = false; // aus oder nicht lesbar: "nicht 1"
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromMinutes(2);
        Assert.False(await p.Service.TryAutologonLockAsync());
        Assert.Equal(0, p.Platform.Locks);
    }

    [Fact]
    public async Task AutologonLock_Failure_IsAuditedAsError()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Platform.LockOk = false;
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromMinutes(2);
        Assert.False(await p.Service.TryAutologonLockAsync());
        Assert.Equal("error", Assert.Single(p.Audit(AuditEvents.AutologonLock)).Outcome);
        await p.TickAsync();
        Assert.False(p.LastState().GetProperty("sperre_nachgeholt").GetBoolean());
    }

    [Fact]
    public async Task AutologonLock_RunsAtServiceStart_BeforeAnythingElse()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromMinutes(2);
        await p.Service.StartAsync(CancellationToken.None);
        for (var i = 0; i < 200 && p.Platform.Locks == 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(1, p.Platform.Locks);
        await p.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AutologonLock_DisabledModule_NeverLocks()
    {
        await using var p = await PowerHarness.CreateAsync(enabled: false);
        p.Platform.LastInputAt = p.Time.GetUtcNow() - TimeSpan.FromMinutes(2);
        await p.Service.StartAsync(CancellationToken.None);
        await p.Service.StopAsync(CancellationToken.None);
        Assert.Equal(0, p.Platform.Locks);
    }

    // ---- Selbstprüfung §8

    [Fact]
    public async Task SelfCheck_Ok_Warning_Unknown()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Reader.WakeArmed = "HID-Tastatur\r\n  Test-NIC \r\n";
        p.Reader.Hibernate = 0;
        p.Reader.StandbyIdle = "Einstellungs-GUID: 29f6c1db\r\n  Mindestmögliche Einstellung: 0x00000000\r\n  Maximal: 0xffffffff\r\n  Aktueller Wechselstromeinstellungsindex: 0x00000000\r\n  Aktueller Gleichstromeinstellungsindex: 0x00000e10\r\n";
        p.Reader.ConsoleLock = "Possible Setting Index: 000\r\n  Current AC Power Setting Index: 0x00000001\r\n  Current DC Power Setting Index: 0x00000001\r\n";
        await p.Service.SelfCheckAsync(CancellationToken.None);
        p.Rule();
        await p.TickAsync();
        var sp = p.LastState().GetProperty("selbstpruefung");
        Assert.Equal("ok", sp.GetProperty("nic_wecken").GetString());
        Assert.Equal("ok", sp.GetProperty("ruhezustand_aus").GetString());
        Assert.Equal("ok", sp.GetProperty("windows_standby_nie").GetString());
        Assert.Equal("ok", sp.GetProperty("anmeldung_nach_reaktivierung").GetString());

        p.Reader.WakeArmed = "nur Tastatur";
        p.Reader.Hibernate = 1;
        p.Reader.StandbyIdle = "Aktueller Wechselstromeinstellungsindex: 0x00000708\r\nAktueller Gleichstromeinstellungsindex: 0x00000708\r\n";
        p.Reader.ConsoleLock = null;
        await p.Service.SelfCheckAsync(CancellationToken.None);
        await p.AdvanceAsync(TimeSpan.FromSeconds(1));
        sp = p.LastState().GetProperty("selbstpruefung");
        Assert.Equal("warnung", sp.GetProperty("nic_wecken").GetString());
        Assert.Equal("warnung", sp.GetProperty("ruhezustand_aus").GetString());
        Assert.Equal("warnung", sp.GetProperty("windows_standby_nie").GetString());
        Assert.Equal("unbekannt", sp.GetProperty("anmeldung_nach_reaktivierung").GetString());
    }

    [Fact]
    public void SelfCheck_Parsing_UsesHexOnly_AndLanguageIndependent()
    {
        Assert.Equal("ok", PowerSelfCheck.StandbyNever("Power Setting GUID: x\n Current AC Power Setting Index: 0x00000000\n Current DC Power Setting Index: 0x00000258\n"));
        Assert.Equal("unbekannt", PowerSelfCheck.StandbyNever("kein Hexwert"));
        Assert.Equal("unbekannt", PowerSelfCheck.StandbyNever(null));
        Assert.Equal("unbekannt", PowerSelfCheck.NicWake(null, "x"));
        Assert.Equal("ok", PowerSelfCheck.NicWake("Tastatur\r\nRealtek PCIe GbE\r\n", "realtek pcie gbe"));
        Assert.Equal("warnung", PowerSelfCheck.NicWake("Intel(R) Ethernet", "Intel")); // N-5: kein Teiltreffer
        Assert.Equal("warnung", PowerSelfCheck.NicWake("Realtek PCIe GbE", "realtek pcie"));
    }

    // ---- Konfiguration

    [Fact]
    public void Config_ExampleSection_IsDisabled_AndParses()
    {
        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "bridge.example.yaml")).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("<STRATA_PORT>", "8080").Replace("<HA_TS_IP>", "broker.test.invalid");
        var c = BridgeConfig.Parse(yaml);
        Assert.NotNull(c.Power);
        Assert.False(c.Power!.Enabled);
        Assert.False(c.Power.Suspend);
        Assert.Equal(5, c.Power.KiNachlaufMinutes);
        Assert.Equal(10300, c.Power.WhisperPort);
    }

    [Fact]
    public void Config_Enabled_WithPlaceholderNic_IsInvalid()
    {
        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "bridge.example.yaml")).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("<STRATA_PORT>", "8080").Replace("<HA_TS_IP>", "broker.test.invalid").Replace("enabled: false\n  suspend", "enabled: true\n  suspend");
        Assert.Throws<InvalidDataException>(() => BridgeConfig.Parse(yaml));
    }

    [Fact]
    public async Task WindowsPlatform_ReadOnlyCalls_DoNotThrow()
    {
        // Nur lesende Aufrufe (kein Lock, kein Suspend).
        var platform = new WindowsPowerPlatform();
        _ = platform.LastInputAge();
        _ = platform.Session();
        _ = platform.HasEstablishedConnection(1);
        Assert.True(platform.Uptime() > TimeSpan.Zero);
        await Task.CompletedTask;
    }
}


/// <summary>Review N-3/N-7: gemeinsamer Kommandopfad mit power_hold, Fehler der Selbstprüfung, echter leerer Repo-Katalog.</summary>
public class PowerReviewTests
{
    [Fact]
    public async Task PowerHold_Replay_IsDuplicateRequest()
    {
        await using var p = await PowerHarness.CreateAsync();
        Assert.Equal("ok", (await p.HoldAsync(30, "replay-0001"))!.Result);
        p.Time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal("duplicate_request", (await p.HoldAsync(30, "replay-0001"))!.Reason);
    }

    [Fact]
    public async Task PowerHold_StaleAndFutureTs_AreRejected()
    {
        await using var p = await PowerHarness.CreateAsync();
        Assert.Equal("stale_ts", (await p.HoldAsync(30, "stale-0001", p.Time.GetUtcNow() - TimeSpan.FromSeconds(301)))!.Reason);
        Assert.Equal("future_ts", (await p.HoldAsync(30, "future-001", p.Time.GetUtcNow() + TimeSpan.FromSeconds(61)))!.Reason);
        p.Rule();
        await p.TickAsync();
        Assert.Null(p.LastState().GetProperty("hold_bis").GetString()); // nichts gesetzt
    }

    [Fact]
    public async Task PowerHold_Retained_AndTopicMismatch_AreRejected()
    {
        await using var p = await PowerHarness.CreateAsync();
        var retained = await p.HoldAsync(30, "retain-0001", retained: true);
        Assert.Equal("schema", retained!.Reason);
        var mismatch = await p.HoldAsync(30, "mismatch-01", topic: Topics.CommandPrefix + "local_ai_mode");
        Assert.Equal("topic_mismatch", mismatch!.Reason);
    }

    [Fact]
    public async Task SelfCheck_Failure_SetsLastSelfCheck_ResultUnknown_AndTickStillRuns()
    {
        await using var p = await PowerHarness.CreateAsync();
        p.Reader.ThrowOnPowercfg = true;
        await p.Service.SelfCheckSafeAsync(CancellationToken.None);
        Assert.NotNull(p.Service.LastSelfCheck);
        p.Rule();
        await p.TickAsync();
        Assert.Equal("unbekannt", p.LastState().GetProperty("selbstpruefung").GetProperty("nic_wecken").GetString());
    }

    [Fact]
    public void RepoCatalog_JobsYaml_IsCurrentlyEmpty_AndValid()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "jobs.yaml")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var result = HerdrBridge.Jobs.JobCatalog.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "jobs.yaml")), s => s);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Jobs);
    }
}
