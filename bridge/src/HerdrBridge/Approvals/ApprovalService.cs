using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using HerdrBridge.Agents;
using HerdrBridge.Approval;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Mqtt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Approvals;

/// <summary>
/// Freigaben nach contracts/approval-v1.md: Named Pipe zum Hook (§3, ACL nur aktueller Benutzer), eigene
/// Hochrisiko-Prüfung, Grenzen (§7), Veröffentlichung (§14.1/§14.6), Entscheidung aus <c>herdr/cmd/approval</c> (§6),
/// Frist 300 s, Audit (§8).
/// </summary>
public sealed class ApprovalService : BackgroundService
{
    private const int MaxServerInstances = 16;

    private readonly ApprovalStore _store;
    private readonly BridgeHub _hub;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly ILogger<ApprovalService> _logger;
    private readonly string _pipeName;
    private readonly string? _herdrSocketPath;
    private readonly IRiskEnvironment _riskEnv;
    private readonly RateLimiter _decisionLimiter;
    private readonly SemaphoreSlim _instances = new(MaxServerInstances, MaxServerInstances);

    public ApprovalService(ApprovalStore store, BridgeHub hub, IAuditLog audit, TimeProvider time, ILogger<ApprovalService> logger,
        string? pipeName = null, IRiskEnvironment? riskEnvironment = null, string? herdrSocketPath = null)
    {
        _store = store;
        _hub = hub;
        _audit = audit;
        _time = time;
        _logger = logger;
        _pipeName = pipeName ?? ApprovalProtocol.PipeName;
        _herdrSocketPath = herdrSocketPath;
        _riskEnv = riskEnvironment ?? SystemRiskEnvironment.Instance;
        _decisionLimiter = new RateLimiter(time, TimeSpan.FromSeconds(1));
        _hub.AgentsChanged += OnAgentsChanged;
    }

    /// <summary>Für Tests: Pipe-Server lauscht.</summary>
    public Task Listening => _listening.Task;

    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await PublishStateAsync(stoppingToken).ConfigureAwait(false);
        var expiry = RunExpiryLoopAsync(stoppingToken);
        var first = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                await _instances.WaitAsync(stoppingToken).ConfigureAwait(false);
                if (!OperatingSystem.IsWindows())
                {
                    throw new PlatformNotSupportedException("Freigabe-Pipe nur unter Windows");
                }

