using HerdrBridge.Jobs;
using Microsoft.Extensions.Logging.Abstractions;

namespace HerdrBridge.Tests;

/// <summary>Phase 4b (review/phase4.md): M-2 Katalog, N-1 pane.split, N-2 Registrierung.</summary>
public class Phase4bCatalogTests
{
    private static string Job(string kind, string mode) => $"""
        version: 1
        jobs:
          - id: j
            title: J
            target: ws
            workdir: 'C:\x'
            start: new_agent
            agent_name: j
            kind: {kind}
            permission_mode: {mode}
            route: cloud
            data_class: gelb
            risk: low
            prompt: p
        """;

    [Theory]
    [InlineData("claude", "auto")]
    [InlineData("claude", "default")]
    [InlineData("claude", "plan")]
    public void M2_AllowedKindAndMode(string kind, string mode)
    {
        var r = JobCatalog.Parse(Job(kind, mode));
        Assert.Single(r.Jobs);
        Assert.Empty(r.Errors);
    }

    [Theory]
    [InlineData("codex", "auto")]
    [InlineData("claude", "bypassPermissions")]
    [InlineData("claude", "bypasspermissions")]
    [InlineData("claude", "acceptEdits")]
    [InlineData("claude", "dontask")]
    [InlineData("gemini", "default")]
    public void M2_OtherKindOrMode_Rejected(string kind, string mode)
    {
        var r = JobCatalog.Parse(Job(kind, mode));
        Assert.Empty(r.Jobs);
        Assert.Single(r.Errors);
    }

    [Fact]
    public void M2_DefaultPath_OutsideRepo()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "herdr-ha-bridge", "jobs.yaml");
        Assert.Equal(expected, new Config.JobsConfig().ResolvedPath);
        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "bridge.example.yaml"))
            .Replace("<STRATA_PORT>", "8080").Replace("<HA_TS_IP>", "broker.test.invalid");
        var example = Config.BridgeConfig.Parse(yaml);
        Assert.True(string.IsNullOrWhiteSpace(example.Jobs.Path));
    }

    [Fact]
    public void M2_NoAutomaticReload()
    {
        var dir = Path.Combine(Path.GetTempPath(), "herdr-jobs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "jobs.yaml");
        File.WriteAllText(file, Job("claude", "auto"));
        var source = new FileJobSource(file, NullLogger<FileJobSource>.Instance);
        Assert.Equal("p", Assert.Single(source.Current()).Prompt);

        File.WriteAllText(file, Job("claude", "auto").Replace("prompt: p", "prompt: geändert"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("p", Assert.Single(source.Current()).Prompt); // erst nach Neustart

        Assert.Equal("geändert", Assert.Single(new FileJobSource(file, NullLogger<FileJobSource>.Instance).Current()).Prompt);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void N1_Split_OnlyWithResolvedWorkspaceOfRun()
    {
        var jobs = Fakes.Phase4Harness.DefaultJobs(@"C:\work");
        var policy = JobCatalog.BuildPolicy(jobs);
        var args = new Dictionary<string, object?>
        {
            ["workspace_id"] = "w4", ["direction"] = "right", ["focus"] = false, ["cwd"] = @"C:\work\a",
        };

        // ohne laufenden Auftrag: kein split
        Assert.Throws<Herdr.HerdrMethodNotAllowedException>(() => Herdr.HerdrMethods.EnsureAllowed("pane.split", args, policy));

        var run = policy with { SplitTarget = new Herdr.SplitTarget("w4", @"C:\work\a") };
        Herdr.HerdrMethods.EnsureAllowed("pane.split", args, run);
        args["workspace_id"] = "w1";
        Assert.Throws<Herdr.HerdrMethodNotAllowedException>(() => Herdr.HerdrMethods.EnsureAllowed("pane.split", args, run));
    }

    [Fact]
    public async Task N1_JobRun_SetsAndClearsSplitTarget()
    {
        await using var h = new Fakes.Phase4Harness();
        await h.InitAsync();
        Assert.Equal("ok", (await h.SendAsync(h.Cmd("job_run", new() { ["job_id"] = "job_a" })))!.Result);
        var split = System.Text.Json.JsonDocument.Parse(h.Herdr.Calls.First(c => c.Method == "pane.split").Params).RootElement;
        Assert.Equal("w4", split.GetProperty("workspace_id").GetString());
        Assert.Null(h.Client.Policy.SplitTarget);
    }

    [Fact]
    public void M2_MissingFile_NoJobs()
    {
        var source = new FileJobSource(Path.Combine(Path.GetTempPath(), "gibt-es-nicht-" + Guid.NewGuid().ToString("N") + ".yaml"),
            NullLogger<FileJobSource>.Instance);
        Assert.Empty(source.Current());
    }
}
