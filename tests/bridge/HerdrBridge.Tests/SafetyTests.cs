using HerdrBridge.Config;
using HerdrBridge.Herdr;
using HerdrBridge.Logging;
using HerdrBridge.Mqtt;
using HerdrBridge.Secrets;
using HerdrBridge.Strata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static HerdrBridge.Tests.TestData;

namespace HerdrBridge.Tests;

public class MethodAllowlistTests
{
    private sealed class CountingTransport : IHerdrTransport
    {
        public int Connects { get; private set; }
        public string Endpoint => "test";

        public Task<Stream> ConnectAsync(CancellationToken ct)
        {
            Connects++;
            throw new HerdrUnavailableException("nicht verbunden");
        }

        public string? ReadInstanceMarker() => null;
    }

    [Theory]
    [InlineData("pane.send_text")]
    [InlineData("pane.send_keys")]
    [InlineData("pane.send_input")]
    [InlineData("pane.close")]
    [InlineData("pane.rename")]
    [InlineData("pane.report_agent")]
    [InlineData("pane.read")]
    [InlineData("agent.prompt")]
    [InlineData("agent.start")]
    [InlineData("agent.send_keys")]
    [InlineData("agent.read")]
    [InlineData("workspace.close")]
    [InlineData("server.stop")]
    [InlineData("events.wait")]
    [InlineData("ping")]
    [InlineData("SESSION.SNAPSHOT")]
    [InlineData("")]
    public async Task NonAllowlistedMethod_Throws_BeforeAnythingIsSent(string method)
    {
        var transport = new CountingTransport();
        var client = new HerdrClient(transport, TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<HerdrMethodNotAllowedException>(() => client.RequestAsync(method, new Dictionary<string, object?>(), CancellationToken.None));
        Assert.Equal(0, transport.Connects);
    }

    [Theory]
    [InlineData("session.snapshot")]
    [InlineData("events.subscribe")]
    [InlineData("agent.list")]
    [InlineData("agent.get")]
    [InlineData("workspace.list")]
    [InlineData("pane.list")]
    [InlineData("pane.get")]
    public async Task AllowlistedMethod_ReachesTransport(string method)
    {
        var transport = new CountingTransport();
        var client = new HerdrClient(transport, TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<HerdrUnavailableException>(() => client.RequestAsync(method, new Dictionary<string, object?>(), CancellationToken.None));
        Assert.Equal(1, transport.Connects);
    }

    [Fact]
    public void Allowlist_IsExactlyTheReadOnlySet()
    {
        Assert.Equal(
            ["agent.get", "agent.list", "events.subscribe", "pane.get", "pane.list", "session.snapshot", "workspace.list"],
            HerdrMethods.Allowed.Order(StringComparer.Ordinal).ToArray());
    }
}

[Collection("SecretRedactor")]
public class SecretLoggingTests : IDisposable
{
    private const string FakeKey = "sk-FAKE-1234567890-abcdefghij-KEY";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "herdr-bridge-test-" + Guid.NewGuid().ToString("N"));

    private sealed class FakeSecrets(string? key) : ISecretSource
    {
        public string? GetStrataApiKey()
        {
            SecretRedactor.Register(key);
            return key;
        }

        public string? GetMqttPassword(string credentialTarget) => null;
    }

    private string ReadAllLogs() =>
        string.Concat(Directory.GetFiles(_dir).Select(File.ReadAllText));

    [Fact]
    public async Task StrataKey_NeverAppearsInLog()
    {
        using (var provider = new JsonLineLoggerProvider(_dir, 1024 * 1024, 3, console: false, LogLevel.Trace))
        {
            var factory = LoggerFactory.Create(b => b.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
            var hub = new BridgeHub(TimeProvider.System, new AgentsConfig(), 22, "test", factory.CreateLogger<BridgeHub>());

            // Probe wirft eine Ausnahme, deren Text den Key enthält (z. B. ein fremder Fehlertext).
            var probe = new FakeStrataProbe
            {
                Health = FakeStrataProbe.Http(200, """{"loaded":true}"""),
                Status = FakeStrataProbe.Launch("""[{"state":"ready"}]"""),
                Metrics = FakeStrataProbe.Http(401, "invalid key " + FakeKey),
            };
            var monitor = new StrataMonitor(probe, new FakeSecrets(FakeKey), hub, new StrataConfig(), TimeProvider.System,
                factory.CreateLogger<StrataMonitor>());
            var state = await monitor.CheckOnceAsync(CancellationToken.None);
            Assert.Equal("http_401", state.Detail);
            Assert.Equal(FakeKey, probe.LastKey);

            probe.ThrowOnHealth = new InvalidOperationException("boom with " + FakeKey);
            await monitor.CheckOnceAsync(CancellationToken.None);

            // Selbst wenn jemand den Key direkt loggt, maskiert der Redactor ihn.
            var logger = factory.CreateLogger("Test");
            logger.LogError(new Exception("inner " + FakeKey), "Fehler mit {Value}", FakeKey);
            logger.LogInformation("Anfang {Prefix}", FakeKey[..10]);
        }

        var logs = ReadAllLogs();
        Assert.NotEmpty(logs);
        Assert.DoesNotContain(FakeKey, logs);
        Assert.DoesNotContain(FakeKey[..10], logs);
        Assert.Contains(SecretRedactor.Mask, logs);
    }

    [Fact]
    public void LogFile_IsJsonLines_AndRotates()
    {
        using (var provider = new JsonLineLoggerProvider(_dir, 64 * 1024, 3, console: false, LogLevel.Information))
        {
            var logger = provider.CreateLogger("HerdrBridge.Test");
            for (var i = 0; i < 2000; i++)
            {
                logger.LogInformation("Zeile {Nr} {Text}", i, new string('x', 100));
            }
        }

        var files = Directory.GetFiles(_dir).Select(Path.GetFileName).Order().ToArray();
        Assert.Contains(JsonLineLoggerProvider.FileName, files);
        Assert.Contains(JsonLineLoggerProvider.FileName + ".1", files);
        Assert.True(files.Length <= 3);
        foreach (var line in File.ReadLines(Path.Combine(_dir, JsonLineLoggerProvider.FileName)))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            Assert.Equal("info", doc.RootElement.GetProperty("level").GetString());
            Assert.Equal("Test", doc.RootElement.GetProperty("cat").GetString());
        }
    }

    public void Dispose()
    {
        SecretRedactor.ResetForTests();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public class ConfigTests
{
    [Fact]
    public void ExampleConfig_ParsesWithPlaceholderReplaced()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "bridge.example.yaml");
        var yaml = File.ReadAllText(path).Replace("<HA_TS_IP>", "broker.test.invalid").Replace("<STRATA_PORT>", "8080");
        var config = BridgeConfig.Parse(yaml);
        Assert.Equal(1883, config.Mqtt.Port);
        Assert.Equal("herdr_bridge", config.Mqtt.Username);
        Assert.Equal("herdr-ha-bridge/mqtt", config.Mqtt.CredentialTarget);
        Assert.Equal(22u, config.Herdr.ExpectedProtocol);
        Assert.Equal(30, config.Strata.PollIntervalSeconds);
        Assert.Equal(600, config.Herdr.ResyncIntervalSeconds);
        Assert.Equal(50, config.Agents.MaxAgents);
        Assert.EndsWith("strata.cmd", config.Strata.ResolvedCliPath);
    }

    [Fact]
    public void ExampleConfig_WithPlaceholder_IsRejected()
    {
        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "bridge.example.yaml")).Replace("<STRATA_PORT>", "8080");
        Assert.Throws<InvalidDataException>(() => BridgeConfig.Parse(yaml));
    }

    [Fact]
    public void ExampleConfig_ContainsNoSecretsOrRealAddresses()
    {
        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "bridge.example.yaml"));
        Assert.DoesNotContain("password", yaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"\b100\.\d+\.\d+\.\d+\b", yaml);
        Assert.DoesNotMatch(@"\b192\.168\.", yaml);
    }
}

