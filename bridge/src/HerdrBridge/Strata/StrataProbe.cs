using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using HerdrBridge.Config;

namespace HerdrBridge.Strata;

/// <summary>
/// Echte Strata-Abfragen. Gibt nie Antworttexte oder Prozessausgaben ins Log;
/// der Key geht nur in den Header der einzelnen /metrics-Anfrage.
/// </summary>
public sealed class StrataProbe : IStrataProbe, IDisposable
{
    private const int MaxBodyBytes = 1024 * 1024;
    private readonly HttpClient _http;
    private readonly StrataConfig _config;

    public StrataProbe(StrataConfig config, HttpMessageHandler? handler = null)
    {
        _config = config;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = new Uri($"http://{config.Host}:{config.Port}/");
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public Task<HttpProbeResult> GetHealthAsync(CancellationToken ct) => GetAsync("health", null, ct);

    public Task<HttpProbeResult> GetMetricsAsync(string apiKey, CancellationToken ct) => GetAsync("metrics", apiKey, ct);

    private async Task<HttpProbeResult> GetAsync(string path, string? apiKey, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_config.HttpTimeoutSeconds));
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var body = await ReadLimitedAsync(response.Content, timeout.Token).ConfigureAwait(false);
            return new HttpProbeResult(ProbeOutcome.Ok, (int)response.StatusCode, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return HttpProbeResult.TimedOut;
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            return HttpProbeResult.Unreachable;
        }
        catch (HttpRequestException)
        {
            return new HttpProbeResult(ProbeOutcome.Failed, null, null);
        }
    }

    private static async Task<string?> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBodyBytes)
            {
                return null;
            }
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary><c>strata launch --status --output json</c> – voller Pfad, Argument-Array, Ausgabe nie loggen.</summary>
    public async Task<CommandProbeResult> GetLaunchStatusAsync(CancellationToken ct)
    {
        var path = _config.ResolvedCliPath;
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
        foreach (var arg in new[] { "launch", "--status", "--output", "json" })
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
        timeout.CancelAfter(TimeSpan.FromSeconds(_config.CommandTimeoutSeconds));
        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            return new CommandProbeResult(ProbeOutcome.Ok, process.ExitCode, stdout);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return new CommandProbeResult(ProbeOutcome.Timeout, null, null);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // schon beendet
        }
    }

    public void Dispose() => _http.Dispose();
}
