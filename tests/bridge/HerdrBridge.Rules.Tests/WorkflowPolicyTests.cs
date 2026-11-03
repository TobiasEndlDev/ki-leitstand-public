using HerdrBridge.Herdr;

namespace HerdrBridge.Rules.Tests;

/// <summary>workflow-v1 §5.5: Positiv- und Negativtest je Tabellenzeile der Herdr-Allowlist.</summary>
public sealed class WorkflowPolicyTests
{
    private const string Root = @"C:\wf";
    private const string Name = "demo-koord";
    private static readonly string[] OpusArgs =
        ["--model", "opus", "--remote-control", "demo-koord", "--settings", @"C:\wf\config\annahme-settings.json", "--strict-mcp-config", "--tools", "Read,Write,Edit,Glob,Grep"];

    private readonly HashSet<string> _validDirs = new(StringComparer.OrdinalIgnoreCase) { @"C:\wf\projects\demo" };
    private readonly WorkflowPolicy _wf;

    public WorkflowPolicyTests()
    {
        _wf = new WorkflowPolicy(Root, _validDirs.Contains);
        _wf.SetKnownLabels(["leitstand"]);
    }

    private static Dictionary<string, object?> P(params (string, object?)[] items) => items.ToDictionary(i => i.Item1, i => i.Item2);

    private void Ok(string method, Dictionary<string, object?> p) =>
        HerdrMethods.EnsureAllowed(method, p, MutationPolicy.ReadOnly, null, _wf);

    private void No(string method, Dictionary<string, object?> p) =>
        Assert.Throws<HerdrMethodNotAllowedException>(() => HerdrMethods.EnsureAllowed(method, p, MutationPolicy.ReadOnly, null, _wf));

    private static Dictionary<string, object?> Create() => P(("label", "workflow"), ("cwd", Root), ("focus", false));

    private static Dictionary<string, object?> Split(string ws = "w9", string cwd = @"C:\wf\projects\demo", Dictionary<string, string>? env = null) =>
        P(("workspace_id", ws), ("direction", "right"), ("focus", false), ("cwd", cwd),
            ("env", env ?? new Dictionary<string, string> { ["ENABLE_CLAUDEAI_MCP_SERVERS"] = "false" }));

    private static Dictionary<string, object?> Start(string name = Name, string kind = "claude", string pane = "w9:p1", string[]? args = null) =>
        P(("name", name), ("kind", kind), ("pane_id", pane), ("args", args ?? OpusArgs), ("timeout_ms", 60000L));

    private void Prepared()
    {
        _wf.SetWorkspace("w9");
        _wf.AddPane("w9:p1", "demo");
    }

    [Fact]
    public void WorkspaceCreate_NurFuerWorkflowImRoot_UndNurWennLabelFehlt()
    {
        Ok("workspace.create", Create());
        No("workspace.create", P(("label", "anders"), ("cwd", Root), ("focus", false)));
        No("workspace.create", P(("label", "workflow"), ("cwd", @"C:\wf\projects"), ("focus", false)));
        No("workspace.create", P(("label", "workflow"), ("cwd", @"C:\wf\.."), ("focus", false)));
        No("workspace.create", P(("label", "workflow"), ("cwd", Root), ("focus", true)));
        No("workspace.create", P(("label", "workflow"), ("cwd", Root), ("focus", false), ("env", new Dictionary<string, string>())));
        No("workspace.create", P(("label", "workflow"), ("cwd", Root)));
        _wf.SetKnownLabels(["leitstand", "workflow"]);
        No("workspace.create", Create());
        var unknown = new WorkflowPolicy(Root, _ => true); // workspace.list nie gesehen
        Assert.Throws<HerdrMethodNotAllowedException>(() => HerdrMethods.EnsureAllowed("workspace.create", Create(), MutationPolicy.ReadOnly, null, unknown));
        Assert.Throws<HerdrMethodNotAllowedException>(() => HerdrMethods.EnsureAllowed("workspace.create", Create(), MutationPolicy.ReadOnly));
    }

    [Fact]
    public void PaneSplit_NurImAufgeloestenWorkspaceMitGenauDemEnvEintrag()
    {
        Prepared();
        Ok("pane.split", Split());
        No("pane.split", Split(ws: "w1")); // fremder Workspace
        No("pane.split", Split(cwd: @"C:\wf\projects\demo\..\x")); // ..
        No("pane.split", Split(cwd: @"C:\wf\projects\..")); // ..
        No("pane.split", Split(cwd: @"C:\wf\projects\Demo2")); // ungültige id
        No("pane.split", Split(cwd: @"C:\wf\projects\demo\sub")); // nicht <id>
        No("pane.split", Split(cwd: @"C:\other\projects\demo")); // fremde Wurzel
        _validDirs.Clear(); // Link / nicht kanonisch / existiert nicht
        No("pane.split", Split());
        _validDirs.Add(@"C:\wf\projects\demo");
        No("pane.split", Split(env: new Dictionary<string, string> { ["ENABLE_CLAUDEAI_MCP_SERVERS"] = "true" }));
        No("pane.split", Split(env: new Dictionary<string, string> { ["ENABLE_CLAUDEAI_MCP_SERVERS"] = "false", ["X"] = "1" }));
        No("pane.split", Split(env: new Dictionary<string, string>()));
        var focus = Split();
        focus["focus"] = true;
        No("pane.split", focus);
        var left = Split();
        left["direction"] = "left";
        No("pane.split", left);
        var extra = Split();
        extra["zusatz"] = 1;
        No("pane.split", extra);
        var unresolved = new WorkflowPolicy(Root, _ => true);
        Assert.Throws<HerdrMethodNotAllowedException>(() => HerdrMethods.EnsureAllowed("pane.split", Split(), MutationPolicy.ReadOnly, null, unresolved));
    }

