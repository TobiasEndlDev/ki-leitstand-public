using System.Text;
using System.Text.Json;
using HerdrBridge.Commands;
using Xunit;

namespace HerdrBridge.Tests;

/// <summary>workflow-v1 1.1: M-2 (Grenzen), M-3 (gesperrt, Ausgabe-Scan), N-3 (id-Muster).</summary>
public sealed class WorkflowRound2Tests
{
    /// <summary>Interne Adresse, zur Laufzeit zusammengesetzt (Secret-Scan des Repos).</summary>
    private static string InternalIp => "10.9" + ".8.7";

    private static string Blocked(string id) => WorkflowHarness.Briefing(id, t => t + "\nServer " + InternalIp + " erreichbar.\n");

    // ---- M-2 ----

    [Fact]
    public async Task M2_Hoechstens_5_Uebernahmen_je_Stunde()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        for (var i = 1; i <= 5; i++)
        {
            await h.DropAsync($"briefing-s{i}.md", Blocked($"s{i}"));
            Assert.NotNull(h.Entry($"s{i}"));
        }

        await h.DropAsync("briefing-s6.md", Blocked("s6"));
        Assert.Null(h.Entry("s6"));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "limit");
        Assert.Single(Directory.GetFiles(Path.Combine(h.Root, "eingang", ".abgelehnt"), "*briefing-s6.md"));

        h.Time.Advance(TimeSpan.FromMinutes(61)); // rollend: danach wieder möglich
        await h.DropAsync("briefing-s7.md", Blocked("s7"));
        Assert.NotNull(h.Entry("s7"));
    }

    [Fact]
    public async Task M2_Hoechstens_20_Uebernahmen_je_Tag_UTC()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        for (var i = 1; i <= 20; i++)
        {
            await h.DropAsync($"briefing-t{i}.md", Blocked($"t{i}"));
            Assert.NotNull(h.Entry($"t{i}"));
            h.Time.Advance(TimeSpan.FromMinutes(30)); // 12:00 bis 22:00, stets unter 5 je Stunde
        }

        await h.DropAsync("briefing-t21.md", Blocked("t21"));
        Assert.Null(h.Entry("t21"));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "limit");
        h.Time.Advance(TimeSpan.FromHours(3)); // nächster UTC-Tag
        await h.DropAsync("briefing-t22.md", Blocked("t22"));
        Assert.NotNull(h.Entry("t22"));
    }

    [Fact]
    public async Task M2_Hoechstens_3_in_der_Warteschlange_und_Ersetzen_zaehlt_nicht()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        foreach (var id in new[] { "w1", "w2", "w3" })
        {
            await h.DropAsync($"briefing-{id}.md", WorkflowHarness.Briefing(id));
        }

        await h.DropAsync("briefing-w4.md", WorkflowHarness.Briefing("w4"));
        Assert.Null(h.Entry("w4"));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "limit");
        await h.DropAsync("briefing-w2.md", WorkflowHarness.Briefing("w2", t => t + "\nNeu.\n")); // Ersetzen eines wartenden: erlaubt
        Assert.Equal(3, h.Service.Snapshot().Count(e => e.Status == "warteschlange"));
    }

    [Fact]
    public async Task M2_Abgelehnte_Dateien_zaehlen_nicht()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        for (var i = 0; i < 8; i++)
        {
            await h.DropAsync($"briefing-bad{i}.md", "kein Kopf");
        }

        await h.DropAsync("briefing-ok.md", Blocked("ok"));
        Assert.NotNull(h.Entry("ok"));
    }

    [Fact]
    public async Task M2_Zaehler_ueberlebt_den_Neustart()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        for (var i = 1; i <= 5; i++)
        {
            await h.DropAsync($"briefing-r{i}.md", Blocked($"r{i}"));
        }

        var second = new HerdrBridge.Workflow.WorkflowService(h.Config, h.Client, h.Hub, h.Audit, h.Time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<HerdrBridge.Workflow.WorkflowService>.Instance, HerdrBridge.SecretGuard.SecretPatterns.Defaults);
        await second.InitializeAsync(CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(h.Downloads, "briefing-r6.md"), Blocked("r6"));
        await second.ScanAsync(CancellationToken.None);
        h.Time.Advance(TimeSpan.FromSeconds(6));
        await second.ScanAsync(CancellationToken.None);
        Assert.DoesNotContain(second.Snapshot(), e => e.Id == "r6");
    }

    // ---- M-3 ----

    [Fact]
    public async Task M3_Interne_Adresse_im_Briefing_startet_keine_Sitzung_und_ist_gesperrt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", Blocked("demo"));
        h.Time.Advance(TimeSpan.FromMinutes(5));
        await h.TickAsync();

        var e = h.Entry("demo")!;
        Assert.Equal("zur_entscheidung", e.Status);
        Assert.Equal("gesperrt", e.Ergebnis);
        Assert.Equal("rot", e.AmpelWirksam);
        Assert.False(e.AnnehmenErlaubt);
        Assert.NotEmpty(e.Befunde);
        Assert.EndsWith("enthält Secret/interne Adresse – bitte maskieren und neu senden", e.PushText, StringComparison.Ordinal);
        Assert.All(h.Herdr.Methods, m => Assert.Equal("session.snapshot", m)); // keine Pane, kein Agent
        var ready = h.Events(Topics.EventBriefingReady).Single();
        Assert.False(ready.GetProperty("annehmen_erlaubt").GetBoolean());
        Assert.True(ready.GetProperty("nonce").GetString()!.Length >= 22);
        var skipped = h.Audit.Entries.Single(a => a.Event == "session_skipped");
        Assert.Contains("C_ip", skipped.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(InternalIp, skipped.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(InternalIp, string.Join(' ', e.Befunde), StringComparison.Ordinal); // nur Orte, kein Zitat
        Assert.Equal("not_allowed", (await h.DecideAsync("demo", ready.GetProperty("nonce").GetString()!, "annehmen"))!.Reason);
        Assert.Equal("ok", (await h.DecideAsync("demo", ready.GetProperty("nonce").GetString()!, "ablehnen"))!.Result);
    }

    [Theory]
    [InlineData("host", "Zugriff auf nas.fritz.box nötig")]
    [InlineData("mac", "MAC aa:bb:cc:dd:ee:ff")]
    [InlineData("secret", "pass" + "word: Abcdefgh12345678")]
    public async Task M3_Auch_Host_Mac_und_Secret_sperren(string id, string zeile)
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync($"briefing-{id}.md", WorkflowHarness.Briefing(id, t => t + "\n" + zeile + "\n"));
        Assert.Equal("gesperrt", h.Entry(id)!.Ergebnis);
        Assert.Equal(0, h.Herdr.Count("pane.split"));
    }

    [Fact]
    public async Task M3_Ausgabe_Scan_ersetzt_Push_und_leert_Befunde()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.StartAsync("demo");
        await h.WriteDoneAsync("demo", raw: JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["v"] = 1, ["ereignis"] = "briefing_neu", ["id"] = "demo", ["ergebnis"] = "fertig", ["ampel"] = "gruen",
            ["push_text"] = "Alles gut", ["befunde"] = new[] { "Server " + InternalIp + " gefunden", "zweiter Befund" }, ["plan"] = true,
            ["ts"] = "2026-11-03T12:10:00Z",
        }));
        await h.TickAsync();
        var e = h.Entry("demo")!;
        Assert.EndsWith("Prüfbericht enthielt Secret/interne Adresse – entfernt", e.PushText, StringComparison.Ordinal);
        Assert.Empty(e.Befunde);
        Assert.NotEqual("gruen", e.AmpelWirksam);
        Assert.DoesNotContain(InternalIp, h.Sink.Messages.Last(m => m.Topic == Topics.EventBriefingReady).Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(InternalIp, h.Sink.Messages.Last(m => m.Topic == Topics.StateWorkflow).Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task M3_Sauberer_Ausgabetext_bleibt_unveraendert()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var nonce = await h.ReadyAsync("demo");
        Assert.Equal("Demo · gruen", h.Entry("demo")!.PushText);
        Assert.Equal(["Befund 1"], h.Entry("demo")!.Befunde);
        Assert.True(nonce.Length >= 22);
    }

    // ---- N-3 ----

    [Fact]
    public async Task N3_Id_mit_fuehrendem_Bindestrich_wird_im_Eingang_abgelehnt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing--x.md", WorkflowHarness.Briefing("demo")); // Dateiname passt nicht → unangetastet
        Assert.True(File.Exists(Path.Combine(h.Downloads, "briefing--x.md")));
        await h.DropAsync("briefing-ok.md", WorkflowHarness.Briefing("-demo", null));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "id");
    }

    [Fact]
    public async Task N3_Kommando_Schema_lehnt_fuehrenden_Bindestrich_ab()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var close = await h.CommandAsync("session_close", new() { ["id"] = "-x" });
        Assert.Equal("schema", close!.Reason);
        var decide = await h.DecideAsync("-x", new string('A', 22), "annehmen");
        Assert.Equal("schema", decide!.Reason);
        Assert.Equal("unknown_target", (await h.CommandAsync("session_close", new() { ["id"] = "x-" }))!.Reason); // gültig, nur unbekannt
    }
}
