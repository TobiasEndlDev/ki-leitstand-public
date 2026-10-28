using System.IO.Pipes;
using System.Text;

namespace HerdrBridge.Herdr;

/// <summary>Öffnet eine Verbindung zum lokalen Herdr-API-Socket.</summary>
public interface IHerdrTransport
{
    /// <summary>Anzeige-/Diagnosename (Pfad ohne Benutzernamen wird nicht garantiert – nicht in Nutzlasten verwenden).</summary>
    string Endpoint { get; }

    Task<Stream> ConnectAsync(CancellationToken ct);

    /// <summary>Kennung der laufenden Server-Instanz (Inhalt der Socket-Markerdatei) oder null.</summary>
    string? ReadInstanceMarker();
}

/// <summary>
/// Herdr unter Windows: Der API-"Socket" ist eine Named Pipe, deren Name der volle Socket-Pfad ist
/// (z. B. <c>\\.\pipe\C:\Users\…\herdr\herdr.sock</c>). Unter demselben Pfad liegt zusätzlich eine
/// kleine Datei mit <c>&lt;pid&gt;:&lt;startzeit&gt;</c> des Servers – sie dient als Instanzkennung,
/// um einen Herdr-Neustart von einer bloßen Wiederverbindung zu unterscheiden.
/// Jede Anfrage braucht eine eigene Verbindung (Herdr schließt nach der Antwort).
/// </summary>
public sealed class NamedPipeHerdrTransport(string socketPath, TimeSpan connectTimeout) : IHerdrTransport
{
    public string Endpoint => socketPath;

    public async Task<Stream> ConnectAsync(CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", socketPath, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync((int)connectTimeout.TotalMilliseconds, ct).ConfigureAwait(false);
            return pipe;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw new HerdrUnavailableException("Herdr-Socket nicht erreichbar", ex);
        }
    }

    public string? ReadInstanceMarker()
    {
        try
        {
            if (!File.Exists(socketPath))
            {
                return null;
            }

            var text = File.ReadAllText(socketPath, Encoding.UTF8).Trim();
            return text.Length is > 0 and <= 128 ? text : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Socket-Pfad, ausdrücklich vor implizit: (1) <c>herdr.socket_path</c> aus bridge.yaml, (2) HERDR_SOCKET_PATH,
    /// (3) %APPDATA%\herdr\herdr.sock. Liefert zusätzlich die Quelle (<c>config</c>|<c>env</c>|<c>default</c>) fürs Log.
    /// </summary>
    public static (string Path, string Source) ResolveSocketPath(string? configured, Func<string, string?>? getEnv = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return (Environment.ExpandEnvironmentVariables(configured), "config");
        }

        var fromEnv = getEnv("HERDR_SOCKET_PATH");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return (fromEnv, "env");
        }

        return (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "herdr", "herdr.sock"), "default");
    }
}

/// <summary>Liest Zeilen (NDJSON) mit Längenbegrenzung.</summary>
internal sealed class LineReader(Stream stream, int maxLineBytes)
{
    private readonly byte[] _buffer = new byte[16 * 1024];
    private readonly MemoryStream _line = new();
    private int _pos;
    private int _len;

    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        _line.SetLength(0);
        while (true)
        {
            if (_pos >= _len)
            {
                _len = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
                _pos = 0;
                if (_len == 0)
                {
                    return _line.Length > 0 ? Decode() : null;
                }
            }

            var idx = Array.IndexOf(_buffer, (byte)'\n', _pos, _len - _pos);
            if (idx >= 0)
            {
                _line.Write(_buffer, _pos, idx - _pos);
                _pos = idx + 1;
                return Decode();
            }

            _line.Write(_buffer, _pos, _len - _pos);
            _pos = _len;
            if (_line.Length > maxLineBytes)
            {
                throw new HerdrProtocolException("Herdr-Zeile überschreitet die Höchstlänge");
            }
        }
    }

    private string Decode()
    {
        var text = Encoding.UTF8.GetString(_line.GetBuffer(), 0, (int)_line.Length);
        return text.TrimEnd('\r');
    }
}
