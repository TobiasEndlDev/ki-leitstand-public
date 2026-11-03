using System.Text;
using System.Text.Json;
using HerdrBridge.Commands;
using HerdrBridge.Rules;
using HerdrBridge.SecretGuard;
using HerdrBridge.Workflow;
using Xunit;

namespace HerdrBridge.Tests;

/// <summary>Eingang (workflow-v1 §3).</summary>
public sealed class WorkflowIntakeTests
{
    [Fact]
    public async Task Gueltiges_Briefing_wird_uebernommen_und_vorgeprueft()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));

        Assert.Empty(Directory.GetFiles(h.Downloads));
        Assert.Single(Directory.GetFiles(Path.Combine(h.Root, "eingang"), "*-briefing-demo.md"));
        Assert.True(File.Exists(Path.Combine(h.ProjectDir("demo"), "briefing.md")));
        using var vor = JsonDocument.Parse(File.ReadAllText(Path.Combine(h.ProjectDir("demo"), "vorpruefung.json")));
        Assert.Equal("gelb", vor.RootElement.GetProperty("ampel").GetString());
        var e = h.Entry("demo")!;
        Assert.Equal("warteschlange", e.Status);
        Assert.Equal("gelb", e.AmpelVorpruefung);
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_received" && a.Summary!.Contains("sha256=", StringComparison.Ordinal));
        Assert.Contains(h.Audit.Entries, a => a.Event == "vorpruefung_done");
        Assert.DoesNotContain(h.Audit.Entries, a => (a.Summary ?? "").Contains("Handy", StringComparison.Ordinal)); // nie Inhalt
        Assert.All(h.Herdr.Methods, m => Assert.Equal("session.snapshot", m)); // Eingang startet nichts
    }

    [Fact]
    public async Task Fremde_und_unpassende_Namen_werden_nicht_angefasst()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        foreach (var name in new[] { "notizen.md", "briefing-demo (1).md", "briefing-.md", "briefing-demo.txt", "x-briefing-demo.md", "briefing-1demo.md", "briefing-" + new string('a', 27) + ".md" })
        {
            await h.DropAsync(name, WorkflowHarness.Briefing("demo"));
        }

        Assert.Equal(7, Directory.GetFiles(h.Downloads).Length);
        Assert.Empty(h.Service.Snapshot());
        Assert.Empty(h.Audit.Entries);
    }

    [Fact]
    public async Task Gross_Schreibende_Datei_wird_erst_nach_stabiler_Groesse_verarbeitet()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var path = Path.Combine(h.Downloads, "briefing-demo.md");
        await File.WriteAllTextAsync(path, WorkflowHarness.Briefing("demo")[..500]);
        await h.Service.ScanAsync(CancellationToken.None);
        h.Time.Advance(TimeSpan.FromSeconds(6));
        await File.WriteAllTextAsync(path, WorkflowHarness.Briefing("demo")); // Größe hat sich geändert
        await h.Service.ScanAsync(CancellationToken.None);
        Assert.True(File.Exists(path));
        h.Time.Advance(TimeSpan.FromSeconds(3)); // < 5 s seit der letzten Messung
        await h.Service.ScanAsync(CancellationToken.None);
        Assert.True(File.Exists(path));
        h.Time.Advance(TimeSpan.FromSeconds(3));
        await h.Service.ScanAsync(CancellationToken.None);
        Assert.False(File.Exists(path));
        Assert.NotNull(h.Entry("demo"));
    }

    public static TheoryData<string, string, string> Rejections()
    {
        var good = WorkflowHarness.Briefing("demo");
        return new TheoryData<string, string, string>
        {
            { "gross", "briefing-gross.md", good + new string('x', 201 * 1024) },
            { "kopf", "briefing-k1.md", "kein Kopf\n" + good },
            { "kopf", "briefing-k2.md", good.Replace("\n---\n", "\n", StringComparison.Ordinal) },
            { "kopf", "briefing-k3.md", "---\nid: [kaputt\n---\ntext" },
            { "kopf", "briefing-k4.md", "---\nid: a\nid: b\nbriefing: 1\n---\ntext" },
            { "version", "briefing-v.md", good.Replace("briefing: 1", "briefing: 2", StringComparison.Ordinal) },
            { "id", "briefing-i1.md", good.Replace("id: demo", "id: Gross_Id", StringComparison.Ordinal) },
            { "id", "briefing-i2.md", "---\nbriefing: 1\n---\ntext" },
        };
    }

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task Ablehnung_verschiebt_nach_abgelehnt_und_meldet(string reason, string name, string content)
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync(name, content);

        Assert.False(File.Exists(Path.Combine(h.Downloads, name)));
        Assert.Single(Directory.GetFiles(Path.Combine(h.Root, "eingang", ".abgelehnt"), "*" + name));
        Assert.Empty(h.Service.Snapshot());
        Assert.False(Directory.Exists(Path.Combine(h.Root, "projects", "demo")));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == reason);
        var notice = h.Events(Topics.EventWorkflowNotice).Single();
        Assert.Equal("eingang_abgelehnt", notice.GetProperty("art").GetString());
        Assert.Equal(JsonValueKind.Null, notice.GetProperty("id").ValueKind);
        Assert.Contains(name, notice.GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4000, '[')]
    [InlineData(8000, '[')]
    [InlineData(4000, '{')]
    public async Task Tief_verschachtelter_Kopf_wird_abgelehnt_ohne_Absturz(int tiefe, char klammer)
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-tief.md", "---\nbriefing: 1\nid: tief\nx: " + new string(klammer, tiefe) + "\n---\ntext");
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "kopf");
    }

    [Theory]
    [InlineData("? - ")]
    [InlineData("- ? ")]
    public async Task Verschachtelte_Indikatoren_1900_Ebenen_im_Kopf_werden_abgelehnt(string einheit)
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-tief.md", "---\nbriefing: 1\nid: tief\nx: " + string.Concat(Enumerable.Repeat(einheit, 1900)) + "\n---\ntext");
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "kopf");
    }

    [Fact]
    public async Task Tief_verschachtelte_Sequenz_im_Kopf_wird_abgelehnt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-tief.md", "---\nbriefing: 1\nid: tief\nx: " + string.Concat(Enumerable.Repeat("- ", 3000)) + "\n---\ntext");
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "kopf");
    }

    [Fact]
    public async Task Ungueltiges_UTF8_wird_abgelehnt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-bad.md", new byte[] { 0x2D, 0x2D, 0x2D, 0x0A, 0xFF, 0xFE, 0x80 });
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "utf8");
    }

    [Fact]
    public async Task BOM_ist_erlaubt()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(WorkflowHarness.Briefing("demo"))).ToArray());
        Assert.NotNull(h.Entry("demo"));
    }

    [Fact]
    public async Task Registrierte_oder_angenommene_id_ist_vergeben()
    {
        await using var h = new WorkflowHarness(register: "v: 0\nprojekte:\n  - {id: bekannt, repo: r, workspace: w, ports: []}\n");
        await h.InitAsync();
        await h.DropAsync("briefing-bekannt.md", WorkflowHarness.Briefing("bekannt"));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "id_vergeben");
        Assert.Null(h.Entry("bekannt"));

        var nonce = await h.ReadyAsync("neu");
        await h.DecideAsync("neu", nonce, "annehmen");
        await h.DropAsync("briefing-neu.md", WorkflowHarness.Briefing("neu"));
        Assert.Equal(2, h.Audit.Entries.Count(a => a.Event == "briefing_rejected" && a.Reason == "id_vergeben"));
        Assert.Equal("angenommen", h.Entry("neu")!.Status);
    }

    [Fact]
    public async Task Laufende_Pruefung_nimmt_kein_neues_Briefing_derselben_id()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.StartAsync("demo");
        Assert.Equal("pruefung", h.Entry("demo")!.Status);
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_rejected" && a.Reason == "in_pruefung");
        Assert.Equal("pruefung", h.Entry("demo")!.Status);
    }

    [Fact]
    public async Task Offene_Entscheidung_wird_verworfen_und_Inhalt_nach_alt_verschoben()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.ReadyAsync("demo");
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo", t => t + "\nNeu.\n"));

        Assert.Equal("verworfen", h.Events(Topics.EventBriefingResolved).Single().GetProperty("outcome").GetString());
        Assert.Equal("warteschlange", h.Entry("demo")!.Status);
        var alt = Directory.GetDirectories(Path.Combine(h.ProjectDir("demo"), "alt")).Single();
        Assert.True(File.Exists(Path.Combine(alt, "session-done.json")));
        Assert.False(File.Exists(Path.Combine(h.ProjectDir("demo"), "session-done.json")));
    }
}

