using System.Text.Json;
using HerdrBridge.Agents;
using HerdrBridge.Approvals;
using HerdrBridge.Audit;
using HerdrBridge.Config;
using HerdrBridge.Core;
using HerdrBridge.Mqtt;
using HerdrBridge.Rules;
using HerdrBridge.Strata;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Power;

/// <summary>Werte von <c>herdr/state/power.status</c> (power-v1 §4).</summary>
public static class PowerStatus
{
    public const string KeepAwakeRule = "wach_regel";
    public const string Active = "aktiv";
    public const string Idle = "leerlauf";
    public const string Announced = "standby_angekuendigt";
    public const string Standby = "standby";
    public const string Off = "aus";
    public const string Unknown = "unbekannt";

    public static readonly IReadOnlyList<string> All = [KeepAwakeRule, Active, Idle, Announced, Standby, Off, Unknown];
}

/// <summary>Ergebnis der Selbstprüfung (power-v1 §8).</summary>
public sealed record SelfCheckResult(string NicWecken, string RuhezustandAus, string WindowsStandbyNie, string AnmeldungNachReaktivierung)
{
    public static readonly SelfCheckResult Unknown = new(PowerSelfCheck.Unknown, PowerSelfCheck.Unknown, PowerSelfCheck.Unknown,
        PowerSelfCheck.Unknown);
}

/// <summary>Zustand für <c>herdr/state/power</c> (ohne <c>ts</c>).</summary>
public sealed record PowerSnapshot(
    string Status,
    long? LeerlaufS,
    int? IdleMin,
    DateTimeOffset? StandbyUm,
    IReadOnlyList<string> Blocker,
    string Regel,
    IReadOnlyList<string> RegelGruende,
    DateTimeOffset? HoldBis,
    SelfCheckResult SelfCheck,
    bool SperreNachgeholt)
{
    public string ToJson(DateTimeOffset ts, bool withIdleSeconds = true) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("status", Status);
        w.WriteNullableNumber("leerlauf_s", withIdleSeconds ? LeerlaufS : null);
        w.WriteNullableNumber("idle_min", IdleMin);
        w.WriteNullableString("standby_um", Iso.Format(StandbyUm));
        w.WriteStartArray("blocker");
        foreach (var b in Blocker)
        {
            w.WriteStringValue(b);
        }

        w.WriteEndArray();
        w.WriteString("regel", Regel);
        w.WriteStartArray("regel_gruende");
        foreach (var g in RegelGruende)
        {
            w.WriteStringValue(g);
        }

        w.WriteEndArray();
        w.WriteNullableString("hold_bis", Iso.Format(HoldBis));
        w.WriteStartObject("selbstpruefung");
        w.WriteString("nic_wecken", SelfCheck.NicWecken);
        w.WriteString("ruhezustand_aus", SelfCheck.RuhezustandAus);
        w.WriteString("windows_standby_nie", SelfCheck.WindowsStandbyNie);
        w.WriteString("anmeldung_nach_reaktivierung", SelfCheck.AnmeldungNachReaktivierung);
        w.WriteEndObject();
        w.WriteBoolean("sperre_nachgeholt", SperreNachgeholt);
        w.WriteString("ts", Iso.Format(ts));
        w.WriteEndObject();
    });
}

