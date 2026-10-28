namespace HerdrBridge.Commands;

/// <summary>Merkt sich request_ids 24 h (cmd.schema.json). Begrenzte Größe gegen Speicher-Flut.</summary>
public sealed class RequestIdStore(TimeProvider time, TimeSpan? retention = null, int capacity = 50_000)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private readonly Queue<(string Id, DateTimeOffset At)> _order = new();
    private readonly TimeSpan _retention = retention ?? TimeSpan.FromHours(24);

    public enum Outcome
    {
        New,
        Duplicate,
        Full,
    }

    /// <summary>Prüft und merkt die ID in einem Schritt.</summary>
    public Outcome TryAdd(string requestId)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            while (_order.Count > 0 && now - _order.Peek().At > _retention)
            {
                var (id, at) = _order.Dequeue();
                if (_seen.TryGetValue(id, out var stored) && stored == at)
                {
                    _seen.Remove(id);
                }
            }

            if (_seen.ContainsKey(requestId))
            {
                return Outcome.Duplicate;
            }

            if (_seen.Count >= capacity)
            {
                return Outcome.Full;
            }

            _seen[requestId] = now;
            _order.Enqueue((requestId, now));
            return Outcome.New;
        }
    }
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
