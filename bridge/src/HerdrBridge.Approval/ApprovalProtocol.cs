using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HerdrBridge.Core;

namespace HerdrBridge.Approval;

/// <summary>Kanal Hook ↔ Bridge nach contracts/approval-v1.md §3.</summary>
public static class ApprovalProtocol
{
    /// <summary>Name der Named Pipe (<c>\\.\pipe\herdr-ha-bridge-approve</c>).</summary>
    public const string PipeName = "herdr-ha-bridge-approve";

    public const int MaxLineBytes = 64 * 1024;
    public const int MaxInputString = 2000;
    public const int MaxInputFields = 20;
    public const int MaxInputDepth = 6;
    public const int SummaryMaxLength = 200;

    public const string KindApproval = "approval";
    public const string KindHighRisk = "high_risk";

    public const string Allow = "allow";
    public const string Deny = "deny";
    public const string NoDecision = "no_decision";

    public static readonly TimeSpan ApprovalTtl = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan HookTotal = TimeSpan.FromSeconds(330);
    public static readonly TimeSpan HighRiskNotify = TimeSpan.FromSeconds(2);

    public static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    public static string Serialize(JsonNode node) => node.ToJsonString(new JsonSerializerOptions
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    });

    /// <summary>
    /// Kürzt <c>tool_input</c> vor dem Senden: Strings ≤ 2000 Zeichen, höchstens 20 Felder je Objekt/Array,
    /// begrenzte Tiefe. Liefert eine Kopie.
    /// </summary>
    public static JsonNode? TrimToolInput(JsonElement element) => TrimNode(element, 0);

    private static JsonNode? TrimNode(JsonElement element, int depth)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new JsonObject();
                if (depth >= MaxInputDepth)
                {
                    return obj;
                }

                foreach (var prop in element.EnumerateObject().Take(MaxInputFields))
                {
                    obj[ForeignText.Truncate(prop.Name, 200)] = TrimNode(prop.Value, depth + 1);
                }

                return obj;
            case JsonValueKind.Array:
                var arr = new JsonArray();
                if (depth >= MaxInputDepth)
                {
                    return arr;
                }

                foreach (var item in element.EnumerateArray().Take(MaxInputFields))
                {
                    arr.Add(TrimNode(item, depth + 1));
                }

                return arr;
            case JsonValueKind.String:
                return JsonValue.Create(ForeignText.Truncate(element.GetString() ?? "", MaxInputString));
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
                return JsonNode.Parse(element.GetRawText());
            default:
                return null;
        }
    }

    /// <summary>
    /// Kurzfassung für Push und Audit (§7): Bash/PowerShell → Befehl, sonst <c>Werkzeug: Pfad</c> bzw.
    /// <c>Werkzeug: erste Parameter</c>. Steuerzeichen entfernt, ≤ 200 Zeichen. Fremdtext, nie interpretiert.
    /// </summary>
    public static string BuildSummary(string toolName, JsonElement? toolInput)
    {
        var tool = ForeignText.Clean(toolName, 80) ?? "?";
        if (toolInput is not { ValueKind: JsonValueKind.Object } input)
        {
            return tool;
        }

        string? text = null;
        if (tool is "Bash" or "PowerShell" && input.TryGetProperty("command", out var cmd) && cmd.ValueKind == JsonValueKind.String)
        {
            text = cmd.GetString();
            return Shorten(text) ?? tool;
        }

        foreach (var key in new[] { "file_path", "notebook_path", "path", "url", "pattern", "query" })
        {
            if (input.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            {
                text = $"{tool}: {v.GetString()}";
                break;
            }
        }

        if (text is null)
        {
            var parts = new List<string>();
            foreach (var prop in input.EnumerateObject().Take(3))
            {
                var value = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString(),
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => prop.Value.GetRawText(),
                    _ => "…",
                };
                parts.Add($"{prop.Name}={ForeignText.Truncate(value ?? "", 60)}");
            }

            text = parts.Count == 0 ? tool : $"{tool}: {string.Join(", ", parts)}";
        }

        return Shorten(text) ?? tool;
    }

    /// <summary>Bereinigt; über 200 Zeichen gekürzt mit sichtbarem „…“ am Ende (approval-v1 §11.2).</summary>
    private static string? Shorten(string? text)
    {
        var clean = ForeignText.Clean(text, int.MaxValue);
        return clean is null || clean.Length <= SummaryMaxLength ? clean : ForeignText.Truncate(clean, SummaryMaxLength - 1) + "…";
    }

    /// <summary>Anfrage Hook → Bridge als eine NDJSON-Zeile (ohne Zeilenumbruch).</summary>
    public static string BuildRequest(string kind, string? paneId, string? workspaceId, string? sessionId, string? toolUseId,
        string toolName, JsonNode? toolInput, string? cwd, string? herdrSocketPath = null)
    {
        var node = new JsonObject
        {
            ["v"] = 1,
            ["kind"] = kind,
            ["herdr_pane_id"] = paneId,
            ["herdr_workspace_id"] = workspaceId,
            ["session_id"] = sessionId,
            ["tool_use_id"] = toolUseId,
            ["tool_name"] = toolName,
            ["tool_input"] = toolInput,
            ["cwd"] = cwd,
            ["herdr_socket_path"] = herdrSocketPath,
        };
        return Serialize(node);
    }

    public static string BuildResponse(string decision, string? approvalId, string? reason)
    {
        var node = new JsonObject
        {
            ["v"] = 1,
            ["decision"] = decision,
            ["approval_id"] = approvalId,
            ["reason"] = reason,
        };
        return Serialize(node);
    }

    /// <summary>Liest eine Zeile (bis <c>\n</c> oder EOF) mit Längenbegrenzung. Null bei EOF ohne Daten oder Überlänge.</summary>
    public static async Task<string?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var n = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (n == 0)
            {
                return buffer.Length > 0 ? Encoding.UTF8.GetString(buffer.ToArray()) : null;
            }

            var idx = Array.IndexOf(chunk, (byte)'\n', 0, n);
            if (idx >= 0)
            {
                buffer.Write(chunk, 0, idx);
                return buffer.Length > maxBytes ? null : Encoding.UTF8.GetString(buffer.ToArray()).TrimEnd('\r');
            }

            buffer.Write(chunk, 0, n);
            if (buffer.Length > maxBytes)
            {
                return null;
            }
        }
    }

    public static async Task WriteLineAsync(Stream stream, string line, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
