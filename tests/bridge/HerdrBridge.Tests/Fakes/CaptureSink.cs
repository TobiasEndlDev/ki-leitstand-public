using System.Text.Json;
using HerdrBridge.Mqtt;

namespace HerdrBridge.Tests.Fakes;

internal sealed record Published(DateTime At, string Topic, string Payload, bool Retain)
{
    public JsonElement Json => JsonDocument.Parse(Payload).RootElement;
}

/// <summary>Merkt sich alle Veröffentlichungen in Reihenfolge.</summary>
internal sealed class CaptureSink : IMqttSink
{
    private readonly Lock _gate = new();
    private readonly List<Published> _messages = [];

    public IReadOnlyList<Published> Messages
    {
        get
        {
            lock (_gate)
            {
                return _messages.ToList();
            }
        }
    }

    public Task PublishAsync(string topic, string payload, bool retain, CancellationToken ct)
    {
        lock (_gate)
        {
            _messages.Add(new Published(DateTime.UtcNow, topic, payload, retain));
        }

        return Task.CompletedTask;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _messages.Clear();
        }
    }

    public async Task<Published> WaitForAsync(Func<Published, bool> predicate, TimeSpan? timeout = null, int skip = 0)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            var match = Messages.Where(predicate).Skip(skip).FirstOrDefault();
            if (match is not null)
            {
                return match;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("Nachricht nicht veröffentlicht. Bisher: " +
            string.Join(" | ", Messages.Select(m => m.Topic + "=" + Trunc(m.Payload))));
    }

    private static string Trunc(string s) => s.Length > 80 ? s[..80] + "…" : s;
}
