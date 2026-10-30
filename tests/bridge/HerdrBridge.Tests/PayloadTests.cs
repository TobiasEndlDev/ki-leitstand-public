using System.Text.Json;
using HerdrBridge.Agents;
using HerdrBridge.Mqtt;
using HerdrBridge.Strata;
using static HerdrBridge.Tests.TestData;

namespace HerdrBridge.Tests;

public class AgentPayloadTests
{
    private static IReadOnlyList<AgentView> Agents(int count, string status = "working")
    {
        var b = new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1);
        for (var i = 1; i <= count; i++)
        {
            b.Pane($"w1:p{i}", "claude", i == 1 ? "blocked" : status, label: $"a{i:D3}");
        }

        var tracker = new AgentTracker();
        tracker.ApplySnapshot(b.Build(), T0);
        return tracker.BuildAllViews();
    }

    [Fact]
    public void State_HasContractShape()
    {
        var json = AgentPayloads.BuildState(Agents(2), 50, T0);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.Equal("2026-10-28T13:00:00Z", root.GetProperty("ts").GetString());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        var counts = root.GetProperty("counts");
        Assert.Equal(1, counts.GetProperty("working").GetInt32());
        Assert.Equal(1, counts.GetProperty("blocked").GetInt32());
        Assert.Equal(0, counts.GetProperty("done").GetInt32());
        Assert.Equal(0, counts.GetProperty("idle").GetInt32());
        Assert.Equal(0, counts.GetProperty("unknown").GetInt32());
        Assert.Equal(2, counts.GetProperty("total").GetInt32());

        var first = root.GetProperty("agents")[0];
        Assert.Equal(
            ["id", "id_stable", "workspace", "label", "agent", "status", "since", "since_exact", "seen", "title"],
            first.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("blocked", first.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("title").ValueKind);
        Assert.DoesNotContain("\n", json);
    }

    [Fact]
    public void State_TruncatesAbove50_CountsStillCoverAll()
    {
        var json = AgentPayloads.BuildState(Agents(60), 50, T0);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(50, root.GetProperty("agents").GetArrayLength());
        Assert.Equal(60, root.GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal(59, root.GetProperty("counts").GetProperty("working").GetInt32());
        // Sortierung: blocked zuerst bleibt in der gekürzten Liste
        Assert.Equal("blocked", root.GetProperty("agents")[0].GetProperty("status").GetString());
    }

    [Fact]
    public void State_Exactly50_IsNotTruncated()
    {
        using var doc = JsonDocument.Parse(AgentPayloads.BuildState(Agents(50), 50, T0));
        Assert.False(doc.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal(50, doc.RootElement.GetProperty("agents").GetArrayLength());
    }

    [Fact]
    public void State_Empty_HasZeroCountsOnlyAfterRealSnapshot()
    {
        using var doc = JsonDocument.Parse(AgentPayloads.BuildState([], 50, T0));
        Assert.Equal(0, doc.RootElement.GetProperty("counts").GetProperty("total").GetInt32());
    }

    [Fact]
    public void Event_HasContractShape()
    {
        var view = Agents(1)[0];
        var json = AgentPayloads.BuildEvent(new AgentTransition(view, AgentState.Working, TransitionSources.Event), T0);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(
            ["v", "ts", "id", "workspace", "label", "agent", "status", "previous", "source"],
            doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("working", doc.RootElement.GetProperty("previous").GetString());
        Assert.Equal("event", doc.RootElement.GetProperty("source").GetString());

        var json2 = AgentPayloads.BuildEvent(new AgentTransition(view, null, TransitionSources.Resync), T0);
        using var doc2 = JsonDocument.Parse(json2);
        Assert.Equal(JsonValueKind.Null, doc2.RootElement.GetProperty("previous").ValueKind);
        Assert.Equal("resync", doc2.RootElement.GetProperty("source").GetString());
    }

    [Fact]
    public void Timestamps_AreUtcSecondsWithZ()
    {
        Assert.Equal("2026-10-28T13:05:00Z", Core.Iso.Format(new DateTimeOffset(2026, 10, 28, 14, 5, 0, 789, TimeSpan.FromHours(1))));
    }
}

public class LocalAiPayloadTests
{
    [Fact]
    public void MissingValues_AreNull_NeverZero()
    {
        var json = new LocalAiState(LocalAiStatus.Unknown, null, null, null, T0, "timeout").ToJson(T0);
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        Assert.Equal(1, r.GetProperty("v").GetInt32());
        Assert.Equal("unbekannt", r.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("model").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("max_context").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("queued").ValueKind);
        Assert.Equal("timeout", r.GetProperty("detail").GetString());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("mode").ValueKind); // v1.1: Modus unbekannt → null
        Assert.Contains("\"unbekannt\"", json); // UTF-8 im Klartext, nicht \u-escaped
    }

    [Fact]
    public void Umlauts_AreWrittenAsUtf8()
    {
        var json = new LocalAiState(LocalAiStatus.Busy, "m", 1, 2, T0, null).ToJson(T0);
        Assert.Contains("beschäftigt", json);
    }
}

public class DiscoveryTests
{
    private static readonly IReadOnlyList<Discovery.Entity> Entities = Discovery.All("0.3.0");

    private static JsonElement Config(string objectId)
    {
        var e = Entities.Single(x => x.ObjectId == objectId);
        return JsonDocument.Parse(e.Payload).RootElement;
    }

    [Fact]
    public void DisplayAndControlEntities_V11()
    {
        Assert.Equal(
            [
                "homeassistant/binary_sensor/herdr_bridge/bridge_online/config",
                "homeassistant/sensor/herdr_bridge/local_ai_status/config",
                "homeassistant/sensor/herdr_bridge/agents_working/config",
                "homeassistant/sensor/herdr_bridge/agents_waiting/config",
                "homeassistant/sensor/herdr_bridge/agents_done_unseen/config",
                "homeassistant/sensor/herdr_bridge/agents_overview/config",
                "homeassistant/sensor/herdr_bridge/agents_pending_approvals/config",
                "homeassistant/select/herdr_bridge/agents_target/config",
                "homeassistant/button/herdr_bridge/agents_stop/config",
                "homeassistant/select/herdr_bridge/agents_job/config",
                "homeassistant/button/herdr_bridge/agents_job_run/config",
                "homeassistant/select/herdr_bridge/local_ai_mode/config",
                "homeassistant/sensor/herdr_bridge/leitstand_report/config",
                "homeassistant/text/herdr_bridge/leitstand_question/config",
                "homeassistant/button/herdr_bridge/leitstand_ask/config",
            ],
            Entities.Select(e => e.Topic).ToArray());
        Assert.Equal(["leitstand_question"], Entities.Where(e => e.Component is "text").Select(e => e.ObjectId).ToArray()); // v1.3 §15.2
    }

    [Theory]
    [InlineData("bridge_online", "binary_sensor.agent_bridge_online")]
    [InlineData("local_ai_status", "sensor.local_ai_status")]
    [InlineData("agents_working", "sensor.agents_working")]
    [InlineData("agents_waiting", "sensor.agents_waiting")]
    [InlineData("agents_done_unseen", "sensor.agents_done_unseen")]
    [InlineData("agents_overview", "sensor.agents_overview")]
    public void UniqueIdAndDefaultEntityId(string objectId, string entityId)
    {
        var c = Config(objectId);
        Assert.Equal($"herdr_bridge_{objectId}", c.GetProperty("unique_id").GetString());
        Assert.Equal(entityId, c.GetProperty("default_entity_id").GetString());
        Assert.False(c.TryGetProperty("object_id", out _));
        Assert.Equal(1, c.GetProperty("qos").GetInt32());

        var device = c.GetProperty("device");
        Assert.Equal("herdr_ha_bridge", device.GetProperty("identifiers")[0].GetString());
        Assert.Equal("Agenten-Brücke", device.GetProperty("name").GetString());
        Assert.Equal("ki-leitstand", device.GetProperty("manufacturer").GetString());
        Assert.Equal("herdr-ha-bridge", device.GetProperty("model").GetString());
        Assert.Equal("0.3.0", device.GetProperty("sw_version").GetString());
        Assert.Equal("herdr-ha-bridge", c.GetProperty("origin").GetProperty("name").GetString());
    }

    [Fact]
    public void BridgeOnline_HasNoAvailability_AndMapsPayloads()
    {
        var c = Config("bridge_online");
        Assert.False(c.TryGetProperty("availability", out _));
        Assert.False(c.TryGetProperty("availability_topic", out _));
        Assert.Equal("herdr/bridge/availability", c.GetProperty("state_topic").GetString());
        Assert.Equal("online", c.GetProperty("payload_on").GetString());
        Assert.Equal("offline", c.GetProperty("payload_off").GetString());
        Assert.Equal("connectivity", c.GetProperty("device_class").GetString());
    }

    [Fact]
    public void LocalAi_BridgeAvailabilityOnly_EnumWithSixOptions_InclRuht()
    {
        var c = Config("local_ai_status");
        var av = c.GetProperty("availability").EnumerateArray().Select(a => a.GetProperty("topic").GetString()!).ToArray();
        Assert.Equal(["herdr/bridge/availability"], av);
        Assert.Equal("enum", c.GetProperty("device_class").GetString());
        Assert.Equal(["aus", "lädt", "bereit", "beschäftigt", "ruht", "unbekannt"],
            c.GetProperty("options").EnumerateArray().Select(o => o.GetString()!).ToArray());
        Assert.Equal("herdr/state/local_ai", c.GetProperty("state_topic").GetString());
    }

    [Theory]
    [InlineData("agents_working", "working")]
    [InlineData("agents_waiting", "blocked")]
    [InlineData("agents_done_unseen", "done")]
    [InlineData("agents_overview", "total")]
    public void AgentSensors_BridgeAndHerdrAvailability_TemplateWithoutFallback(string objectId, string field)
    {
        var c = Config(objectId);
        var av = c.GetProperty("availability").EnumerateArray().Select(a => a.GetProperty("topic").GetString()!).ToArray();
        Assert.Equal(["herdr/bridge/availability", "herdr/bridge/herdr"], av);
        Assert.Equal("all", c.GetProperty("availability_mode").GetString());
        Assert.Equal("herdr/state/agents", c.GetProperty("state_topic").GetString());
        if (objectId == "agents_overview")
        {
            // §8: state_class: measurement nur für die drei Zähl-Sensoren.
            Assert.False(c.TryGetProperty("state_class", out _));
        }
        else
        {
            Assert.Equal("measurement", c.GetProperty("state_class").GetString());
        }

        Assert.False(c.TryGetProperty("unit_of_measurement", out _));

        var template = c.GetProperty("value_template").GetString()!;
        Assert.Contains($"value_json.counts.{field}", template);
        Assert.Contains("value_json.v == 1", template);
        Assert.DoesNotContain("default", template);
        Assert.DoesNotContain("| int", template);
        Assert.DoesNotContain("else 0", template);
        Assert.EndsWith("else None }}", template);
    }

    [Fact]
    public void Overview_AttributesFromWholePayload()
    {
        var c = Config("agents_overview");
        Assert.Equal("herdr/state/agents", c.GetProperty("json_attributes_topic").GetString());
        var t = c.GetProperty("json_attributes_template").GetString()!;
        foreach (var key in new[] { "agents", "counts", "truncated", "ts" })
        {
            Assert.Contains($"'{key}': value_json.{key}", t);
        }
    }
}
