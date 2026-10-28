using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HerdrApprove;

/// <summary>
/// Ergänzt bzw. entfernt genau einen Eintrag unter <c>hooks.PermissionRequest</c> einer Claude-Code-settings.json
/// (approval-v1 §4: <c>matcher "*"</c>, <c>type command</c>, <c>timeout 360</c>). Alle anderen Inhalte bleiben
/// inhaltlich unverändert (Reihenfolge der Schlüssel bleibt; die Einrückung wird einheitlich 2 Leerzeichen).
/// Erkennung des eigenen Eintrags: Befehl enthält <c>herdr-approve</c>.
/// </summary>
public static class SettingsEditor
{
    public const int TimeoutSeconds = 360;
    private const string Marker = "herdr-approve";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Befehlszeile für den Hook: Pfad mit Schrägstrichen in Anführungszeichen (Bash und cmd verstehen das).</summary>
    public static string HookCommand(string exePath) => "\"" + exePath.Replace('\\', '/') + "\"";

    public static string Add(string json, string exePath)
    {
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

        var list = hooks["PermissionRequest"] as JsonArray;
        if (list is null)
        {
            if (hooks["PermissionRequest"] is not null)
            {
                throw new InvalidDataException("'hooks.PermissionRequest' ist keine Liste");
            }

            list = new JsonArray();
            hooks["PermissionRequest"] = list;
        }

        RemoveOwn(list);
        list.Add(new JsonObject
        {
            ["matcher"] = "*",
            ["hooks"] = new JsonArray(new JsonObject
            {
                ["type"] = "command",
                ["command"] = HookCommand(exePath),
                ["timeout"] = TimeoutSeconds,
            }),
        });
        return root.ToJsonString(WriteOptions) + Environment.NewLine;
    }

    public static string Remove(string json)
    {
        var root = Parse(json);
        if (root["hooks"] is JsonObject hooks && hooks["PermissionRequest"] is JsonArray list)
        {
            RemoveOwn(list);
            if (list.Count == 0)
            {
                hooks.Remove("PermissionRequest");
            }
        }

        return root.ToJsonString(WriteOptions) + Environment.NewLine;
    }

    /// <summary>Weitere (fremde) PermissionRequest-Hooks – Prüfpunkt für den Reviewer (§4: kein zweiter erlaubender Hook).</summary>
    public static IReadOnlyList<string> ForeignPermissionHooks(string json)
    {
        var result = new List<string>();
        if (Parse(json)["hooks"] is JsonObject hooks && hooks["PermissionRequest"] is JsonArray list)
        {
            foreach (var entry in list)
            {
                if (entry?["hooks"] is JsonArray inner)
                {
                    foreach (var h in inner)
                    {
                        var cmd = h?["command"]?.GetValue<string>() ?? "";
                        if (!cmd.Contains(Marker, StringComparison.OrdinalIgnoreCase))
                        {
                            result.Add(cmd);
                        }
                    }
                }
            }
        }

        return result;
    }

    private static JsonObject Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JsonObject();
        }

        return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow })
            as JsonObject ?? throw new InvalidDataException("settings.json ist kein JSON-Objekt");
    }

    private static void RemoveOwn(JsonArray list)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (list[i]?["hooks"] is not JsonArray inner)
            {
                continue;
            }

            for (var j = inner.Count - 1; j >= 0; j--)
            {
                var cmd = inner[j]?["command"]?.GetValue<string>() ?? "";
                if (cmd.Contains(Marker, StringComparison.OrdinalIgnoreCase))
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
