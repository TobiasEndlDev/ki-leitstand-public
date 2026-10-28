using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HerdrBridge.Commands;

/// <summary>
/// Merkt sich request_ids 24 h (cmd.schema.json). Begrenzte Größe gegen Speicher-Flut.
/// Mit <paramref name="file"/> zusätzlich dauerhaft (approval-v1 §10.8): je neue ID eine Zeile
/// <c>&lt;unix-sekunden&gt; &lt;request_id&gt;</c>; beim Start geladen, Abgelaufenes verworfen und die Datei verdichtet.
/// </summary>
public sealed partial class RequestIdStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private readonly Queue<(string Id, DateTimeOffset At)> _order = new();
    private readonly TimeProvider _time;
    private readonly TimeSpan _retention;
    private readonly int _capacity;
    private readonly string? _file;
    private int _appendedSinceCompact;

    public RequestIdStore(TimeProvider time, TimeSpan? retention = null, int capacity = 50_000, string? file = null)
    {
        _time = time;
        _retention = retention ?? TimeSpan.FromHours(24);
        _capacity = capacity;
        _file = file;
        if (_file is not null)
        {
            Load();
        }
    }

    /// <summary>Standardort: %LOCALAPPDATA%\herdr-ha-bridge\state\request-ids.txt</summary>
    public static string DefaultFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "herdr-ha-bridge", "state", "request-ids.txt");

    public enum Outcome
    {
        New,
        Duplicate,
        Full,
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _seen.Count;
            }
        }
    }

    /// <summary>Prüft und merkt die ID in einem Schritt.</summary>
    public Outcome TryAdd(string requestId)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            PruneLocked(now);
            if (_seen.ContainsKey(requestId))
            {
                return Outcome.Duplicate;
            }

            if (_seen.Count >= _capacity)
            {
                return Outcome.Full;
            }

            _seen[requestId] = now;
            _order.Enqueue((requestId, now));
            Persist(requestId, now);
            return Outcome.New;
        }
    }

    private void PruneLocked(DateTimeOffset now)
    {
        while (_order.Count > 0 && now - _order.Peek().At > _retention)
        {
            var (id, at) = _order.Dequeue();
            if (_seen.TryGetValue(id, out var stored) && stored == at)
            {
                _seen.Remove(id);
            }
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_file))
            {
                return;
            }

            var now = _time.GetUtcNow();
            foreach (var line in File.ReadLines(_file!))
            {
                var m = LinePattern().Match(line);
                if (!m.Success || !long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var secs))
                {
                    continue; // kaputte Zeile ignorieren
                }

                var at = DateTimeOffset.FromUnixTimeSeconds(secs);
                var id = m.Groups[2].Value;
                if (now - at > _retention || at > now + TimeSpan.FromMinutes(5) || _seen.ContainsKey(id) || _seen.Count >= _capacity)
                {
                    continue;
                }

                _seen[id] = at;
                _order.Enqueue((id, at));
            }

            Compact();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Datei nicht lesbar: nur Speicher (Replay-Schutz bleibt über das ts-Fenster).
        }
    }

    private void Persist(string id, DateTimeOffset at)
    {
        if (_file is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.AppendAllText(_file, Format(id, at), new UTF8Encoding(false));
            if (++_appendedSinceCompact > Math.Max(1000, _seen.Count))
            {
                Compact();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Compact()
    {
        var tmp = _file + ".tmp";
        var sb = new StringBuilder();
        foreach (var (id, at) in _order.Where(e => _seen.TryGetValue(e.Id, out var s) && s == e.At))
        {
            sb.Append(Format(id, at));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_file!)!);
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
        File.Move(tmp, _file!, overwrite: true);
        _appendedSinceCompact = 0;
    }

    private static string Format(string id, DateTimeOffset at) =>
        at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + " " + id + "\n";

    // request_id-Muster aus cmd.schema.json – fremde Inhalte in der Datei werden nicht übernommen.
    [GeneratedRegex(@"^(\d{1,12}) ([A-Za-z0-9_-]{8,64})\z", RegexOptions.CultureInvariant)]
    private static partial Regex LinePattern();
}

/// <summary>Höchstens eine Ausführung je Schlüssel und Intervall (approval-v1 §7: 1 Entscheidung/s).</summary>
public sealed class RateLimiter(TimeProvider time, TimeSpan interval)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _last = new(StringComparer.Ordinal);

    public bool TryAcquire(string key)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (_last.TryGetValue(key, out var last) && now - last < interval)
            {
                return false;
            }

            _last[key] = now;
            return true;
        }
    }
}

/// <summary>Gleitendes Fenster: höchstens <paramref name="max"/> Ereignisse je Schlüssel in <paramref name="window"/>.</summary>
public sealed class SlidingWindowLimiter(TimeProvider time, int max, TimeSpan window)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _events = new(StringComparer.Ordinal);

    public bool TryAcquire(string key)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (!_events.TryGetValue(key, out var q))
            {
                q = new Queue<DateTimeOffset>();
                _events[key] = q;
            }

            while (q.Count > 0 && now - q.Peek() >= window)
            {
                q.Dequeue();
            }

            if (q.Count >= max)
            {
                return false;
            }

            q.Enqueue(now);
            return true;
        }
    }
}
