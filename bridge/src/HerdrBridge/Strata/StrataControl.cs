using System.Diagnostics;
using System.Text;
using HerdrBridge.Config;

namespace HerdrBridge.Strata;

/// <summary>Modus der lokalen KI setzen (Aktion <c>local_ai_mode</c>).</summary>
public interface IStrataControl
{
    /// <param name="mode"><c>bereit</c> oder <c>aus</c></param>
    Task<CommandProbeResult> SetModeAsync(string mode, CancellationToken ct);
}

/// <summary>
/// <c>strata launch --preset "IQ2_XS 64K" --yes --no-tui</c> bzw. <c>strata launch --stop --preset "IQ2_XS 64K"</c>
/// (contracts/strata-control.md): voller Pfad, Argument-Array, Ausgabe wird gelesen und verworfen, nie geloggt
/// (enthält den Anfang des Keys und die Tailscale-Adresse).
/// </summary>
public sealed class StrataControl(StrataConfig config) : IStrataControl
{
    public static IReadOnlyList<string> Arguments(string mode, string preset) => mode switch
    {
        "bereit" => ["launch", "--preset", preset, "--yes", "--no-tui"],
        "aus" => ["launch", "--stop", "--preset", preset],
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public async Task<CommandProbeResult> SetModeAsync(string mode, CancellationToken ct)
    {
        var path = config.ResolvedCliPath;
        if (!File.Exists(path))
        {
            return new CommandProbeResult(ProbeOutcome.Failed, null, null);
        }

        var psi = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in Arguments(mode, config.Preset))
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new CommandProbeResult(ProbeOutcome.Failed, null, null);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new CommandProbeResult(ProbeOutcome.Failed, null, null);
        }

        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(mode == "bereit" ? config.StartTimeoutSeconds : config.CommandTimeoutSeconds * 3));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            _ = await stdout.ConfigureAwait(false);
            _ = await stderr.ConfigureAwait(false);

            // Ausgabe absichtlich nicht weitergeben.
            return new CommandProbeResult(ProbeOutcome.Ok, process.ExitCode, null);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return new CommandProbeResult(ProbeOutcome.Timeout, null, null);
        }
    }
}
