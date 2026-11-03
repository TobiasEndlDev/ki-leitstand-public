using Xunit;

namespace HerdrBridge.Tests;

/// <summary>Befunde der Abnahme P2: (A) Vertrauensdialog, (B) doppelter Empfang.</summary>
public sealed class WorkflowAbnahmeTests
{
    private const string TrustScreen = "Do you trust the files in this folder?\n> 1. Yes, I trust this folder\n  2. No, exit";

    // ---- A ----

    [Fact]
    public async Task A_Vertrauensdialog_bricht_sofort_mit_ordner_nicht_vertraut_ab()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Herdr.StartStatus = "blocked"; // Herdr meldet den Dialog als blocked
        h.Herdr.VisibleText = TrustScreen;
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        h.Time.Advance(TimeSpan.FromMinutes(3));
        await h.TickAsync();

        Assert.Equal("fehler", h.Entry("demo")!.Status);
        Assert.Contains(h.Audit.Entries, a => a.Event == "session_failed" && a.Reason == "ordner_nicht_vertraut");
        var notice = h.Events(Topics.EventWorkflowNotice).Last();
        Assert.Equal("fehler", notice.GetProperty("art").GetString());
        Assert.Equal("Ordner projects einmal vertrauen", notice.GetProperty("text").GetString());
        Assert.Equal(0, h.Herdr.Count("agent.prompt")); // der Prompt hätte "No, exit" gewählt
        Assert.Equal(1, h.Herdr.Count("pane.close")); // eigene Pane wird geschlossen
    }

    [Fact]
    public async Task A_Blocked_ohne_Dialog_ist_weiter_nicht_bereit()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Herdr.StartStatus = "blocked";
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        h.Time.Advance(TimeSpan.FromMinutes(3));
        await h.TickAsync();
        Assert.Contains(h.Audit.Entries, a => a.Event == "session_failed" && a.Reason == "nicht_bereit");
        Assert.DoesNotContain("vertrauen", h.Events(Topics.EventWorkflowNotice).Last().GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Nach_Vertrauen_reicht_erneutes_Senden_derselben_Datei()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Herdr.StartStatus = "blocked";
        h.Herdr.VisibleText = TrustScreen;
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        h.Time.Advance(TimeSpan.FromMinutes(3));
        await h.TickAsync();
        Assert.Equal("fehler", h.Entry("demo")!.Status);

        h.Herdr.StartStatus = "idle";
        h.Herdr.VisibleText = "Claude Code";
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo")); // gleiche Datei, Status fehler → erlaubt
        h.Time.Advance(TimeSpan.FromMinutes(3));
        await h.TickAsync();
        Assert.Equal("pruefung", h.Entry("demo")!.Status);
    }

    // ---- B ----

    [Fact]
    public async Task B_Dieselbe_Datei_erneut_in_Downloads_raeumt_nichts_ab_und_startet_nichts()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var nonce = await h.ReadyAsync("demo");
        var received = h.Audit.Entries.Count(a => a.Event == "briefing_received");

        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo")); // identischer Inhalt

        Assert.Equal(received, h.Audit.Entries.Count(a => a.Event == "briefing_received"));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "duplikat");
        Assert.Empty(h.Events(Topics.EventBriefingResolved)); // kein verworfen → HA-Push bleibt
        Assert.Equal("zur_entscheidung", h.Entry("demo")!.Status);
        Assert.False(Directory.Exists(Path.Combine(h.ProjectDir("demo"), "alt")));
        Assert.Equal("ok", (await h.DecideAsync("demo", nonce, "ablehnen"))!.Result); // Nonce gilt weiter
    }

    [Fact]
    public async Task B_Dieselbe_gesperrte_Datei_erzeugt_kein_zweites_session_skipped_und_kein_verworfen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var ip = "10.9" + ".8.7";
        string Text() => WorkflowHarness.Briefing("secret", t => t + "\nServer " + ip + "\n");
        await h.DropAsync("briefing-secret.md", Text());
        await h.DropAsync("briefing-secret.md", Text());
        Assert.Single(h.Audit.Entries, a => a.Event == "session_skipped");
        Assert.Single(h.Events(Topics.EventBriefingReady));
        Assert.Empty(h.Events(Topics.EventBriefingResolved));
    }

    [Fact]
    public async Task B_Geaenderte_Datei_gleicher_id_ersetzt_weiterhin()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.ReadyAsync("demo");
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo", t => t + "\nNeu.\n"));
        Assert.Equal("verworfen", h.Events(Topics.EventBriefingResolved).Single().GetProperty("outcome").GetString());
        Assert.Equal("warteschlange", h.Entry("demo")!.Status);
    }

    [Fact]
    public async Task B_Archiv_und_Projektordner_werden_nie_als_Eingang_gelesen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        var received = h.Audit.Entries.Count(a => a.Event == "briefing_received");
        for (var i = 0; i < 5; i++)
        {
            h.Time.Advance(TimeSpan.FromSeconds(40));
            await h.Service.ScanAsync(CancellationToken.None);
        }

        Assert.Equal(received, h.Audit.Entries.Count(a => a.Event == "briefing_received"));
        Assert.Single(Directory.GetFiles(Path.Combine(h.Root, "eingang"), "*briefing-demo.md"));
    }

    [Fact]
    public async Task B_Audit_nennt_Dateiname_und_Zeit_der_Quelle_fuer_die_Nachverfolgung()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        var summary = h.Audit.Entries.Single(a => a.Event == "briefing_received").Summary!;
        Assert.Contains("datei=briefing-demo.md", summary, StringComparison.Ordinal);
        Assert.Contains("quelle_mtime=", summary, StringComparison.Ordinal);
    }
}
