using System.Text.Json;
using HerdrApprove;
using HerdrBridge.SecretGuard;

namespace HerdrBridge.Tests;

/// <summary>Phase 6 (contracts/secret-guard.md): Fälle aus tests/secret-guard-cases.md, Maskierung, Registrierung.</summary>
public class Phase6Tests
{
    // Fake-Secrets nur zur Laufzeit zusammengesetzt (gitleaks, Auftrag §0).
    private static string Rep(char c, int n) => new(c, n);

    private static readonly string FakeGithub = "gh" + "p_" + "aB3" + Rep('x', 33);
    private static readonly string FakeAnthropic = "sk-" + "ant-api03-" + "Q1w2" + Rep('Z', 36);
    private static readonly string FakeJwt = "ey" + "JhbGciOiJIUzI1NiJ9" + ".ey" + "Jpc3MiOiJhYmMxMjMifQ" + "." + "s1G" + Rep('n', 40);

    public static TheoryData<string, string> SecretCases => new()
    {
        { "S1", "mein Token ist " + FakeGithub + ", bitte pushen" },
        { "S2", "Nimm den Key " + FakeAnthropic + " für den Test" },
        { "S3", "Hier der Schlüssel:\n-----BEGIN " + "OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAA\n-----END " + "OPENSSH PRIVATE KEY-----" },
        { "S4", "curl -H \"Authorization: Bearer " + FakeJwt + "\" http://ha.local/api/" },
        { "S5", "mqtt password: " + "Somm" + "er2026!x9z" },
    };

    public static TheoryData<string, string> NormalCases => new()
    {
        { "N1", "Das Passwort steht in secrets.yaml, bitte nicht anfassen." },
        { "N2", "Ersetze den Wert durch <TOKEN> und committe die Datei." },
        { "N3", "Code:\npassword = os.environ[\"DB_PASSWORD\"]\nconnect(password)" },
        { "N4", "Welche Automationen schalten das Licht im Bad, wenn die Lüftung läuft?" },
        { "N5", "Setz STRATA_API_KEY als Benutzervariable." },
        { "N6", "token: ${HA_TOKEN}" },
        { "N7", "scikit-learn bzw. sk-learn importieren" },
        { "N8", "max_tokens: 40960" },
        { "N9", "api_key = config.api_key" },
        { "N10", "Lies .credentials.json nicht, das Passwort dort ist ********." },
    };

    private static string Event(string prompt) => JsonSerializer.Serialize(new { session_id = "s", hook_event_name = "UserPromptSubmit", prompt });

    private static string Guard(string prompt) => SecretGuardHook.Evaluate(Event(prompt), SecretPatterns.Defaults, _ => { });

