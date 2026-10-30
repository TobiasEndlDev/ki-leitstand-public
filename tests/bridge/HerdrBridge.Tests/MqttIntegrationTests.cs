using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HerdrBridge.Agents;
using HerdrBridge.Config;
using HerdrBridge.Mqtt;
using HerdrBridge.Secrets;
using HerdrBridge.Strata;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using MQTTnet.Server;
using static HerdrBridge.Tests.TestData;

namespace HerdrBridge.Tests;

/// <summary>MQTT gegen einen eingebetteten MQTTnet-Broker (kein echter Broker nötig).</summary>
public class MqttIntegrationTests : IAsyncLifetime
{
    private const string TestPassword = "test-password-only-for-embedded-broker";
    private readonly ConcurrentQueue<(string ClientId, string Topic, string Payload, bool Retain, int Qos)> _published = new();
    private readonly ConcurrentQueue<(string ClientId, string? User, string? Password, int KeepAlive, bool Clean)> _connects = new();
    private MqttServer _broker = null!;
    private int _brokerPort;
    private TcpProxy? _proxy;
    private readonly CancellationTokenSource _cts = new();
    private MqttConnectionService? _service;

    private sealed class FakeSecrets(string? password) : ISecretSource
    {
        public string? GetStrataApiKey() => null;
        public string? GetMqttPassword(string credentialTarget) => password;
    }

