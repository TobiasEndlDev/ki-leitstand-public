using HerdrBridge.Config;
using HerdrBridge.Mqtt;
using HerdrBridge.Secrets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Strata;

/// <summary>Fragt Strata alle 30 s ab und veröffentlicht <c>herdr/state/local_ai</c>.</summary>
public sealed class StrataMonitor(
    IStrataProbe probe,
    ISecretSource secrets,
    BridgeHub hub,
    StrataConfig config,
    TimeProvider time,
    ILogger<StrataMonitor> logger) : BackgroundService
{
    private string? _lastStatus;
    private string? _lastDetail;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await hub.SetLocalAiAsync(LocalAiState.Pending, stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(config.PollIntervalSeconds), time);
        do
        {
            await CheckOnceAsync(stoppingToken).ConfigureAwait(false);
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    public async Task<LocalAiState> CheckOnceAsync(CancellationToken ct)
    {
        LocalAiState state;
        try
        {
            // Key bei jeder Abfrage neu lesen (Key-Wechsel ohne Neustart).
            var key = secrets.GetStrataApiKey();
            state = await StrataEvaluator.EvaluateAsync(probe, key, time.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Nur der Typ – Meldungen könnten Teile von Antworten enthalten.
            logger.LogWarning("Strata-Abfrage fehlgeschlagen: {Error}", ex.GetType().Name);
            state = new LocalAiState(LocalAiStatus.Unknown, null, null, null, time.GetUtcNow(), "internal_error");
        }

        if (state.Status != _lastStatus || state.Detail != _lastDetail)
        {
            logger.LogInformation("Lokale KI: {Status} (detail {Detail})", state.Status, state.Detail ?? "-");
            _lastStatus = state.Status;
            _lastDetail = state.Detail;
        }

        await hub.SetLocalAiAsync(state, ct).ConfigureAwait(false);
        return state;
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