/// <summary>
/// Bereitschaft von PC und lokaler KI (contracts/power-v1.md): Regel von HA (§3), Zustand (§4), Blocker (§5),
/// Standby-Ablauf (§6), Halt (§7), Selbstprüfung (§8), Sperre nach Autologon (§9).
/// Im Zweifel bleibt der PC wach: fehlende/ungültige Regel, fehlende Quelle und jeder Blocker verhindern den Standby.
/// </summary>
public sealed class PowerService : BackgroundService
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan PublishInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan SelfCheckInterval = TimeSpan.FromHours(6);
    public static readonly TimeSpan Announcement = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan InputBlockWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan LockUptimeLimit = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LogonInputSlack = TimeSpan.FromSeconds(5);

    private readonly PowerConfig _config;
    private readonly BridgeHub _hub;
    private readonly ApprovalStore _approvals;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly IPowerPlatform _platform;
    private readonly IPowerSystemReader _reader;
    private readonly ILogger<PowerService> _logger;

    private readonly Lock _ruleGate = new();
    private readonly SemaphoreSlim _tickGate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);

    private PowerRule? _rule;
    private string _ruleState = "fehlt";
    private DateTimeOffset? _holdUntil;

    // Zustand der Auswertung (nur unter _tickGate)
    private DateTimeOffset? _idleSince;
    private DateTimeOffset? _standbyAt;
    private DateTimeOffset _lastKiBusy = DateTimeOffset.MinValue;
    private DateTimeOffset _lastWhisper = DateTimeOffset.MinValue;
    private SelfCheckResult _selfCheck = SelfCheckResult.Unknown;
    private DateTimeOffset? _lastSelfCheck;
    private bool _lockCaught;
    private string? _lastFingerprint;
    private DateTimeOffset _lastPublish = DateTimeOffset.MinValue;

    public PowerService(
        BridgeConfig config,
        BridgeHub hub,
        ApprovalStore approvals,
        IAuditLog audit,
        TimeProvider time,
        IPowerPlatform platform,
        IPowerSystemReader reader,
        ILogger<PowerService> logger,
        Leitstand.LeitstandService? leitstand = null)
    {
        _config = config.Power ?? new PowerConfig();
        _hub = hub;
        _approvals = approvals;
        _audit = audit;
        _time = time;
        _platform = platform;
        _reader = reader;
        _logger = logger;
        LeitstandAgentId = leitstand?.LeitstandId ?? "";
    }

    public bool Enabled => _config.Enabled;

    /// <summary>Stabile ID des Leitstand-Agenten; er zählt nicht als Arbeit (§5).</summary>
    internal string LeitstandAgentId { get; set; }

    /// <summary>Wartezeit zwischen Veröffentlichung <c>standby</c> und dem Standby (§6 Schritt 3: mindestens 2 s).</summary>
    internal TimeSpan SuspendDelay { get; set; } = TimeSpan.FromSeconds(2);

    // ---------------------------------------------------------------- Eingänge

    /// <summary><c>herdr/config/power</c> empfangen (§3). Ungültig → Regel verworfen, es gilt <c>wach_halten</c>.</summary>
    public void OnConfigMessage(ReadOnlySpan<byte> payload)
    {
        if (!Enabled)
        {
            return;
        }

        var result = PowerRules.Validate(payload, _time.GetUtcNow());
        lock (_ruleGate)
        {
            if (result.Ok)
            {
                _rule = result.Rule;
                _ruleState = "ok";
            }
            else
            {
                _rule = null;
                _ruleState = "ungueltig";
            }
        }

        if (!result.Ok)
        {
            // Nur der Grund-Code, nie der Inhalt.
            _audit.Write(new AuditEntry(AuditEvents.PowerPolicyRejected, Outcome: CmdResultsRejected, Reason: result.Code));
        }

        _wake.Release();
    }

    private const string CmdResultsRejected = "rejected";

    /// <summary><c>power_hold</c> (§7): setzt bzw. löscht <c>hold_bis</c>; eine Ankündigung wird dadurch abgebrochen.</summary>
    public async Task HoldAsync(int minutes, CancellationToken ct)
    {
        lock (_ruleGate)
        {
            _holdUntil = minutes == 0 ? null : _time.GetUtcNow().AddMinutes(minutes);
        }

        await TickAsync(ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- Dienst

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Sperre nach Autologon als erster Schritt, vor Discovery und MQTT (Hub-Gate kann warten oder werfen).
            if (Enabled)
            {
                await TryAutologonLockAsync().ConfigureAwait(false);
            }

            await _hub.SetPowerDiscoveryAsync(stoppingToken).ConfigureAwait(false);
            if (!Enabled)
            {
                await TickAsync(stoppingToken).ConfigureAwait(false); // veröffentlicht einmal status = aus
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                if (_lastSelfCheck is null || _time.GetUtcNow() - _lastSelfCheck >= SelfCheckInterval)
                {
                    await SelfCheckSafeAsync(stoppingToken).ConfigureAwait(false);
                }

                try
                {
                    await TickAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Eine fehlgeschlagene Runde darf die Bereitschaftslogik nicht beenden; Typ reicht (keine Inhalte).
                    _logger.LogWarning("Power-Runde fehlgeschlagen: {Error}", ex.GetType().Name);
                }

                await WaitAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Beenden
        }
    }

    private async Task WaitAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(TickInterval, _time, cts.Token);
        var signal = _wake.WaitAsync(cts.Token);
        await Task.WhenAny(delay, signal).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(delay, signal).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // erwartet
        }

        while (_wake.CurrentCount > 0)
        {
            await _wake.WaitAsync(0, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- Sperre nach Autologon (§9)

    /// <summary>
    /// Beim Bridge-Start: Systemlaufzeit &lt; 10 min, <c>AutoAdminLogon</c> = 1, Sitzung nicht gesperrt und seit der Anmeldung
    /// keine Eingabe → sperren. Fail-safe: sind Sitzung oder Eingabe nicht lesbar, wird trotzdem gesperrt (erneutes Sperren schadet
    /// nicht); nur eine nachweislich gesperrte Sitzung oder nachweisliche Eingabe seit der Anmeldung lässt die Sperre aus.
    /// <c>AutoAdminLogon</c> nicht lesbar heißt: nicht 1. Ein Sperrfehler geht ins Audit (<c>autologon_lock</c>, Outcome error).
    /// Keine weitere Bedingung, kein Kommando von außen.
    /// </summary>
    public Task<bool> TryAutologonLockAsync()
    {
        if (_platform.Uptime() >= LockUptimeLimit || !_reader.AutoAdminLogonEnabled())
        {
            return Task.FromResult(false);
        }

        var session = _platform.Session();
        if (session is { Locked: true })
        {
            return Task.FromResult(false);
        }

        if (session is { Locked: false } s && _platform.LastInputAge() is { } inputAge && inputAge < s.SinceLogon - LogonInputSlack)
        {
            return Task.FromResult(false); // seit der Anmeldung gab es Eingaben
        }

        if (!_platform.Lock())
        {
            _logger.LogWarning("Sperre nach Autologon fehlgeschlagen (LockWorkStation)");
            _audit.Write(new AuditEntry(AuditEvents.AutologonLock, Outcome: "error"));
            return Task.FromResult(false);
        }

        _lockCaught = true;
        _audit.Write(new AuditEntry(AuditEvents.AutologonLock, Outcome: "ok"));
        _logger.LogInformation("Sitzung nach Autologon gesperrt (Schicht 2)");
        return Task.FromResult(true);
    }

    // ---------------------------------------------------------------- Selbstprüfung (§8)

    public async Task SelfCheckAsync(CancellationToken ct)
    {
        var nic = PowerSelfCheck.NicWake(await _reader.PowercfgAsync(PowerSelfCheck.WakeArmedArgs, ct).ConfigureAwait(false), _config.NicName);
        var hibernate = PowerSelfCheck.HibernateOff(_reader.HibernateEnabled());
        var standby = PowerSelfCheck.StandbyNever(await _reader.PowercfgAsync(PowerSelfCheck.StandbyIdleArgs, ct).ConfigureAwait(false));
        var consoleLock = PowerSelfCheck.LockOnResume(await _reader.PowercfgAsync(PowerSelfCheck.ConsoleLockArgs, ct).ConfigureAwait(false));
        _selfCheck = new SelfCheckResult(nic, hibernate, standby, consoleLock);
        _lastSelfCheck = _time.GetUtcNow();
        if (new[] { nic, hibernate, standby, consoleLock }.Contains(PowerSelfCheck.Warning))
        {
            _logger.LogWarning("Power-Selbstprüfung: {Nic}/{Hibernate}/{Standby}/{Lock}", nic, hibernate, standby, consoleLock);
        }
    }

    /// <summary>Selbstprüfung mit eigener Fehlerbehandlung: Bei Fehler Ergebnis <c>unbekannt</c>; <c>_lastSelfCheck</c> wird immer gesetzt.</summary>
    internal async Task SelfCheckSafeAsync(CancellationToken ct)
    {
        try
        {
            await SelfCheckAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _selfCheck = SelfCheckResult.Unknown;
            _logger.LogWarning("Power-Selbstprüfung fehlgeschlagen: {Error}", ex.GetType().Name);
        }
        finally
        {
            _lastSelfCheck = _time.GetUtcNow();
        }
    }

    internal DateTimeOffset? LastSelfCheck => _lastSelfCheck;

    // ---------------------------------------------------------------- Auswertung (§5, §6)

    /// <summary>Eine Auswertungsrunde: Blocker bestimmen, Ankündigung/Abbruch/Ausführung, Zustand veröffentlichen.</summary>
    public async Task<PowerSnapshot> TickAsync(CancellationToken ct)
    {
        await _tickGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!Enabled)
            {
                var off = new PowerSnapshot(PowerStatus.Off, null, null, null, [], "fehlt", [], null, SelfCheckResult.Unknown, false);
                await PublishAsync(off, ct).ConfigureAwait(false);
                return off;
            }

            var snapshot = Evaluate(_time.GetUtcNow());
            if (_standbyAt is { } at && _time.GetUtcNow() >= at && snapshot.Status == PowerStatus.Announced)
            {
                snapshot = await StandbyAsync(snapshot, ct).ConfigureAwait(false);
            }

            await PublishAsync(snapshot, ct).ConfigureAwait(false);
            return snapshot;
        }
        finally
        {
            _tickGate.Release();
        }
    }

    private (PowerRule? Rule, string RuleState, DateTimeOffset? Hold) Rules(DateTimeOffset now)
    {
        lock (_ruleGate)
        {
            if (_holdUntil is { } h && h <= now)
            {
                _holdUntil = null;
            }

            return (_rule, _ruleState, _holdUntil);
        }
    }

    private PowerSnapshot Evaluate(DateTimeOffset now)
    {
        var (rule, ruleState, hold) = Rules(now);
        var blockers = Blockers(now, hold);
        if (blockers.Count > 0)
        {
            _idleSince = null;
        }
        else
        {
            _idleSince ??= now;
        }

        string status;
        long? idleSeconds = null;
        if (rule is null || !rule.SleepAllowed)
        {
            Cancel(rule is null ? "regel_" + ruleState : "wach_halten");
            status = PowerStatus.KeepAwakeRule;
        }
        else if (blockers.Count > 0)
        {
            Cancel(blockers[0]);
            status = PowerStatus.Active;
            idleSeconds = 0;
        }
        else
        {
            idleSeconds = (long)(now - _idleSince!.Value).TotalSeconds;
            if (_standbyAt is null && idleSeconds >= (rule.IdleMin - 10) * 60L)
            {
                _standbyAt = now + Announcement;
                _audit.Write(new AuditEntry(AuditEvents.PowerStandbyAnnounced, Outcome: "ok"));
            }

            status = _standbyAt is null ? PowerStatus.Idle : PowerStatus.Announced;
        }

        return new PowerSnapshot(status, idleSeconds, rule?.IdleMin, _standbyAt, blockers, ruleState, rule?.Gruende ?? [], hold, _selfCheck,
            _lockCaught);
    }

    private void Cancel(string reason)
    {
        if (_standbyAt is null)
        {
            return;
        }

        _standbyAt = null;
        _audit.Write(new AuditEntry(AuditEvents.PowerStandbyCancelled, Outcome: "cancelled", Reason: Short(reason)));
    }

    private static string Short(string reason) => reason.StartsWith("agent:", StringComparison.Ordinal) ? "agent" : reason;

    private List<string> Blockers(DateTimeOffset now, DateTimeOffset? hold)
    {
        var list = new List<string>();

        // eingabe: nicht lesbar = Blocker (fehlende Quelle)
        if (_platform.LastInputAge() is not { } age || age < InputBlockWindow)
        {
            list.Add("eingabe");
        }

        // agent:<n>: Herdr weg oder noch kein Abgleich = fehlende Quelle
        if (!_hub.HerdrOnline || _hub.CurrentAgents is not { } agents)
        {
            list.Add("agent:unbekannt");
        }
        else
        {
            var working = agents.Count(a => a.Id != LeitstandAgentId && a.Status is AgentState.Working or AgentState.Blocked);
            if (working > 0)
            {
                list.Add("agent:" + working);
            }
        }

        if (_approvals.OpenNormal().Count > 0)
        {
            list.Add("freigabe_offen");
        }

        // ki_anfrage: Strata beschäftigt oder Whisper-Verbindung, je innerhalb ki_nachlauf_min; unbekannte Quelle = Blocker
        var strata = _hub.LocalAi.Status;
        if (strata == LocalAiStatus.Busy)
        {
            _lastKiBusy = now;
        }

        bool? whisper = _config.WhisperPort > 0 ? _platform.HasEstablishedConnection(_config.WhisperPort) : false;
        if (whisper == true)
        {
            _lastWhisper = now;
        }

        var grace = TimeSpan.FromMinutes(_config.KiNachlaufMinutes);
        if (strata == LocalAiStatus.Unknown || whisper is null || now - _lastKiBusy <= grace || now - _lastWhisper <= grace)
        {
            list.Add("ki_anfrage");
        }

        if (hold is { } h && h > now)
        {
            list.Add("hold");
        }

        return list;
    }

    /// <summary>§6 Schritt 3: <c>standby</c> veröffentlichen, warten, erneut prüfen, dann S3 (oder Simulation).</summary>
    private async Task<PowerSnapshot> StandbyAsync(PowerSnapshot announced, CancellationToken ct)
    {
        await PublishAsync(announced with { Status = PowerStatus.Standby, StandbyUm = null }, ct, force: true).ConfigureAwait(false);
        await Task.Delay(SuspendDelay, _time, ct).ConfigureAwait(false);

        // Zwischen Ankündigung und Ausführung kann etwas passiert sein (Eingabe, Regel, Halt).
        var again = Evaluate(_time.GetUtcNow());
        if (again.Status != PowerStatus.Announced)
        {
            return again;
        }

        _standbyAt = null;
        if (_config.Suspend)
        {
            _audit.Write(new AuditEntry(AuditEvents.PowerSuspend, Outcome: "ok"));
            var ok = await Task.Run(_platform.Suspend, CancellationToken.None).ConfigureAwait(false);
            if (!ok)
            {
                _audit.Write(new AuditEntry(AuditEvents.PowerSuspendFailed, Outcome: "error"));
                _logger.LogWarning("Standby fehlgeschlagen (SetSuspendState)");
            }
        }
        else
        {
            _audit.Write(new AuditEntry(AuditEvents.PowerSuspendSimulated, Outcome: "ok"));
            _logger.LogInformation("Standby simuliert (power.suspend: false)");
        }

        // §6 Schritt 4: nach dem Aufwachen neu bestimmen, leerlauf_s beginnt bei 0.
        _idleSince = null;
        return Evaluate(_time.GetUtcNow());
    }

    // ---------------------------------------------------------------- Veröffentlichung (§4)

    private async Task PublishAsync(PowerSnapshot snapshot, CancellationToken ct, bool force = false)
    {
        var now = _time.GetUtcNow();
        var fingerprint = snapshot.ToJson(DateTimeOffset.UnixEpoch, withIdleSeconds: false);
        // Bei jeder Statusänderung und alle 60 s; abgeschaltet (aus) nur einmal (der Hub sendet beim Verbinden erneut).
        var changed = fingerprint != _lastFingerprint;
        var due = snapshot.Status != PowerStatus.Off && now - _lastPublish >= PublishInterval;
        if (!force && !changed && !due)
        {
            return;
        }

        _lastFingerprint = fingerprint;
        _lastPublish = now;
        await _hub.SetRetainedStateAsync(Topics.StatePower, snapshot.ToJson(now), ct).ConfigureAwait(false);
    }
}
