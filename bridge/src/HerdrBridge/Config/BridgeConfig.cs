using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace HerdrBridge.Config;

/// <summary>Inhalt von bridge.yaml. Enthält nie Secrets.</summary>
public sealed class BridgeConfig
{
    public MqttConfig Mqtt { get; set; } = new();
    public StrataConfig Strata { get; set; } = new();
    public HerdrConfig Herdr { get; set; } = new();
    public AgentsConfig Agents { get; set; } = new();
    public LoggingConfig Logging { get; set; } = new();
    public JobsConfig Jobs { get; set; } = new();
    public AuditConfig Audit { get; set; } = new();
    public StateConfig State { get; set; } = new();

    /// <summary>Phase 5 (mqtt-v1 §15). Fehlt der Abschnitt: Leitstand-Funktionen aus, Status <c>aus</c>.</summary>
    public LeitstandConfig? Leitstand { get; set; }

    /// <summary>briefing-workflow P1 (power-v1 §6). Fehlt der Abschnitt: <c>status: aus</c>.</summary>
    public PowerConfig? Power { get; set; }

    /// <summary>briefing-workflow P2 (workflow-v1 §10). Fehlt der Abschnitt: <c>enabled: false</c>.</summary>
    public WorkflowConfig? Workflow { get; set; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "herdr-ha-bridge", "bridge.yaml");

    public static BridgeConfig Load(string path)
    {
        var yaml = File.ReadAllText(path);
        return Parse(yaml);
    }

    public static BridgeConfig Parse(string yaml)
    {
        HerdrBridge.Rules.YamlGuard.EnsureShallow(yaml);
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .Build();
        var config = deserializer.Deserialize<BridgeConfig?>(yaml) ?? new BridgeConfig();
        config.Validate();
        return config;
    }

    public void Validate()
    {
        var errors = new List<string>();
        if (Mqtt.Port is <= 0 or > 65535) errors.Add("mqtt.port");
        if (Strata.Port is <= 0 or > 65535) errors.Add("strata.port");
        if (Strata.PollIntervalSeconds < 5) errors.Add("strata.poll_interval_s (>= 5)");
        if (Herdr.ExpectedProtocol == 0) errors.Add("herdr.expected_protocol");
        if (Herdr.ResyncIntervalSeconds < 30) errors.Add("herdr.resync_interval_s (>= 30)");
        if (Agents.MaxAgents is < 1 or > 500) errors.Add("agents.max_agents (1..500)");
        if (ContainsPlaceholder(Mqtt.Host)) errors.Add("mqtt.host enthält noch einen Platzhalter");
        if (ContainsPlaceholder(Strata.CliPath)) errors.Add("strata.cli_path enthält noch einen Platzhalter");
        if (Leitstand is { } ls)
        {
            if (string.IsNullOrWhiteSpace(ls.Dir) || ContainsPlaceholder(ls.Dir)) errors.Add("leitstand.dir");
            if (string.IsNullOrWhiteSpace(ls.WorkspaceLabel) || string.IsNullOrWhiteSpace(ls.PaneLabel)) errors.Add("leitstand.workspace_label/pane_label");
            if (ls.OutboxScanSeconds < 5 || ls.BlockedAfterSeconds < 10 || ls.LageIntervalSeconds < 60 || ls.QuestionTimeoutSeconds < 30
                || ls.ProposalTtlSeconds < 60) errors.Add("leitstand.*_s zu klein");
        }

        if (Power is { Enabled: true } pw)
        {
            if (pw.WhisperPort is <= 0 or > 65535) errors.Add("power.whisper_port");
            if (pw.KiNachlaufMinutes is < 1 or > 60) errors.Add("power.ki_nachlauf_min (1..60)");
            if (string.IsNullOrWhiteSpace(pw.NicName) || ContainsPlaceholder(pw.NicName)) errors.Add("power.nic_name");
        }

        if (errors.Count > 0)
        {
            throw new InvalidDataException("bridge.yaml ungültig: " + string.Join(", ", errors));
        }
    }

    private static bool ContainsPlaceholder(string? value) => value is not null && value.Contains('<');
}

