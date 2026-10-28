using System.Text.Json;
using HerdrBridge.Core;
using HerdrBridge.Strata;

namespace HerdrBridge.Mqtt;

/// <summary>Discovery-Nutzlasten nach contracts/mqtt-v1.md §8 (nur Anzeige-Entities, Phase 3).</summary>
public static class Discovery
{
    public const string NodeId = "herdr_bridge";

    public sealed record Entity(string Component, string ObjectId, string Payload)
    {
        public string Topic => $"homeassistant/{Component}/{NodeId}/{ObjectId}/config";
    }

    // Zustand unknown statt Rückfallwert: fehlt das Feld oder ist v ≠ 1, rendert die Vorlage "None" → HA: unknown.
    private static string CountTemplate(string field) =>
        "{{ value_json.counts." + field + " if value_json.v == 1 and value_json.counts is defined and value_json.counts." + field + " is defined else None }}";

    private const string TotalTemplate =
        "{{ value_json.counts.total if value_json.v == 1 and value_json.counts is defined and value_json.counts.total is defined else None }}";

    private const string LocalAiTemplate =
        "{{ value_json.status if value_json.v == 1 and value_json.status is defined else None }}";

    private const string OverviewAttributesTemplate =
        "{{ {'agents': value_json.agents, 'counts': value_json.counts, 'truncated': value_json.truncated, 'ts': value_json.ts} | tojson if value_json.v == 1 else {} | tojson }}";

    public static IReadOnlyList<Entity> All(string bridgeVersion) =>
    [
        new("binary_sensor", "bridge_online", Build(bridgeVersion, "binary_sensor", "bridge_online", "Agenten-Brücke online", w =>
        {
            w.WriteString("state_topic", Topics.Availability);
            w.WriteString("payload_on", Topics.Online);
            w.WriteString("payload_off", Topics.Offline);
            w.WriteString("device_class", "connectivity");
        }, AvailabilityKind.None)),

        new("sensor", "local_ai_status", Build(bridgeVersion, "sensor", "local_ai_status", "Lokale KI – Status", w =>
        {
            w.WriteString("state_topic", Topics.StateLocalAi);
            w.WriteString("value_template", LocalAiTemplate);
            w.WriteString("device_class", "enum");
            w.WriteStartArray("options");
            foreach (var option in LocalAiStatus.All)
            {
                w.WriteStringValue(option);
            }

            w.WriteEndArray();
        }, AvailabilityKind.Bridge)),

        CountSensor(bridgeVersion, "agents_working", "Agenten arbeiten", "working"),
        CountSensor(bridgeVersion, "agents_waiting", "Agenten warten auf dich", "blocked"),
        CountSensor(bridgeVersion, "agents_done_unseen", "Agenten fertig (ungesehen)", "done"),

        new("sensor", "agents_overview", Build(bridgeVersion, "sensor", "agents_overview", "Agenten – Übersicht", w =>
        {
            w.WriteString("state_topic", Topics.StateAgents);
            w.WriteString("value_template", TotalTemplate);
            w.WriteString("state_class", "measurement");
            w.WriteString("json_attributes_topic", Topics.StateAgents);
            w.WriteString("json_attributes_template", OverviewAttributesTemplate);
        }, AvailabilityKind.BridgeAndHerdr)),
    ];

    private static Entity CountSensor(string version, string objectId, string name, string field) =>
        new("sensor", objectId, Build(version, "sensor", objectId, name, w =>
        {
            w.WriteString("state_topic", Topics.StateAgents);
            w.WriteString("value_template", CountTemplate(field));
            w.WriteString("state_class", "measurement");
        }, AvailabilityKind.BridgeAndHerdr));

    private enum AvailabilityKind
    {
        None,
        Bridge,
        BridgeAndHerdr,
    }

    private static string Build(string version, string component, string objectId, string name, Action<Utf8JsonWriter> body, AvailabilityKind availability) =>
        Json.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("name", name);
            w.WriteString("unique_id", $"{NodeId}_{objectId}");
            w.WriteString("default_entity_id", $"{component}.{objectId switch
            {
                "bridge_online" => "agent_bridge_online",
                _ => objectId,
            }}");
            w.WriteNumber("qos", 1);
            body(w);

            switch (availability)
            {
                case AvailabilityKind.Bridge:
                    w.WriteStartArray("availability");
                    WriteAvailability(w, Topics.Availability);
                    w.WriteEndArray();
                    w.WriteString("availability_mode", "all");
                    break;
                case AvailabilityKind.BridgeAndHerdr:
                    w.WriteStartArray("availability");
                    WriteAvailability(w, Topics.Availability);
                    WriteAvailability(w, Topics.HerdrLink);
                    w.WriteEndArray();
                    w.WriteString("availability_mode", "all");
                    break;
            }

            w.WriteStartObject("device");
            w.WriteStartArray("identifiers");
            w.WriteStringValue("herdr_ha_bridge");
            w.WriteEndArray();
            w.WriteString("name", "Agenten-Brücke");
            w.WriteString("manufacturer", "ki-leitstand");
            w.WriteString("model", "herdr-ha-bridge");
            w.WriteString("sw_version", version);
            w.WriteEndObject();

            w.WriteStartObject("origin");
            w.WriteString("name", "herdr-ha-bridge");
            w.WriteString("sw_version", version);
            w.WriteEndObject();

            w.WriteEndObject();
        });

    private static void WriteAvailability(Utf8JsonWriter w, string topic)
    {
        w.WriteStartObject();
        w.WriteString("topic", topic);
        w.WriteString("payload_available", Topics.Online);
        w.WriteString("payload_not_available", Topics.Offline);
        w.WriteEndObject();
    }
}