    [Theory]
    [MemberData(nameof(SecretCases))]
    public void Secret_Blocked_ReasonWithoutSecret(string id, string prompt)
    {
        var output = Guard(prompt);
        Assert.False(string.IsNullOrEmpty(output), id);
        var r = JsonDocument.Parse(output).RootElement;
        Assert.Equal("block", r.GetProperty("decision").GetString());
        var reason = r.GetProperty("reason").GetString()!;
        Assert.Matches(@"^Blockiert: möglicher .+ \(Muster `.+`\) an Zeichen \d+\.", reason);
        foreach (var secret in new[] { FakeGithub, FakeAnthropic, FakeJwt, "er2026!x9z", "b3BlbnNzaC1rZXktdjEAAAA" })
        {
            Assert.DoesNotContain(secret, reason, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(NormalCases))]
    public void Normal_NotBlocked(string id, string prompt) => Assert.True(Guard(prompt) == "", id);

    [Fact]
    public void Guard_BadJsonOrNoPrompt_PassesSilently()
    {
        var logs = new List<string>();
        Assert.Equal("", SecretGuardHook.Evaluate("{kaputt", SecretPatterns.Defaults, logs.Add));
        Assert.Equal("", SecretGuardHook.Evaluate("{\"x\":1}", SecretPatterns.Defaults, logs.Add));
        Assert.Single(logs);
    }

    [Fact]
    public void Guard_Position_IsOneBased()
    {
        var reason = JsonDocument.Parse(Guard("abc " + FakeGithub)).RootElement.GetProperty("reason").GetString()!;
        Assert.Contains("an Zeichen 5.", reason);
        Assert.Contains("GitHub-Token", reason);
    }

    [Fact]
    public void PatternFile_Additive_DisableClass_InvalidLineSkipped()
    {
        var file = Path.Combine(Path.GetTempPath(), "sp-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, "# eigene\nfirma\tFIRMA-[0-9]{6}\n!env_line\nkaputt\t([\n");
        try
        {
            var logs = new List<string>();
            var patterns = SecretPatterns.Load(file, logs.Add);
            // Standardmuster gelten weiter (Datei ergänzt nur), !env_line schaltet genau diese Klasse ab.
            var expected = SecretPatterns.Defaults.Select(p => p.Class).Where(c => c != "env_line").Append("firma").ToArray();
            Assert.Equal(expected, patterns.Select(p => p.Class).ToArray());
            Assert.Single(logs);
            Assert.NotEmpty(SecretPatterns.Scan("Code FIRMA-123456", patterns));
            Assert.NotEmpty(SecretPatterns.Scan("x " + FakeGithub, patterns));
            Assert.Same(SecretPatterns.Defaults, SecretPatterns.Load(file + ".fehlt", logs.Add));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ExampleFile_ListsDefaults_OnlyAsComments()
    {
        var lines = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "secret-patterns.example.txt")).Replace("\r\n", "\n").Split('\n');
        Assert.All(lines.Where(l => l.Length > 0), l => Assert.StartsWith("#", l)); // ergänzt nichts, schaltet nichts ab
        var defaults = SecretPatterns.DefaultText.Replace("\r\n", "\n").Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#'));
        Assert.All(defaults, d => Assert.Contains("# " + d, lines));
    }

    // ---------- herdr-mask ----------

    [Fact]
    public void Mask_Ip_Token_Email_TsNet()
    {
        var (text, count) = Masker.Mask(
            "HA unter 192.0.2.10:8123, Version 2026.10.1, pc.tail1234.ts.net, Mail a.b@example.org, password=" + "Geh" + "eim12345",
            SecretPatterns.Defaults, []);
        Assert.Equal("HA unter <IP>:8123, Version 2026.10.1, <HOST>, Mail <EMAIL>, password=<TOKEN>", text);
        Assert.Equal(4, count);
        Assert.Contains("<TOKEN>", Masker.Mask("x " + FakeGithub, SecretPatterns.Defaults, []).Text);
    }

    [Fact]
    public void Mask_NamesFile_NamedPlaceholdersFirst()
    {
        var names = Masker.ParseNames("# lokal\n192.0.2.10=<HA_IP>\nmein-pc=<HOST>\nkaputt\n");
        var (text, count) = Masker.Mask("ping 192.0.2.10 und 192.0.2.99 von mein-pc", SecretPatterns.Defaults, names);
        Assert.Equal("ping <HA_IP> und <IP> von <HOST>", text);
        Assert.Equal(3, count);
    }

    // ---------- Registrierung ----------

    [Fact]
    public void Settings_UserPromptSubmit_AddRemove_ForeignAborts()
    {
        const string exe = @"C:\x\herdr-secret-guard.exe";
        var json = SettingsEditor.Add("{\"hooks\":{\"PermissionRequest\":[{\"matcher\":\"*\",\"hooks\":[{\"type\":\"command\",\"command\":\"a\"}]}]}}",
            exe, "UserPromptSubmit", 10, matcher: null);
        var entry = JsonDocument.Parse(json).RootElement.GetProperty("hooks").GetProperty("UserPromptSubmit")[0];
        Assert.False(entry.TryGetProperty("matcher", out _));
        Assert.Equal("\"C:/x/herdr-secret-guard.exe\"", entry.GetProperty("hooks")[0].GetProperty("command").GetString());
        Assert.True(JsonDocument.Parse(json).RootElement.GetProperty("hooks").TryGetProperty("PermissionRequest", out _));
        Assert.False(JsonDocument.Parse(SettingsEditor.Remove(json, exe, "UserPromptSubmit")).RootElement.GetProperty("hooks")
            .TryGetProperty("UserPromptSubmit", out _));
        var foreign = "{\"hooks\":{\"UserPromptSubmit\":[{\"hooks\":[{\"type\":\"command\",\"command\":\"other\"}]}]}}";
        Assert.Throws<ForeignHookException>(() => SettingsEditor.Add(foreign, exe, "UserPromptSubmit", 10, null));
    }
}
