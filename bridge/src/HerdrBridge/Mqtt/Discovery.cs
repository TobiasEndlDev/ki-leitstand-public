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

    /// <summary>Job-Auswahl: Anzeige-Titel → job_id.</summary>
    public sealed record JobOption(string Id, string Title);

    /// <summary>Dynamische Optionen (Agent-IDs, Jobs); Änderungen → Discovery neu (§14.3).</summary>
    public sealed record Options(IReadOnlyList<string> AgentIds, IReadOnlyList<JobOption> Jobs, bool Power = false, bool Workflow = false)
    {
        public static readonly Options Empty = new([], []);
    }

    /// <summary>Platzhalter-Option, wenn es keine Agenten bzw. Jobs gibt (HA braucht mindestens eine Option).</summary>
    public const string NoneOption = "keiner";

    public static IReadOnlyList<Entity> All(string bridgeVersion) => All(bridgeVersion, Options.Empty);

    public static IReadOnlyList<Entity> All(string bridgeVersion, Options options) =>
    [
        new("binary_sensor", "bridge_online", Build(bridgeVersion, "binary_sensor", "bridge_online", "Agenten-Brücke online", w =>
        {
            w.WriteString("state_topic", Topics.Availability);
            w.WriteString("payload_on", Topics.Online);
            w.WriteString("payload_off", Topics.Offline);
            w.WriteString("device_class", "connectivity");
            w.WriteString("json_attributes_topic", Topics.Info);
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
            w.WriteString("json_attributes_topic", Topics.StateAgents);
            w.WriteString("json_attributes_template", OverviewAttributesTemplate);
        }, AvailabilityKind.BridgeAndHerdr)),

        .. Phase4(bridgeVersion, options),
        .. Phase5(bridgeVersion),
        .. PowerEntities(bridgeVersion, options.Power),
        .. WorkflowEntities(bridgeVersion, options.Workflow),
    ];

    // request_id aus Zeitstempel in Mikrosekunden (Schema: ^[A-Za-z0-9_-]{8,64}$), ts mit Zeitzone (utcnow().isoformat()).
    private static string RequestIdExpr(string prefix) =>
        "'" + prefix + "' ~ ((as_timestamp(now()) * 1000000) | int | string)";

    private const string TsExpr = "utcnow().isoformat()";

    private static readonly System.Text.Json.JsonSerializerOptions TemplateJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static string StopTemplate =>
        "{{ {'v': 1, 'action': 'agent_stop', 'request_id': " + RequestIdExpr("btn-") + ", 'ts': " + TsExpr
        + ", 'target': states('select.agents_target')} | tojson }}";

    /// <summary>Titel → job_id als Jinja-Dict (JSON-Literal); unbekannter Titel → <c>unbekannt</c> (Bridge: unknown_job).</summary>
    internal static string JobRunTemplate(IReadOnlyList<JobOption> jobs) =>
        "{% set m = " + System.Text.Json.JsonSerializer.Serialize(jobs.ToDictionary(j => j.Title, j => j.Id), TemplateJson) + " %}"
        + "{{ {'v': 1, 'action': 'job_run', 'request_id': " + RequestIdExpr("btn-") + ", 'ts': " + TsExpr
        + ", 'job_id': m.get(states('select.agents_job'), 'unbekannt')} | tojson }}";

    internal const string LocalAiModeCommandTemplate =
        "{{ {'v': 1, 'action': 'local_ai_mode', 'request_id': 'sel-' ~ ((as_timestamp(now()) * 1000000) | int | string), 'ts': utcnow().isoformat(), 'mode': {'Aus': 'aus', 'Bereit': 'bereit'}[value]} | tojson }}";

    private const string LocalAiModeValueTemplate =
        "{{ {'aus': 'Aus', 'bereit': 'Bereit'}.get(value_json.mode) if value_json.v == 1 and value_json.mode is defined and value_json.mode is not none else None }}";

    private const string ApprovalsCountTemplate =
        "{{ value_json.count if value_json.v == 1 and value_json.count is defined else None }}";

    private const string ApprovalsAttributesTemplate =
        "{{ {'approvals': value_json.approvals} | tojson if value_json.v == 1 else {} | tojson }}";

    private const string JobsAttributesTemplate =
        "{{ {'jobs': value_json.jobs} | tojson if value_json.v == 1 else {} | tojson }}";

    private static IEnumerable<Entity> Phase4(string version, Options options)
    {
        yield return new("sensor", "agents_pending_approvals", Build(version, "sensor", "agents_pending_approvals", "Offene Freigaben", w =>
        {
            w.WriteString("state_topic", Topics.StateApprovals);
            w.WriteString("value_template", ApprovalsCountTemplate);
            w.WriteString("json_attributes_topic", Topics.StateApprovals);
            w.WriteString("json_attributes_template", ApprovalsAttributesTemplate);
        }, AvailabilityKind.BridgeAndHerdr));

        yield return new("select", "agents_target", Build(version, "select", "agents_target", "Agent wählen", w =>
        {
            w.WriteString("command_topic", Topics.UiAgentsTarget);
            w.WriteBoolean("optimistic", true);
            w.WriteBoolean("retain", false);
            WriteOptions(w, options.AgentIds);
        }, AvailabilityKind.BridgeAndHerdr));

        yield return new("button", "agents_stop", Build(version, "button", "agents_stop", "Agent stoppen", w =>
        {
            w.WriteString("command_topic", Topics.CommandPrefix + "agent_stop");
            w.WriteString("command_template", StopTemplate);
            w.WriteBoolean("retain", false);
        }, AvailabilityKind.BridgeAndHerdr));

        yield return new("select", "agents_job", Build(version, "select", "agents_job", "Auftrag wählen", w =>
        {
            w.WriteString("command_topic", Topics.UiAgentsJob);
            w.WriteBoolean("optimistic", true);
            w.WriteBoolean("retain", false);
            WriteOptions(w, options.Jobs.Select(j => j.Title).ToList());
            w.WriteString("json_attributes_topic", Topics.StateJobs);
            w.WriteString("json_attributes_template", JobsAttributesTemplate);
        }, AvailabilityKind.BridgeAndHerdr));

        yield return new("button", "agents_job_run", Build(version, "button", "agents_job_run", "Auftrag starten", w =>
        {
            w.WriteString("command_topic", Topics.CommandPrefix + "job_run");
            w.WriteString("command_template", JobRunTemplate(options.Jobs));
            w.WriteBoolean("retain", false);
        }, AvailabilityKind.BridgeAndHerdr));

        yield return new("select", "local_ai_mode", Build(version, "select", "local_ai_mode", "Lokale KI – Modus", w =>
        {
            w.WriteString("command_topic", Topics.CommandPrefix + "local_ai_mode");
            w.WriteString("command_template", LocalAiModeCommandTemplate);
            w.WriteBoolean("retain", false);
            w.WriteString("state_topic", Topics.StateLocalAi);
            w.WriteString("value_template", LocalAiModeValueTemplate);
            WriteOptions(w, ["Aus", "Bereit"]);
        }, AvailabilityKind.Bridge));
    }

    private const string LeitstandValueTemplate =
        "{{ value_json.report_ts if value_json.v == 1 and value_json.report_ts is defined and value_json.report_ts else None }}";

    private const string LeitstandAttributesTemplate =
        "{{ {'summary': value_json.summary, 'details_path': value_json.details_path, 'status': value_json.status, "
        + "'last_question': value_json.last_question, 'last_answer': value_json.last_answer, 'answer_ts': value_json.answer_ts, "
        + "'pending': value_json.pending, 'notes': value_json.notes} | tojson if value_json.v == 1 else {} | tojson }}";

    internal static string LeitstandAskTemplate =>
        "{{ {'v': 1, 'action': 'leitstand_ask', 'request_id': " + RequestIdExpr("ask-") + ", 'ts': " + TsExpr
        + ", 'question': states('text.leitstand_question')} | tojson }}";

    /// <summary>mqtt-v1 §15.2 (+ §15.7 notes). Recorder-Ausschluss und „nie an Assist“ stellt HA ein.</summary>
    private static IEnumerable<Entity> Phase5(string version)
    {
        yield return new("sensor", "leitstand_report", Build(version, "sensor", "leitstand_report", "Leitstand – Bericht", w =>
        {
            w.WriteString("state_topic", Topics.StateLeitstand);
            w.WriteString("value_template", LeitstandValueTemplate);
            w.WriteString("device_class", "timestamp");
            w.WriteString("json_attributes_topic", Topics.StateLeitstand);
            w.WriteString("json_attributes_template", LeitstandAttributesTemplate);
        }, AvailabilityKind.Bridge));

        yield return new("text", "leitstand_question", Build(version, "text", "leitstand_question", "Leitstand – Frage", w =>
        {
            w.WriteString("command_topic", Topics.UiLeitstandQuestion);
            w.WriteBoolean("retain", false);
            w.WriteNumber("max", 255); // HA lehnt text-Entities mit max > 255 ab (mqtt-v1 §15.8)
            w.WriteString("mode", "text");
        }, AvailabilityKind.Bridge));

        yield return new("button", "leitstand_ask", Build(version, "button", "leitstand_ask", "Leitstand fragen", w =>
        {
            w.WriteString("command_topic", Topics.CommandPrefix + "leitstand_ask");
            w.WriteString("command_template", LeitstandAskTemplate);
            w.WriteBoolean("retain", false);
        }, AvailabilityKind.Bridge));
    }

    private const string PowerStatusTemplate =
        "{{ value_json.status if value_json.v == 1 and value_json.status is defined else None }}";

    /// <summary>power-v1 §4: <c>sensor.pc_standby_status</c>. Nur wenn der Hub es verlangt (Power-Dienst läuft).</summary>
    private static IEnumerable<Entity> PowerEntities(string version, bool include)
    {
        if (!include)
        {
            yield break;
        }

        yield return new("sensor", "pc_standby_status", Build(version, "sensor", "pc_standby_status", "PC – Standby-Status", w =>
        {
            w.WriteString("state_topic", Topics.StatePower);
            w.WriteString("value_template", PowerStatusTemplate);
            w.WriteString("device_class", "enum");
            w.WriteStartArray("options");
            foreach (var option in Power.PowerStatus.All)
            {
                w.WriteStringValue(option);
            }

            w.WriteEndArray();
            w.WriteString("json_attributes_topic", Topics.StatePower);
        }, AvailabilityKind.Bridge));
    }

    private const string WorkflowCountTemplate =
        "{{ value_json.briefings | selectattr('status', 'eq', 'zur_entscheidung') | list | length if value_json.v == 1 else None }}";

    /// <summary>workflow-v1 §7.1: <c>sensor.workflow_briefings</c> „Briefings – offen“ (Zustand = Anzahl zur Entscheidung, Attribute = Nutzlast).</summary>
    private static IEnumerable<Entity> WorkflowEntities(string version, bool include)
    {
        if (!include)
        {
            yield break;
        }

        yield return new("sensor", "workflow_briefings", Build(version, "sensor", "workflow_briefings", "Briefings – offen", w =>
        {
            w.WriteString("state_topic", Topics.StateWorkflow);
            w.WriteString("value_template", WorkflowCountTemplate);
            w.WriteString("state_class", "measurement");
            w.WriteString("json_attributes_topic", Topics.StateWorkflow);
        }, AvailabilityKind.Bridge));
    }

    private static void WriteOptions(Utf8JsonWriter w, IReadOnlyList<string> values)
    {
        w.WriteStartArray("options");
        foreach (var v in values.Count == 0 ? [NoneOption] : values)
        {
            w.WriteStringValue(v);
        }

        w.WriteEndArray();
    }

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
