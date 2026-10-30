using System.Security.Cryptography;
using System.Text;
using HerdrBridge.Agents;
using HerdrBridge.Commands;
using HerdrBridge.Core;

namespace HerdrBridge.Approvals;

public static class ApprovalOutcomes
{
    public const string Allowed = "allowed";
    public const string Denied = "denied";
    public const string Expired = "expired";
    public const string Cancelled = "cancelled";
    public const string Terminal = "terminal";
}

public static class ApprovalRisk
{
    public const string Normal = "normal";
    public const string High = "high";
}

/// <summary>Eine Freigabe (normal) oder ein Hochrisiko-Hinweis (ohne Nonce, mqtt-v1 §14.6).</summary>
public sealed class Approval
{
    public required string Id { get; init; }
    public string? Nonce { get; init; }
    public required string Risk { get; init; }
    public string? PaneId { get; init; }
    public string? AgentId { get; init; }
    public string? Workspace { get; init; }
    public string? Label { get; init; }
    public required string Tool { get; init; }
    public required string Summary { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Phase 5: Vorschlag des Leitstands (approval-v1 §12); null bei Hook-Freigaben.</summary>
    public ProposalInfo? Proposal { get; init; }

    /// <summary>null solange offen.</summary>
    public string? Outcome { get; internal set; }

    public DateTimeOffset? ResolvedAt { get; internal set; }

    /// <summary>Hochrisiko: Agent wurde nach dem Hinweis als <c>blocked</c> gesehen.</summary>
    internal bool SeenBlocked { get; set; }

    internal TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Wird mit dem Outcome erfüllt, sobald die Freigabe entschieden ist.</summary>
    public Task<string> Resolved => Completion.Task;

    public bool IsOpen => Outcome is null;
}

public enum CreateStatus
{
    Created,
    TooManyOpen,
    AgentLimit,
    TooManyProposals,
}

/// <summary>
/// Offene und entschiedene Freigaben. Grenzen nach approval-v1 §7, Prüfreihenfolge §6, genau einmal entschieden.
/// Threadsicher (ein Lock).
/// </summary>
public sealed class ApprovalStore
{
    public const int MaxOpen = 10;
    public const int MaxPerAgentPerHour = 30;
    public const int MaxOpenHighRisk = 50;
    public const int MaxOpenProposals = 3;
    public static readonly TimeSpan HighRiskTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ResolvedRetention = TimeSpan.FromHours(24);
    private const int MaxResolved = 2000;

    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly TimeSpan _ttl;
    private readonly Dictionary<string, Approval> _all = new(StringComparer.Ordinal);
    private readonly Queue<Approval> _resolvedOrder = new();
    private readonly SlidingWindowLimiter _perAgent;

    public ApprovalStore(TimeProvider time, TimeSpan? ttl = null)
    {
        _time = time;
        _ttl = ttl ?? HerdrBridge.Approval.ApprovalProtocol.ApprovalTtl;
        _perAgent = new SlidingWindowLimiter(time, MaxPerAgentPerHour, TimeSpan.FromHours(1));
    }

    public (CreateStatus Status, Approval? Approval) TryCreate(AgentView agent, string tool, string summary)
    {
        lock (_gate)
        {
            if (_all.Values.Count(a => a.IsOpen && a.Risk == ApprovalRisk.Normal) >= MaxOpen)
            {
                return (CreateStatus.TooManyOpen, null);
            }

            if (!_perAgent.TryAcquire(agent.Id))
            {
                return (CreateStatus.AgentLimit, null);
            }

            var now = _time.GetUtcNow();
            var approval = new Approval
            {
                Id = Guid.NewGuid().ToString("D"),
                Nonce = NewNonce(),
                Risk = ApprovalRisk.Normal,
                PaneId = agent.PaneId,
                AgentId = agent.Id,
                Workspace = agent.Workspace,
                Label = agent.Label,
                Tool = tool,
                Summary = summary,
                CreatedAt = now,
                ExpiresAt = now + _ttl,
            };
            _all[approval.Id] = approval;
            return (CreateStatus.Created, approval);
        }
    }

    /// <summary>Vorschlag als Freigabe (approval-v1 §12): eigene TTL, höchstens 3 offen, risk normal.</summary>
    public (CreateStatus Status, Approval? Approval) TryCreateProposal(string requesterId, string workspace, string label, ProposalInfo proposal,
        string tool, string text, TimeSpan ttl)
    {
        lock (_gate)
        {
            var open = _all.Values.Where(a => a.IsOpen && a.Risk == ApprovalRisk.Normal).ToList();
            if (open.Count(a => a.Proposal is not null) >= MaxOpenProposals)
            {
                return (CreateStatus.TooManyProposals, null);
            }

            if (open.Count >= MaxOpen)
            {
                return (CreateStatus.TooManyOpen, null);
            }

            if (!_perAgent.TryAcquire(requesterId))
            {
                return (CreateStatus.AgentLimit, null);
            }

            var now = _time.GetUtcNow();
            var approval = new Approval
            {
                Id = Guid.NewGuid().ToString("D"),
                Nonce = NewNonce(),
                Risk = ApprovalRisk.Normal,
                AgentId = requesterId,
                Workspace = workspace,
                Label = label,
                Tool = tool,
                Summary = text,
                CreatedAt = now,
                ExpiresAt = now + ttl,
                Proposal = proposal,
            };
            _all[approval.Id] = approval;
            return (CreateStatus.Created, approval);
        }
    }

