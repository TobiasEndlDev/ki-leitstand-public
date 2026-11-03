using HerdrBridge.Config;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Workflow;

/// <summary>
/// Beobachter für den Eingang (workflow-v1 §3): Dateisystem-Ereignis plus Abgleich alle 30 s, dazu der Takt der Sitzungen.
/// Ohne <c>workflow.enabled</c> macht er nichts (kein Beobachter, keine Herdr-Aufrufe).
/// </summary>
public sealed class WorkflowHost(WorkflowService service, WorkflowConfig? config, TimeProvider time, ILogger<WorkflowHost> logger) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Republish = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (config is not { Enabled: true } || !service.Enabled)
        {
            return;
        }

        try
        {
            await service.InitializeAsync(stoppingToken).ConfigureAwait(false);
            using var signal = new SemaphoreSlim(0, 1);
            using var watcher = TryWatch(config.ResolvedDownloads, signal);
            using var timer = new PeriodicTimer(Tick, time);
            var lastScan = DateTimeOffset.MinValue;
            var lastPublish = time.GetUtcNow();
            do
            {
                var now = time.GetUtcNow();
                var signaled = signal.CurrentCount > 0 && signal.Wait(0, CancellationToken.None);
                if (signaled || service.HasPendingFiles || now - lastScan >= TimeSpan.FromSeconds(config.ScanSeconds))
                {
                    lastScan = now;
                    await Guard(() => service.ScanAsync(stoppingToken)).ConfigureAwait(false);
                }

                await Guard(() => service.TickAsync(stoppingToken)).ConfigureAwait(false);
                if (now - lastPublish >= Republish)
                {
                    lastPublish = now;
                    await Guard(() => service.FlushAsync(stoppingToken, force: true)).ConfigureAwait(false);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Beenden
        }
    }

    private FileSystemWatcher? TryWatch(string folder, SemaphoreSlim signal)
    {
        try
        {
            var watcher = new FileSystemWatcher(folder, "briefing-*") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
            FileSystemEventHandler handler = (_, _) => Release(signal);
            watcher.Created += handler;
            watcher.Changed += handler;
            watcher.Renamed += (_, _) => Release(signal);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException)
        {
            logger.LogWarning("Workflow: Dateiüberwachung nicht möglich ({Error}), nur Abgleich alle {Seconds} s", ex.GetType().Name, config?.ScanSeconds);
            return null;
        }
    }

    private static void Release(SemaphoreSlim signal)
    {
        try
        {
            signal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private async Task Guard(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError("Workflow: Durchlauf fehlgeschlagen ({Error})", ex.GetType().Name);
        }
    }
}
