using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HerdrApprove;

/// <summary>Weitere PermissionRequest-Hooks vorhanden – Registrierung abgebrochen (approval-v1 §11.3).</summary>
public sealed class ForeignHookException(IReadOnlyList<string> commands, string hookEvent = "PermissionRequest")
    : Exception("Weitere " + hookEvent + "-Hooks vorhanden: " + string.Join(" | ", commands))
{
    public IReadOnlyList<string> Commands { get; } = commands;
}

/// <summary>
/// Ergänzt bzw. entfernt genau einen Eintrag unter <c>hooks.PermissionRequest</c> einer Claude-Code-settings.json
/// (approval-v1 §4: <c>matcher "*"</c>, <c>type command</c>, <c>timeout 360</c>). Alle anderen Inhalte bleiben
/// inhaltlich unverändert (Reihenfolge der Schlüssel bleibt; die Einrückung wird einheitlich 2 Leerzeichen).
/// Der eigene Eintrag wird am <b>genauen</b> Befehl erkannt (§11.3), nicht per Teilstring. Gibt es weitere
/// PermissionRequest-Hooks, bricht <see cref="Add"/> ab (ein zweiter erlaubender Hook setzt sich durch, §4).
/// </summary>
public static class SettingsEditor
{
    public const int TimeoutSeconds = 360;

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Befehlszeile für den Hook: Pfad mit Schrägstrichen in Anführungszeichen (Bash und cmd verstehen das).</summary>
    public static string HookCommand(string exePath) => "\"" + exePath.Replace('\\', '/') + "\"";

    /// <param name="hookEvent">Phase 6: auch <c>UserPromptSubmit</c> (secret-guard v1 §1, ohne matcher).</param>
    public static string Add(string json, string exePath, string hookEvent = "PermissionRequest", int timeoutSeconds = TimeoutSeconds,
        string? matcher = "*")
    {
        var own = HookCommand(exePath);
        var foreign = ForeignPermissionHooks(json, exePath, hookEvent);
        if (foreign.Count > 0)
        {
            throw new ForeignHookException(foreign, hookEvent);
        }

        var root = Parse(json);
        var hooks = root["hooks"] as JsonObject;
        if (hooks is null)
        {
            if (root["hooks"] is not null)
            {
                throw new InvalidDataException("'hooks' ist kein Objekt");
            }

            hooks = new JsonObject();
            root["hooks"] = hooks;
        }

        var list = hooks[hookEvent] as JsonArray;
        if (list is null)
        {
            if (hooks[hookEvent] is not null)
            {
                throw new InvalidDataException("'hooks." + hookEvent + "' ist keine Liste");
            }

            list = new JsonArray();
            hooks[hookEvent] = list;
        }

        RemoveOwn(list, own);
        var entry = new JsonObject();
        if (matcher is not null)
        {
            entry["matcher"] = matcher;
        }

        entry["hooks"] = new JsonArray(new JsonObject
        {
            ["type"] = "command",
            ["command"] = own,
            ["timeout"] = timeoutSeconds,
        });
        list.Add(entry);
        return root.ToJsonString(WriteOptions) + Environment.NewLine;
    }

    /// <summary>Entfernt nur Einträge mit genau dem eigenen Befehl; fremde Hooks bleiben unberührt.</summary>
    public static string Remove(string json, string exePath, string hookEvent = "PermissionRequest")
    {
        var root = Parse(json);
        if (root["hooks"] is JsonObject hooks && hooks[hookEvent] is JsonArray list)
        {
            RemoveOwn(list, HookCommand(exePath));
            if (list.Count == 0)
            {
                hooks.Remove(hookEvent);
            }
        }

        return root.ToJsonString(WriteOptions) + Environment.NewLine;
    }

    /// <summary>Alle PermissionRequest-Hooks, deren Befehl nicht genau der eigene ist (auch unlesbare Einträge).</summary>
    public static IReadOnlyList<string> ForeignPermissionHooks(string json, string exePath, string hookEvent = "PermissionRequest")
    {
        var own = HookCommand(exePath);
        var result = new List<string>();
        var root = Parse(json);
        if (root["hooks"] is not JsonObject hooks || hooks[hookEvent] is not { } node)
        {
            return result;
        }

        if (node is not JsonArray list)
        {
            return ["(hooks." + hookEvent + " ist keine Liste)"];
        }

        foreach (var entry in list)
        {
            if (entry?["hooks"] is not JsonArray inner)
            {
                result.Add("(Eintrag ohne hooks-Liste)");
                continue;
            }

            foreach (var h in inner)
            {
                var cmd = CommandOf(h);
                if (cmd != own)
                {
                    result.Add(cmd ?? "(Hook ohne command)");
                }
            }
        }

        return result;
    }

    private static string? CommandOf(JsonNode? hook) =>
        hook?["command"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static JsonObject Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JsonObject();
        }

        return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow })
            as JsonObject ?? throw new InvalidDataException("settings.json ist kein JSON-Objekt");
    }

    private static void RemoveOwn(JsonArray list, string own)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (list[i]?["hooks"] is not JsonArray inner)
            {
                continue;
            }

            for (var j = inner.Count - 1; j >= 0; j--)
            {
                if (CommandOf(inner[j]) == own)
                {
                    inner.RemoveAt(j);
                }
            }

            if (inner.Count == 0)
            {
                list.RemoveAt(i);
            }
        }
    }
}