    public int OpenProposalCount()
    {
        lock (_gate)
        {
            return _all.Values.Count(a => a.IsOpen && a.Proposal is not null);
        }
    }

    /// <summary>Offene Freigabe-Anfrage oder Hochrisiko-Hinweis dieses Agenten (mqtt-v1 §15.4, Auslöser „wartet“).</summary>
    public bool HasOpenFor(string agentId)
    {
        lock (_gate)
        {
            return _all.Values.Any(a => a.IsOpen && a.Proposal is null && a.AgentId == agentId);
        }
    }

    /// <summary>Hochrisiko-Hinweis: eigene approval_id, keine Nonce, nie entscheidbar.</summary>
    public (Approval Hint, Approval? Evicted) CreateHighRisk(AgentView? agent, string tool, string summary)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            Approval? evicted = null;
            var open = _all.Values.Where(a => a.IsOpen && a.Risk == ApprovalRisk.High).OrderBy(a => a.CreatedAt).ToList();
            if (open.Count >= MaxOpenHighRisk)
            {
                evicted = open[0];
                ResolveLocked(evicted, ApprovalOutcomes.Expired, now);
            }

            var hint = new Approval
            {
                Id = Guid.NewGuid().ToString("D"),
                Risk = ApprovalRisk.High,
                PaneId = agent?.PaneId,
                AgentId = agent?.Id,
                Workspace = agent?.Workspace,
                Label = agent?.Label,
                Tool = tool,
                Summary = summary,
                CreatedAt = now,
                ExpiresAt = now + HighRiskTtl,
            };
            _all[hint.Id] = hint;
            return (hint, evicted);
        }
    }

    /// <summary>Offene, nicht-hochriskante Freigaben (für <c>herdr/state/approvals</c>), älteste zuerst.</summary>
    public IReadOnlyList<Approval> OpenNormal()
    {
        lock (_gate)
        {
            return _all.Values.Where(a => a.IsOpen && a.Risk == ApprovalRisk.Normal).OrderBy(a => a.CreatedAt).ToList();
        }
    }

    /// <summary>
    /// Prüfungen aus approval-v1 §6 nach <c>request_id</c>: approval_id offen → Nonce (konstante Zeit) → nicht abgelaufen.
    /// Bereits entschiedene → <c>already_resolved</c>; durch Fristablauf beendete → nach der Nonce <c>expired</c>.
    /// </summary>
    public (string? Reason, Approval? Approval) Check(string approvalId, string nonce)
    {
        lock (_gate)
        {
            if (!_all.TryGetValue(approvalId, out var approval) || approval.Risk != ApprovalRisk.Normal)
            {
                return (CmdReasons.UnknownApproval, null);
            }

            if (approval.Outcome is not null and not ApprovalOutcomes.Expired)
            {
                return (CmdReasons.AlreadyResolved, approval);
            }

            if (!NonceEquals(approval.Nonce!, nonce))
            {
                return (CmdReasons.NonceMismatch, approval);
            }

            if (approval.Outcome == ApprovalOutcomes.Expired || _time.GetUtcNow() >= approval.ExpiresAt)
            {
                return (CmdReasons.Expired, approval);
            }

            return (null, approval);
        }
    }

    /// <summary>Entscheidet genau einmal. false, wenn schon entschieden.</summary>
    public bool TryResolve(Approval approval, string outcome)
    {
        lock (_gate)
        {
            return ResolveLocked(approval, outcome, _time.GetUtcNow());
        }
    }

    /// <summary>Abgelaufene offene Freigaben/Hinweise beenden; liefert die beendeten.</summary>
    public IReadOnlyList<Approval> ExpireDue()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            var due = _all.Values.Where(a => a.IsOpen && now >= a.ExpiresAt).ToList();
            foreach (var a in due)
            {
                ResolveLocked(a, ApprovalOutcomes.Expired, now);
            }

            Prune(now);
            return due;
        }
    }

    /// <summary>
    /// Hochrisiko-Hinweise: Verlässt der Agent nach dem Hinweis <c>blocked</c> (am Terminal entschieden) → <c>terminal</c>.
    /// Verschwindet er → <c>cancelled</c>.
    /// </summary>
    public IReadOnlyList<Approval> ApplyAgents(IReadOnlyList<AgentView> agents)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            var resolved = new List<Approval>();
            var byPane = agents.ToDictionary(a => a.PaneId, StringComparer.Ordinal);
            foreach (var hint in _all.Values.Where(a => a.IsOpen && a.Risk == ApprovalRisk.High && a.PaneId is not null).ToList())
            {
                if (!byPane.TryGetValue(hint.PaneId!, out var agent) || agent.Id != hint.AgentId)
                {
                    if (ResolveLocked(hint, ApprovalOutcomes.Cancelled, now))
                    {
                        resolved.Add(hint);
                    }

                    continue;
                }

                if (agent.Status == AgentState.Blocked)
                {
                    hint.SeenBlocked = true;
                    continue;
                }

                // approval-v1 §10.2: blocked verlassen ODER nach dem Hinweis (neu) working gemeldet → am Terminal entschieden.
                var workingAfterHint = agent.Status == AgentState.Working && agent.SinceExact && agent.Since >= hint.CreatedAt;
                if ((hint.SeenBlocked || workingAfterHint) && ResolveLocked(hint, ApprovalOutcomes.Terminal, now))
                {
                    resolved.Add(hint);
                }
            }

            return resolved;
        }
    }

    private bool ResolveLocked(Approval approval, string outcome, DateTimeOffset now)
    {
        if (approval.Outcome is not null)
        {
            return false;
        }

        approval.Outcome = outcome;
        approval.ResolvedAt = now;
        _resolvedOrder.Enqueue(approval);
        approval.Completion.TrySetResult(outcome);
        return true;
    }

    private void Prune(DateTimeOffset now)
    {
        while (_resolvedOrder.Count > 0
            && (_resolvedOrder.Count > MaxResolved || now - _resolvedOrder.Peek().ResolvedAt > ResolvedRetention))
        {
            _all.Remove(_resolvedOrder.Dequeue().Id);
        }
    }

    /// <summary>128 Bit, base64url ohne Auffüllung (22 Zeichen).</summary>
    public static string NewNonce() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool NonceEquals(string expected, string actual)
    {
        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(actual);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}