                pipe = CreatePipe(first);
                first = false;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // z. B. zweite Bridge-Instanz besitzt die Pipe schon (FirstPipeInstance).
                _instances.Release();
                _logger.LogError("Freigabe-Pipe nicht verfügbar: {Error}. Neuer Versuch in 30 s.", ex.GetType().Name);
                first = true;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), _time, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            try
            {
                _listening.TrySetResult();
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                _instances.Release();
                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleConnectionAsync(pipe, stoppingToken).ConfigureAwait(false);
                }
                finally
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    _instances.Release();
                }
            }, CancellationToken.None);
        }

        try
        {
            await expiry.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Pipe nur für das eigene Benutzerkonto (approval-v1 §3); erste Instanz exklusiv gegen Übernahme des Namens.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreatePipe(bool firstInstance)
    {
        var user = WindowsIdentity.GetCurrent().User!;
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize,
            AccessControlType.Allow));
        var options = PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, options, 0, 0, security);
    }

    private async Task HandleConnectionAsync(Stream pipe, CancellationToken ct)
    {
        string? line;
        using (var read = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            read.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                line = await ApprovalProtocol.ReadLineAsync(pipe, ApprovalProtocol.MaxLineBytes, read.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                return;
            }
        }

        if (line is null)
        {
            return;
        }

        string response;
        try
        {
            response = await HandleRequestAsync(line, WaitForDisconnectAsync(pipe, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Freigabe-Anfrage fehlgeschlagen: {Error}", ex.GetType().Name);
            response = ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, "internal");
        }

        try
        {
            await ApprovalProtocol.WriteLineAsync(pipe, response, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Hook schon weg – Entscheidung ist trotzdem verbraucht (genau einmal).
        }
    }

    /// <summary>Endet, wenn der Hook die Verbindung schließt (EOF), sonst nie.</summary>
    private static async Task WaitForDisconnectAsync(Stream pipe, CancellationToken ct)
    {
        var buffer = new byte[1];
        try
        {
            while (await pipe.ReadAsync(buffer, ct).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
        catch (OperationCanceledException)
        {
            await Task.Delay(Timeout.Infinite, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Eine Anfrage des Hooks (eine Zeile) → Antwortzeile. <paramref name="hookGone"/> endet, wenn der Hook aufgibt.</summary>
    internal async Task<string> HandleRequestAsync(string line, Task hookGone, CancellationToken ct)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, "bad_request");
        }

        using (doc)
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number
                || v.GetInt32() != 1)
            {
                return ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, "bad_request");
            }

            var kind = r.GetStringOrNull("kind");
            var tool = Core.ForeignText.Clean(r.GetStringOrNull("tool_name"), 120) ?? "?";
            var paneId = r.GetStringOrNull("herdr_pane_id");
            var cwd = r.GetStringOrNull("cwd");
            JsonElement? input = r.TryGetProperty("tool_input", out var ti) ? ti : null;
            var summary = ApprovalProtocol.BuildSummary(tool, input);
            // approval-v1 §10.7: Anfrage aus einer anderen Herdr-Session → keine Zuordnung, keine Freigabe.
            var sameSession = SameSession(r.GetStringOrNull("herdr_socket_path"));
            var agent = sameSession ? FindAgent(paneId) : null;

            if (kind == ApprovalProtocol.KindHighRisk)
            {
                await PublishHighRiskAsync(agent, tool, summary, "hook", ct).ConfigureAwait(false);
                return ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, "high_risk");
            }

            if (kind != ApprovalProtocol.KindApproval)
            {
                return ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, "bad_request");
            }

            // 5. Eigene Hochrisiko-Prüfung. Gekürzte Eingabe (≥ 2000 Zeichen) ist nicht vollständig lesbar → hoch.
            var risk = RiskClassifier.Classify(r.GetStringOrNull("tool_name"), input, cwd, _riskEnv);
            if (!risk.High && input is { } i && HasTruncatedString(i))
            {
                risk = RiskResult.Hit(RiskGroups.Unclear, "Eingabe gekürzt");
            }

            if (risk.High)
            {
                await PublishHighRiskAsync(agent, tool, summary, risk.Group!, ct).ConfigureAwait(false);
                return ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, "high_risk");
            }

            if (!sameSession)
            {
                _logger.LogWarning("Freigabe-Anfrage aus anderer Herdr-Session abgelehnt");
                _audit.Write(new AuditEntry(AuditEvents.ApprovalRequested, Tool: tool, Summary: summary, Outcome: ApprovalProtocol.NoDecision,
                    Reason: "other_session"));
                return ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, "other_session");
            }

            if (agent is null)
            {
                _audit.Write(new AuditEntry(AuditEvents.ApprovalRequested, Tool: tool, Summary: summary, Outcome: ApprovalProtocol.NoDecision,
                    Reason: "unknown_pane"));
                return ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, "unknown_pane");
            }

            var (status, approval) = _store.TryCreate(agent, tool, summary);
            if (status != CreateStatus.Created)
            {
                var reason = status == CreateStatus.TooManyOpen ? "zu viele offene Freigaben" : "zu viele Freigaben pro Stunde";
                _logger.LogWarning("Freigabe abgelehnt für {Agent}: {Reason}", agent.Id, reason);
                _audit.Write(new AuditEntry(AuditEvents.ApprovalRequested, AgentId: agent.Id, Tool: tool, Summary: summary,
                    Outcome: ApprovalProtocol.NoDecision, Reason: reason));
                return ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, null, reason);
            }

            _audit.Write(new AuditEntry(AuditEvents.ApprovalRequested, ApprovalId: approval!.Id, AgentId: agent.Id, Tool: tool, Summary: summary));
            _logger.LogInformation("Freigabe {Id} angelegt für {Agent} ({Tool})", approval.Id, agent.Id, tool);
            await PublishStateAsync(ct).ConfigureAwait(false);
            await _hub.PublishEventAsync(Topics.EventApprovalRequested, ApprovalPayloads.Requested(approval, _time.GetUtcNow()), ct)
                .ConfigureAwait(false);

            // Warten: Entscheidung (cmd), Frist (Ablauf-Schleife) oder Hook weg.
            var first = await Task.WhenAny(approval.Resolved, hookGone).ConfigureAwait(false);
            if (first != approval.Resolved && _store.TryResolve(approval, ApprovalOutcomes.Cancelled))
            {
                await OnResolvedAsync(approval, ct).ConfigureAwait(false);
            }

            var outcome = await approval.Resolved.ConfigureAwait(false);
            return outcome switch
            {
                ApprovalOutcomes.Allowed => ApprovalProtocol.BuildResponse(ApprovalProtocol.Allow, approval.Id, null),
                ApprovalOutcomes.Denied => ApprovalProtocol.BuildResponse(ApprovalProtocol.Deny, approval.Id, null),
                _ => ApprovalProtocol.BuildResponse(ApprovalProtocol.NoDecision, approval.Id, outcome),
            };
        }
    }

    /// <summary>
    /// Aktionsspezifische Prüfung für <c>herdr/cmd/approval</c> nach approval-v1 §6 (nach ts und request_id):
    /// approval_id offen → Nonce → nicht abgelaufen → Rate-Limit (1/s) → genau einmal entscheiden.
    /// </summary>
    public async Task<CmdOutcome> DecideAsync(Command cmd, CancellationToken ct)
    {
        var (reason, approval) = _store.Check(cmd.ApprovalId!, cmd.Nonce!);
        if (reason is null && !_decisionLimiter.TryAcquire("approval"))
        {
            reason = CmdReasons.RateLimited;
        }

        if (reason is not null)
        {
            _audit.Write(new AuditEntry(AuditEvents.DecisionRejected, ApprovalId: cmd.ApprovalId, RequestId: cmd.RequestId,
                AgentId: approval?.AgentId, Tool: approval?.Tool, Summary: approval?.Summary, Outcome: cmd.Decision, Reason: reason,
                Action: cmd.Action));
            return CmdOutcome.Reject(reason);
        }

        var outcome = cmd.Decision == "allow" ? ApprovalOutcomes.Allowed : ApprovalOutcomes.Denied;
        if (!_store.TryResolve(approval!, outcome))
        {
            _audit.Write(new AuditEntry(AuditEvents.DecisionRejected, ApprovalId: cmd.ApprovalId, RequestId: cmd.RequestId,
                AgentId: approval!.AgentId, Reason: CmdReasons.AlreadyResolved, Action: cmd.Action));
            return CmdOutcome.Reject(CmdReasons.AlreadyResolved);
        }

        _audit.Write(new AuditEntry(AuditEvents.DecisionReceived, ApprovalId: approval!.Id, RequestId: cmd.RequestId, AgentId: approval.AgentId,
            Tool: approval.Tool, Summary: approval.Summary, Outcome: outcome, Action: cmd.Action));
        await OnResolvedAsync(approval, ct).ConfigureAwait(false);
        if (outcome == ApprovalOutcomes.Allowed && approval.Proposal is not null)
        {
            // approval-v1 §12 Nr. 3: genau den angezeigten Vorschlag ausführen; Ergebnis als cmd_result, keine Wiederholung.
            return ProposalExecutor is { } execute
                ? await execute(approval, cmd, ct).ConfigureAwait(false)
                : CmdOutcome.Fail(CmdReasons.NotEnabled);
        }

        return CmdOutcome.Ok(outcome);
    }

    /// <summary>Phase 5: führt einen freigegebenen Vorschlag aus (gesetzt vom Leitstand-Dienst).</summary>
    public Func<Approval, Command, CancellationToken, Task<CmdOutcome>>? ProposalExecutor { get; set; }

    /// <summary>Vorschlag des Leitstands als Freigabe-Anfrage veröffentlichen (approval-v1 §12). Nicht im Hook-Pfad.</summary>
    public async Task<CreateStatus> RequestProposalAsync(string requesterId, string workspace, string label, ProposalInfo proposal, string text,
        TimeSpan ttl, CancellationToken ct)
    {
        var tool = proposal.Type == "run_job" ? "Vorschlag: Auftrag starten" : "Vorschlag: Prompt an Agent";
        var (status, approval) = _store.TryCreateProposal(requesterId, workspace, label, proposal, tool, text, ttl);
        if (status != CreateStatus.Created)
        {
            return status;
        }

        _audit.Write(new AuditEntry(AuditEvents.ApprovalRequested, ApprovalId: approval!.Id, AgentId: requesterId, Tool: tool, Summary: text));
        _logger.LogInformation("Vorschlag {Proposal} als Freigabe {Id} angelegt ({Type})", proposal.Id, approval.Id, proposal.Type);
        await PublishStateAsync(ct).ConfigureAwait(false);
        await _hub.PublishEventAsync(Topics.EventApprovalRequested, ApprovalPayloads.Requested(approval, _time.GetUtcNow()), ct)
            .ConfigureAwait(false);
        return status;
    }

    private async Task PublishHighRiskAsync(AgentView? agent, string tool, string summary, string group, CancellationToken ct)
    {
        var (hint, evicted) = _store.CreateHighRisk(agent, tool, summary);
        if (evicted is not null)
        {
            await OnResolvedAsync(evicted, ct).ConfigureAwait(false);
        }

        _audit.Write(new AuditEntry(AuditEvents.HighRisk, ApprovalId: hint.Id, AgentId: agent?.Id, Tool: tool, Summary: summary,
            Outcome: "terminal", Reason: group));
        _logger.LogInformation("Hochrisiko-Hinweis {Id} für {Agent} ({Tool}, {Group})", hint.Id, agent?.Id ?? "-", tool, group);
        await _hub.PublishEventAsync(Topics.EventApprovalRequested, ApprovalPayloads.Requested(hint, _time.GetUtcNow()), ct)
            .ConfigureAwait(false);
    }

    private async Task OnResolvedAsync(Approval approval, CancellationToken ct)
    {
        var evt = approval.Outcome == ApprovalOutcomes.Expired ? AuditEvents.Expired : AuditEvents.Resolved;
        _audit.Write(new AuditEntry(evt, ApprovalId: approval.Id, AgentId: approval.AgentId, Tool: approval.Tool, Summary: approval.Summary,
            Outcome: approval.Outcome, Reason: approval.Risk == ApprovalRisk.High ? "high_risk" : null));
        _logger.LogInformation("Freigabe {Id} beendet: {Outcome}", approval.Id, approval.Outcome);
        if (approval.Risk == ApprovalRisk.Normal)
        {
            await PublishStateAsync(ct).ConfigureAwait(false);
        }

        await _hub.PublishEventAsync(Topics.EventApprovalResolved, ApprovalPayloads.Resolved(approval, _time.GetUtcNow()), ct)
            .ConfigureAwait(false);
    }

    public Task PublishStateAsync(CancellationToken ct) =>
        _hub.SetRetainedStateAsync(Topics.StateApprovals, ApprovalPayloads.State(_store.OpenNormal(), _time.GetUtcNow()), ct);

    /// <summary>Einmal prüfen: abgelaufene Freigaben (300 s) und Hinweise (30 min) beenden.</summary>
    public async Task ExpireOnceAsync(CancellationToken ct)
    {
        foreach (var approval in _store.ExpireDue())
        {
            await OnResolvedAsync(approval, ct).ConfigureAwait(false);
        }
    }

    private async Task RunExpiryLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), _time, ct).ConfigureAwait(false);
            try
            {
                await ExpireOnceAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Fristprüfung fehlgeschlagen: {Error}", ex.GetType().Name);
            }
        }
    }

    private void OnAgentsChanged(IReadOnlyList<AgentView> agents)
    {
        var resolved = _store.ApplyAgents(agents);
        foreach (var hint in resolved)
        {
            _ = Task.Run(() => OnResolvedAsync(hint, CancellationToken.None));
        }
    }

    /// <summary>Socket-Pfad des Hooks (HERDR_SOCKET_PATH) gleich dem der Bridge? Ohne Vorgabe (nur Tests) immer true.</summary>
    private bool SameSession(string? hookSocketPath)
    {
        if (_herdrSocketPath is null)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(hookSocketPath))
        {
            return false;
        }

        static string Norm(string p)
        {
            try
            {
                return Path.GetFullPath(p.Trim().Replace('/', '\\')).TrimEnd('\\');
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return p.Trim();
            }
        }

        return string.Equals(Norm(hookSocketPath), Norm(_herdrSocketPath), StringComparison.OrdinalIgnoreCase);
    }

    private AgentView? FindAgent(string? paneId)
    {
        if (string.IsNullOrEmpty(paneId) || !_hub.HerdrOnline)
        {
            return null;
        }

        return _hub.CurrentAgents?.FirstOrDefault(a => a.PaneId == paneId);
    }

    private static bool HasTruncatedString(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => (element.GetString()?.Length ?? 0) >= ApprovalProtocol.MaxInputString,
        JsonValueKind.Object => element.EnumerateObject().Any(p => HasTruncatedString(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasTruncatedString),
        _ => false,
    };
}
