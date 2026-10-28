using HerdrBridge.Core;

namespace HerdrBridge.Agents;

public sealed record AgentCounts(int Working, int Blocked, int Done, int Idle, int Unknown)
{
    public int Total => Working + Blocked + Done + Idle + Unknown;

    public static AgentCounts From(IEnumerable<AgentView> agents)
    {
        int working = 0, blocked = 0, done = 0, idle = 0, unknown = 0;
        foreach (var a in agents)
        {
            switch (a.Status)
            {
                case AgentState.Working: working++; break;
                case AgentState.Blocked: blocked++; break;
                case AgentState.Done: done++; break;
                case AgentState.Idle: idle++; break;
                default: unknown++; break;
            }
        }

        return new AgentCounts(working, blocked, done, idle, unknown);
    }
}

/// <summary>Nutzlasten für <c>herdr/state/agents</c> (§5.1) und <c>herdr/event/agent_*</c> (§7).</summary>
public static class AgentPayloads
{
    public const int DefaultMaxAgents = 50;

    /// <param name="agents">bereits nach §5.4 sortiert (siehe <see cref="AgentTracker.BuildAllViews"/>)</param>
    public static string BuildState(IReadOnlyList<AgentView> agents, int maxAgents, DateTimeOffset ts)
    {
        var counts = AgentCounts.From(agents);
        var truncated = agents.Count > maxAgents;
        return Json.Write(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteString("ts", Iso.Format(ts));
            w.WriteStartObject("counts");
            w.WriteNumber("working", counts.Working);
            w.WriteNumber("blocked", counts.Blocked);
            w.WriteNumber("done", counts.Done);
            w.WriteNumber("idle", counts.Idle);
            w.WriteNumber("unknown", counts.Unknown);
            w.WriteNumber("total", counts.Total);
            w.WriteEndObject();
            w.WriteBoolean("truncated", truncated);
            w.WriteStartArray("agents");
            foreach (var a in agents.Take(maxAgents))
            {
                w.WriteStartObject();
                w.WriteString("id", a.Id);
                w.WriteBoolean("id_stable", a.IdStable);
                w.WriteString("workspace", a.Workspace);
                w.WriteString("label", a.Label);
                w.WriteNullableString("agent", a.Agent);
                w.WriteString("status", a.Status.ToWire());
                w.WriteString("since", Iso.Format(a.Since));
                w.WriteBoolean("since_exact", a.SinceExact);
                w.WriteBoolean("seen", a.Seen);
                w.WriteNullableString("title", a.Title);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    public static string BuildEvent(AgentTransition transition, DateTimeOffset ts)
    {
        var a = transition.Agent;
        return Json.Write(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteString("ts", Iso.Format(ts));
            w.WriteString("id", a.Id);
            w.WriteString("workspace", a.Workspace);
            w.WriteString("label", a.Label);
            w.WriteNullableString("agent", a.Agent);
            w.WriteString("status", a.Status.ToWire());
            w.WriteNullableString("previous", transition.Previous?.ToWire());
            w.WriteString("source", transition.Source);
            w.WriteEndObject();
        });
    }

    /// <summary>Topic für einen Übergang oder null, wenn kein Ereignis entsteht (nur nach blocked/done).</summary>
    public static string? EventTopic(AgentTransition transition)
    {
        if (transition.Previous == transition.Agent.Status)
        {
            return null;
        }

        return transition.Agent.Status switch
        {
            AgentState.Blocked => Topics.EventAgentBlocked,
            AgentState.Done => Topics.EventAgentDone,
            _ => null,
        };
    }
}

/// <summary>Technische Drossel: dasselbe Ereignis für denselben Agenten höchstens alle N Sekunden (§7).</summary>
public sealed class EventThrottle(TimeProvider time, TimeSpan window)
{
    private readonly Dictionary<(string Id, string Topic), DateTimeOffset> _last = new();

    public bool TryAcquire(string agentId, string topic)
    {
        var now = time.GetUtcNow();
        if (_last.TryGetValue((agentId, topic), out var last) && now - last < window)
        {
            return false;
        }

        _last[(agentId, topic)] = now;
        if (_last.Count > 1000)
        {
            foreach (var key in _last.Where(kv => now - kv.Value >= window).Select(kv => kv.Key).ToList())
            {
                _last.Remove(key);
            }
        }

        return true;
    }
}