/// <summary>Nutzlasten nach mqtt-v1 §14.1/§14.6/§14.7: Nonce nur im Ereignis approval_requested (risk normal).</summary>
public static class ApprovalPayloads
{
    public static string State(IReadOnlyList<Approval> open, DateTimeOffset ts) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(ts));
        w.WriteNumber("count", open.Count);
        w.WriteStartArray("approvals");
        foreach (var a in open.Take(ApprovalStore.MaxOpen))
        {
            w.WriteStartObject();
            WriteEntry(w, a, withNonce: false); // approval-v1 §11.1: keine Nonce im retained Zustand
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string Requested(Approval a, DateTimeOffset ts) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(ts));
        WriteEntry(w, a, withNonce: a.Risk == ApprovalRisk.Normal);
        w.WriteNullableString("pane_id", a.PaneId); // mqtt-v1 §14.7.4 (N-4)
        w.WriteString("risk", a.Risk);
        if (a.Proposal is { } p)
        {
            // approval-v1 §12 Nr. 1
            w.WriteString("source", "leitstand");
            w.WriteString("proposal_id", p.Id);
            w.WriteString("proposal_type", p.Type);
            w.WriteString("target", p.Target);
            w.WriteString("route", p.Route);
            w.WriteString("data_class", p.DataClass);
            w.WriteString("reason", p.Reason);
        }

        w.WriteEndObject();
    });

    public static string Resolved(Approval a, DateTimeOffset ts) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        w.WriteString("ts", Iso.Format(ts));
        w.WriteString("approval_id", a.Id);
        w.WriteString("outcome", a.Outcome ?? ApprovalOutcomes.Cancelled);
        w.WriteNullableString("id", a.AgentId);
        w.WriteNullableString("workspace", a.Workspace);
        w.WriteNullableString("label", a.Label);
        w.WriteString("tool", a.Tool);
        w.WriteString("risk", a.Risk);
        if (a.Proposal is { } p)
        {
            w.WriteString("source", "leitstand");
            w.WriteString("proposal_id", p.Id);
        }

        w.WriteEndObject();
    });

    private static void WriteEntry(System.Text.Json.Utf8JsonWriter w, Approval a, bool withNonce)
    {
        w.WriteString("approval_id", a.Id);
        if (withNonce && a.Nonce is not null)
        {
            w.WriteString("nonce", a.Nonce);
        }

        w.WriteNullableString("id", a.AgentId);
        w.WriteNullableString("workspace", a.Workspace);
        w.WriteNullableString("label", a.Label);
        w.WriteString("tool", a.Tool);
        w.WriteString("summary", a.Summary);
        w.WriteString("created_at", Iso.Format(a.CreatedAt));
        w.WriteString("expires_at", Iso.Format(a.ExpiresAt));
    }
}

/// <summary>Vorschlag aus <c>leitstand/outbox</c> (contracts/leitstand-outbox.schema.json), geprüft.</summary>
/// <param name="TargetPane">prompt_agent: Herdr-Pane des Ziels beim Anlegen (mqtt-v1 §15.9 Nr. 2).</param>
public sealed record ProposalInfo(string Id, string Type, string Target, string Route, string DataClass, string Reason,
    string? TargetPane = null);