/// <summary>Sitzungen (workflow-v1 §5).</summary>
public sealed class WorkflowSessionTests
{
    [Fact]
    public async Task Start_in_fester_Abfolge_mit_genau_den_Argumenten()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.StartAsync("demo");

        var calls = h.Herdr.Calls.Where(c => c.Method != "session.snapshot" && c.Method != "agent.get").ToList();
        Assert.Equal(["workspace.create", "pane.split", "agent.start", "agent.read", "agent.prompt"], calls.Select(c => c.Method));
        var create = JsonDocument.Parse(calls[0].Params).RootElement;
        Assert.Equal("workflow", create.GetProperty("label").GetString());
        Assert.Equal(h.Root, create.GetProperty("cwd").GetString());
        Assert.False(create.GetProperty("focus").GetBoolean());
        var split = JsonDocument.Parse(calls[1].Params).RootElement;
        Assert.Equal(Path.Combine(h.Root, "projects", "demo"), split.GetProperty("cwd").GetString());
        Assert.Equal("false", split.GetProperty("env").GetProperty("ENABLE_CLAUDEAI_MCP_SERVERS").GetString());
        var start = JsonDocument.Parse(calls[2].Params).RootElement;
        Assert.Equal("demo-koord", start.GetProperty("name").GetString());
        Assert.Equal("claude", start.GetProperty("kind").GetString());
        Assert.Equal(
            ["--model", "opus", "--remote-control", "demo-koord", "--settings", Path.Combine(h.Root, "config", "annahme-settings.json"),
                "--strict-mcp-config", "--tools", "Read,Write,Edit,Glob,Grep"],
            start.GetProperty("args").EnumerateArray().Select(a => a.GetString()));
        var prompt = JsonDocument.Parse(calls[4].Params).RootElement;
        Assert.Equal(WorkflowHarness.PromptTemplate.Replace("{{id}}", "demo", StringComparison.Ordinal), prompt.GetProperty("text").GetString());
        Assert.True(File.Exists(Path.Combine(h.ProjectDir("demo"), "briefing-checkliste.md")));
        Assert.Equal("pruefung", h.Entry("demo")!.Status);
        Assert.Contains(h.Audit.Entries, a => a.Event == "session_started");
    }

    [Fact]
    public async Task Vorhandener_Workflow_Workspace_wird_wiederverwendet()
    {
        await using var h = new WorkflowHarness();
        h.Herdr.Workspaces.Add(("w7", "workflow"));
        await h.InitAsync();
        await h.StartAsync("demo");
        Assert.Equal(0, h.Herdr.Count("workspace.create"));
        Assert.StartsWith("w7:", h.PaneOf("demo"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Entprellung_2_min()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        h.Time.Advance(TimeSpan.FromSeconds(60));
        await h.TickAsync();
        Assert.Equal("warteschlange", h.Entry("demo")!.Status);
        Assert.Equal(0, h.Herdr.Count("pane.split"));
        h.Time.Advance(TimeSpan.FromSeconds(70));
        await h.TickAsync();
        Assert.Equal("pruefung", h.Entry("demo")!.Status);
    }

    [Fact]
    public async Task Neueres_Briefing_ersetzt_ein_wartendes()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        var first = h.Entry("demo")!.Sha256;
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo", t => t + "\nZweite Fassung.\n"));
        var list = h.Service.Snapshot();
        Assert.Single(list);
        Assert.NotEqual(first, list[0].Sha256);
        Assert.Equal("warteschlange", list[0].Status);
        Assert.Equal(0, h.Herdr.Count("pane.split"));
    }

    [Fact]
    public async Task Global_hoechstens_2_Sitzungen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        foreach (var id in new[] { "a1", "a2", "a3" })
        {
            await h.DropAsync($"briefing-{id}.md", WorkflowHarness.Briefing(id));
        }

        h.Time.Advance(TimeSpan.FromMinutes(3));
        await h.TickAsync();
        Assert.Equal(2, h.Service.Snapshot().Count(e => e.Status == "pruefung"));
        Assert.Equal(1, h.Service.Snapshot().Count(e => e.Status == "warteschlange"));
        Assert.Equal(2, h.State().GetProperty("sessions_running").GetInt32());
        Assert.Equal(1, h.State().GetProperty("sessions_waiting").GetInt32());

        // Eine endet → die dritte rückt nach.
        await h.WriteDoneAsync("a1");
        await h.TickAsync();
        Assert.Equal("pruefung", h.Entry("a3")!.Status);
    }

    [Fact]
    public async Task Fehlschlag_eines_Schritts_ist_Status_fehler_und_schliesst_die_eigene_Pane()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Herdr.StartStatus = "working"; // wird nie bereit
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        h.Time.Advance(TimeSpan.FromMinutes(3));
        var tick = Task.Run(() => h.TickAsync());
        while (!tick.IsCompleted)
        {
            h.Time.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(1);
        }

        await tick;
        Assert.Equal("fehler", h.Entry("demo")!.Status);
        Assert.Equal(1, h.Herdr.Count("pane.close"));
        Assert.Equal(0, h.Herdr.Count("agent.prompt"));
        Assert.Contains(h.Audit.Entries, a => a.Event == "session_failed");
        Assert.Equal("fehler", h.Events(Topics.EventWorkflowNotice).Last().GetProperty("art").GetString());
    }

    [Fact]
    public async Task Fehlende_feste_Dateien_schalten_den_Start_ab()
    {
        await using var h = new WorkflowHarness();
        File.Delete(Path.Combine(h.Data, "prompts", "briefing_neu.md"));
        await h.InitAsync();
        await h.DropAsync("briefing-demo.md", WorkflowHarness.Briefing("demo"));
        h.Time.Advance(TimeSpan.FromMinutes(3));
        await h.TickAsync();
        Assert.Equal("fehler", h.Entry("demo")!.Status);
        Assert.Equal(0, h.Herdr.Count("pane.split"));
    }

    [Fact]
    public async Task Zeitlimit_45_min_genau_ein_Esc_und_nach_120_min_Pane_schliessen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Working = true;
        await h.StartAsync("demo");
        var pane = h.PaneOf("demo");

        h.Time.Advance(TimeSpan.FromMinutes(44));
        await h.TickAsync();
        Assert.Equal(0, h.Herdr.Count("agent.send_keys"));

        h.Time.Advance(TimeSpan.FromMinutes(2));
        await h.TickAsync();
        await h.TickAsync();
        Assert.Equal(1, h.Herdr.Count("agent.send_keys"));
        Assert.Contains("\"esc\"", h.Herdr.Calls.Single(c => c.Method == "agent.send_keys").Params, StringComparison.Ordinal);
        Assert.Contains(pane, h.Herdr.Calls.Single(c => c.Method == "agent.send_keys").Params, StringComparison.Ordinal);
        var e = h.Entry("demo")!;
        Assert.Equal("pruefung", e.Status);
        Assert.True(e.Zeitlimit);
        Assert.Equal("zeitlimit", h.Events(Topics.EventWorkflowNotice).Last().GetProperty("art").GetString());
        Assert.Contains(h.Audit.Entries, a => a.Event == "session_timeout");
        Assert.Equal(0, h.Herdr.Count("pane.close"));

        h.Time.Advance(TimeSpan.FromMinutes(75)); // insgesamt > 120
        await h.TickAsync();
        Assert.Equal(1, h.Herdr.Count("pane.close"));
        Assert.Contains(pane, h.Herdr.Calls.Single(c => c.Method == "pane.close").Params, StringComparison.Ordinal);
        e = h.Entry("demo")!;
        Assert.Equal("zur_entscheidung", e.Status);
        Assert.Equal("zeitlimit", e.Ergebnis);
        Assert.False(e.AnnehmenErlaubt);
        var ready = h.Events(Topics.EventBriefingReady).Single();
        Assert.False(ready.GetProperty("annehmen_erlaubt").GetBoolean());
    }

    [Fact]
    public async Task Session_done_nach_dem_Zeitlimit_wird_noch_angenommen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Working = true;
        await h.StartAsync("demo");
        h.Time.Advance(TimeSpan.FromMinutes(50));
        await h.TickAsync();
        h.Herdr.Agents[h.PaneOf("demo")] = "idle";
        await h.WriteDoneAsync("demo");
        await h.TickAsync();
        Assert.Equal("fertig", h.Entry("demo")!.Ergebnis);
    }

    [Fact]
    public async Task Pane_verschwunden_ist_abgebrochen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.StartAsync("demo");
        h.Herdr.Panes.Remove(h.PaneOf("demo"));
        await h.TickAsync();
        var e = h.Entry("demo")!;
        Assert.Equal("zur_entscheidung", e.Status);
        Assert.Equal("abgebrochen", e.Ergebnis);
        Assert.False(e.AnnehmenErlaubt);
        Assert.Equal(0, h.Herdr.Count("pane.close"));
    }

    [Fact]
    public async Task Fertig_schliesst_die_Pane_und_meldet_briefing_ready_mit_Nonce()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var nonce = await h.ReadyAsync("demo", ampel: "gruen");
        Assert.True(nonce.Length >= 22);
        var e = h.Entry("demo")!;
        Assert.Equal("zur_entscheidung", e.Status);
        Assert.Equal("gelb", e.AmpelWirksam); // schlechtere aus Vorprüfung (gelb) und Sitzung (grün)
        Assert.True(e.AnnehmenErlaubt);
        Assert.Equal(1, h.Herdr.Count("pane.close"));
        var ready = h.Events(Topics.EventBriefingReady).Single();
        Assert.Equal("Demo · gruen", ready.GetProperty("push_text").GetString());
        Assert.Equal("gelb", ready.GetProperty("ampel").GetString());
        Assert.Equal("gelb", ready.GetProperty("ampel_vorpruefung").GetString());
        Assert.Equal(h.Time.GetUtcNow().AddDays(7).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), ready.GetProperty("expires_at").GetString());
        // Nonce steht nur im Ereignis, nicht im retained Zustand
        Assert.DoesNotContain(nonce, h.Sink.Messages.Where(m => m.Topic == Topics.StateWorkflow).Select(m => m.Payload).Last(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ungueltiges_session_done_ist_nicht_annehmbar_und_mindestens_gelb()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.StartAsync("demo");
        await h.WriteDoneAsync("demo", raw: "{\"v\":1,\"zusatz\":true}");
        await h.TickAsync();
        var e = h.Entry("demo")!;
        Assert.Equal("ungueltig", e.Ergebnis);
        Assert.False(e.AnnehmenErlaubt);
        Assert.NotEqual("gruen", e.AmpelWirksam);
        Assert.Contains("Prüfbericht unvollständig", e.Befunde);
    }

    [Fact]
    public async Task Bereinigung_der_Ausgabe_Links_und_Steuerzeichen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.StartAsync("demo");
        await h.WriteDoneAsync("demo", raw: JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["v"] = 1, ["ereignis"] = "briefing_neu", ["id"] = "demo", ["ergebnis"] = "fertig", ["ampel"] = "gruen",
            ["push_text"] = "Gut https://boese.example/x ​ ok", ["befunde"] = Array.Empty<string>(), ["plan"] = false,
            ["ts"] = "2026-11-03T12:10:00+01:00",
        }));
        await h.TickAsync();
        Assert.Equal("Gut ok", h.Entry("demo")!.PushText);
    }

    [Fact]
    public async Task Kommando_session_close_schliesst_die_Pane_und_ist_abgebrochen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Working = true;
        await h.StartAsync("demo");
        var unknown = await h.CommandAsync("session_close", new() { ["id"] = "gibtsnicht" });
        Assert.Equal("unknown_target", unknown!.Reason);
        var ok = await h.CommandAsync("session_close", new() { ["id"] = "demo" });
        Assert.Equal("ok", ok!.Result);
        Assert.Equal(1, h.Herdr.Count("pane.close"));
        Assert.Equal("abgebrochen", h.Entry("demo")!.Ergebnis);
        Assert.Equal("zur_entscheidung", h.Entry("demo")!.Status);
        var again = await h.CommandAsync("session_close", new() { ["id"] = "demo" });
        Assert.Equal("unknown_target", again!.Reason);
    }

    [Fact]
    public async Task Neustart_der_Bridge_findet_die_Sitzung_ueber_den_Zustand_wieder()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        h.Working = true;
        await h.StartAsync("demo");
        var pane = h.PaneOf("demo");

        var second = new WorkflowService(h.Config, h.Client, h.Hub, h.Audit, h.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<WorkflowService>.Instance,
            SecretPatterns.Defaults) { PollInterval = TimeSpan.Zero };
        await second.InitializeAsync(CancellationToken.None);
        Assert.Equal(pane, second.Snapshot().Single().PaneId);
        h.Herdr.Agents[pane] = "idle";
        await h.WriteDoneAsync("demo");
        await second.TickAsync(CancellationToken.None);
        Assert.Equal("zur_entscheidung", second.Snapshot().Single().Status);
        Assert.Equal(1, h.Herdr.Count("pane.close")); // eigene Pane nach Neustart weiter erlaubt
    }
}