public class SocketPathTests
{
    private static string? NoEnv(string _) => null;

    private static Func<string, string?> Env(string value) => name => name == "HERDR_SOCKET_PATH" ? value : null;

    [Fact]
    public void ConfiguredPath_WinsOverEnvironment()
    {
        var (path, source) = HerdrBridge.Herdr.NamedPipeHerdrTransport.ResolveSocketPath(@"C:\test\herdr.sock", Env(@"C:\env\herdr.sock"));
        Assert.Equal(@"C:\test\herdr.sock", path);
        Assert.Equal("config", source);
    }

    [Fact]
    public void Environment_UsedWhenConfigEmpty()
    {
        foreach (var configured in new[] { null, "", "   " })
        {
            var (path, source) = HerdrBridge.Herdr.NamedPipeHerdrTransport.ResolveSocketPath(configured, Env(@"C:\env\herdr.sock"));
            Assert.Equal(@"C:\env\herdr.sock", path);
            Assert.Equal("env", source);
        }
    }

    [Fact]
    public void Default_IsAppDataHerdrSock()
    {
        var (path, source) = HerdrBridge.Herdr.NamedPipeHerdrTransport.ResolveSocketPath(null, NoEnv);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "herdr", "herdr.sock"), path);
        Assert.Equal("default", source);
    }

    [Fact]
    public void ConfiguredPath_ExpandsEnvironmentVariables()
    {
        var (path, _) = HerdrBridge.Herdr.NamedPipeHerdrTransport.ResolveSocketPath(@"%APPDATA%\herdr\sessions\x\herdr.sock", NoEnv);
        Assert.DoesNotContain("%", path);
        Assert.EndsWith(@"\herdr\sessions\x\herdr.sock", path);
    }
}
