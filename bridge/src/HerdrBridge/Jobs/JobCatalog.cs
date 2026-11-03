using System.Text.RegularExpressions;
using HerdrBridge.Herdr;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace HerdrBridge.Jobs;

/// <summary>Ein geprüfter Job aus jobs.yaml (v1). <see cref="Workdir"/> ist aufgelöst (Umgebungsvariablen).</summary>
public sealed record JobDefinition(
    string Id,
    string Title,
    string Target,
    string Workdir,
    string Start,
    string AgentName,
    string Kind,
    string PermissionMode,
    string? RequiresFile,
    string? RequiresMarker,
    string Risk,
    string Prompt)
{
    public const string NewAgent = "new_agent";
    public const string ExistingAgent = "existing_agent";

    public AgentStartSpec StartSpec => new(AgentName, Kind, ["--permission-mode", PermissionMode]);
}

/// <summary>
/// Liest und prüft jobs.yaml (Briefing D11, Kopfkommentar dort). Ungültige Jobs werden übersprungen und gemeldet;
/// Parameter gibt es in v1 nicht. Der Prompt bleibt unverändert (auch Zeilenumbrüche).
/// </summary>
public static partial class JobCatalog
{
    /// <summary>mqtt-v1 §14.7.2 (M-2): feste Listen; alles andere wird beim Laden abgelehnt.</summary>
    public static readonly IReadOnlySet<string> AllowedKinds = new HashSet<string>(StringComparer.Ordinal) { "claude" };

    public static readonly IReadOnlySet<string> AllowedModes = new HashSet<string>(StringComparer.Ordinal) { "auto", "default", "plan" };

    public sealed record LoadResult(IReadOnlyList<JobDefinition> Jobs, IReadOnlyList<string> Errors);

    private sealed class FileModel
    {
        public int Version { get; set; }
        public DefaultsModel? Defaults { get; set; }
        public List<JobModel>? Jobs { get; set; }
    }

    private sealed class DefaultsModel
    {
        public string? Kind { get; set; }
        public string? PermissionMode { get; set; }
    }

    private sealed class RequiresModel
    {
        public string? File { get; set; }
        public string? Marker { get; set; }
    }

    private sealed class JobModel
    {
        public string? Id { get; set; }
        public string? Title { get; set; }
        public string? Target { get; set; }
        public string? Workdir { get; set; }
        public string? Start { get; set; }
        public string? AgentName { get; set; }
        public string? Kind { get; set; }
        public string? PermissionMode { get; set; }
        public RequiresModel? Requires { get; set; }
        public string? Route { get; set; }
        public string? DataClass { get; set; }
        public string? Risk { get; set; }
        public string? Prompt { get; set; }
    }

    public static LoadResult Parse(string yaml, Func<string, string>? expand = null)
    {
        expand ??= Environment.ExpandEnvironmentVariables;
        HerdrBridge.Rules.YamlGuard.EnsureShallow(yaml);
        var deserializer = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build();
        var model = deserializer.Deserialize<FileModel?>(yaml) ?? new FileModel();
        var errors = new List<string>();
        var jobs = new List<JobDefinition>();
        if (model.Version != 1)
        {
            return new LoadResult([], ["version muss 1 sein"]);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var j in model.Jobs ?? [])
        {
            var id = j.Id ?? "?";
            var problems = new List<string>();
            if (j.Id is null || !IdPattern().IsMatch(j.Id)) problems.Add("id");
            if (string.IsNullOrWhiteSpace(j.Title) || j.Title.Length > 80) problems.Add("title");
            if (string.IsNullOrWhiteSpace(j.Target)) problems.Add("target");
            if (string.IsNullOrWhiteSpace(j.Workdir)) problems.Add("workdir");
            if (j.Start is not (JobDefinition.NewAgent or JobDefinition.ExistingAgent)) problems.Add("start");
            if (j.AgentName is null || !AgentNamePattern().IsMatch(j.AgentName)) problems.Add("agent_name");
            if (j.Risk is not ("low" or "none")) problems.Add("risk");
            // AI-ROUTING.md: Rot nie in die Cloud (Phase 6, Auftrag Nr. 5).
            if (j.Route is not ("local" or "cloud") || j.DataClass is not ("grün" or "gelb" or "rot")) problems.Add("route/data_class");
            else if (j.Route == "cloud" && j.DataClass == "rot") problems.Add("route cloud mit data_class rot");
            if (string.IsNullOrWhiteSpace(j.Prompt)) problems.Add("prompt");
            if (j.Requires is { } r && (string.IsNullOrEmpty(r.File) || string.IsNullOrEmpty(r.Marker) || !IsSafeRelative(r.File)))
            {
                problems.Add("requires");
            }

            var kind = j.Kind ?? model.Defaults?.Kind;
            var mode = j.PermissionMode ?? model.Defaults?.PermissionMode;
            if (kind is null || !AllowedKinds.Contains(kind)) problems.Add("kind (nur claude)");
            if (mode is null || !AllowedModes.Contains(mode)) problems.Add("permission_mode (nur auto, default, plan)");
            if (j.Id is not null && !ids.Add(j.Id)) problems.Add("id doppelt");

            if (problems.Count > 0)
            {
                errors.Add($"Job {id}: ungültig ({string.Join(", ", problems)})");
                continue;
            }

            jobs.Add(new JobDefinition(j.Id!, j.Title!.Trim(), j.Target!, expand(j.Workdir!), j.Start!, j.AgentName!, kind!, mode!,
                j.Requires?.File, j.Requires?.Marker, j.Risk!, j.Prompt!));
        }

        return new LoadResult(jobs, errors);
    }

    /// <summary>Allowlist für schreibende Herdr-Aufrufe aus dem Katalog.</summary>
    public static MutationPolicy BuildPolicy(IReadOnlyList<JobDefinition> jobs) => new(
        jobs.Select(j => j.Prompt).ToHashSet(StringComparer.Ordinal),
        jobs.Where(j => j.Start == JobDefinition.NewAgent).Select(j => j.Workdir).ToHashSet(StringComparer.Ordinal),
        jobs.Where(j => j.Start == JobDefinition.NewAgent).Select(j => j.StartSpec).ToList());

    private static bool IsSafeRelative(string path) =>
        !Path.IsPathRooted(path) && !path.Split('/', '\\').Contains("..") && !path.Contains(':');

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AgentNamePattern();
}