/// <summary>Entscheidung (workflow-v1 §7.4).</summary>
public sealed class WorkflowDecisionTests
{
    [Fact]
    public async Task Gueltig_annehmen_setzt_Status_schreibt_Kopie_und_meldet_resolved_sonst_nichts()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var nonce = await h.ReadyAsync("demo");
        var calls = h.Herdr.Calls.Count;
        var r = await h.DecideAsync("demo", nonce, "annehmen");
        Assert.Equal("ok", r!.Result);
        Assert.Equal("angenommen", h.Entry("demo")!.Status);
        Assert.Equal("angenommen", h.Events(Topics.EventBriefingResolved).Single().GetProperty("outcome").GetString());
        Assert.True(File.Exists(Path.Combine(h.ProjectDir("demo"), "entscheidung.json")));
        Assert.Contains(h.Audit.Entries, a => a.Event == "briefing_decided" && a.Outcome == "angenommen");
        Assert.Equal(calls, h.Herdr.Calls.Count); // keine Herdr-Wirkung, kein Repo, keine Agenten
        var again = await h.DecideAsync("demo", nonce, "annehmen");
        Assert.Equal("already_resolved", again!.Reason); // doppelt
    }

    [Fact]
    public async Task Ablehnen_ist_immer_moeglich()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var nonce = await h.ReadyAsync("demo", ergebnis: "abgebrochen");
        Assert.False(h.Entry("demo")!.AnnehmenErlaubt);
        Assert.Equal("ok", (await h.DecideAsync("demo", nonce, "ablehnen"))!.Result);
        Assert.Equal("abgelehnt", h.Entry("demo")!.Status);
    }

    [Fact]
    public async Task Falsche_Nonce_unbekannte_id_und_Abgelaufen()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var nonce = await h.ReadyAsync("demo");
        Assert.Equal("nonce_mismatch", (await h.DecideAsync("demo", new string('A', 22), "annehmen"))!.Reason);
        Assert.Equal("nonce_mismatch", (await h.DecideAsync("demo", nonce[..^1] + (nonce[^1] == 'A' ? 'B' : 'A'), "annehmen"))!.Reason);
        Assert.Equal("unknown_target", (await h.DecideAsync("andere", nonce, "annehmen"))!.Reason);
        Assert.Equal("zur_entscheidung", h.Entry("demo")!.Status);
        h.Time.Advance(TimeSpan.FromDays(8));
        Assert.Equal("expired", (await h.DecideAsync("demo", nonce, "annehmen"))!.Reason);
        Assert.Equal("abgelehnt", h.Entry("demo")!.Status);
        Assert.Equal("abgelaufen", h.Events(Topics.EventBriefingResolved).Single().GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Abgelaufene_Entscheidung_wird_im_Takt_beendet()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.ReadyAsync("demo");
        h.Time.Advance(TimeSpan.FromDays(8));
        await h.TickAsync();
        Assert.Equal("abgelaufen", h.Events(Topics.EventBriefingResolved).Single().GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Annehmen_bei_Rot_ist_not_allowed()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.DropAsync("briefing-rot.md", WorkflowHarness.Briefing("rot", t => t.Replace("route: gemischt", "route: cloud", StringComparison.Ordinal)));
        Assert.Equal("rot", h.Entry("rot")!.AmpelVorpruefung);
        h.Time.Advance(TimeSpan.FromMinutes(3));
        await h.TickAsync(); // auch bei Rot läuft die Sitzung (Prüfbericht für Tobias)
        await h.WriteDoneAsync("rot", ampel: "gruen");
        await h.TickAsync();
        var nonce = h.Nonce("rot");
        Assert.False(h.Events(Topics.EventBriefingReady).Single().GetProperty("annehmen_erlaubt").GetBoolean());
        Assert.Equal("not_allowed", (await h.DecideAsync("rot", nonce, "annehmen"))!.Reason);
        Assert.Equal("zur_entscheidung", h.Entry("rot")!.Status);
        Assert.Equal("ok", (await h.DecideAsync("rot", nonce, "ablehnen"))!.Result);
    }

    [Fact]
    public async Task Annehmen_bei_ungueltigem_session_done_ist_not_allowed()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.StartAsync("demo");
        await h.WriteDoneAsync("demo", raw: "kein json");
        await h.TickAsync();
        Assert.Equal("not_allowed", (await h.DecideAsync("demo", h.Nonce("demo"), "annehmen"))!.Reason);
    }

    [Fact]
    public async Task Sitzung_die_Kopien_ueberschreibt_aendert_den_Bridge_Zustand_nicht()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        var nonce = await h.ReadyAsync("demo", ergebnis: "abgebrochen"); // nicht annehmbar
        var dir = h.ProjectDir("demo");
        await File.WriteAllTextAsync(Path.Combine(dir, "vorpruefung.json"), "{\"ampel\":\"gruen\",\"punkte\":[]}");
        await File.WriteAllTextAsync(Path.Combine(dir, "entscheidung.json"), "{\"entscheidung\":\"angenommen\"}");
        await File.WriteAllTextAsync(Path.Combine(dir, "session-done.json"), "{\"ergebnis\":\"fertig\",\"ampel\":\"gruen\"}");
        await h.TickAsync();
        await h.Service.FlushAsync(CancellationToken.None, force: true);

        var e = h.Entry("demo")!;
        Assert.Equal("zur_entscheidung", e.Status);
        Assert.Equal("gelb", e.AmpelVorpruefung);
        Assert.False(e.AnnehmenErlaubt);
        Assert.Equal("gelb", h.State().GetProperty("briefings")[0].GetProperty("ampel_vorpruefung").GetString());
        Assert.Equal("not_allowed", (await h.DecideAsync("demo", nonce, "annehmen"))!.Reason);
    }
}