public sealed class MqttConfig
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 1883;
    public string Username { get; set; } = "herdr_bridge";

    /// <summary>Ziel der generischen Anmeldeinformation im Windows-Anmeldeinformationsspeicher.</summary>
    public string CredentialTarget { get; set; } = "herdr-ha-bridge/mqtt";

    public string ClientId { get; set; } = "herdr-ha-bridge";
    public int KeepaliveSeconds { get; set; } = 30;
    public int MaxBackoffSeconds { get; set; } = 60;
}

public sealed class StrataConfig
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8080;

    /// <summary>Voller Pfad zu strata.cmd; Umgebungsvariablen (%LOCALAPPDATA%) werden aufgelöst.</summary>
    public string CliPath { get; set; } = @"%LOCALAPPDATA%\Strata\terminal\current\bin\strata.cmd";

    [YamlMember(Alias = "poll_interval_s")]
    public int PollIntervalSeconds { get; set; } = 30;

    [YamlMember(Alias = "http_timeout_s")]
    public int HttpTimeoutSeconds { get; set; } = 5;

    [YamlMember(Alias = "command_timeout_s")]
    public int CommandTimeoutSeconds { get; set; } = 20;

    /// <summary>Preset für local_ai_mode (contracts/strata-control.md).</summary>
    public string Preset { get; set; } = "IQ2_XS 64K";

    /// <summary>Höchstdauer für `strata launch … --yes --no-tui` (Start lädt ca. 15 s warm).</summary>
    [YamlMember(Alias = "start_timeout_s")]
    public int StartTimeoutSeconds { get; set; } = 180;

    public string ResolvedCliPath => Environment.ExpandEnvironmentVariables(CliPath);
}

public sealed class HerdrConfig
{
    /// <summary>Ausdrücklich vor implizit: gesetzt → dieser Pfad; leer → HERDR_SOCKET_PATH → %APPDATA%\herdr\herdr.sock.</summary>
    public string? SocketPath { get; set; }

    public uint ExpectedProtocol { get; set; } = 22;

    [YamlMember(Alias = "resync_interval_s")]
    public int ResyncIntervalSeconds { get; set; } = 600;

    [YamlMember(Alias = "request_timeout_s")]
    public int RequestTimeoutSeconds { get; set; } = 5;

    [YamlMember(Alias = "max_backoff_s")]
    public int MaxBackoffSeconds { get; set; } = 30;
}

public sealed class AgentsConfig
{
    public int MaxAgents { get; set; } = 50;

    [YamlMember(Alias = "coalesce_ms")]
    public int CoalesceMilliseconds { get; set; } = 250;

    [YamlMember(Alias = "republish_interval_s")]
    public int RepublishIntervalSeconds { get; set; } = 300;

    [YamlMember(Alias = "event_throttle_s")]
    public int EventThrottleSeconds { get; set; } = 5;
}

public sealed class JobsConfig
{
    /// <summary>Pfad zu jobs.yaml (Umgebungsvariablen erlaubt). Leer (Vorgabe, mqtt-v1 §14.7.2) → %APPDATA%\herdr-ha-bridge\jobs.yaml.</summary>
    public string? Path { get; set; }

    public string ResolvedPath => string.IsNullOrWhiteSpace(Path)
        ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "herdr-ha-bridge", "jobs.yaml")
        : Environment.ExpandEnvironmentVariables(Path);
}

public sealed class StateConfig
{
    /// <summary>Leer → %LOCALAPPDATA%\herdr-ha-bridge\state (request_ids 24 h, approval-v1 §10.8).</summary>
    public string? Directory { get; set; }

    public string RequestIdsFile => string.IsNullOrWhiteSpace(Directory)
        ? Commands.RequestIdStore.DefaultFile
        : System.IO.Path.Combine(Environment.ExpandEnvironmentVariables(Directory), "request-ids.txt");
}

public sealed class AuditConfig
{
    /// <summary>Leer → %LOCALAPPDATA%\herdr-ha-bridge\audit (approval-v1 §8).</summary>
    public string? Directory { get; set; }

    public string ResolvedDirectory => string.IsNullOrWhiteSpace(Directory)
        ? Audit.JsonlAuditLog.DefaultDirectory
        : Environment.ExpandEnvironmentVariables(Directory);
}

public sealed class LoggingConfig
{
    /// <summary>Leer → %LOCALAPPDATA%\herdr-ha-bridge\logs.</summary>
    public string? Directory { get; set; }

    public string Level { get; set; } = "Information";

