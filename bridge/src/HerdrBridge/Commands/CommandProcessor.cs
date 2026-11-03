using System.Threading.Channels;
using HerdrBridge.Approvals;
using HerdrBridge.Audit;
using HerdrBridge.Herdr;
using HerdrBridge.Jobs;
using HerdrBridge.Mqtt;
using HerdrBridge.Strata;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Commands;

/// <summary>Eingehende MQTT-Nachricht auf <c>herdr/cmd/+</c>.</summary>
public sealed record IncomingCommand(string Topic, byte[] Payload, bool Retained);

/// <summary>
/// Prüfkette für alle Kommandos (bridge-phase4 §1.1, approval-v1 §6): kaputtes JSON → Schema → Topic passt zu action
/// → retained (verwerfen, Grund <c>schema</c>) → ts → request_id → aktionsspezifisch → Rate-Limit → Ausführung.
/// Antwort immer auf <c>herdr/cmd_result/&lt;request_id&gt;</c> (ohne lesbare request_id nur Audit). Jede Ablehnung ins Audit.
/// </summary>
public sealed class CommandProcessor(
    BridgeHub hub,
    ApprovalService approvals,
    JobService jobs,
    IStrataControl strata,
    HerdrClient herdr,
    IAuditLog audit,
    TimeProvider time,
    ILogger<CommandProcessor> logger,
    RequestIdStore? requestIds = null,
    Leitstand.LeitstandService? leitstand = null,
    Power.PowerService? power = null,
    Workflow.WorkflowService? workflow = null)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan MaxFuture = TimeSpan.FromSeconds(60);

    private readonly RequestIdStore _requestIds = requestIds ?? new RequestIdStore(time);

    // approval-v1 §7: 1 Entscheidung/s (in ApprovalService). Für die übrigen Aktionen gilt dieselbe Grenze je Aktion.
    private readonly RateLimiter _limiter = new(time, TimeSpan.FromSeconds(1));

    // approval-v1 §10.3: local_ai_mode zusätzlich höchstens 1 je 30 s (kein Hin- und Herschalten von Strata).
    private readonly RateLimiter _localAiLimiter = new(time, TimeSpan.FromSeconds(30));

    // power-v1 §7: Rate-Limit wie local_ai_mode (1/s und 1 je 30 s).
    private readonly RateLimiter _powerLimiter = new(time, TimeSpan.FromSeconds(30));

    /// <summary>Nach local_ai_mode: Strata sofort neu abfragen (gesetzt von <see cref="StrataMonitor"/>).</summary>
    public Func<CancellationToken, Task>? RefreshLocalAi { get; set; }

    public async Task<CmdOutcome?> HandleAsync(IncomingCommand msg, CancellationToken ct)
    {
        var parsed = CommandParser.Parse(msg.Payload);
        if (!parsed.Ok)
        {
            return await RejectAsync(parsed.RequestId, parsed.Action, CmdOutcome.Reject(parsed.Reason!, parsed.Detail), ct).ConfigureAwait(false);
        }

        var cmd = parsed.Command!;
        if (msg.Topic != Topics.CommandPrefix + cmd.Action)
        {
            return await RejectAsync(cmd.RequestId, cmd.Action, CmdOutcome.Reject(CmdReasons.TopicMismatch), ct).ConfigureAwait(false);
        }

        if (msg.Retained)
        {
            return await RejectAsync(cmd.RequestId, cmd.Action, CmdOutcome.Reject(CmdReasons.Schema, "retained"), ct).ConfigureAwait(false);
        }

        var now = time.GetUtcNow();
        var skew = now - cmd.Ts;
        await hub.SetClockSkewAsync((long)Math.Round(skew.TotalSeconds), ct).ConfigureAwait(false);
        if (skew > MaxAge)
        {
            return await RejectAsync(cmd.RequestId, cmd.Action, CmdOutcome.Reject(CmdReasons.StaleTs), ct).ConfigureAwait(false);
        }

        if (-skew > MaxFuture)
        {
            return await RejectAsync(cmd.RequestId, cmd.Action, CmdOutcome.Reject(CmdReasons.FutureTs), ct).ConfigureAwait(false);
        }

        switch (_requestIds.TryAdd(cmd.RequestId))
        {
            case RequestIdStore.Outcome.Duplicate:
                return await RejectAsync(cmd.RequestId, cmd.Action, CmdOutcome.Reject(CmdReasons.DuplicateRequest), ct).ConfigureAwait(false);
            case RequestIdStore.Outcome.Full:
                return await RejectAsync(cmd.RequestId, cmd.Action, CmdOutcome.Reject(CmdReasons.RateLimited, "request_id-Speicher voll"), ct)
                    .ConfigureAwait(false);
        }

        audit.Write(new AuditEntry(AuditEvents.CmdReceived, ApprovalId: cmd.ApprovalId, RequestId: cmd.RequestId, AgentId: cmd.Target ?? cmd.Id,
            Action: cmd.Action));

        CmdOutcome outcome;
        try
        {
            outcome = await ExecuteAsync(cmd, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Kommando {Action} fehlgeschlagen: {Error}", cmd.Action, ex.GetType().Name);
            outcome = CmdOutcome.Fail(CmdReasons.Internal);
        }

        if (cmd.Action != CmdActions.Approval || outcome.Result != CmdResults.Ok)
        {
            // Entscheidungen protokolliert ApprovalService selbst (decision_received/decision_rejected).
            audit.Write(new AuditEntry(outcome.Result == CmdResults.Rejected ? AuditEvents.CmdRejected : AuditEvents.CmdExecuted,
                ApprovalId: cmd.ApprovalId, RequestId: cmd.RequestId, AgentId: cmd.Target ?? cmd.Id, Outcome: outcome.Result, Reason: outcome.Reason,
                Action: cmd.Action));
        }

        logger.LogInformation("Kommando {Action} {RequestId}: {Result} {Reason}", cmd.Action, cmd.RequestId, outcome.Result, outcome.Reason ?? "");
        await ReplyAsync(cmd.RequestId, cmd.Action, outcome, ct).ConfigureAwait(false);
        return outcome;
    }

    private async Task<CmdOutcome> ExecuteAsync(Command cmd, CancellationToken ct)
    {
        switch (cmd.Action)
        {
            case CmdActions.Approval:
                return await approvals.DecideAsync(cmd, ct).ConfigureAwait(false);

            case CmdActions.AgentStop:
            {
                if (!hub.HerdrOnline)
                {
                    return CmdOutcome.Fail(CmdReasons.HerdrUnavailable);
                }

                var agent = hub.CurrentAgents?.FirstOrDefault(a => a.Id == cmd.Target);
                if (agent is null)
                {
                    return CmdOutcome.Reject(CmdReasons.UnknownTarget);
                }

                if (!_limiter.TryAcquire(cmd.Action))
                {
                    return CmdOutcome.Reject(CmdReasons.RateLimited);
                }

                try
                {
                    await herdr.SendEscAsync(agent.PaneId, ct).ConfigureAwait(false);
                    return CmdOutcome.Ok("Esc gesendet");
                }
                catch (HerdrApiException ex) when (ex.Code is "agent_not_found" or "pane_not_found")
                {
                    return CmdOutcome.Reject(CmdReasons.TargetNotRunning);
                }
                catch (HerdrApiException)
                {
                    return CmdOutcome.Fail(CmdReasons.Internal, "Herdr-Fehler");
                }
                catch (HerdrException)
                {
                    return CmdOutcome.Fail(CmdReasons.HerdrUnavailable);
                }
            }

            case CmdActions.JobRun:
            {
                var (reject, execute) = await jobs.PrepareAsync(cmd, ct).ConfigureAwait(false);
                if (reject is not null)
                {
                    return reject;
                }

                if (!_limiter.TryAcquire(cmd.Action))
                {
                    return CmdOutcome.Reject(CmdReasons.RateLimited);
                }

                return await execute!(ct).ConfigureAwait(false);
            }

            case CmdActions.LeitstandAsk:
                // Phase 5 (mqtt-v1 §15.4): ohne Leitstand-Konfiguration weiter not_enabled.
                if (leitstand is null)
                {
                    return CmdOutcome.Reject(CmdReasons.NotEnabled);
                }

                if (!_limiter.TryAcquire(cmd.Action))
                {
                    return CmdOutcome.Reject(CmdReasons.RateLimited);
                }

                return await leitstand.AskAsync(cmd, ct).ConfigureAwait(false);

            case CmdActions.PowerHold:
            {
                // power-v1 §7: ohne aktivierte Funktion not_enabled; Rate-Limit wie local_ai_mode.
                if (power is not { Enabled: true })
                {
                    return CmdOutcome.Reject(CmdReasons.NotEnabled);
                }

                if (!_limiter.TryAcquire(cmd.Action) || !_powerLimiter.TryAcquire(cmd.Action))
                {
                    return CmdOutcome.Reject(CmdReasons.RateLimited);
                }

                await power.HoldAsync(cmd.Minutes!.Value, ct).ConfigureAwait(false);
                return CmdOutcome.Ok(cmd.Minutes == 0 ? "Halt aufgehoben" : "Halt " + cmd.Minutes + " min");
            }

            case CmdActions.BriefingDecision:
                // workflow-v1 §7.4: Prüfungen und Rate-Limit (1/s) im Dienst, nach Nonce und Frist wie approval-v1.
                return workflow is { Enabled: true } ? await workflow.DecideAsync(cmd, ct).ConfigureAwait(false) : CmdOutcome.Reject(CmdReasons.NotEnabled);

            case CmdActions.SessionClose:
                return workflow is { Enabled: true } ? await workflow.CloseSessionAsync(cmd, ct).ConfigureAwait(false) : CmdOutcome.Reject(CmdReasons.NotEnabled);

            default: // local_ai_mode
            {
                if (!_limiter.TryAcquire(cmd.Action) || !_localAiLimiter.TryAcquire(cmd.Action))
                {
                    return CmdOutcome.Reject(CmdReasons.RateLimited);
                }

                var result = await strata.SetModeAsync(cmd.Mode!, ct).ConfigureAwait(false);
                if (RefreshLocalAi is { } refresh)
                {
                    await refresh(ct).ConfigureAwait(false);
                }

                return result is { Outcome: ProbeOutcome.Ok, ExitCode: 0 }
                    ? CmdOutcome.Ok("Modus " + cmd.Mode)
                    : CmdOutcome.Fail(CmdReasons.StrataCliFailed, result.Outcome == ProbeOutcome.Timeout ? "Zeitüberschreitung" : "Exit-Code ungleich 0");
            }
        }
    }

    private async Task<CmdOutcome> RejectAsync(string? requestId, string? action, CmdOutcome outcome, CancellationToken ct)
    {
        audit.Write(new AuditEntry(AuditEvents.CmdRejected, RequestId: requestId, Outcome: outcome.Result, Reason: outcome.Reason,
            Action: action));
        logger.LogInformation("Kommando abgelehnt ({Reason}), request_id {RequestId}", outcome.Reason, requestId ?? "-");
        if (requestId is not null)
        {
            await ReplyAsync(requestId, action ?? "unknown", outcome, ct).ConfigureAwait(false);
        }

        return outcome;
    }

    private Task ReplyAsync(string requestId, string action, CmdOutcome outcome, CancellationToken ct) =>
        hub.PublishTransientAsync(Topics.CommandResultPrefix + requestId, outcome.ToJson(requestId, action, time.GetUtcNow()), ct);
}

/// <summary>Warteschlange zwischen MQTT-Empfang und <see cref="CommandProcessor"/> (begrenzt, mehrere Arbeiter).</summary>
public sealed class CommandDispatcher(CommandProcessor processor, IAuditLog audit, ILogger<CommandDispatcher> logger) : BackgroundService
{
    private const int Workers = 4;
    private readonly Channel<IncomingCommand> _queue = Channel.CreateBounded<IncomingCommand>(
        new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Vom MQTT-Empfang aufgerufen; blockiert nie. Voll → verworfen (Audit).</summary>
    public void Enqueue(IncomingCommand msg)
    {
        if (!_queue.Writer.TryWrite(msg))
        {
            audit.Write(new AuditEntry(AuditEvents.CmdRejected, Reason: CmdReasons.RateLimited, Outcome: CmdResults.Rejected));
            logger.LogWarning("Kommando verworfen: Warteschlange voll");
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => WorkAsync(stoppingToken)));

    private async Task WorkAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var msg in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await processor.HandleAsync(msg, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError("Kommandoverarbeitung: {Error}", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
