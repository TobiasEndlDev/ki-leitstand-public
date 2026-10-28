using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Commands;

/// <summary>
/// Nur im Dry-Run (<c>--dry-run --command-file &lt;pfad&gt;</c>): neue Zeilen der Datei als Kommandos einspeisen,
/// Form <c>&lt;topic&gt; &lt;json&gt;</c> (nicht retained). Ersatz für den Broker bei lokalen Tests; durchläuft dieselbe Prüfkette.
/// </summary>
public sealed class DryRunCommandFeeder(string path, CommandDispatcher dispatcher, TimeProvider time, ILogger<DryRunCommandFeeder> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long offset = File.Exists(path) ? new FileInfo(path).Length : 0;
        logger.LogInformation("Dry-Run: Kommandos aus {Path} (ab Byte {Offset})", path, offset);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!File.Exists(path) || new FileInfo(path).Length <= offset)
            {
                continue;
            }

            string text;
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                stream.Seek(offset, SeekOrigin.Begin);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                text = await reader.ReadToEndAsync(stoppingToken).ConfigureAwait(false);
            }

            var lastNewline = text.LastIndexOf('\n');
            if (lastNewline < 0)
            {
                continue;
            }

            offset += Encoding.UTF8.GetByteCount(text[..(lastNewline + 1)]);
            foreach (var line in text[..lastNewline].Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                var space = line.IndexOf(' ');
                if (space <= 0)
                {
                    continue;
                }

                dispatcher.Enqueue(new IncomingCommand(line[..space], Encoding.UTF8.GetBytes(line[(space + 1)..]), Retained: false));
            }
        }
    }
}
