using HerdrBridge.Agents;
using HerdrBridge.Approvals;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Config;
using HerdrBridge.Core;
using HerdrBridge.Herdr;
using HerdrBridge.Jobs;
using HerdrBridge.Mqtt;
using HerdrBridge.Strata;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Leitstand;

public static class LeitstandStatus
{
    public const string Off = "aus";
    public const string NotConnected = "nicht_verbunden";
    public const string Ready = "bereit";
    public const string Working = "arbeitet";
    public const string WaitingForAi = "wartet_auf_ki";
    public const string Unknown = "unbekannt";
}

/// <summary>
/// Leitstand (mqtt-v1 §15): <c>herdr/state/leitstand</c>, Outbox → Vorschläge als Freigaben (approval-v1 §12),
/// Auslöser an die Leitstand-Sitzung (§15.4), Antworten aus <c>answers/</c>. Startet, stoppt und schließt die Sitzung nie.
/// </summary>
public sealed class LeitstandService : BackgroundService
{
    public const string TimeoutAnswer = "Keine Antwort (Zeitlimit)";
    private const int MaxNotes = 3;
    private const int MaxAnswer = 1000;
    private const int MaxAnswerBytes = 64 * 1024;
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SendCooldown = TimeSpan.FromSeconds(15);

    private readonly LeitstandConfig? _config;
    private readonly BridgeHub _hub;
    private readonly ApprovalService _approvals;
    private readonly ApprovalStore _store;
    private readonly JobService _jobs;
    private readonly HerdrClient _client;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly ILogger<LeitstandService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
    private readonly Lock _agentsGate = new();

    // Auslöser (je Art höchstens einer offen; Ereignisse je Agent zusammengefasst)
    private readonly Dictionary<string, string> _events = new(StringComparer.Ordinal); // agent-id → "blocked" | "done"
    private readonly Dictionary<string, AgentState> _lastStatus = new(StringComparer.Ordinal);
    private readonly HashSet<string> _blockedFired = new(StringComparer.Ordinal);
    private bool _lagePending;
    private DateTimeOffset _lastLage;
    private OpenQuestion? _question;
    private DateTimeOffset _cooldownUntil = DateTimeOffset.MinValue;

    // Zustand
    private string? _reportKey;
    private DateTimeOffset? _reportTs;
    private string? _summary;
    private string? _detailsPath;
    private string? _lastQuestion;
    private string? _lastAnswer;
    private DateTimeOffset? _answerTs;
    private readonly List<(DateTimeOffset Ts, string Id, string Text)> _notes = [];
    private string? _published;

    private readonly HashSet<string> _seenProposals = new(StringComparer.Ordinal);
    private DateTimeOffset _lastScan = DateTimeOffset.MinValue;

    private sealed record OpenQuestion(string RequestId, string Text, DateTimeOffset At, bool Sent);

    public LeitstandService(BridgeConfig config, BridgeHub hub, ApprovalService approvals, ApprovalStore store, JobService jobs,
        HerdrClient client, IAuditLog audit, TimeProvider time, ILogger<LeitstandService> logger)
    {
        _config = config.Leitstand;
        _hub = hub;
        _approvals = approvals;
        _store = store;
        _jobs = jobs;
        _client = client;
        _audit = audit;
        _time = time;
        _logger = logger;
        _lastLage = time.GetUtcNow();
        LeitstandId = _config is null ? "" : IdNormalizer.Normalize(_config.WorkspaceLabel) + "/" + IdNormalizer.Normalize(_config.PaneLabel);
        if (_config is not null)
        {
            approvals.ProposalExecutor = ExecuteProposalAsync;
            hub.AgentsChanged += OnAgentsChanged;
        }
    }

    public bool Enabled => _config is not null;

    /// <summary>Agent-ID der Leitstand-Sitzung (§15.1), z. B. <c>leitstand/leitstand</c>.</summary>
    public string LeitstandId { get; }

    /// <summary>Mindestalter einer Outbox-Datei (halb geschriebene Dateien nicht lesen). Tests setzen 0.</summary>
    public TimeSpan MinFileAge { get; init; } = TimeSpan.FromSeconds(1);

    private string Dir => _config!.ResolvedDir;

