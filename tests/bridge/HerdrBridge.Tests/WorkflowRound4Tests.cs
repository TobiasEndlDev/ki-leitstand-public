using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace HerdrBridge.Tests;

/// <summary>Review-Nachprüfung: M-4, N-9, N-10.</summary>
public sealed class WorkflowRound4Tests
{
    private static string Ip => "10.9" + ".8.7";

    private static void Cmd(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + args) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit(10000);
        Assert.Equal(0, p.ExitCode);
    }

    // ---- M-4 ----

    [Fact]
    public async Task M4_IP_im_Titel_erscheint_nirgends_nur_die_id()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo", t => t.Replace("title: \"Briefing-Workflow", "title: \"Server " + Ip + " Briefing-Workflow", StringComparison.Ordinal)));

        var e = h.Entry("demo")!;
        Assert.Equal("gesperrt", e.Ergebnis);
        Assert.Equal("demo", e.Title);
        Assert.StartsWith("demo · ", e.PushText, StringComparison.Ordinal);
        foreach (var m in h.Sink.Messages)
        {
            Assert.DoesNotContain(Ip, m.Payload, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Ip, File.ReadAllText(Path.Combine(h.ProjectDir("demo"), "vorpruefung.json")), StringComparison.Ordinal);
        Assert.DoesNotContain(Ip, File.ReadAllText(Path.Combine(h.Data, "state.json")), StringComparison.Ordinal);
        Assert.DoesNotContain(h.Audit.Entries, a => (a.Summary ?? "").Contains(Ip, StringComparison.Ordinal));
    }

    [Fact]
    public async Task M4_Token_im_Titel_wird_ersetzt_auch_wenn_nur_der_Titel_betroffen_ist()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var token = "gh" + "p_" + new string('A', 36);
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo", t => t.Replace("title: \"Briefing-Workflow", "title: \"" + token + " Briefing-Workflow", StringComparison.Ordinal)));
        var e = h.Entry("demo")!;
        Assert.Equal("demo", e.Title);
        foreach (var m in h.Sink.Messages)
        {
            Assert.DoesNotContain(token, m.Payload, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task M4_Harmloser_Titel_bleibt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        Assert.StartsWith("Briefing-Workflow", h.Entry("demo")!.Title, StringComparison.Ordinal);
    }

    // ---- N-9 ----

    [Fact]
    public async Task N9_Junction_wird_vor_verworfen_geprueft_der_alte_Eintrag_bleibt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var nonce = await h.ReadyAsync("demo");
        var elsewhere = Path.Combine(h.Dir, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.Delete(h.ProjectDir("demo"), recursive: true);
        Cmd($"mklink /J \"{h.ProjectDir("demo")}\" \"{elsewhere}\"");

        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo", t => t + "\nAndere Fassung.\n")); // nicht identisch (sonst duplikat)
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "link");
        Assert.Empty(h.Events(Topics.EventBriefingResolved)); // nichts verworfen
        Assert.Equal("zur_entscheidung", h.Entry("demo")!.Status);
        Assert.Equal("ok", (await h.DecideAsync("demo", nonce, "ablehnen"))!.Result); // Nonce gilt weiter
        Directory.Delete(h.ProjectDir("demo"));
    }

    [Fact]
    public async Task N9_IO_Fehler_nach_den_Pruefungen_laesst_keine_alte_Ampel_weiterleben()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        Assert.Equal("warteschlange", h.Entry("demo")!.Status);

        Directory.Delete(Path.Combine(h.Root, "eingang"), recursive: true);
        await File.WriteAllTextAsync(Path.Combine(h.Root, "eingang"), "blockiert"); // Archivordner nicht anlegbar
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo", t => t + "\nNeu.\n"));

        Assert.Null(h.Entry("demo")); // alter Eintrag samt Ampel ist weg
        Assert.True(File.Exists(Path.Combine(h.Downloads, "briefing-demo.md"))); // Datei bleibt für einen neuen Versuch liegen
    }

    // ---- N-10 ----

    [Fact]
    public async Task N10_Pane_mit_anderem_Arbeitsordner_wird_nicht_geschlossen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Working = true;
        await h.StartAsync("demo");
        var pane = h.PaneOf("demo");
        Assert.Equal(Path.Combine(h.Root, "projects", "demo"), h.Herdr.Cwds[pane]);

        h.Herdr.Cwds[pane] = Path.Combine(h.Root, "projects", "anderes");
        h.Time.Advance(TimeSpan.FromMinutes(130));
        await h.TickAsync();
        Assert.Equal(0, h.Herdr.Count("pane.close"));
        Assert.Equal("abgebrochen", h.Entry("demo")!.Ergebnis);
    }

    [Fact]
    public async Task N10_Eigener_Arbeitsordner_gilt_auch_mit_abweichender_Schreibweise()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Working = true;
        await h.StartAsync("demo");
        h.Herdr.Cwds[h.PaneOf("demo")] = (Path.Combine(h.Root, "projects", "demo") + "\\").ToUpperInvariant();
        h.Time.Advance(TimeSpan.FromMinutes(130));
        await h.TickAsync();
        Assert.Equal(1, h.Herdr.Count("pane.close"));
    }
}
