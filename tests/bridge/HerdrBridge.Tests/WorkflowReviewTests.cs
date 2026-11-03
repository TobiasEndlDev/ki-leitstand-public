using System.Diagnostics;
using System.Text.Json;
using HerdrBridge.Herdr;
using HerdrBridge.SecretGuard;
using HerdrBridge.Workflow;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HerdrBridge.Tests;

/// <summary>Korrekturen aus review/bw-p2.md (H-1, H-2, M-1, N-4, N-7, N-8).</summary>
public sealed class WorkflowReviewTests
{
    private static void Cmd(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + args) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit(10000);
        Assert.Equal(0, p.ExitCode);
    }

    // ---- H-1 ----

    [Fact]
    public async Task H1_Vollbreite_Ziffern_ersetzen_ein_wartendes_Briefing_konsistent()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        var first = h.Entry("demo")!.Sha256;

        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo", t => t + "\nHost １９２.１６８.1.2 und Phase\n### Phase 99999999999999999999\n"));
        var e = h.Entry("demo")!;
        Assert.NotEqual(first, e.Sha256);
        using var vor = JsonDocument.Parse(File.ReadAllText(Path.Combine(h.ProjectDir("demo"), "vorpruefung.json")));
        Assert.Equal(e.Sha256, vor.RootElement.GetProperty("sha256").GetString()); // Datei und Zustand gehören zum selben Briefing
        Assert.Equal("warteschlange", e.Status);
    }

    // ---- H-2 ----

    private static async Task<(WorkflowHarness H, string Pane)> Running()
    {
        var h = new WorkflowHarness();
        await h.InitAsync();
        h.Working = true;
        await h.StartAsync("demo");
        return (h, h.PaneOf("demo"));
    }

    [Fact]
    public async Task H2_Gleiche_pane_id_in_anderem_Workspace_wird_nie_geschlossen()
    {
        var (h, pane) = await Running();
        await using var _ = h;
        h.Herdr.Panes[pane] = "w1"; // nach dem Herdr-Neustart gehört die ID zu einem anderen Workspace
        h.Time.Advance(TimeSpan.FromMinutes(200));
        await h.TickAsync();
        Assert.Equal(0, h.Herdr.Count("pane.close"));
        Assert.Equal(0, h.Herdr.Count("agent.send_keys"));
        Assert.Equal("abgebrochen", h.Entry("demo")!.Ergebnis);
        Assert.Equal("zur_entscheidung", h.Entry("demo")!.Status);
    }

    [Fact]
    public async Task H2_Fremder_Agentname_in_der_Pane_wird_nie_geschlossen_und_kein_Esc()
    {
        var (h, pane) = await Running();
        await using var _ = h;
        h.Herdr.Names[pane] = "bau-koord";
        h.Time.Advance(TimeSpan.FromMinutes(50));
        await h.TickAsync();
        Assert.Equal(0, h.Herdr.Count("agent.send_keys"));
        Assert.Equal(0, h.Herdr.Count("pane.close"));
        Assert.Equal("abgebrochen", h.Entry("demo")!.Ergebnis);
    }

    [Fact]
    public async Task H2_Nach_Bridge_Neustart_zaehlt_die_gespeicherte_Pane_erst_nach_der_Pruefung()
    {
        var (h, pane) = await Running();
        await using var _ = h;
        h.Herdr.Panes[pane] = "w1";
        var second = new WorkflowService(h.Config, h.Client, h.Hub, h.Audit, h.Time, NullLogger<WorkflowService>.Instance, SecretPatterns.Defaults)
        {
            PollInterval = TimeSpan.Zero,
        };
        await second.InitializeAsync(CancellationToken.None);
        Assert.False(h.Client.Workflow!.OwnsPane(pane)); // vor der Prüfung nicht eigen
        h.Time.Advance(TimeSpan.FromHours(3));
        await second.TickAsync(CancellationToken.None);
        Assert.Equal(0, h.Herdr.Count("pane.close"));
        Assert.Equal("abgebrochen", second.Snapshot().Single().Ergebnis);
    }

    [Fact]
    public async Task H2_session_close_schliesst_eine_fremde_Pane_nicht()
    {
        var (h, pane) = await Running();
        await using var _ = h;
        h.Herdr.Panes[pane] = "w1";
        var r = await h.CommandAsync("session_close", new() { ["id"] = "demo" });
        Assert.Equal("ok", r!.Result);
        Assert.Equal(0, h.Herdr.Count("pane.close"));
        Assert.Equal("abgebrochen", h.Entry("demo")!.Ergebnis);
    }

    [Fact]
    public async Task H2_Eigene_Pane_wird_weiter_geschlossen()
    {
        var (h, pane) = await Running();
        await using var _ = h;
        h.Time.Advance(TimeSpan.FromMinutes(130));
        await h.TickAsync();
        Assert.Equal(1, h.Herdr.Count("pane.close"));
        Assert.Contains(pane, h.Herdr.Calls.Single(c => c.Method == "pane.close").Params, StringComparison.Ordinal);
    }

    // ---- M-1, N-4 ----

    [Fact]
    public async Task M1_Prompt_geht_an_die_eigene_pane_id()
    {
        var (h, pane) = await Running();
        await using var _ = h;
        var prompt = JsonDocument.Parse(h.Herdr.Calls.Single(c => c.Method == "agent.prompt").Params).RootElement;
        Assert.Equal(pane, prompt.GetProperty("target").GetString());
    }

    [Fact]
    public async Task N4_Workflow_Esc_nur_an_eigene_Panes()
    {
        var (h, pane) = await Running();
        await using var _ = h;
        await Assert.ThrowsAsync<HerdrMethodNotAllowedException>(() => h.Client.SendWorkflowEscAsync("w1:p1", CancellationToken.None));
        await h.Client.SendWorkflowEscAsync(pane, CancellationToken.None);
        Assert.Equal(1, h.Herdr.Count("agent.send_keys"));
        await h.Client.SendEscAsync("w1:p1", CancellationToken.None); // agent_stop bleibt unverändert
        Assert.Equal(2, h.Herdr.Count("agent.send_keys"));
    }

    // ---- N-7, N-8 ----

    [Fact]
    public async Task N7_Hardlink_im_Eingang_wird_abgelehnt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var original = Path.Combine(h.Dir, "fremd.md");
        await File.WriteAllTextAsync(original, WorkflowHarness.Briefing("demo"));
        Cmd($"mklink /H \"{Path.Combine(h.Downloads, "briefing-demo.md")}\" \"{original}\"");
        await h.Service.ScanAsync(CancellationToken.None);
        h.Time.Advance(TimeSpan.FromSeconds(6));
        await h.Service.ScanAsync(CancellationToken.None);
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "link");
        Assert.Null(h.Entry("demo"));
    }

    [Fact]
    public async Task N7_Junction_als_Projektordner_wird_abgelehnt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var elsewhere = Path.Combine(h.Dir, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Cmd($"mklink /J \"{h.ProjectDir("demo")}\" \"{elsewhere}\"");
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "link");
        Assert.Empty(Directory.GetFiles(elsewhere));
        Directory.Delete(h.ProjectDir("demo")); // nur die Junction entfernen
    }

    [Fact]
    public async Task N8_Unlesbares_state_json_wird_gesichert_und_gemeldet()
    {
        await using var h = new WorkflowHarness();
        await File.WriteAllTextAsync(Path.Combine(h.Data, "state.json"), "{kaputt");
        await h.InitAsync();
        Assert.Single(Directory.GetFiles(h.Data, "state.json.defekt-*"));
        Assert.Contains(h.Events(Topics.EventWorkflowNotice), n => n.GetProperty("art").GetString() == "fehler");
        Assert.Empty(h.Service.Snapshot());
    }
}