    public async Task InitializeAsync()
    {
        _brokerPort = FreePort();
        var factory = new MqttFactory();
        _broker = factory.CreateMqttServer(new MqttServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointPort(_brokerPort)
            .Build());
        _broker.ValidatingConnectionAsync += e =>
        {
            _connects.Enqueue((e.ClientId, e.UserName, e.Password, e.KeepAlivePeriod ?? -1, e.CleanSession ?? false));
            return Task.CompletedTask;
        };
        _broker.InterceptingPublishAsync += e =>
        {
            _published.Enqueue((e.ClientId, e.ApplicationMessage.Topic, e.ApplicationMessage.ConvertPayloadToString() ?? "",
                e.ApplicationMessage.Retain, (int)e.ApplicationMessage.QualityOfServiceLevel));
            return Task.CompletedTask;
        };
        await _broker.StartAsync();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task<BridgeHub> StartBridgeAsync(int port, bool withAgents = true)
    {
        var hub = new BridgeHub(TimeProvider.System, new AgentsConfig(), 22, "0.3.0-test", NullLogger<BridgeHub>.Instance);
        await hub.SetHerdrOnlineAsync(true, CancellationToken.None);
        await hub.SetLocalAiAsync(new LocalAiState(LocalAiStatus.Ready, "m", 65536, 0, T0, null), CancellationToken.None);
        if (withAgents)
        {
            var tracker = new AgentTracker();
            tracker.ApplySnapshot(LoadFixtureSnapshot(), T0);
            await hub.PublishAgentsNowAsync(tracker.BuildAllViews(), CancellationToken.None);
        }

        var config = new MqttConfig { Host = "127.0.0.1", Port = port, MaxBackoffSeconds = 1 };
        _service = new MqttConnectionService(config, hub, new FakeSecrets(TestPassword), TimeProvider.System, NullLogger<MqttConnectionService>.Instance);
        await _service.StartAsync(_cts.Token);
        return hub;
    }

    private List<(string ClientId, string Topic, string Payload, bool Retain, int Qos)> Bridge() =>
        _published.Where(p => p.ClientId == "herdr-ha-bridge").ToList();

    private async Task WaitUntil(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Bedingung nicht erreicht. Bisher: " + string.Join(" | ", _published.Select(p => p.Topic + "=" + p.Payload[..Math.Min(40, p.Payload.Length)])));
            }

            await Task.Delay(25);
        }
    }

    private async Task<string?> RetainedPayload(string topic)
    {
        var retained = await _broker.GetRetainedMessagesAsync();
        return retained.FirstOrDefault(m => m.Topic == topic)?.ConvertPayloadToString();
    }

    [Fact]
    public async Task Connect_UsesContractSettings_AndPublishesInContractOrder()
    {
        await StartBridgeAsync(_brokerPort);
        await WaitUntil(() => Bridge().Any(p => p.Topic == Topics.Availability && p.Payload == Topics.Online));

        var connect = Assert.Single(_connects);
        Assert.Equal("herdr-ha-bridge", connect.ClientId);
        Assert.Equal("herdr_bridge", connect.User);
        Assert.Equal(TestPassword, connect.Password);
        Assert.Equal(30, connect.KeepAlive);
        Assert.True(connect.Clean);

        var topics = Bridge().Select(p => p.Topic).ToList();
        var discoveryIdx = topics.Select((t, i) => (t, i)).Where(x => x.t.StartsWith("homeassistant/", StringComparison.Ordinal)).Select(x => x.i).ToList();
        Assert.Equal(15, discoveryIdx.Count); // v1.1: 6 Anzeige- + 6 Steuer-Entities, v1.3: + 3 Leitstand
        var herdrIdx = topics.IndexOf(Topics.HerdrLink);
        var localAiIdx = topics.IndexOf(Topics.StateLocalAi);
        var agentsIdx = topics.IndexOf(Topics.StateAgents);
        var onlineIdx = topics.IndexOf(Topics.Availability);
        Assert.True(discoveryIdx.Max() < herdrIdx, "Discovery vor herdr/bridge/herdr");
        Assert.True(herdrIdx < localAiIdx && localAiIdx < agentsIdx && agentsIdx < onlineIdx, "herdr → local_ai → agents → online");
        Assert.True(onlineIdx == topics.Count - 1, string.Join(", ", topics));

        Assert.All(Bridge(), p => Assert.Equal(1, p.Qos));
        Assert.All(Bridge(), p => Assert.True(p.Retain, p.Topic));
        Assert.DoesNotContain(Bridge(), p => p.Topic.StartsWith("herdr/cmd", StringComparison.Ordinal)
            || p.Topic.StartsWith("herdr/state/approvals", StringComparison.Ordinal));

        Assert.Equal("online", await RetainedPayload(Topics.Availability));
        Assert.NotNull(await RetainedPayload("homeassistant/sensor/herdr_bridge/agents_overview/config"));
    }

    [Fact]
    public async Task HomeAssistantOnline_TriggersFullRepublish()
    {
        await StartBridgeAsync(_brokerPort);
        await WaitUntil(() => Bridge().Any(p => p.Topic == Topics.Availability));
        await Task.Delay(200);
        var before = Bridge().Count;

        await _broker.InjectApplicationMessage(new InjectedMqttApplicationMessage(
            new MqttApplicationMessageBuilder().WithTopic(Topics.HomeAssistantStatus).WithPayload("online").Build())
        { SenderClientId = "homeassistant" });

        await WaitUntil(() => Bridge().Skip(before).Count(p => p.Topic == Topics.Availability) >= 1);
        var again = Bridge().Skip(before).Select(p => p.Topic).ToList();
        Assert.Equal(15, again.Count(t => t.StartsWith("homeassistant/", StringComparison.Ordinal)));
        Assert.Contains(Topics.StateAgents, again);
        Assert.Contains(Topics.StateLocalAi, again);
        Assert.Contains(Topics.HerdrLink, again);
        Assert.Equal(Topics.Availability, again[^1]);
    }

    [Fact]
    public async Task HomeAssistantOffline_DoesNothing()
    {
        await StartBridgeAsync(_brokerPort);
        await WaitUntil(() => Bridge().Any(p => p.Topic == Topics.Availability));
        await Task.Delay(200);
        var before = Bridge().Count;
        await _broker.InjectApplicationMessage(new InjectedMqttApplicationMessage(
            new MqttApplicationMessageBuilder().WithTopic(Topics.HomeAssistantStatus).WithPayload("offline").Build())
        { SenderClientId = "homeassistant" });
        await Task.Delay(500);
        Assert.Equal(before, Bridge().Count);
    }

    [Fact]
    public async Task HardAbort_BrokerPublishesLastWill_Offline()
    {
        _proxy = new TcpProxy(_brokerPort);
        await StartBridgeAsync(_proxy.Port);
        await WaitUntil(() => Bridge().Any(p => p.Topic == Topics.Availability && p.Payload == Topics.Online));
        Assert.Equal("online", await RetainedPayload(Topics.Availability));

        // Verbindung hart kappen (kein DISCONNECT) → Broker veröffentlicht den LWT.
        _proxy.KillAll();
        await WaitUntil(() => _published.Any(p => p.Topic == Topics.Availability && p.Payload == Topics.Offline));
        Assert.Contains(_published, p => p.Topic == Topics.Availability && p.Payload == Topics.Offline && p.Retain);

        // Bridge verbindet neu und setzt sich wieder online (komplette Reihenfolge erneut).
        var onlineCount = Bridge().Count(p => p.Topic == Topics.Availability && p.Payload == Topics.Online);
        await WaitUntil(() => Bridge().Count(p => p.Topic == Topics.Availability && p.Payload == Topics.Online) > onlineCount, 15000);
        Assert.Equal("online", await RetainedPayload(Topics.Availability));
    }

    [Fact]
    public async Task GracefulStop_PublishesOffline()
    {
        await StartBridgeAsync(_brokerPort);
        await WaitUntil(() => Bridge().Any(p => p.Topic == Topics.Availability && p.Payload == Topics.Online));
        await _cts.CancelAsync();
        await _service!.StopAsync(CancellationToken.None);
        await WaitUntil(() => Bridge().Any(p => p.Topic == Topics.Availability && p.Payload == Topics.Offline));
        Assert.Equal("offline", await RetainedPayload(Topics.Availability));
    }

    [Fact]
    public async Task WithoutSnapshot_AgentsAreNotPublished_NeverZero()
    {
        await StartBridgeAsync(_brokerPort, withAgents: false);
        await WaitUntil(() => Bridge().Any(p => p.Topic == Topics.Availability));
        Assert.DoesNotContain(Bridge(), p => p.Topic == Topics.StateAgents);
    }

    [Fact]
    public async Task MissingPassword_NoCrashLoop_NoConnect()
    {
        var hub = new BridgeHub(TimeProvider.System, new AgentsConfig(), 22, "t", NullLogger<BridgeHub>.Instance);
        var service = new MqttConnectionService(new MqttConfig { Host = "127.0.0.1", Port = _brokerPort }, hub, new FakeSecrets(null),
            TimeProvider.System, NullLogger<MqttConnectionService>.Instance);
        await service.StartAsync(_cts.Token);
        await Task.Delay(500);
        Assert.Empty(_connects);
        Assert.False(service.ExecuteTask!.IsCompleted);
        await _cts.CancelAsync();
        await service.StopAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        if (!_cts.IsCancellationRequested)
        {
            await _cts.CancelAsync();
        }

        if (_service is not null)
        {
            await _service.StopAsync(CancellationToken.None);
        }

        _proxy?.Dispose();
        await _broker.StopAsync();
        _broker.Dispose();
        _cts.Dispose();
    }

    /// <summary>Einfacher TCP-Proxy, um einen harten Verbindungsabbruch zu simulieren.</summary>
    private sealed class TcpProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentBag<TcpClient> _clients = [];
        private readonly int _target;
        private readonly CancellationTokenSource _cts = new();

        public TcpProxy(int target)
        {
            _target = target;
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient inbound;
                try
                {
                    inbound = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (Exception)
                {
                    return;
                }

                var outbound = new TcpClient();
                await outbound.ConnectAsync(IPAddress.Loopback, _target);
                _clients.Add(inbound);
                _clients.Add(outbound);
                _ = Pump(inbound.GetStream(), outbound.GetStream());
                _ = Pump(outbound.GetStream(), inbound.GetStream());
            }
        }

        private static async Task Pump(Stream from, Stream to)
        {
            try
            {
                await from.CopyToAsync(to);
            }
            catch (Exception)
            {
                // Abbruch
            }
        }

        public void KillAll()
        {
            foreach (var c in _clients)
            {
                c.Client.LingerState = new LingerOption(true, 0); // RST statt FIN
                c.Dispose();
            }

            _clients.Clear();
        }

        public void Dispose()
        {
            _cts.Cancel();
            KillAll();
            _listener.Stop();
        }
    }
}