    private string Outbox => Path.Combine(Dir, "outbox");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_config is null)
        {
            await PublishStateAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        using var watcher = CreateWatcher();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var scan = _time.GetUtcNow() - _lastScan >= TimeSpan.FromSeconds(_config.OutboxScanSeconds);
                await TickAsync(scan, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Leitstand-Durchlauf fehlgeschlagen: {Error}", ex.GetType().Name);
            }

            try
            {
                await _signal.WaitAsync(TickInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private FileSystemWatcher? CreateWatcher()
    {
        try
        {
            if (!Directory.Exists(Outbox))
            {
                _logger.LogWarning("Leitstand-Outbox fehlt: {Path} – nur Abgleich", Outbox);
                return null;
            }

            var w = new FileSystemWatcher(Outbox, "*.json") { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            FileSystemEventHandler onChange = (_, _) => _ = SignalScanLaterAsync();
            w.Created += onChange;
            w.Changed += onChange;
            w.Renamed += (_, _) => _ = SignalScanLaterAsync();
            w.EnableRaisingEvents = true;
            return w;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Outbox-Überwachung nicht möglich ({Error}) – nur Abgleich alle 30 s", ex.GetType().Name);
            return null;
        }
    }

    private async Task SignalScanLaterAsync()
    {
        await Task.Delay(MinFileAge + TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
        _lastScan = DateTimeOffset.MinValue;
        _signal.Release();
    }

    /// <summary>Ein Durchlauf: Bericht, Antworten, Zeitlimit, Auslöser sammeln und senden, Outbox (optional), Zustand.</summary>
    public async Task TickAsync(bool scanOutbox, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_config is null)
            {
                await PublishStateLockedAsync(ct).ConfigureAwait(false);
                return;
            }

            var now = _time.GetUtcNow();
            RefreshReport();
            await CheckAnswerLockedAsync(now, ct).ConfigureAwait(false);
            CollectTriggers(now);
            await TrySendLockedAsync(now, ct).ConfigureAwait(false);
            if (scanOutbox)
            {
                _lastScan = now;
                await ScanOutboxLockedAsync(ct).ConfigureAwait(false);
            }

            await PublishStateLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PublishStateAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await PublishStateLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------- Frage (herdr/cmd/leitstand_ask) ----------

    /// <summary>Aktion <c>leitstand_ask</c> (cmd.schema.json, mqtt-v1 §15.4 <c>frage</c>).</summary>
    public async Task<CmdOutcome> AskAsync(Command cmd, CancellationToken ct)
    {
        if (_config is null)
        {
            return CmdOutcome.Reject(CmdReasons.NotEnabled);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_hub.LocalAi.Mode != "bereit")
            {
                return CmdOutcome.Reject(CmdReasons.NotEnabled, "Modus nicht bereit");
            }

            if (FindLeitstand() is null)
            {
                return CmdOutcome.Reject(CmdReasons.TargetNotRunning, "Leitstand nicht verbunden");
            }

            if (_question is not null)
            {
                return CmdOutcome.Reject(CmdReasons.RateLimited, "Frage offen");
            }

            // Auf eine Zeile gebracht, Steuerzeichen entfernt (§15.4).
            var text = ForeignText.Clean(cmd.Question, 500);
            if (text is null)
            {
                return CmdOutcome.Reject(CmdReasons.Schema, "Frage leer");
            }

            _question = new OpenQuestion(cmd.RequestId, text, _time.GetUtcNow(), Sent: false);
            _lastQuestion = text;
            _lastAnswer = null;
            _answerTs = null;
            await PublishStateLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        _signal.Release();
        return CmdOutcome.Ok("Frage angenommen");
    }

    private async Task CheckAnswerLockedAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_question is not { } q)
        {
            return;
        }

        var file = Path.Combine(Dir, "answers", q.RequestId + ".md");
        string? text = null;
        try
        {
            if (File.Exists(file))
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buffer = new byte[(int)Math.Min(fs.Length, MaxAnswerBytes)];
                fs.ReadExactly(buffer);
                text = ForeignText.Clean(System.Text.Encoding.UTF8.GetString(buffer), MaxAnswer) ?? "";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // nächster Durchlauf
        }

        if (text is not null)
        {
            _question = null;
            _lastAnswer = text;
            _answerTs = now;
            _audit.Write(new AuditEntry(AuditEvents.AnswerPublished, RequestId: q.RequestId, Summary: "Länge " + text.Length));
            await PublishStateLockedAsync(ct).ConfigureAwait(false);
            await _hub.PublishEventAsync(Topics.EventLeitstandAnswer, Json.Write(w =>
            {
                w.WriteStartObject();
                w.WriteNumber("v", 1);
                w.WriteString("ts", Iso.Format(now));
                w.WriteString("request_id", q.RequestId);
                w.WriteString("question", q.Text);
                w.WriteString("text", text);
                w.WriteEndObject();
            }), ct).ConfigureAwait(false);
            return;
        }

        if (now - q.At >= TimeSpan.FromSeconds(_config!.QuestionTimeoutSeconds))
        {
            _question = null;
            _lastAnswer = TimeoutAnswer;
            _answerTs = now;
            _audit.Write(new AuditEntry(AuditEvents.AnswerPublished, RequestId: q.RequestId, Outcome: "timeout"));
        }
    }

    // ---------- Auslöser ----------

    private bool TriggersActive(IReadOnlyList<AgentView>? agents) =>
        _hub.LocalAi.Mode == "bereit" && agents?.Any(a => a.Id == LeitstandId) == true;

    private void OnAgentsChanged(IReadOnlyList<AgentView> agents)
    {
        lock (_agentsGate)
        {
            var active = TriggersActive(agents);
            foreach (var a in agents.Where(a => a.Id != LeitstandId))
            {
                if (_lastStatus.TryGetValue(a.Id, out var prev) && prev != AgentState.Done && a.Status == AgentState.Done && active)
                {
                    _events[a.Id] = "done";
                }

                _lastStatus[a.Id] = a.Status;
            }

            foreach (var gone in _lastStatus.Keys.Except(agents.Select(a => a.Id)).ToList())
            {
                _lastStatus.Remove(gone);
            }
        }
    }

    private void CollectTriggers(DateTimeOffset now)
    {
        var agents = _hub.CurrentAgents;
        lock (_agentsGate)
        {
            if (!TriggersActive(agents))
            {
                // Nur wenn Modus bereit und Leitstand vorhanden (§15.4); kein Rückstau aus der Zeit davor.
                _events.Clear();
                _lagePending = false;
                _lastLage = now;
                return;
            }

            var others = agents!.Where(a => a.Id != LeitstandId).ToList();
            foreach (var a in others.Where(a => a.Status == AgentState.Blocked))
            {
                var key = a.Id + "|" + a.Since.UtcTicks;
                if (now - a.Since >= TimeSpan.FromSeconds(_config!.BlockedAfterSeconds) && !_blockedFired.Contains(key)
                    && !_store.HasOpenFor(a.Id))
                {
                    _blockedFired.Add(key);
                    _events[a.Id] = "blocked";
                }
            }

            _blockedFired.RemoveWhere(k => !others.Any(a => a.Status == AgentState.Blocked && k == a.Id + "|" + a.Since.UtcTicks));

            if (!others.Any(a => a.Status == AgentState.Working))
            {
                _lastLage = now;
            }
            else if (now - _lastLage >= TimeSpan.FromSeconds(_config!.LageIntervalSeconds))
            {
                _lagePending = true;
                _lastLage = now;
            }
        }
    }

    private IReadOnlyList<string> Pending()
    {
        var list = new List<string>(3);
        lock (_agentsGate)
        {
            if (_events.Count > 0)
            {
                list.Add(TriggerText.Ereignis);
            }

            if (_lagePending)
            {
                list.Add(TriggerText.Lage);
            }
        }

        if (_question is not null)
        {
            list.Add(TriggerText.Frage);
        }

        return list;
    }

    private bool HasUnsent()
    {
        lock (_agentsGate)
        {
            return _events.Count > 0 || _lagePending || _question is { Sent: false };
        }
    }

    private async Task TrySendLockedAsync(DateTimeOffset now, CancellationToken ct)
    {
        var agents = _hub.CurrentAgents;
        var leitstand = FindLeitstand();
        _client.LeitstandPane = leitstand?.PaneId;
        if (leitstand is null || _hub.LocalAi.Mode != "bereit" || now < _cooldownUntil || !HasUnsent()
            || leitstand.Status is not (AgentState.Idle or AgentState.Done)
            || _hub.LocalAi.Status is not (LocalAiStatus.Ready or LocalAiStatus.Resting))
        {
            return;
        }

        string kind;
        string head;
        Dictionary<string, string>? sentEvents = null;
        if (_question is { Sent: false } q)
        {
            (kind, head) = (TriggerText.Frage, TriggerText.Question(q.RequestId, q.Text));
        }
        else
        {
            lock (_agentsGate)
            {
                if (_events.Count > 0)
                {
                    sentEvents = new Dictionary<string, string>(_events);
                    kind = TriggerText.Ereignis;
                    head = string.Join("\n", sentEvents.OrderBy(e => e.Key, StringComparer.Ordinal).Take(20).Select(e =>
                    {
                        var since = agents?.FirstOrDefault(a => a.Id == e.Key)?.Since ?? now;
                        return e.Value == "done"
                            ? TriggerText.EventDone(e.Key)
                            : TriggerText.EventWaiting(e.Key, (int)Math.Max(0, (now - since).TotalMinutes));
                    }));
                }
                else
                {
                    (kind, head) = (TriggerText.Lage, "[LAGE]");
                }
            }
        }

        var text = TriggerText.WithState(head, (agents ?? []).Where(a => a.Id != LeitstandId).ToList(), now);
        try
        {
            await _client.PromptAsync(leitstand.PaneId, text, ct).ConfigureAwait(false);
        }
        catch (HerdrException ex)
        {
            _logger.LogWarning("Auslöser {Kind} nicht gesendet: {Error}", kind, ex.GetType().Name);
            return;
        }

        _cooldownUntil = now + SendCooldown;
        if (kind == TriggerText.Frage)
        {
            _question = _question! with { Sent = true };
        }
        else
        {
            lock (_agentsGate)
            {
                if (kind == TriggerText.Lage)
                {
                    _lagePending = false;
                }
                else
                {
                    foreach (var key in sentEvents!.Keys.OrderBy(k => k, StringComparer.Ordinal).Take(20))
                    {
                        _events.Remove(key);
                    }
                }
            }
        }

        // §15.6: Art, ohne Text.
        _audit.Write(new AuditEntry(AuditEvents.TriggerSent, RequestId: kind == TriggerText.Frage ? _question!.RequestId : null,
            AgentId: LeitstandId, Action: kind));
        _logger.LogInformation("Auslöser {Kind} an Leitstand gesendet", kind);
    }

    private AgentView? FindLeitstand() =>
        _config is null || !_hub.HerdrOnline ? null : _hub.CurrentAgents?.FirstOrDefault(a => a.Id == LeitstandId);

    // ---------- Outbox ----------

    private async Task ScanOutboxLockedAsync(CancellationToken ct)
    {
        string[] files;
        try
        {
            files = Directory.Exists(Outbox) ? Directory.GetFiles(Outbox, "*.json", SearchOption.TopDirectoryOnly) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < MinFileAge)
                {
                    continue;
                }

                await HandleProposalFileLockedAsync(file, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Outbox-Datei nicht verarbeitet: {Error}", ex.GetType().Name);
            }
        }
    }

    private async Task HandleProposalFileLockedAsync(string file, CancellationToken ct)
    {
        var name = Path.GetFileName(file);
        var stem = Path.GetFileNameWithoutExtension(file);
        string? reason;
        ProposalValidator.Proposal? proposal = null;
        if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
        {
            reason = ProposalValidator.Schema; // mqtt-v1 §15.9 Nr. 3: kein Link
        }
        else if (await ReadAtMostAsync(file, ProposalValidator.MaxBytes + 1, ct).ConfigureAwait(false) is var bytes
                 && bytes.Length > ProposalValidator.MaxBytes)
        {
            reason = ProposalValidator.TooLarge;
        }
        else if (_seenProposals.Contains(stem) || File.Exists(Path.Combine(Outbox, ".done", name))
                 || File.Exists(Path.Combine(Outbox, ".rejected", name)))
        {
            reason = ProposalValidator.Duplicate;
        }
        else
        {
            var agentIds = (_hub.CurrentAgents ?? []).Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
            var jobIds = _jobs.Jobs.Select(j => j.Id).ToHashSet(StringComparer.Ordinal);
            (proposal, reason) = ProposalValidator.Validate(bytes, stem, agentIds, LeitstandId, jobIds);
        }

        if (proposal is not null && proposal.Info.Type == "note")
        {
            _notes.Insert(0, (_time.GetUtcNow(), proposal.Info.Id, ForeignText.Clean(proposal.Text, 500) ?? "-"));
            if (_notes.Count > MaxNotes)
            {
                _notes.RemoveRange(MaxNotes, _notes.Count - MaxNotes);
            }
        }
        else if (proposal is not null && _store.OpenProposalCount() >= ApprovalStore.MaxOpenProposals)
        {
            reason = ProposalValidator.TooMany;
        }
        else if (proposal is not null)
        {
            // §15.9 Nr. 2: Pane des Ziels merken; Nr. 4: zuerst nach .done/, dann Freigabe (scheitert Move → keine Freigabe).
            var info = proposal.Info with
            {
                TargetPane = proposal.Info.Type == "prompt_agent"
                    ? _hub.CurrentAgents?.FirstOrDefault(a => a.Id == proposal.Info.Target)?.PaneId
                    : null,
            };
            var done = Move(file, ".done");
            _seenProposals.Add(info.Id);
            var leitstand = FindLeitstand();
            var status = await _approvals.RequestProposalAsync(LeitstandId, leitstand?.Workspace ?? _config!.WorkspaceLabel,
                leitstand?.Label ?? _config!.PaneLabel, info, proposal.Text, TimeSpan.FromSeconds(_config!.ProposalTtlSeconds), ct)
                .ConfigureAwait(false);
            if (status == CreateStatus.Created)
            {
                _audit.Write(new AuditEntry(AuditEvents.ProposalReceived, AgentId: info.Target, Tool: info.Type, Summary: "proposal " + info.Id));
                return;
            }

            reason = status == CreateStatus.AgentLimit ? CmdReasons.RateLimited : ProposalValidator.TooMany;
            Reject(name, info.Type, reason);
            Move(done, ".rejected");
            return;
        }

        if (reason is null)
        {
            _seenProposals.Add(proposal!.Info.Id);
            _audit.Write(new AuditEntry(AuditEvents.ProposalReceived, AgentId: proposal.Info.Target, Tool: proposal.Info.Type,
                Summary: "proposal " + proposal.Info.Id));
            Move(file, ".done");
            return;
        }

        Reject(name, proposal?.Info.Type, reason);
        Move(file, ".rejected");
    }

    private void Reject(string name, string? type, string reason)
    {
        _audit.Write(new AuditEntry(AuditEvents.ProposalRejected, Tool: type, Summary: "file " + ForeignText.Clean(name, 80), Reason: reason));
        _logger.LogInformation("Vorschlag {File} abgelehnt: {Reason}", ForeignText.Clean(name, 80), reason);
    }

    /// <summary>Höchstens <paramref name="max"/> Bytes über einen Stream (§15.9 Nr. 3), nie die ganze Datei.</summary>
    private static async Task<byte[]> ReadAtMostAsync(string file, int max, CancellationToken ct)
    {
        await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var buffer = new byte[max];
        var total = 0;
        int n;
        while (total < max && (n = await fs.ReadAsync(buffer.AsMemory(total, max - total), ct).ConfigureAwait(false)) > 0)
        {
            total += n;
        }

        return buffer[..total];
    }

    private string Move(string file, string sub)
    {
        var dir = Path.Combine(Outbox, sub);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, Path.GetFileName(file));
        if (File.Exists(dest))
        {
            dest = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + "." + Guid.NewGuid().ToString("N")[..8] + ".json");
        }

        File.Move(file, dest);
        return dest;
    }

    // ---------- Ausführung nach „Einmal erlauben“ (§15.5, approval-v1 §12 Nr. 3) ----------

    private async Task<CmdOutcome> ExecuteProposalAsync(Approvals.Approval approval, Command cmd, CancellationToken ct)
    {
        var p = approval.Proposal!;
        var outcome = p.Type == "run_job" ? await RunJobAsync(p, cmd, ct).ConfigureAwait(false) : await PromptAgentAsync(p, approval.Summary, ct)
            .ConfigureAwait(false);
        _audit.Write(new AuditEntry(AuditEvents.ProposalExecuted, ApprovalId: approval.Id, RequestId: cmd.RequestId, AgentId: p.Target,
            Tool: p.Type, Summary: "proposal " + p.Id, Outcome: outcome.Result, Reason: outcome.Reason));
        return outcome;
    }

    private async Task<CmdOutcome> RunJobAsync(ProposalInfo p, Command cmd, CancellationToken ct)
    {
        var (reject, execute) = await _jobs.PrepareAsync(cmd with { Action = CmdActions.JobRun, JobId = p.Target, Params = null }, ct)
            .ConfigureAwait(false);
        return reject ?? await execute!(ct).ConfigureAwait(false);
    }

    private async Task<CmdOutcome> PromptAgentAsync(ProposalInfo p, string text, CancellationToken ct)
    {
        if (!_hub.HerdrOnline)
        {
            return CmdOutcome.Fail(CmdReasons.HerdrUnavailable);
        }

        var agent = _hub.CurrentAgents?.FirstOrDefault(a => a.Id == p.Target);
        // §15.9 Nr. 2: andere Pane als beim Anlegen (Agent geschlossen, neue Pane mit gleichem Label) → nicht ausführen.
        if (agent is null || agent.Id == LeitstandId || agent.PaneId != p.TargetPane)
        {
            return CmdOutcome.Reject(CmdReasons.TargetNotRunning);
        }

        if (agent.Status is not (AgentState.Idle or AgentState.Done))
        {
            return CmdOutcome.Reject(CmdReasons.TargetBusy);
        }

        try
        {
            _client.ApprovePromptOnce(agent.PaneId, text);
            await _client.PromptAsync(agent.PaneId, text, ct).ConfigureAwait(false);
            return CmdOutcome.Ok("Prompt gesendet");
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

    // ---------- Bericht und Zustand ----------

    private void RefreshReport()
    {
        try
        {
            var dir = new DirectoryInfo(Path.Combine(Dir, "reports"));
            var newest = dir.Exists ? dir.EnumerateFiles("*.md").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault() : null;
            if (newest is null)
            {
                return;
            }

            var key = newest.Name + "|" + newest.LastWriteTimeUtc.Ticks;
            if (key == _reportKey)
            {
                return;
            }

            _summary = ReportReader.Summary(ReportReader.ReadCapped(newest.FullName));
            _reportTs = new DateTimeOffset(newest.LastWriteTimeUtc, TimeSpan.Zero);
            _detailsPath = "reports/" + newest.Name;
            _reportKey = key;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // nächster Durchlauf
        }
    }

    private string Status()
    {
        if (_config is null || _hub.LocalAi.Mode == "aus")
        {
            return LeitstandStatus.Off;
        }

        var leitstand = FindLeitstand();
        if (leitstand is null)
        {
            return LeitstandStatus.NotConnected;
        }

        var ai = _hub.LocalAi.Status;
        return leitstand.Status switch
        {
            AgentState.Working => LeitstandStatus.Working,
            _ when HasUnsent() && ai is LocalAiStatus.Busy or LocalAiStatus.Loading => LeitstandStatus.WaitingForAi,
            AgentState.Idle or AgentState.Done when ai is LocalAiStatus.Ready or LocalAiStatus.Resting => LeitstandStatus.Ready,
            _ => LeitstandStatus.Unknown,
        };
    }

    private async Task PublishStateLockedAsync(CancellationToken ct)
    {
        var body = BuildState(null);
        if (body == _published)
        {
            return;
        }

        _published = body;
        await _hub.SetRetainedStateAsync(Topics.StateLeitstand, BuildState(_time.GetUtcNow()), ct).ConfigureAwait(false);
    }

    private string BuildState(DateTimeOffset? ts) => Json.Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("v", 1);
        if (ts is { } t)
        {
            w.WriteString("ts", Iso.Format(t));
        }

        w.WriteString("status", Status());
        w.WriteNullableString("report_ts", Iso.Format(_reportTs));
        w.WriteNullableString("summary", _summary);
        w.WriteNullableString("details_path", _detailsPath);
        w.WriteNullableString("last_question", _lastQuestion);
        w.WriteNullableString("last_answer", _lastAnswer);
        w.WriteNullableString("answer_ts", Iso.Format(_answerTs));
        w.WriteStartArray("pending");
        foreach (var kind in Pending())
        {
            w.WriteStringValue(kind);
        }

        w.WriteEndArray();
        w.WriteStartArray("notes"); // mqtt-v1 §15.7
        foreach (var (noteTs, id, text) in _notes)
        {
            w.WriteStartObject();
            w.WriteString("ts", Iso.Format(noteTs));
            w.WriteString("id", id);
            w.WriteString("text", text);
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    });
}
