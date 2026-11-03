using System.Reflection;
using HerdrBridge.Agents;
using HerdrBridge.Approvals;
using HerdrBridge.Audit;
using HerdrBridge.Commands;
using HerdrBridge.Jobs;
using HerdrBridge.Config;
using HerdrBridge.Herdr;
using HerdrBridge.Logging;
using HerdrBridge.Mqtt;
using HerdrBridge.Power;
using HerdrBridge.Secrets;
using HerdrBridge.Strata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (ArgValue(args, "--vorpruefen") is { } briefingFile)
        {
            return await Workflow.PreCheckCli.RunAsync(briefingFile, ArgValue(args, "--register"), ArgValue(args, "--ausnahmen"), Console.Out, Console.Error, TimeProvider.System)
                .ConfigureAwait(false);
        }

        var dryRun = args.Contains("--dry-run");
        var console = dryRun || args.Contains("--console");
        var configPath = ArgValue(args, "--config") ?? BridgeConfig.DefaultPath;
        if (!console)
        {
            Core.ConsoleWindow.HideIfOwnedAlone();
        }

        BridgeConfig config;
        try
        {
            // Ausdrücklich angegebene Konfiguration muss existieren (sonst liefe die Bridge still mit Standardwerten).
            if (ArgValue(args, "--config") is not null && !File.Exists(configPath))
            {
                throw new InvalidDataException($"Konfigurationsdatei nicht gefunden: {configPath}");
            }

            config = File.Exists(configPath) ? BridgeConfig.Load(configPath) : new BridgeConfig();

            // Kommandos aus Datei nur im Dry-Run und nur mit ausdrücklich gesetztem Herdr-Socket (nie implizit die Arbeits-Session).
            if (ArgValue(args, "--command-file") is not null && (!dryRun || string.IsNullOrWhiteSpace(config.Herdr.SocketPath)))
            {
                throw new InvalidDataException("--command-file nur mit --dry-run und gesetztem herdr.socket_path");
            }
            if (!dryRun && string.IsNullOrWhiteSpace(config.Mqtt.Host))
            {
                throw new InvalidDataException($"mqtt.host fehlt (Konfiguration: {configPath})");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or YamlDotNet.Core.YamlException)
        {
            await Console.Error.WriteLineAsync("Konfiguration ungültig: " + ex.Message).ConfigureAwait(false);
            return 2;
        }

        var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?.Split('+')[0] ?? "0.0.0";

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        var level = Enum.TryParse<LogLevel>(config.Logging.Level, ignoreCase: true, out var l) ? l : LogLevel.Information;
        builder.Logging.AddProvider(new JsonLineLoggerProvider(
            config.Logging.ResolvedDirectory,
            (long)config.Logging.MaxFileMegabytes * 1024 * 1024,
            config.Logging.MaxFiles,
            console && !dryRun,
            level));

        AddBridgeServices(builder.Services, config, version, dryRun, ArgValue(args, "--command-file"));

        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("HerdrBridge");
        logger.LogInformation("herdr-ha-bridge {Version} startet (dry-run: {DryRun}, Herdr-Protokoll erwartet {Protocol})",
            version, dryRun, config.Herdr.ExpectedProtocol);
        var (socketPath, socketSource) = NamedPipeHerdrTransport.ResolveSocketPath(config.Herdr.SocketPath);
        logger.LogInformation("Herdr-Socket: {SocketPath} (Quelle: {Source})", socketPath, socketSource);
        await host.RunAsync().ConfigureAwait(false);
        logger.LogInformation("herdr-ha-bridge beendet");
        return 0;
    }

    public static void AddBridgeServices(IServiceCollection services, BridgeConfig config, string version, bool dryRun,
        string? commandFile = null)
    {
        services.AddSingleton(config);
        services.AddSingleton(config.Mqtt);
        services.AddSingleton(config.Strata);
        services.AddSingleton(config.Herdr);
        services.AddSingleton(config.Agents);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISecretSource, WindowsSecretSource>();

        services.AddSingleton(sp => new BridgeHub(
            sp.GetRequiredService<TimeProvider>(), config.Agents, config.Herdr.ExpectedProtocol, version,
            sp.GetRequiredService<ILogger<BridgeHub>>()));

        services.AddSingleton<IHerdrTransport>(_ => new NamedPipeHerdrTransport(
            NamedPipeHerdrTransport.ResolveSocketPath(config.Herdr.SocketPath).Path, TimeSpan.FromSeconds(2)));
        services.AddSingleton(sp => new HerdrClient(sp.GetRequiredService<IHerdrTransport>(),
            TimeSpan.FromSeconds(config.Herdr.RequestTimeoutSeconds)));
        services.AddSingleton<AgentTracker>();
        services.AddSingleton<IStrataProbe>(_ => new StrataProbe(config.Strata));
        services.AddSingleton<IStrataControl>(_ => new StrataControl(config.Strata));
        services.AddSingleton<IAuditLog>(sp => new JsonlAuditLog(config.Audit.ResolvedDirectory, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new RequestIdStore(sp.GetRequiredService<TimeProvider>(), file: config.State.RequestIdsFile));
        services.AddSingleton(sp => new ApprovalStore(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new ApprovalService(sp.GetRequiredService<ApprovalStore>(), sp.GetRequiredService<BridgeHub>(),
            sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<ApprovalService>>(),
            herdrSocketPath: NamedPipeHerdrTransport.ResolveSocketPath(config.Herdr.SocketPath).Path));
        services.AddSingleton<IJobSource>(sp =>
        {
            var logger = sp.GetRequiredService<ILogger<FileJobSource>>();
            if (!string.IsNullOrWhiteSpace(config.Jobs.Path))
            {
                // mqtt-v1 §14.7.2: Vorgabe ist %APPDATA%\herdr-ha-bridge\jobs.yaml (außerhalb jedes Agenten-Arbeitsordners).
                logger.LogWarning("jobs.path gesetzt ({Path}) – abweichend von der Vorgabe; nur für Tests verwenden", config.Jobs.ResolvedPath);
            }

            return new FileJobSource(config.Jobs.ResolvedPath, logger);
        });
        services.AddSingleton<JobService>();
        services.AddSingleton<StrataMonitor>();
        services.AddSingleton<Leitstand.LeitstandService>();
        services.AddSingleton<IPowerPlatform, WindowsPowerPlatform>();
        services.AddSingleton<IPowerSystemReader, WindowsPowerSystemReader>();
        services.AddSingleton<PowerService>();
        services.AddSingleton(config.Workflow ?? new WorkflowConfig());
        services.AddSingleton<Workflow.WorkflowService>();
        services.AddSingleton(sp =>
        {
            var processor = ActivatorUtilities.CreateInstance<CommandProcessor>(sp);
            var monitor = sp.GetRequiredService<StrataMonitor>();
            processor.RefreshLocalAi = async ct => await monitor.CheckOnceAsync(ct).ConfigureAwait(false);
            return processor;
        });
        services.AddSingleton<CommandDispatcher>();

        // Reihenfolge der Dienste: zuerst die MQTT-Seite (hängt den Sink an), dann die Quellen.
        if (dryRun)
        {
            services.AddSingleton<DryRunSink>();
            services.AddHostedService<DryRunService>();
            if (commandFile is not null)
            {
                services.AddHostedService(sp => new DryRunCommandFeeder(commandFile, sp.GetRequiredService<CommandDispatcher>(),
                    sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<DryRunCommandFeeder>>()));
            }
        }
        else
        {
            services.AddHostedService<MqttConnectionService>();
        }

        services.AddHostedService<AgentsPublisher>();
        services.AddHostedService<HerdrMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<StrataMonitor>());
        services.AddHostedService(sp => sp.GetRequiredService<ApprovalService>());
        services.AddHostedService(sp => sp.GetRequiredService<JobService>());
        services.AddHostedService(sp => sp.GetRequiredService<Leitstand.LeitstandService>());
        services.AddHostedService(sp => sp.GetRequiredService<PowerService>());
        services.AddHostedService<Workflow.WorkflowHost>();
        services.AddHostedService(sp => sp.GetRequiredService<CommandDispatcher>());
    }

    private static string? ArgValue(string[] args, string name)
    {
        var idx = Array.IndexOf(args, name);
        return idx >= 0 && idx + 1 < args.Length ? args[idx + 1] : null;
    }
}

/// <summary>Zusammenfassung und 5-min-Neuveröffentlichung von <c>herdr/state/agents</c>.</summary>
public sealed class AgentsPublisher(BridgeHub hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await hub.RunAgentsLoopAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Beenden
        }
    }
}