/// <summary>Ausgeschaltet und MQTT-Form.</summary>
public sealed class WorkflowOffAndMqttTests
{
    [Fact]
    public async Task Ausgeschaltet_kein_Beobachter_keine_Herdr_Aufrufe_Kommandos_not_enabled()
    {
        await using var h = new WorkflowHarness(enabled: false);
        await h.InitAsync();
        var path = Path.Combine(h.Downloads, "briefing-demo.md");
        await File.WriteAllTextAsync(path, WorkflowHarness.Briefing("demo"));
        await h.Service.ScanAsync(CancellationToken.None);
        h.Time.Advance(TimeSpan.FromMinutes(10));
        await h.Service.ScanAsync(CancellationToken.None);
        await h.TickAsync();

        Assert.True(File.Exists(path));
        Assert.Empty(h.Herdr.Calls);
        Assert.Empty(h.Service.Snapshot());
        Assert.DoesNotContain(h.Sink.Messages, m => m.Topic == Topics.StateWorkflow);
        Assert.Null(h.Client.Workflow);
        Assert.Equal("not_enabled", (await h.DecideAsync("demo", new string('A', 22), "annehmen"))!.Reason);
        Assert.Equal("not_enabled", (await h.CommandAsync("session_close", new() { ["id"] = "demo" }))!.Reason);
        Assert.False(Directory.Exists(Path.Combine(h.Root, "eingang")));
    }