    [Fact]
    public void AgentStart_NurSpezifikationMitEigenerPane()
    {
        Prepared();
        Ok("agent.start", Start());
        Ok("agent.start", Start(args: [.. OpusArgs.Select(a => a == "opus" ? "sonnet" : a)]));
        No("agent.start", Start(args: [.. OpusArgs.Select(a => a == "opus" ? "haiku" : a)])); // Modell
        No("agent.start", Start(name: "demo-bau")); // Name
        No("agent.start", Start(name: "other-koord")); // fremder Name zur Pane
        No("agent.start", Start(kind: "codex"));
        No("agent.start", Start(pane: "w1:p1")); // fremde Pane
        No("agent.start", Start(args: [.. OpusArgs, "--dangerously-skip-permissions"]));
        No("agent.start", Start(args: [.. OpusArgs.Select(a => a == "--strict-mcp-config" ? "--x" : a)]));
        No("agent.start", Start(args: [.. OpusArgs.Select(a => a == "Read,Write,Edit,Glob,Grep" ? "Bash" : a)]));
        No("agent.start", Start(args: [.. OpusArgs.Select(a => a.EndsWith("annahme-settings.json", StringComparison.Ordinal) ? @"C:\x\s.json" : a)]));
        var extra = Start();
        extra["zusatz"] = 1;
        No("agent.start", extra);
    }

    [Fact]
    public void AgentPrompt_NurGerenderteVorlageByteGleichAnDieEigeneSitzung()
    {
        Prepared();
        _wf.SetPrompt("demo", "Text demo Ende");
        Ok("agent.prompt", P(("target", "w9:p1"), ("text", "Text demo Ende"))); // M-1: Ziel ist die eigene pane_id
        No("agent.prompt", P(("target", "w9:p1"), ("text", "Text demo Ende "))); // nicht byte-gleich
        No("agent.prompt", P(("target", "w9:p1"), ("text", "text demo ende")));
        No("agent.prompt", P(("target", "w1:p1"), ("text", "Text demo Ende"))); // fremde Pane
        No("agent.prompt", P(("target", Name), ("text", "Text demo Ende"))); // Name als Ziel nicht mehr
        No("agent.prompt", P(("target", "w9:p1"), ("text", "Text demo Ende"), ("wait", null)));
        _wf.AddPane("w9:p2", "anders"); // Text einer anderen id passt nicht zu dieser Pane
        No("agent.prompt", P(("target", "w9:p2"), ("text", "Text demo Ende")));
        _wf.RemovePane("w9:p1");
        No("agent.prompt", P(("target", "w9:p1"), ("text", "Text demo Ende"))); // Pane nicht mehr eigen
    }

    [Fact]
    public void N3_Id_mit_Bindestrich_am_Anfang_ist_nie_erlaubt()
    {
        _validDirs.Add(@"C:\wf\projects\-x");
        Prepared();
        No("pane.split", Split(cwd: @"C:\wf\projects\-x"));
        _wf.AddPane("w9:p2", "-x");
        No("agent.start", Start(name: "-x-koord", pane: "w9:p2", args: ["--model", "opus", "--remote-control", "-x-koord", "--settings", @"C:\wf\config\annahme-settings.json", "--strict-mcp-config", "--tools", "Read,Write,Edit,Glob,Grep"]));
    }

    [Fact]
    public void PaneClose_NurEigenePanes()
    {
        Prepared();
        Ok("pane.close", P(("pane_id", "w9:p1")));
        No("pane.close", P(("pane_id", "w1:p1"))); // fremde Pane
        No("pane.close", P(("pane_id", "w9:p1"), ("zusatz", 1)));
        No("pane.close", P());
        _wf.RemovePane("w9:p1");
        No("pane.close", P(("pane_id", "w9:p1")));
        Assert.Throws<HerdrMethodNotAllowedException>(() => HerdrMethods.EnsureAllowed("pane.close", P(("pane_id", "w9:p1")), MutationPolicy.ReadOnly));
    }

    [Theory]
    [InlineData("workspace.close")]
    [InlineData("pane.send_text")]
    [InlineData("agent.rename")]
    [InlineData("pane.send_keys")]
    public void AndereMethodenBleibenVerboten(string method) => No(method, P(("pane_id", "w9:p1")));

    [Fact]
    public void BestehendeJobRegelnBleibenNeben_DerWorkflowRegel()
    {
        // pane.split ohne env geht weiter über die Job-Policy; der Workflow-Zweig öffnet sie nicht.
        var plain = P(("workspace_id", "w9"), ("direction", "right"), ("focus", false), ("cwd", @"C:\wf\projects\demo"));
        Prepared();
        No("pane.split", plain);
    }

    [Theory]
    [InlineData("demo", true)]
    [InlineData("abcdefghijklmnopqrstuvwxyz", true)]
    [InlineData("abcdefghijklmnopqrstuvwxyz0", false)]
    [InlineData("1demo", false)]
    [InlineData("-demo", false)]
    public void IsValidId_Agentenname(string id, bool ok) => Assert.Equal(ok, WorkflowPolicy.IsValidId(id));
}
