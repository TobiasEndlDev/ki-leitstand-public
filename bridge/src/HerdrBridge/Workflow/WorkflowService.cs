using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HerdrBridge.Agents;
using HerdrBridge.Approvals;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Config;
using HerdrBridge.Core;
using HerdrBridge.Herdr;
using HerdrBridge.Jobs;
using HerdrBridge.Mqtt;
using HerdrBridge.Rules;
using Microsoft.Extensions.Logging;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace HerdrBridge.Workflow;

/// <summary>
/// Eingang, Vorprüfung und Annahme-Sitzungen (contracts/workflow-v1.md). Das Briefing ist fremder Text: Die Bridge hält ihren
/// Zustand selbst (<c>state.json</c>) und liest aus <c>projects\&lt;id&gt;\</c> nur <c>session-done.json</c>. Alle Herdr-Aufrufe
/// laufen über die Allowlist in <c>HerdrBridge.Rules</c>. Ein Schloss schützt Zustand und Dateien; Herdr-Aufrufe haben eigene Zeitgrenzen.
/// </summary>
public sealed partial class WorkflowService
{
    public const string Fixed = "briefing_neu.md";
    public const int MaxPerHour = 5;
    public const int MaxPerDay = 20;
    public const int MaxWaiting = 3;
    public const long MaxBriefingBytes = 200 * 1024;
    public const int MaxHeadBytes = 8 * 1024;
    public const string WorkspaceLabel = WorkflowPolicy.WorkspaceLabel;

    private readonly WorkflowConfig _config;
    private readonly HerdrClient _herdr;
    private readonly BridgeHub _hub;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly IReadOnlyList<HerdrBridge.SecretGuard.SecretPattern>? _patterns;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RateLimiter _limiter;
    private readonly Dictionary<string, (long Size, DateTimeOffset Sample)> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly WorkflowStateStore _store;
    private WorkflowStateFile _state = new();
    private WorkflowPolicy? _policy;
    private string? _promptTemplate;
    private string? _checklist;
    private bool _dirty;
    private readonly List<string> _notices = [];

    public WorkflowService(WorkflowConfig config, HerdrClient herdr, BridgeHub hub, IAuditLog audit, TimeProvider time,
        ILogger<WorkflowService> logger, IReadOnlyList<HerdrBridge.SecretGuard.SecretPattern>? patterns = null)
    {
        _config = config;
        _herdr = herdr;
        _hub = hub;
        _audit = audit;
        _time = time;
        _logger = logger;
        _patterns = patterns;
        _store = new WorkflowStateStore(Path.Combine(config.ResolvedDataDir, "state.json"));
        _limiter = new RateLimiter(time, TimeSpan.FromSeconds(1));
        Root = config.ResolvedRoot.TrimEnd('\\', '/');
        Settings = WorkflowSettings.Default;
    }

    public bool Enabled => _config.Enabled;
    public string Root { get; }
    public WorkflowSettings Settings { get; private set; }
    public string ProjectsDir => Path.Combine(Root, "projects");
    public string EingangDir => Path.Combine(Root, "eingang");
    public string RejectedDir => Path.Combine(EingangDir, ".abgelehnt");
    public string RegisterFile => Path.Combine(Root, "projects.yaml");
    public string AusnahmenFile => Path.Combine(Root, "config", "ausnahmen.yaml");
    public string SettingsFile => Path.Combine(Root, "config", "workflow.yaml");
    public string PromptFile => Path.Combine(_config.ResolvedDataDir, "prompts", Fixed);
    public string ChecklistFile => Path.Combine(_config.ResolvedDataDir, "briefing-checkliste.md");

    /// <summary>Wartet noch eine Datei auf die Stabilitätsprüfung? (Der Beobachter gleicht dann öfter ab.)</summary>
    public bool HasPendingFiles => _seen.Count > 0;

    public IReadOnlyList<BriefingEntry> Snapshot()
    {
        _gate.Wait();
        try
        {
            return [.. _state.Briefings.Select(Copy)];
        }
        finally
        {
            _gate.Release();
        }
    }

    private static BriefingEntry Copy(BriefingEntry e) =>
        JsonSerializer.Deserialize<BriefingEntry>(JsonSerializer.Serialize(e, CopyOptions), CopyOptions)!;

    private static readonly JsonSerializerOptions CopyOptions = new();

    // ------------------------------------------------------------------ Start

    /// <summary>Lädt Schwellen, feste Dateien und Zustand; setzt die Herdr-Regeln. Ohne <c>enabled</c> passiert nichts.</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        if (!Enabled)
        {
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Settings = LoadSettings();
            _policy = new WorkflowPolicy(Root, CwdValid);
            _herdr.Workflow = _policy;
            LoadFixedFiles();
            _state = _store.Load(out var damaged);
            if (damaged)
            {
                _logger.LogWarning("Workflow: state.json unlesbar, gesichert als .defekt-<ts>");
                _notices.Add("state.json war unlesbar und wurde gesichert; offene Briefings bitte prüfen.");
            }
            Directory.CreateDirectory(ProjectsDir);
            Directory.CreateDirectory(RejectedDir);
            _dirty = true;
        }
        finally
        {
            _gate.Release();
        }

        await _hub.SetWorkflowDiscoveryAsync(ct).ConfigureAwait(false);
        foreach (var text in _notices)
        {
            await NoticeAsync("fehler", null, text, ct).ConfigureAwait(false);
        }