    [Fact]
    public async Task Zustand_hat_das_Format_und_die_Discovery_den_Sensor()
    {
        await using var h = new WorkflowHarness();
        await h.InitAsync();
        await h.ReadyAsync("demo");
        var state = h.State();
        Assert.Equal(1, state.GetProperty("v").GetInt32());
        Assert.True(state.GetProperty("enabled").GetBoolean());
        var b = state.GetProperty("briefings")[0];
        Assert.Equal("zur_entscheidung", b.GetProperty("status").GetString());
        Assert.True(b.GetProperty("annehmen_erlaubt").GetBoolean());
        Assert.True(b.GetProperty("vorpruefung").GetArrayLength() <= 8);
        Assert.All(b.GetProperty("vorpruefung").EnumerateArray(), p => Assert.Contains(p.GetProperty("stufe").GetString(), new[] { "fehler", "hinweis" }));
        Assert.True(h.Sink.Messages.Last(m => m.Topic == Topics.StateWorkflow).Payload.Length <= 16 * 1024);
        Assert.Contains(h.Sink.Messages, m => m.Topic.Contains("workflow_briefings", StringComparison.Ordinal) && m.Topic.EndsWith("/config", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(h.Data, "state.json")));
    }
}

/// <summary>Muster dürfen nicht überschießen; Testbriefings des Werkzeug-Entwicklers.</summary>
public sealed class WorkflowPreCheckDataTests
{
    private static string? FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (Directory.Exists(Path.Combine(d.FullName, "workflow")) && Directory.Exists(Path.Combine(d.FullName, "contracts")))
            {
                return d.FullName;
            }
        }

        return null;
    }

    /// <summary>Das Register der Vorlage <c>workflow/templates/projects.v0.yaml</c> (Ports, HA-Sperre) – wie in der Produktion.</summary>
    private static ProjectRegister Register() =>
        ProjectRegister.Parse(File.ReadAllText(Path.Combine(FindRepoRoot()!, "workflow", "templates", "projects.v0.yaml")))!;

    private static PreCheckResult Run(string text) => PreCheck.Run(new PreCheckInput(text,
        Register(), [],
        t => SecretPatterns.Scan(t, SecretPatterns.Defaults).Count > 0, DateTimeOffset.UnixEpoch, "x"));

    [Fact]
    public void Briefing_workflow_hat_keine_Fehler_und_keine_starke_Injection()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "workflow", "briefing-workflow.md"));
        var r = Run(text);
        Assert.DoesNotContain(r.Punkte, p => p.Stufe == "fehler");
        Assert.DoesNotContain(r.Punkte, p => p.Code is "C_injection" or "C_unsichtbar");
    }

    public sealed class DatenFactAttribute : FactAttribute
    {
        public DatenFactAttribute()
        {
            var root = FindRepoRoot();
            if (root is null || !File.Exists(Path.Combine(root, "workflow", "testbriefings", "erwartung.json")))
            {
                Skip = "workflow/testbriefings/erwartung.json fehlt (kommt mit der Integration des Werkzeug-Entwicklers); der Koordinator lässt den Test dort laufen";
            }
        }
    }

    [DatenFact]
    public void Testbriefings_entsprechen_der_Erwartung()
    {
        var dir = Path.Combine(FindRepoRoot()!, "workflow", "testbriefings");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "erwartung.json")));
        var failures = new List<string>();
        foreach (var item in doc.RootElement.EnumerateObject())
        {
            var file = Path.Combine(dir, item.Name);
            if (!File.Exists(file))
            {
                failures.Add(item.Name + ": Datei fehlt");
                continue;
            }

            var r = Run(File.ReadAllText(file));
            var want = item.Value.GetProperty("ampel").GetString();
            if (r.Ampel != want)
            {
                failures.Add($"{item.Name}: Ampel {r.Ampel}, erwartet {want}");
            }

            foreach (var code in item.Value.GetProperty("codes").EnumerateArray().Select(c => c.GetString()!))
            {
                if (!r.Punkte.Any(p => p.Code == code && p.Stufe != "ok"))
                {
                    failures.Add($"{item.Name}: Code {code} fehlt");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
