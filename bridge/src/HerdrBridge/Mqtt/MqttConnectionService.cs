using System.Threading.Channels;
using HerdrBridge.Config;
using HerdrBridge.Secrets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace HerdrBridge.Mqtt;

/// <summary>
/// Verbindung zum Broker: LWT, Keepalive 30 s, Clean Session, QoS 1, feste Client-ID,
/// Wiederverbinden mit Backoff (max. 60 s), Neuveröffentlichung bei <c>homeassistant/status = online</c>.
/// </summary>
public sealed class MqttConnectionService(
    MqttConfig config,
    BridgeHub hub,
    ISecretSource secrets,
    TimeProvider time,
    ILogger<MqttConnectionService> logger,
    Commands.CommandDispatcher? commands = null,
    Power.PowerService? power = null) : BackgroundService
{
    private static readonly TimeSpan MissingPasswordLogInterval = TimeSpan.FromMinutes(10);
    private DateTimeOffset _lastMissingPasswordLog = DateTimeOffset.MinValue;

    /// <summary>Für Tests: Verbindung ist aufgebaut und Erstveröffentlichung abgeschlossen.</summary>
    public event Action? Published;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoff = TimeSpan.FromSeconds(1);
        var maxBackoff = TimeSpan.FromSeconds(Math.Max(1, config.MaxBackoffSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            var password = secrets.GetMqttPassword(config.CredentialTarget);
            if (password is null)
            {
                var now = time.GetUtcNow();
                if (now - _lastMissingPasswordLog >= MissingPasswordLogInterval)
                {
                    logger.LogError(
                        "MQTT-Passwort fehlt: generische Anmeldeinformation {Target} im Windows-Anmeldeinformationsspeicher anlegen. Neuer Versuch alle 60 s.",
                        config.CredentialTarget);
                    _lastMissingPasswordLog = now;
                }

                await DelayAsync(TimeSpan.FromSeconds(60), stoppingToken).ConfigureAwait(false);
                continue;
            }

            var connectedOnce = false;
            try
            {
                connectedOnce = await RunSessionAsync(password, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("MQTT-Verbindung fehlgeschlagen: {Error}", Describe(ex));
            }

            if (connectedOnce)
            {
                backoff = TimeSpan.FromSeconds(1);
            }

            logger.LogInformation("MQTT: neuer Verbindungsversuch in {Seconds} s", (int)backoff.TotalSeconds);
            await DelayAsync(backoff, stoppingToken).ConfigureAwait(false);
            backoff = TimeSpan.FromTicks(Math.Min(maxBackoff.Ticks, backoff.Ticks * 2));
        }
    }

    /// <returns>true, wenn die Verbindung stand (Backoff zurücksetzen)</returns>
    private async Task<bool> RunSessionAsync(string password, CancellationToken ct)
    {
        var factory = new MqttFactory();
        using var client = factory.CreateMqttClient();
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var haStatus = Channel.CreateUnbounded<string>();

        client.DisconnectedAsync += _ =>
        {
            disconnected.TrySetResult();
            return Task.CompletedTask;
        };
        client.ApplicationMessageReceivedAsync += e =>
        {
            if (e.ApplicationMessage.Topic == Topics.HomeAssistantStatus)
            {
                haStatus.Writer.TryWrite(e.ApplicationMessage.ConvertPayloadToString() ?? "");
            }
            else if (power is not null && e.ApplicationMessage.Topic == Topics.ConfigPower)
            {
                power.OnConfigMessage(e.ApplicationMessage.PayloadSegment);
            }
            else if (commands is not null && e.ApplicationMessage.Topic.StartsWith(Topics.CommandPrefix, StringComparison.Ordinal))
            {
                // Retain-Flag mitgeben: retained Kommandos verwirft der Prozessor (§14.1).
                commands.Enqueue(new Commands.IncomingCommand(e.ApplicationMessage.Topic, e.ApplicationMessage.PayloadSegment.ToArray(),
                    e.ApplicationMessage.Retain));
            }

            return Task.CompletedTask;
        };

        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(config.Host, config.Port)
            .WithClientId(config.ClientId)
            .WithCredentials(config.Username, password)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(config.KeepaliveSeconds))
            .WithCleanSession(true)
            .WithTimeout(TimeSpan.FromSeconds(10))
            .WithWillTopic(Topics.Availability)
            .WithWillPayload(Topics.Offline)
            .WithWillRetain(true)
            .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();

        var result = await client.ConnectAsync(options, ct).ConfigureAwait(false);
        if (result.ResultCode != MqttClientConnectResultCode.Success)
        {
            logger.LogWarning("MQTT-Verbindung abgelehnt: {Code}", result.ResultCode);
            return false;
        }

        logger.LogInformation("MQTT verbunden mit {Host}:{Port} als {ClientId}", config.Host, config.Port, config.ClientId);
        var sink = new MqttNetSink(client);
        try
        {
            // Reihenfolge §2: LWT (beim Verbinden) → Discovery → Zustände → availability online.
            await hub.AttachAsync(sink, ct).ConfigureAwait(false);
            var subscribe = new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter(f => f.WithTopic(Topics.HomeAssistantStatus).WithAtLeastOnceQoS())
                .WithTopicFilter(f => f.WithTopic(Topics.CommandFilter).WithAtLeastOnceQoS());
            if (power is { Enabled: true })
            {
                // power-v1 §2: retained Regel von HA (ACL: herdr_bridge liest herdr/config/#).
                subscribe.WithTopicFilter(f => f.WithTopic(Topics.ConfigPower).WithAtLeastOnceQoS());
            }

            await client.SubscribeAsync(subscribe.Build(), ct).ConfigureAwait(false);
            Published?.Invoke();

            while (!ct.IsCancellationRequested)
            {
                var readTask = haStatus.Reader.ReadAsync(ct).AsTask();
                var finished = await Task.WhenAny(readTask, disconnected.Task).ConfigureAwait(false);
                if (finished == disconnected.Task)
                {
                    logger.LogWarning("MQTT-Verbindung getrennt");
                    return true;
                }

                var status = await readTask.ConfigureAwait(false);
                if (status == Topics.Online)
                {
                    logger.LogInformation("homeassistant/status = online: Discovery und Zustände werden neu gesendet");
                    await hub.RepublishAllAsync(ct).ConfigureAwait(false);
                }
            }

            return true;
        }
        finally
        {
            hub.Detach(sink);
            if (ct.IsCancellationRequested && client.IsConnected)
            {
                await ShutdownAsync(client).ConfigureAwait(false);
            }

        }
    }

    private async Task ShutdownAsync(IMqttClient client)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await client.PublishAsync(
                new MqttApplicationMessageBuilder()
                    .WithTopic(Topics.Availability)
                    .WithPayload(Topics.Offline)
                    .WithRetainFlag(true)
                    .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                    .Build(),
                cts.Token).ConfigureAwait(false);
            await client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), cts.Token).ConfigureAwait(false);
            logger.LogInformation("MQTT geordnet beendet (availability = offline)");
        }
        catch (Exception ex)
        {
            logger.LogWarning("MQTT-Abmeldung unvollständig: {Error}", Describe(ex));
        }
    }

    private async Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, time, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Beenden
        }
    }

    // Nur Typ und Meldung; MQTTnet-Meldungen enthalten keine Zugangsdaten, der Redactor maskiert sie zusätzlich.
    private static string Describe(Exception ex) =>
        ex.InnerException is null ? $"{ex.GetType().Name}: {ex.Message}" : $"{ex.GetType().Name}: {ex.Message} ({ex.InnerException.GetType().Name})";

    private sealed class MqttNetSink(IMqttClient client) : IMqttSink
    {
        public async Task PublishAsync(string topic, string payload, bool retain, CancellationToken ct)
        {
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(payload)
                .WithRetainFlag(retain)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .Build();
            var result = await client.PublishAsync(message, ct).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                throw new InvalidOperationException($"PUBACK {result.ReasonCode}");
            }
        }
    }
}

/// <summary>Dry-Run: schreibt jede Nachricht mit Zeitstempel auf die Konsole und ins Log, sendet nichts.</summary>
public sealed class DryRunSink(TimeProvider time, ILogger<DryRunSink> logger) : IMqttSink
{
    public Task PublishAsync(string topic, string payload, bool retain, CancellationToken ct)
    {
        var stamp = time.GetUtcNow().UtcDateTime.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        Console.Out.WriteLine($"{stamp} MQTT {(retain ? "R" : "-")} {topic} {payload}");
        logger.LogInformation("dry-run publish {Topic} retain={Retain} {Payload}", topic, retain, payload);
        return Task.CompletedTask;
    }
}

/// <summary>Dienst für den Dry-Run: hängt den Sink einmal an den Hub.</summary>
public sealed class DryRunService(BridgeHub hub, DryRunSink sink, ILogger<DryRunService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Dry-Run: keine MQTT-Verbindung, Nachrichten nur auf Konsole/Log");
        await hub.AttachAsync(sink, stoppingToken).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await hub.PublishShutdownAsync(cancellationToken).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }
}