    [YamlMember(Alias = "max_file_mb")]
    public int MaxFileMegabytes { get; set; } = 5;

    public int MaxFiles { get; set; } = 5;

    public string ResolvedDirectory => string.IsNullOrWhiteSpace(Directory)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "herdr-ha-bridge", "logs")
        : Environment.ExpandEnvironmentVariables(Directory);
}

/// <summary>Leitstand-Sitzung (mqtt-v1 §15). Zeiten nach §15.4 bzw. approval-v1 §12.</summary>
public sealed class LeitstandConfig
{
    /// <summary>Arbeitsordner des Leitstands (Umgebungsvariablen erlaubt), mit reports/, outbox/, answers/.</summary>
    public string Dir { get; set; } = "";

    public string WorkspaceLabel { get; set; } = "leitstand";

    public string PaneLabel { get; set; } = "leitstand";

    [YamlMember(Alias = "outbox_scan_s")]
    public int OutboxScanSeconds { get; set; } = 30;

    [YamlMember(Alias = "blocked_after_s")]
    public int BlockedAfterSeconds { get; set; } = 120;

    [YamlMember(Alias = "lage_interval_s")]
    public int LageIntervalSeconds { get; set; } = 1800;

    [YamlMember(Alias = "question_timeout_s")]
    public int QuestionTimeoutSeconds { get; set; } = 600;

    [YamlMember(Alias = "proposal_ttl_s")]
    public int ProposalTtlSeconds { get; set; } = 1800;

    public string ResolvedDir => Environment.ExpandEnvironmentVariables(Dir);
}

/// <summary>Standby-Steuerung (power-v1 §6). <c>enabled</c> und <c>suspend</c> sind standardmäßig aus.</summary>
public sealed class PowerConfig
{
    public bool Enabled { get; set; }

    /// <summary>false: alles läuft, nur der Standby selbst wird durch das Audit <c>power_suspend_simulated</c> ersetzt.</summary>
    public bool Suspend { get; set; }

    /// <summary>Lokaler Port des Whisper-Dienstes (Blocker <c>ki_anfrage</c>).</summary>
    [YamlMember(Alias = "whisper_port")]
    public int WhisperPort { get; set; }

    [YamlMember(Alias = "ki_nachlauf_min")]
    public int KiNachlaufMinutes { get; set; } = 5;

    /// <summary>Anzeigename des Netzwerkadapters für die Selbstprüfung <c>nic_wecken</c>.</summary>
    [YamlMember(Alias = "nic_name")]
    public string NicName { get; set; } = "";
}

/// <summary>Briefing-Workflow (workflow-v1 §2, §10). Standardmäßig aus.</summary>
public sealed class WorkflowConfig
{
    public bool Enabled { get; set; }

    /// <summary><c>&lt;WORKFLOW_ROOT&gt;</c>, Umgebungsvariablen erlaubt.</summary>
    public string Root { get; set; } = "%USERPROFILE%" + System.IO.Path.DirectorySeparatorChar + "ki-workflow";

    /// <summary>Nur die oberste Ebene wird beobachtet.</summary>
    public string Downloads { get; set; } = "%USERPROFILE%" + System.IO.Path.DirectorySeparatorChar + "Downloads";

    /// <summary>Leer → Ordner herdr-ha-bridge/workflow unter %APPDATA% (state.json, prompts/briefing_neu.md, briefing-checkliste.md).</summary>
    [YamlMember(Alias = "data_dir")]
    public string? DataDir { get; set; }

    /// <summary>Abgleich des Download-Ordners (Ereignis plus Abgleich alle 30 s).</summary>
    [YamlMember(Alias = "scan_s")]
    public int ScanSeconds { get; set; } = 30;

    /// <summary>Größe in zwei Abgleichen im Abstand von mindestens so vielen Sekunden gleich.</summary>
    [YamlMember(Alias = "stable_s")]
    public int StableSeconds { get; set; } = 5;

    public string ResolvedRoot => Environment.ExpandEnvironmentVariables(Root);

    public string ResolvedDownloads => Environment.ExpandEnvironmentVariables(Downloads);

    public string ResolvedDataDir => string.IsNullOrWhiteSpace(DataDir)
        ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "herdr-ha-bridge", "workflow")
        : Environment.ExpandEnvironmentVariables(DataDir);
}
