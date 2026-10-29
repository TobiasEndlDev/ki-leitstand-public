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
    public void M2_MissingFile_NoJobs()
    {
        var source = new FileJobSource(Path.Combine(Path.GetTempPath(), "gibt-es-nicht-" + Guid.NewGuid().ToString("N") + ".yaml"),
            NullLogger<FileJobSource>.Instance);
        Assert.Empty(source.Current());
    }
}
