using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HerdrBridge.Approval;

namespace HerdrApprove;

/// <summary>Einstellungen des Hooks (in Tests ersetzbar).</summary>
public sealed class HookOptions
{
    public string PipeName { get; init; } = ApprovalProtocol.PipeName;
    public TimeSpan Total { get; init; } = ApprovalProtocol.HookTotal;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan HighRiskNotify { get; init; } = ApprovalProtocol.HighRiskNotify;
    public Func<string, string?> GetEnv { get; init; } = Environment.GetEnvironmentVariable;
    public IRiskEnvironment RiskEnvironment { get; init; } = SystemRiskEnvironment.Instance;
}

/// <summary>
/// Ablauf nach contracts/approval-v1.md §2 (Schritte 2–4, 10). Ergebnis ist genau eine der zwei Ausgaben aus §4
/// oder null (= nichts ausgeben, Exit 0: Claude Codes Rückfrage bleibt im Terminal stehen).
/// Jeder Fehler endet ohne Entscheidung.
/// </summary>
public static partial class HookRunner
{
    public static async Task<string?> RunAsync(string stdin, HookOptions options, CancellationToken ct)
    {
        try
        {
            using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
            total.CancelAfter(options.Total);
            return await RunCoreAsync(stdin, options, total.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Fail-closed: ohne Entscheidung beenden (auch bei Gesamtfrist, Pipe-Abbruch, kaputtem JSON).
            return null;
        }
    }

    private static async Task<string?> RunCoreAsync(string stdin, HookOptions options, CancellationToken ct)
    {
        // 2. Nur innerhalb von Herdr.
        if (options.GetEnv("HERDR_ENV") != "1")
        {
            return null;
        }

        using var doc = JsonDocument.Parse(stdin);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("hook_event_name", out var ev) || ev.GetString() != "PermissionRequest")
        {
            return null;
        }

        var toolName = Str(root, "tool_name");
        var cwd = Str(root, "cwd");
        JsonElement? toolInput = root.TryGetProperty("tool_input", out var ti) ? ti : null;
        var paneId = NullIfEmpty(options.GetEnv("HERDR_PANE_ID"));
        var workspaceId = NullIfEmpty(options.GetEnv("HERDR_WORKSPACE_ID"));

        // 3. Eigene Hochrisiko-Prüfung (gleiche Bibliothek wie die Bridge).
        var risk = RiskClassifier.Classify(toolName, toolInput, cwd, options.RiskEnvironment);
        var trimmed = toolInput is { } t ? ApprovalProtocol.TrimToolInput(t) : null;
        var request = (string kind) => ApprovalProtocol.BuildRequest(kind, paneId, workspaceId, Str(root, "session_id"),
            Str(root, "tool_use_id"), toolName ?? "", trimmed, cwd, NullIfEmpty(options.GetEnv("HERDR_SOCKET_PATH")));

        if (risk.High)
        {
            using var notify = CancellationTokenSource.CreateLinkedTokenSource(ct);
            notify.CancelAfter(options.HighRiskNotify);
            try
            {
                await using var pipe = await ConnectAsync(options, notify.Token).ConfigureAwait(false);
                await ApprovalProtocol.WriteLineAsync(pipe, request(ApprovalProtocol.KindHighRisk), notify.Token).ConfigureAwait(false);
                _ = await ApprovalProtocol.ReadLineAsync(pipe, ApprovalProtocol.MaxLineBytes, notify.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // best effort
            }

            return null;
        }

        // Fehlende Herdr-Zuordnung → nichts raten.
        if (paneId is null || string.IsNullOrEmpty(toolName))
        {
            return null;
        }

        // 4. Anfrage an die Bridge und warten (bis zur Gesamtfrist).
        await using var conn = await ConnectAsync(options, ct).ConfigureAwait(false);
        await ApprovalProtocol.WriteLineAsync(conn, request(ApprovalProtocol.KindApproval), ct).ConfigureAwait(false);
        var line = await ApprovalProtocol.ReadLineAsync(conn, ApprovalProtocol.MaxLineBytes, ct).ConfigureAwait(false);
        if (line is null)
        {
            return null;
        }

        using var response = JsonDocument.Parse(line);
        var r = response.RootElement;
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || v.GetInt32() != 1)
        {
            return null;
        }

        var decision = Str(r, "decision");
        var approvalId = Str(r, "approval_id");
        if (approvalId is null || !UuidPattern().IsMatch(approvalId))
        {
            return null;
        }

        // 10. Genau die zwei Formen aus §4.
        return decision switch
        {
            ApprovalProtocol.Allow => Output("allow", $"Einmal erlaubt in Home Assistant (Freigabe {approvalId})"),
            ApprovalProtocol.Deny => Output("deny", $"In Home Assistant abgelehnt (Freigabe {approvalId})"),
            _ => null,
        };
    }

    public static string Output(string behavior, string message) => ApprovalProtocol.Serialize(new JsonObject
    {
        ["hookSpecificOutput"] = new JsonObject
        {
            ["hookEventName"] = "PermissionRequest",
            ["decision"] = new JsonObject
            {
                ["behavior"] = behavior,
                ["message"] = message,
            },
        },
    });

    private static async Task<NamedPipeClientStream> ConnectAsync(HookOptions options, CancellationToken ct)
    {
        // CurrentUserOnly: Der Server muss demselben Benutzerkonto gehören (keine fremde Pipe gleichen Namens).
        var pipe = new NamedPipeClientStream(".", options.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connect.CancelAfter(options.ConnectTimeout);
            await pipe.ConnectAsync(connect.Token).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex UuidPattern();
}
