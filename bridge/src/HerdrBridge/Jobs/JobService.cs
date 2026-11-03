using HerdrBridge.Agents;
using HerdrBridge.Commands;
using HerdrBridge.Core;
using HerdrBridge.Herdr;
using HerdrBridge.Mqtt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Jobs;

/// <summary>Quelle für jobs.yaml (Datei; in Tests ersetzbar).</summary>
public interface IJobSource
{
    /// <summary>Katalog, einmal beim Start geladen (mqtt-v1 §14.7.2: kein automatisches Neuladen).</summary>
    IReadOnlyList<JobDefinition> Current();
}

/// <summary>
/// jobs.yaml aus <c>%APPDATA%\herdr-ha-bridge\jobs.yaml</c> (außerhalb jedes Agenten-Arbeitsordners, M-2).
/// Wird genau einmal gelesen; Änderungen wirken erst nach einem Neustart der Bridge.
/// Ungültige Jobs fehlen im Katalog (nicht verfügbar) und erzeugen eine Warnung im Log.
/// </summary>
public sealed class FileJobSource(string path, ILogger<FileJobSource> logger) : IJobSource
{
    private readonly Lazy<IReadOnlyList<JobDefinition>> _jobs = new(() => Load(path, logger), LazyThreadSafetyMode.ExecutionAndPublication);

    public IReadOnlyList<JobDefinition> Current() => _jobs.Value;

    private static IReadOnlyList<JobDefinition> Load(string path, ILogger logger)
    {
        try
        {
            if (!File.Exists(path))
            {
                logger.LogWarning("jobs.yaml nicht gefunden: {Path} – keine Aufträge", path);
                return [];
            }

            var result = JobCatalog.Parse(YamlFile.ReadAllText(path));
            foreach (var error in result.Errors)
            {
                logger.LogWarning("jobs.yaml: {Error} – Job nicht verfügbar", error);
            }

            logger.LogInformation("jobs.yaml geladen: {Count} Aufträge aus {Path} (Änderungen erst nach Neustart)", result.Jobs.Count, path);
            return result.Jobs;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
        {
            logger.LogError("jobs.yaml nicht lesbar ({Error}) – keine Aufträge", ex.GetType().Name);
            return [];
        }
    }
}

/// <summary>
/// Aktion <c>job_run</c> und Zustand <c>herdr/state/jobs</c> (mqtt-v1 §14.1, jobs.yaml v1).
/// Prüft deterministisch: Workspace existiert, Arbeitsordner existiert, <c>requires</c> erfüllt, Agent läuft (nicht).
/// Ablauf new_agent: pane.split (ohne Fokus, cwd = workdir) → agent.start → warten auf idle → agent.prompt (unverändert).
/// </summary>
public sealed class JobService(
    IJobSource source,
    HerdrClient client,
    BridgeHub hub,
    TimeProvider time,
    ILogger<JobService> logger) : BackgroundService
{
    public static readonly TimeSpan StateInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan StartReadiness = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    private const int MaxRequiresBytes = 1024 * 1024;

    private int _running;

    /// <summary>Wartezeit zwischen Statusabfragen beim Warten auf idle (Tests verkürzen sie).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    public IReadOnlyList<JobDefinition> Jobs => source.Current();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublishStateAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Auftragsstatus nicht ermittelt: {Error}", ex.GetType().Name);
            }