        _notices.Clear();
        await FlushAsync(ct, force: true).ConfigureAwait(false);
    }

    private WorkflowSettings LoadSettings()
    {
        string? text = null;
        try
        {
            if (File.Exists(SettingsFile))
            {
                text = YamlFile.ReadAllText(SettingsFile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text = "";
        }

        var settings = WorkflowSettings.Parse(text, out var valid);
        if (!valid)
        {
            _logger.LogWarning("workflow.yaml ungültig – Standardwerte");
        }

        return settings;
    }

    private bool LoadFixedFiles()
    {
        try
        {
            _promptTemplate = File.Exists(PromptFile) ? File.ReadAllText(PromptFile, Encoding.UTF8) : null;
            _checklist = File.Exists(ChecklistFile) ? File.ReadAllText(ChecklistFile, Encoding.UTF8) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _promptTemplate = _checklist = null;
        }

        if (_promptTemplate is null || _checklist is null)
        {
            _logger.LogWarning("Workflow: Prompt-Vorlage oder Checkliste fehlt – Sitzungsstart aus");
            return false;
        }

        return true;
    }

    /// <summary>Kanonisch, existiert, kein Link (workflow-v1 §5.5, <c>pane.split</c>).</summary>
    private bool CwdValid(string cwd)
    {
        try
        {
            var full = Path.GetFullPath(cwd);
            if (!string.Equals(full.TrimEnd('\\'), cwd.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || !Directory.Exists(cwd))
            {
                return false;
            }

            for (var dir = new DirectoryInfo(cwd); dir is not null && dir.FullName.Length >= Root.Length; dir = dir.Parent)
            {
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ Eingang (§3)

    [GeneratedRegex(@"^briefing-[a-z][a-z0-9-]{0,25}\.md\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,25}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    /// <summary>Ein Abgleich des Download-Ordners (nur oberste Ebene). Der Beobachter ruft ihn bei Ereignissen und alle 30 s auf.</summary>
    public async Task ScanAsync(CancellationToken ct)
    {
        if (!Enabled)
        {
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(_config.ResolvedDownloads).Where(f => NamePattern().IsMatch(Path.GetFileName(f))).Order(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var gone in _seen.Keys.Where(k => !files.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                _seen.Remove(gone);
            }

            foreach (var file in files)
            {
                try
                {
                    await IntakeAsync(file, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("Eingang: Datei nicht verarbeitbar ({Error}), später erneut", ex.GetType().Name);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        await FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task IntakeAsync(string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            _seen.Remove(path);
            return;
        }

        var now = _time.GetUtcNow();
        if (!_seen.TryGetValue(path, out var sample) || sample.Size != info.Length)
        {
            _seen[path] = (info.Length, now);
            return;
        }

        if (now - sample.Sample < TimeSpan.FromSeconds(_config.StableSeconds) || IsLocked(path))
        {
            return;
        }

        _seen.Remove(path);
        var name = Path.GetFileName(path);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            await RejectAsync(path, name, "link", ct).ConfigureAwait(false);
            return;
        }

        if (info.Length > MaxBriefingBytes)
        {
            await RejectAsync(path, name, "gross", ct).ConfigureAwait(false);
            return;
        }

        if (HardLinkCount(path) > 1)
        {
            await RejectAsync(path, name, "link", ct).ConfigureAwait(false); // N-7: Hardlink auf eine fremde Datei
            return;
        }

        byte[] bytes;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bytes = new byte[MaxBriefingBytes + 1];
            var read = 0;
            while (read < bytes.Length && await stream.ReadAsync(bytes.AsMemory(read), ct).ConfigureAwait(false) is var n and > 0)
            {
                read += n;
            }

            Array.Resize(ref bytes, read);
        }

        if (bytes.Length > MaxBriefingBytes)
        {
            await RejectAsync(path, name, "gross", ct).ConfigureAwait(false);
            return;
        }

        string text;
        try
        {
            var offset = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            await RejectAsync(path, name, "utf8", ct).ConfigureAwait(false);
            return;
        }

        var (reason, id) = CheckHead(text);
        if (reason is not null)
        {
            await RejectAsync(path, name, reason, ct).ConfigureAwait(false);
            return;
        }

        await AcceptAsync(path, name, bytes, text, id!, ct).ConfigureAwait(false);
    }

    /// <summary>Anzahl der Hardlinks (Windows, <c>GetFileInformationByHandle</c>); bei Fehler 1.</summary>
    internal static uint HardLinkCount(string path)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                return 1;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(stream.SafeFileHandle, out var info) ? info.NumberOfLinks : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out ByHandleFileInformation info);

    private static bool IsLocked(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>§3 Punkt 3: erste Zeile <c>---</c>, schließende <c>---</c> innerhalb von 8 KB, YAML mit <c>briefing: 1</c> und gültiger id.</summary>
    internal static (string? Reason, string? Id) CheckHead(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd() != "---")
        {
            return ("kopf", null);
        }

        var bytes = 0;
        var end = -1;
        for (var i = 1; i < lines.Length; i++)
        {
            bytes += Encoding.UTF8.GetByteCount(lines[i]) + 1;
            if (bytes > MaxHeadBytes)
            {
                break;
            }

            if (lines[i].TrimEnd() == "---")
            {
                end = i;
                break;
            }
        }

        if (end < 0)
        {
            return ("kopf", null);
        }

        IDictionary<object, object>? map;
        try
        {
            var yaml = string.Join('\n', lines.Skip(1).Take(end - 1));
            map = HerdrBridge.Rules.YamlGuard.Run(yaml, () =>
            {
                new YamlDotNet.RepresentationModel.YamlStream().Load(new StringReader(yaml)); // doppelte Schlüssel werfen
                return new DeserializerBuilder().Build().Deserialize<object?>(yaml);
            }) as IDictionary<object, object>;
        }
        catch (Exception ex) when (ex is YamlException or InvalidCastException or ArgumentException or InvalidOperationException)
        {
            return ("kopf", null);
        }

        if (map is null)
        {
            return ("kopf", null);
        }

        string? Get(string key) => map.TryGetValue(key, out var v) && v is string s ? s : null;
        if (Get("briefing") != "1")
        {
            return ("version", null);
        }

        return Get("id") is { } id && IdPattern().IsMatch(id) ? (null, id) : ("id", null);
    }

    private async Task RejectAsync(string path, string name, string reason, CancellationToken ct)
    {
        var target = UniquePath(RejectedDir, Stamp() + "-" + name);
        Directory.CreateDirectory(RejectedDir);
        File.Move(path, target);
        _audit.Write(new AuditEntry(AuditEvents.BriefingRejected, Reason: reason, Outcome: CmdResults.Rejected));
        await NoticeAsync("eingang_abgelehnt", null, (ForeignText.Clean(name, 60) ?? "?") + ": " + reason, ct).ConfigureAwait(false);
        _logger.LogInformation("Eingang: Briefing abgelehnt ({Reason})", reason);
    }

    private async Task AcceptAsync(string path, string name, byte[] bytes, string text, string id, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var existing = _state.Briefings.FirstOrDefault(b => b.Id == id);
        var register = ReadRegister();

        // §3.6
        if (existing is { Status: BriefingStatus.Angenommen } || register?.Projekte.Any(p => p.Id == id) == true)
        {
            await RejectAsync(path, name, "id_vergeben", ct).ConfigureAwait(false);
            return;
        }

        if (existing is { Status: BriefingStatus.Pruefung })
        {
            await RejectAsync(path, name, "in_pruefung", ct).ConfigureAwait(false);
            return;
        }

        // Doppelter Empfang (Abnahme P2): dieselbe Datei (id + SHA-256) noch in Warteschlange, Prüfung oder Entscheidung → nichts anfassen
        // (kein verworfen, kein neuer Lauf, kein Zähler). Nach fehler/abgelehnt ist ein erneutes Senden derselben Datei ausdrücklich erlaubt.
        if (existing is { Status: BriefingStatus.Warteschlange or BriefingStatus.ZurEntscheidung } && existing.Sha256 == Convert.ToHexStringLower(SHA256.HashData(bytes)))
        {
            await RejectAsync(path, name, "duplikat", ct).ConfigureAwait(false);
            return;
        }

        // §3 Punkt 1a (M-2): Grenzen; abgelehnte Dateien zählen nicht
        _state.Intakes.RemoveAll(t => now - t > TimeSpan.FromDays(2));
        if (_state.Intakes.Count(t => now - t < TimeSpan.FromHours(1)) >= MaxPerHour
            || _state.Intakes.Count(t => t.UtcDateTime.Date == now.UtcDateTime.Date) >= MaxPerDay
            || _state.Briefings.Count(b => b.Status == BriefingStatus.Warteschlange && b.Id != id) >= MaxWaiting)
        {
            await RejectAsync(path, name, "limit", ct).ConfigureAwait(false);
            return;
        }

        // H-1: zuerst prüfen (fail-closed), erst danach verwerfen, verschieben, kopieren – nie ein halber Zustand.
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        // Vorprüfung (§4): Register und Workspace-Labels bei jeder Prüfung frisch
        IReadOnlyCollection<string>? labels = null;
        try
        {
            labels = (await _herdr.GetSnapshotAsync(ct).ConfigureAwait(false)).Workspaces.Select(w => w.Label).ToList();
        }
        catch (HerdrException)
        {
            // Herdr nicht erreichbar: B_workspace wird nicht_geprueft
        }

        var patterns = _patterns ?? HerdrBridge.SecretGuard.SecretPatterns.Load(null, m => _logger.LogWarning("Muster: {Message}", m));
        var result = PreCheck.Run(new PreCheckInput(text, register, labels,
            t => HerdrBridge.SecretGuard.SecretPatterns.Scan(t, patterns).Count > 0, now, hash,
            AusnahmenReader.Read(AusnahmenFile, m => _logger.LogWarning("Ausnahmen: {Message}", m))));
        // N-7/N-9: Junction als Projektordner zuerst prüfen, bevor etwas verworfen oder verändert wird
        var dir = Path.Combine(ProjectsDir, id);
        if (Directory.Exists(dir) && new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            await RejectAsync(path, name, "link", ct).ConfigureAwait(false);
            return;
        }

        // M-3/M-4: Secret/interne Adresse → gesperrt, und dann überall die id statt des Titels
        var blocking = result.Punkte.Where(p => p.Stufe == Stufe.Fehler && p.Code is "C_secret" or "C_ip" or "C_host" or "C_mac").ToList();
        if (blocking.Count > 0 && result.Title != id)
        {
            result = result with { Title = id };
        }

        if (existing is { Status: BriefingStatus.ZurEntscheidung })
        {
            await PublishResolvedAsync(existing, "verworfen", ct).ConfigureAwait(false);
        }

        // N-9: den alten Eintrag vor den Dateioperationen entfernen – ein Fehler danach lässt nie eine alte Ampel weiterleben.
        // Ein neueres Briefing derselben id ersetzt ein wartendes (§5.1): kein Ablehnungsgrund, nur Ablage des alten Inhalts.
        _state.Briefings.RemoveAll(b => b.Id == id);
        _dirty = true;
        ArchiveOld(dir);
        Directory.CreateDirectory(dir);

        var archive = UniquePath(EingangDir, Stamp() + "-" + name);
        Directory.CreateDirectory(EingangDir);
        var sourceTime = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        File.Move(path, archive);
        File.Copy(archive, Path.Combine(dir, "briefing.md"), overwrite: true);
        _audit.Write(new AuditEntry(AuditEvents.BriefingReceived, Summary: $"id={id} bytes={bytes.Length} sha256={hash} datei={name} quelle_mtime={Iso.Format(sourceTime)}"));

        File.WriteAllText(Path.Combine(dir, "vorpruefung.json"), result.ToJson(), new UTF8Encoding(false));
        _audit.Write(new AuditEntry(AuditEvents.VorpruefungDone, Summary: $"id={id} ampel={result.Ampel} fehler={result.Count(Stufe.Fehler)} hinweis={result.Count(Stufe.Hinweis)} nicht_geprueft={result.Count(Stufe.NichtGeprueft)}"));

        _state.Intakes.Add(now);
        var entry = new BriefingEntry
        {
            Id = id,
            Title = result.Title,
            Status = BriefingStatus.Warteschlange,
            Sha256 = hash,
            Size = bytes.Length,
            ReadyAt = now,
            Since = now,
            AmpelVorpruefung = result.Ampel,
            AmpelWirksam = result.Ampel,
            Vorpruefung = [.. result.Punkte],
            PushText = (result.Title.Length > 0 ? result.Title : id) + " · Prüfung wartet",
        };
        _state.Briefings.Add(entry);
        _dirty = true;

        // §5.1 (1.1, M-3): Secret/interne Adresse im Briefing → keine Cloud-Sitzung, sofort zur Entscheidung (gesperrt)
        if (blocking.Count > 0)
        {
            entry.Ergebnis = SessionDone.Gesperrt;
            entry.AmpelWirksam = Ampel.Rot;
            entry.AnnehmenErlaubt = false;
            entry.Title = id;
            entry.PushText = $"{id} · enthält Secret/interne Adresse – bitte maskieren und neu senden";
            entry.Befunde = [.. blocking.Select(p => p.Text.Length > 120 ? p.Text[..120] : p.Text)];
            _audit.Write(new AuditEntry(AuditEvents.SessionSkipped, Summary: $"id={id} codes={string.Join(',', blocking.Select(p => p.Code).Distinct())}"));
            await ToDecisionAsync(entry, ct).ConfigureAwait(false);
        }
    }

    private ProjectRegister? ReadRegister()
    {
        try
        {
            return File.Exists(RegisterFile) ? ProjectRegister.Parse(YamlFile.ReadAllText(RegisterFile)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Bisherigen Inhalt von <c>projects\&lt;id&gt;\</c> nach <c>alt\&lt;ts&gt;\</c> verschieben (§3.6).</summary>
    private void ArchiveOld(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }

        var entries = Directory.EnumerateFileSystemEntries(dir).Where(e => !string.Equals(Path.GetFileName(e), "alt", StringComparison.OrdinalIgnoreCase)).ToList();
        if (entries.Count == 0)
        {
            return;
        }

        var alt = Path.Combine(dir, "alt", Stamp());
        Directory.CreateDirectory(alt);
        foreach (var e in entries)
        {
            var target = Path.Combine(alt, Path.GetFileName(e));
            if (Directory.Exists(e) && !new DirectoryInfo(e).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Move(e, target);
            }
            else
            {
                File.Move(e, target);
            }
        }
    }

    private string Stamp() => _time.GetUtcNow().UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string UniquePath(string dir, string fileName)
    {
        var path = Path.Combine(dir, fileName);
        for (var i = 1; File.Exists(path); i++)
        {
            path = Path.Combine(dir, Path.GetFileNameWithoutExtension(fileName) + "-" + i.ToString(CultureInfo.InvariantCulture) + Path.GetExtension(fileName));
        }

        return path;
    }

    // ------------------------------------------------------------------ Sitzungen (§5)

    /// <summary>Warteschlange abarbeiten, laufende Sitzungen überwachen, abgelaufene Entscheidungen beenden.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        if (!Enabled || _policy is null)
        {
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            if (_hub.HerdrOnline)
            {
                foreach (var e in _state.Briefings.Where(e => e.Status == BriefingStatus.Pruefung).ToList())
                {
                    await MonitorAsync(e, ct).ConfigureAwait(false);
                }

                var running = _state.Briefings.Count(e => e.Status == BriefingStatus.Pruefung);
                foreach (var e in _state.Briefings.Where(e => e.Status == BriefingStatus.Warteschlange).OrderBy(e => e.ReadyAt).ToList())
                {
                    if (now < e.ReadyAt + TimeSpan.FromMinutes(Settings.EntprellungMin))
                    {
                        continue;
                    }

                    if (running >= Settings.MaxSessions)
                    {
                        break;
                    }

                    await StartSessionAsync(e, ct).ConfigureAwait(false);
                    if (e.Status == BriefingStatus.Pruefung)
                    {
                        running++;
                    }
                }
            }

            foreach (var e in _state.Briefings.Where(e => e.Status == BriefingStatus.ZurEntscheidung && e.ExpiresAt is { } x && now > x).ToList())
            {
                await ExpireAsync(e, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        await FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task StartSessionAsync(BriefingEntry e, CancellationToken ct)
    {
        var policy = _policy!;
        if ((_promptTemplate is null || _checklist is null) && !LoadFixedFiles())
        {
            await FailAsync(e, "dateien", "fehlt", ct).ConfigureAwait(false);
            return;
        }

        var step = "workspace";
        string? pane = null;
        try
        {
            var snapshot = await _herdr.GetSnapshotAsync(ct).ConfigureAwait(false);
            policy.SetKnownLabels(snapshot.Workspaces.Select(w => w.Label));
            var workspaceId = snapshot.Workspaces.FirstOrDefault(w => w.Label == WorkspaceLabel)?.WorkspaceId
                ?? await _herdr.CreateWorkspaceAsync(WorkspaceLabel, Root, ct).ConfigureAwait(false);
            policy.SetWorkspace(workspaceId);

            step = "checkliste";
            var dir = Path.Combine(ProjectsDir, e.Id);
            File.WriteAllText(Path.Combine(dir, "briefing-checkliste.md"), _checklist!, new UTF8Encoding(false));

            step = "pane";
            pane = await _herdr.SplitWorkflowPaneAsync(workspaceId, policy.ProjectDir(e.Id),
                new Dictionary<string, string> { [WorkflowPolicy.EnvName] = WorkflowPolicy.EnvValue }, ct).ConfigureAwait(false);
            policy.AddPane(pane, e.Id);
            e.PaneId = pane;

            step = "agent";
            e.Model = Settings.ModelAnnahme;
            var name = WorkflowPolicy.AgentName(e.Id);
            await _herdr.StartAgentAsync(pane, new AgentStartSpec(name, "claude", policy.AnnahmeArgs(e.Model, e.Id)), JobService.StartReadiness, ct)
                .ConfigureAwait(false);

            step = "bereit";
            var state = await WaitForIdleAsync(pane, ct).ConfigureAwait(false);

            // Der Vertrauensdialog meldet Herdr als blocked: zuerst den Bildschirm prüfen, dann erst "nicht bereit" melden.
            if (JobService.IsTrustDialog(await _herdr.ReadVisibleAsync(pane, ct).ConfigureAwait(false)))
            {
                await FailAsync(e, step, "ordner_nicht_vertraut", ct, TrustNotice).ConfigureAwait(false);
                return;
            }

            if (state is not (AgentState.Idle or AgentState.Done))
            {
                await FailAsync(e, step, "nicht_bereit", ct).ConfigureAwait(false);
                return;
            }

            step = "prompt";
            var prompt = _promptTemplate!.Replace("{{id}}", e.Id, StringComparison.Ordinal);
            policy.SetPrompt(e.Id, prompt);
            await _herdr.PromptAsync(pane, prompt, ct).ConfigureAwait(false);

            var now = _time.GetUtcNow();
            e.Status = BriefingStatus.Pruefung;
            e.StartedAt = now;
            e.Since = now;
            _audit.Write(new AuditEntry(AuditEvents.SessionStarted, Summary: $"id={e.Id} modell={e.Model} pane_id={pane}"));
            _dirty = true;
        }
        catch (HerdrApiException ex)
        {
            await FailAsync(e, step, ForeignText.Clean(ex.Code, 40) ?? "herdr_fehler", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HerdrException or HerdrMethodNotAllowedException or IOException or UnauthorizedAccessException)
        {
            await FailAsync(e, step, ex.GetType().Name, ct).ConfigureAwait(false);
        }
    }

    private async Task<AgentState> WaitForIdleAsync(string paneId, CancellationToken ct)
    {
        var deadline = _time.GetUtcNow() + JobService.IdleTimeout;
        var last = AgentState.Unknown;
        var polls = 0;
        while (_time.GetUtcNow() < deadline)
        {
            last = AgentStates.Parse((await _herdr.GetAgentAsync(paneId, ct).ConfigureAwait(false))?.AgentStatus);
            if (last is AgentState.Idle or AgentState.Done or AgentState.Blocked)
            {
                return last;
            }

            // Zeigt Claude den Dialog, ohne dass Herdr "blocked" meldet, nicht die ganze Wartezeit verstreichen lassen.
            if (++polls % 10 == 0 && JobService.IsTrustDialog(await _herdr.ReadVisibleAsync(paneId, ct).ConfigureAwait(false)))
            {
                return AgentState.Blocked;
            }

            await Task.Delay(PollInterval, _time, ct).ConfigureAwait(false);
        }

        return last;
    }

    /// <summary>Wartezeit beim Warten auf idle (Tests verkürzen sie).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Fester Hinweistext (Abnahme P2): Claude fragt beim ersten Start in einem neuen Ordner nach Vertrauen.</summary>
    public const string TrustNotice = "Ordner projects einmal vertrauen";

    private async Task FailAsync(BriefingEntry e, string step, string reason, CancellationToken ct, string? noticeText = null)
    {
        await ClosePaneAsync(e, ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        e.Status = BriefingStatus.Fehler;
        e.Since = now;
        e.PushText = $"{(e.Title.Length > 0 ? e.Title : e.Id)} · Sitzung nicht gestartet";
        e.AnnehmenErlaubt = false;
        _audit.Write(new AuditEntry(AuditEvents.SessionFailed, Summary: $"id={e.Id} schritt={step}", Reason: reason, Outcome: CmdResults.Error));
        _logger.LogWarning("Workflow: Sitzung {Id} nicht gestartet (Schritt {Step}, {Reason})", e.Id, step, reason);
        await NoticeAsync("fehler", e.Id, noticeText ?? $"Sitzung für {e.Id} nicht gestartet (Schritt {step}).", ct).ConfigureAwait(false);
        _dirty = true;
    }

    /// <summary><c>pane.close</c> nur der eigenen Pane (Allowlist prüft das nochmals); Fehler hindern das Weitermachen nicht.</summary>
    private async Task ClosePaneAsync(BriefingEntry e, CancellationToken ct)
    {
        if (e.PaneId is { } pane)
        {
            try
            {
                await _herdr.ClosePaneAsync(pane, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HerdrException or HerdrMethodNotAllowedException)
            {
                _logger.LogInformation("Workflow: pane.close für {Id} nicht möglich ({Error})", e.Id, ex.GetType().Name);
            }

            _policy?.RemovePane(pane);
        }

        _policy?.ClearPrompt(e.Id);
    }

    private async Task MonitorAsync(BriefingEntry e, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var started = e.StartedAt ?? e.Since;
        var elapsed = now - started;
        AgentState state;
        try
        {
            // H-2: erst die Identität (Workspace workflow, Agent <id>-koord), dann alles andere. Fremde Pane = verschwunden, nie schließen.
            var check = await VerifyAsync(e, ct).ConfigureAwait(false);
            if (!check.Own)
            {
                _audit.Write(new AuditEntry(AuditEvents.SessionClosed, Summary: $"id={e.Id}", Reason: "pane_verschwunden"));
                await FinishWithoutFileAsync(e, SessionDone.Abgebrochen, closePane: false, ct).ConfigureAwait(false);
                return;
            }

            state = check.State;
        }
        catch (HerdrException)
        {
            return; // Herdr gerade nicht erreichbar: beim nächsten Durchlauf erneut
        }

        var donePath = Path.Combine(ProjectsDir, e.Id, "session-done.json");
        if (state is AgentState.Idle or AgentState.Done && File.Exists(donePath))
        {
            if (ReadDone(donePath, e.Id) is { } done)
            {
                await FinishWithFileAsync(e, done, ct).ConfigureAwait(false);
                return;
            }
        }

        var max = TimeSpan.FromMinutes(Settings.SessionMaxMin);
        if (elapsed >= max)
        {
            _audit.Write(new AuditEntry(AuditEvents.SessionClosed, Summary: $"id={e.Id}", Reason: "zeitlimit_max"));
            await FinishWithoutFileAsync(e, SessionDone.Zeitlimit, closePane: true, ct).ConfigureAwait(false);
            return;
        }

        if (elapsed >= TimeSpan.FromMinutes(Settings.SessionTimeoutMin) && !e.EscSent)
        {
            e.EscSent = true;
            e.Zeitlimit = true;
            _dirty = true;
            try
            {
                await _herdr.SendWorkflowEscAsync(e.PaneId!, ct).ConfigureAwait(false);
            }
            catch (HerdrException ex)
            {
                _logger.LogInformation("Workflow: Esc an {Id} nicht möglich ({Error})", e.Id, ex.GetType().Name);
            }

            _audit.Write(new AuditEntry(AuditEvents.SessionTimeout, Summary: $"id={e.Id}"));
            await NoticeAsync("zeitlimit", e.Id, $"Prüfung von {e.Id} dauert zu lange (Zeitlimit {Settings.SessionTimeoutMin} min).", ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Gehört die gespeicherte Pane noch zu dieser Sitzung? Frisch aus dem Snapshot: Workspace mit dem Label <c>workflow</c>,
    /// und ein Agent darin heißt <c>&lt;id&gt;-koord</c>. Nur dann nimmt die Policy die Pane als eigene an (Neustart-fest).
    /// </summary>
    private async Task<(bool Own, AgentState State)> VerifyAsync(BriefingEntry e, CancellationToken ct)
    {
        if (e.PaneId is null)
        {
            return (false, AgentState.Unknown);
        }

        var snapshot = await _herdr.GetSnapshotAsync(ct).ConfigureAwait(false);
        var workspace = snapshot.Workspaces.FirstOrDefault(w => w.Label == WorkspaceLabel);
        var pane = snapshot.Panes.FirstOrDefault(p => p.PaneId == e.PaneId);
        var agent = snapshot.Agents.FirstOrDefault(a => a.PaneId == e.PaneId);
        var own = workspace is not null && pane is not null && pane.WorkspaceId == workspace.WorkspaceId
            && (agent is null || agent.Name == WorkflowPolicy.AgentName(e.Id))
            && (pane?.Cwd is not { } cwd || string.Equals(cwd.TrimEnd((char)92, (char)47), Path.Combine(ProjectsDir, e.Id).TrimEnd((char)92, (char)47), StringComparison.OrdinalIgnoreCase));
        if (!own)
        {
            _policy?.RemovePane(e.PaneId);
            return (false, AgentState.Unknown);
        }

        _policy?.AddPane(e.PaneId, e.Id);
        return (true, AgentStates.Parse(agent?.AgentStatus));
    }

    /// <summary>Datei lesen und prüfen. null = noch nicht lesbar (gesperrt); ungültig liefert ein Ergebnis ohne Daten.</summary>
    private SessionDoneResult? ReadDone(string path, string id)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return new SessionDoneResult(null, "link");
            }

            if (info.Length > SessionDone.MaxBytes)
            {
                return new SessionDoneResult(null, "zu_gross");
            }

            return SessionDone.Validate(File.ReadAllBytes(path), id);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool SecretScan(string text)
    {
        var patterns = _patterns ?? HerdrBridge.SecretGuard.SecretPatterns.Load(null, m => _logger.LogWarning("Muster: {Message}", m));
        return HerdrBridge.SecretGuard.SecretPatterns.Scan(text, patterns).Count > 0;
    }

    private async Task FinishWithFileAsync(BriefingEntry e, SessionDoneResult done, CancellationToken ct)
    {
        await ClosePaneAsync(e, ct).ConfigureAwait(false);
        var title = e.Title.Length > 0 ? e.Title : e.Id;
        if (done.Data is { } d)
        {
            e.Ergebnis = d.Ergebnis;
            e.AmpelWirksam = SessionDone.EffectiveAmpel(e.AmpelVorpruefung, d.Ampel);
            if (d.Ergebnis != SessionDone.Fertig)
            {
                e.AmpelWirksam = Ampel.Worse(e.AmpelWirksam, Ampel.Gelb); // N-2: unvollständig ist nie grün
            }

            e.AnnehmenErlaubt = SessionDone.AnnehmenErlaubt(e.AmpelWirksam, d.Ergebnis, fileValid: true);
            e.PushText = d.PushText;
            e.Befunde = [.. d.Befunde];
            if (d.Befunde.Prepend(d.PushText).Any(t => PreCheck.HasSensitive(t, SecretScan)))
            {
                // §6 (1.1, M-3): Ausgabe-Scan – fester Text, befunde leer, mindestens gelb
                e.PushText = title + " · Prüfbericht enthielt Secret/interne Adresse – entfernt";
                e.Befunde = [];
                e.AmpelWirksam = Ampel.Worse(e.AmpelWirksam, Ampel.Gelb);
                e.AnnehmenErlaubt = SessionDone.AnnehmenErlaubt(e.AmpelWirksam, d.Ergebnis, fileValid: true);
            }
        }
        else
        {
            e.Ergebnis = SessionDone.Ungueltig;
            e.AmpelWirksam = Ampel.Worse(e.AmpelVorpruefung, Ampel.Gelb);
            e.AnnehmenErlaubt = false;
            e.PushText = title + " · Prüfbericht unvollständig";
            e.Befunde = ["Prüfbericht unvollständig"];
        }

        _audit.Write(new AuditEntry(AuditEvents.SessionDone, Summary: $"id={e.Id}", Outcome: e.Ergebnis, Reason: e.AmpelWirksam));
        await ToDecisionAsync(e, ct).ConfigureAwait(false);
    }

    private async Task FinishWithoutFileAsync(BriefingEntry e, string ergebnis, bool closePane, CancellationToken ct)
    {
        if (closePane)
        {
            await ClosePaneAsync(e, ct).ConfigureAwait(false);
        }
        else
        {
            if (e.PaneId is not null)
            {
                _policy?.RemovePane(e.PaneId);
            }

            _policy?.ClearPrompt(e.Id);
        }

        var title = e.Title.Length > 0 ? e.Title : e.Id;
        e.Ergebnis = ergebnis == SessionDone.Zeitlimit ? SessionDone.Zeitlimit : SessionDone.Abgebrochen;
        e.AmpelWirksam = Ampel.Worse(e.AmpelVorpruefung, Ampel.Gelb);
        e.AnnehmenErlaubt = false;
        e.PushText = title + " · Prüfung nicht abgeschlossen";
        e.Befunde = [ergebnis == SessionDone.Zeitlimit ? "Zeitlimit der Prüfung erreicht" : "Prüfung abgebrochen"];
        await ToDecisionAsync(e, ct).ConfigureAwait(false);
    }

    private async Task ToDecisionAsync(BriefingEntry e, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        e.Status = BriefingStatus.ZurEntscheidung;
        e.Since = now;
        e.Nonce = ApprovalStore.NewNonce();
        e.ExpiresAt = now + WorkflowPayloads.NonceTtl;
        _dirty = true;
        await _hub.PublishEventAsync(Topics.EventBriefingReady, WorkflowPayloads.Ready(e, now), ct).ConfigureAwait(false);
    }

    private async Task ExpireAsync(BriefingEntry e, CancellationToken ct)
    {
        e.Status = BriefingStatus.Abgelehnt;
        e.Outcome = "abgelaufen";
        e.Since = _time.GetUtcNow();
        e.Nonce = null;
        _dirty = true;
        await PublishResolvedAsync(e, "abgelaufen", ct).ConfigureAwait(false);
    }

    private Task PublishResolvedAsync(BriefingEntry e, string outcome, CancellationToken ct) =>
        _hub.PublishEventAsync(Topics.EventBriefingResolved, WorkflowPayloads.Resolved(e.Id, outcome, _time.GetUtcNow()), ct);

    private Task NoticeAsync(string art, string? id, string text, CancellationToken ct = default) =>
        _hub.PublishEventAsync(Topics.EventWorkflowNotice, WorkflowPayloads.Notice(art, id, text, _time.GetUtcNow()), ct);

    // ------------------------------------------------------------------ Kommandos (§7.4)

    public async Task<CmdOutcome> DecideAsync(Command cmd, CancellationToken ct)
    {
        if (!Enabled)
        {
            return CmdOutcome.Reject(CmdReasons.NotEnabled);
        }

        CmdOutcome outcome;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            outcome = await DecideLockedAsync(cmd, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await FlushAsync(ct).ConfigureAwait(false);
        return outcome;
    }

    private async Task<CmdOutcome> DecideLockedAsync(Command cmd, CancellationToken ct)
    {
        var e = _state.Briefings.FirstOrDefault(b => b.Id == cmd.Id);
        if (e is null)
        {
            return CmdOutcome.Reject(CmdReasons.UnknownTarget);
        }

        if (e.Status != BriefingStatus.ZurEntscheidung || e.Nonce is null)
        {
            return CmdOutcome.Reject(CmdReasons.AlreadyResolved);
        }

        if (!ApprovalStore.NonceEquals(e.Nonce, cmd.Nonce!))
        {
            return CmdOutcome.Reject(CmdReasons.NonceMismatch);
        }

        var now = _time.GetUtcNow();
        if (e.ExpiresAt is { } expires && now > expires)
        {
            await ExpireAsync(e, ct).ConfigureAwait(false);
            return CmdOutcome.Reject(CmdReasons.Expired);
        }

        var accept = cmd.Decision == "annehmen";
        if (accept && !e.AnnehmenErlaubt)
        {
            return CmdOutcome.Reject(CmdReasons.NotAllowed, "Annehmen nicht erlaubt");
        }

        if (!_limiter.TryAcquire(CmdActions.BriefingDecision))
        {
            return CmdOutcome.Reject(CmdReasons.RateLimited);
        }

        var outcome = accept ? "angenommen" : "abgelehnt";
        e.Status = accept ? BriefingStatus.Angenommen : BriefingStatus.Abgelehnt;
        e.Outcome = outcome;
        e.Since = now;
        e.Nonce = null; // einmal verbraucht
        _dirty = true;
        try
        {
            // Kopie zum Lesen; nie Quelle.
            File.WriteAllText(Path.Combine(ProjectsDir, e.Id, "entscheidung.json"),
                Json.Write(w =>
                {
                    w.WriteStartObject();
                    w.WriteNumber("v", 1);
                    w.WriteString("id", e.Id);
                    w.WriteString("entscheidung", outcome);
                    w.WriteString("ampel", e.AmpelWirksam);
                    w.WriteString("ts", Iso.Format(now));
                    w.WriteEndObject();
                }), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Workflow: entscheidung.json nicht schreibbar ({Error})", ex.GetType().Name);
        }

        _audit.Write(new AuditEntry(AuditEvents.BriefingDecided, RequestId: cmd.RequestId, Summary: $"id={e.Id}", Outcome: outcome, Reason: e.AmpelWirksam));
        await PublishResolvedAsync(e, outcome, ct).ConfigureAwait(false);
        return CmdOutcome.Ok(outcome);
    }

    public async Task<CmdOutcome> CloseSessionAsync(Command cmd, CancellationToken ct)
    {
        if (!Enabled)
        {
            return CmdOutcome.Reject(CmdReasons.NotEnabled);
        }

        CmdOutcome outcome;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var e = _state.Briefings.FirstOrDefault(b => b.Id == cmd.Id && b.Status == BriefingStatus.Pruefung);
            if (e is null)
            {
                outcome = CmdOutcome.Reject(CmdReasons.UnknownTarget);
            }
            else if (!_limiter.TryAcquire(CmdActions.SessionClose))
            {
                outcome = CmdOutcome.Reject(CmdReasons.RateLimited);
            }
            else
            {
                _audit.Write(new AuditEntry(AuditEvents.SessionClosed, RequestId: cmd.RequestId, Summary: $"id={e.Id}", Reason: "kommando"));
                var closePane = false;
                try
                {
                    closePane = (await VerifyAsync(e, ct).ConfigureAwait(false)).Own; // H-2: nur die eigene Pane schließen
                }
                catch (HerdrException)
                {
                    // Herdr nicht erreichbar: nichts schließen
                }

                await FinishWithoutFileAsync(e, SessionDone.Abgebrochen, closePane, ct).ConfigureAwait(false);
                outcome = CmdOutcome.Ok("Sitzung geschlossen");
            }
        }
        finally
        {
            _gate.Release();
        }

        await FlushAsync(ct).ConfigureAwait(false);
        return outcome;
    }

    // ------------------------------------------------------------------ Veröffentlichen

    /// <summary>Zustand speichern und <c>herdr/state/workflow</c> veröffentlichen (bei Änderung; <paramref name="force"/>: immer, alle 5 min).</summary>
    public async Task FlushAsync(CancellationToken ct, bool force = false)
    {
        if (!Enabled)
        {
            return;
        }

        string payload;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_dirty && !force)
            {
                return;
            }

            _dirty = false;
            try
            {
                _store.Save(_state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Workflow: state.json nicht schreibbar ({Error})", ex.GetType().Name);
            }

            payload = WorkflowPayloads.State(_state.Briefings, enabled: true, _time.GetUtcNow());
        }
        finally
        {
            _gate.Release();
        }

        await _hub.SetRetainedStateAsync(Topics.StateWorkflow, payload, ct).ConfigureAwait(false);
    }
}