            try
            {
                await Task.Delay(StateInterval, time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Katalog laden, Allowlist setzen, <c>herdr/state/jobs</c> und Discovery-Optionen veröffentlichen.</summary>
    public async Task PublishStateAsync(CancellationToken ct)
    {
        var jobs = source.Current();

        // Ziel eines gerade laufenden Auftrags (N-1) nicht überschreiben.
        client.Policy = JobCatalog.BuildPolicy(jobs) with { SplitTarget = client.Policy.SplitTarget };
        SessionSnapshot? snapshot = null;
        try
        {
            snapshot = await client.GetSnapshotAsync(ct).ConfigureAwait(false);
        }
        catch (HerdrException)
        {
            // Herdr nicht erreichbar → available: false, reason herdr_unavailable
        }

        var payload = Json.Write(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteStartArray("jobs");
            foreach (var job in jobs)
            {
                var (reason, _) = snapshot is null ? (CmdReasons.HerdrUnavailable, null) : Check(job, snapshot);
                w.WriteStartObject();
                w.WriteString("id", job.Id);
                w.WriteString("title", job.Title);
                w.WriteString("risk", job.Risk);
                w.WriteBoolean("available", reason is null);
                w.WriteNullableString("reason", reason);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        });
        await hub.SetJobOptionsAsync(jobs.Select(j => new Discovery.JobOption(j.Id, j.Title)).ToList(), ct).ConfigureAwait(false);
        await hub.SetRetainedStateAsync(Topics.StateJobs, payload, ct, onlyIfChanged: true).ConfigureAwait(false);
    }

    /// <summary>Vorbedingungen (ohne Seiteneffekt). Null = erfüllt.</summary>
    public (string? Reason, string? Detail) Check(JobDefinition job, SessionSnapshot snapshot)
    {
        var workspaces = snapshot.Workspaces.Where(w => w.Label == job.Target).ToList();
        if (workspaces.Count == 0)
        {
            return (CmdReasons.JobPrecondition, "Workspace fehlt");
        }

        if (workspaces.Count > 1)
        {
            return (CmdReasons.JobPrecondition, "Workspace mehrdeutig");
        }

        var named = snapshot.Agents.Where(a => a.Name == job.AgentName).ToList();
        if (job.Start == JobDefinition.NewAgent)
        {
            if (named.Count > 0)
            {
                return (CmdReasons.JobPrecondition, "Agent läuft schon");
            }

            if (!Directory.Exists(job.Workdir))
            {
                return (CmdReasons.JobPrecondition, "Arbeitsordner fehlt");
            }
        }
        else
        {
            if (named.Count != 1)
            {
                return (CmdReasons.JobPrecondition, "Agent läuft nicht");
            }

            if (AgentStates.Parse(named[0].AgentStatus) is not (AgentState.Idle or AgentState.Done))
            {
                return (CmdReasons.JobPrecondition, "Agent nicht idle/done");
            }
        }

        if (job.RequiresFile is not null && !RequiresMet(job))
        {
            return (CmdReasons.JobPrecondition, "Voraussetzung fehlt");
        }

        return (null, null);
    }

    /// <summary>requires: Datei relativ zu workdir existiert und hat eine Zeile, die mit marker beginnt.</summary>
    public static bool RequiresMet(JobDefinition job)
    {
        try
        {
            var root = Path.GetFullPath(job.Workdir);
            var file = Path.GetFullPath(Path.Combine(root, job.RequiresFile!));
            if (!file.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)
                || new FileInfo(file).Length > MaxRequiresBytes)
            {
                return false;
            }

            return File.ReadLines(file).Any(l => l.StartsWith(job.RequiresMarker!, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Aktionsspezifische Prüfung für <c>job_run</c>. Liefert entweder eine Ablehnung oder die Ausführung
    /// (die der Aufrufer erst nach dem Rate-Limit startet).
    /// </summary>
    public async Task<(CmdOutcome? Reject, Func<CancellationToken, Task<CmdOutcome>>? Execute)> PrepareAsync(Command cmd, CancellationToken ct)
    {
        var job = source.Current().FirstOrDefault(j => j.Id == cmd.JobId);
        if (job is null)
        {
            return (CmdOutcome.Reject(CmdReasons.UnknownJob), null);
        }

        if (cmd.Params is { Count: > 0 })
        {
            return (CmdOutcome.Reject(CmdReasons.UnknownParam, "v1 kennt keine Parameter"), null);
        }

        SessionSnapshot snapshot;
        try
        {
            snapshot = await client.GetSnapshotAsync(ct).ConfigureAwait(false);
        }
        catch (HerdrException)
        {
            return (CmdOutcome.Fail(CmdReasons.HerdrUnavailable), null);
        }

        var (reason, detail) = Check(job, snapshot);
        if (reason is not null)
        {
            return (CmdOutcome.Reject(reason, detail), null);
        }

        if (Volatile.Read(ref _running) != 0)
        {
            return (CmdOutcome.Reject(CmdReasons.JobPrecondition, "anderer Auftrag startet gerade"), null);
        }

        var workspaceId = snapshot.Workspaces.Single(w => w.Label == job.Target).WorkspaceId;
        var existing = snapshot.Agents.FirstOrDefault(a => a.Name == job.AgentName)?.PaneId;
        return (null, token => RunAsync(job, workspaceId, existing, token));
    }

    private async Task<CmdOutcome> RunAsync(JobDefinition job, string workspaceId, string? existingPane, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return CmdOutcome.Reject(CmdReasons.JobPrecondition, "anderer Auftrag startet gerade");
        }

        try
        {
            // N-1: pane.split nur in genau dem Workspace, den PrepareAsync für diesen Lauf aufgelöst hat.
            client.Policy = JobCatalog.BuildPolicy(source.Current()) with { SplitTarget = new SplitTarget(workspaceId, job.Workdir) };
            string paneId;
            if (job.Start == JobDefinition.NewAgent)
            {
                paneId = await client.SplitPaneAsync(workspaceId, job.Workdir, ct).ConfigureAwait(false);
                logger.LogInformation("Auftrag {Job}: Pane {Pane} angelegt, starte Agent {Name}", job.Id, paneId, job.AgentName);
                await client.StartAgentAsync(paneId, job.StartSpec, StartReadiness, ct).ConfigureAwait(false);
            }
            else
            {
                paneId = existingPane!;
            }

            var status = await WaitForIdleAsync(paneId, ct).ConfigureAwait(false);
            if (status is not (AgentState.Idle or AgentState.Done))
            {
                logger.LogWarning("Auftrag {Job}: Agent nicht bereit ({Status}), Prompt nicht gesendet", job.Id, status.ToWire());
                return CmdOutcome.Fail(CmdReasons.JobPrecondition, $"Agent {status.ToWire()}, Prompt nicht gesendet");
            }

            // approval-v1 §10.1: Herdr meldet beim Vertrauensdialog „bereit“; ein Prompt würde „No, exit“ wählen.
            if (IsTrustDialog(await client.ReadVisibleAsync(paneId, ct).ConfigureAwait(false)))
            {
                logger.LogWarning("Auftrag {Job}: Vertrauensdialog im Arbeitsordner erkannt, Prompt nicht gesendet", job.Id);
                return CmdOutcome.Reject(CmdReasons.JobPrecondition, "Ordner nicht vertraut");
            }

            await client.PromptAsync(paneId, job.Prompt, ct).ConfigureAwait(false);
            logger.LogInformation("Auftrag {Job}: Prompt an {Pane} gesendet", job.Id, paneId);
            await PublishStateAsync(ct).ConfigureAwait(false);
            return CmdOutcome.Ok($"Auftrag {job.Id} gestartet");
        }
        catch (HerdrApiException ex)
        {
            logger.LogWarning("Auftrag {Job}: Herdr-Fehler {Code}", job.Id, ex.Code);
            return CmdOutcome.Fail(CmdReasons.Internal, "Herdr: " + ForeignText.Clean(ex.Code, 60));
        }
        catch (HerdrException)
        {
            return CmdOutcome.Fail(CmdReasons.HerdrUnavailable);
        }
        finally
        {
            client.Policy = client.Policy with { SplitTarget = null };
            Volatile.Write(ref _running, 0);
        }
    }

    /// <summary>
    /// Vertrauensdialog von Claude Code („Do you trust the files in this folder?“ / „Yes, I trust this folder“).
    /// Leerraum wird zusammengefasst, weil schmale Panes jedes Wort umbrechen.
    /// </summary>
    public static bool IsTrustDialog(string screen)
    {
        var flat = string.Join(' ', screen.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        return flat.Contains("trust this folder", StringComparison.Ordinal)
            || flat.Contains("trust the files in this folder", StringComparison.Ordinal);
    }

    private async Task<AgentState> WaitForIdleAsync(string paneId, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + IdleTimeout;
        var last = AgentState.Unknown;
        while (time.GetUtcNow() < deadline)
        {
            var agent = await client.GetAgentAsync(paneId, ct).ConfigureAwait(false);
            last = AgentStates.Parse(agent?.AgentStatus);
            if (last is AgentState.Idle or AgentState.Done or AgentState.Blocked)
            {
                return last;
            }

            await Task.Delay(PollInterval, time, ct).ConfigureAwait(false);
        }

        return last;
    }
}
