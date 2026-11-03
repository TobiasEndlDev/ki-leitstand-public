using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace HerdrBridge.Rules;

/// <summary>Ampel nach workflow-v1 §4.1 und §6 (Reihenfolge: grün &lt; gelb &lt; rot).</summary>
public static class Ampel
{
    public const string Gruen = "gruen";
    public const string Gelb = "gelb";
    public const string Rot = "rot";

    public static int Rank(string ampel) => ampel switch { Rot => 2, Gelb => 1, _ => 0 };

    public static string Worse(string a, string b) => Rank(a) >= Rank(b) ? a : b;
}

/// <summary>Stufen der Prüfpunkte (workflow-v1 §4.1).</summary>
public static class Stufe
{
    public const string Ok = "ok";
    public const string Hinweis = "hinweis";
    public const string Fehler = "fehler";
    public const string NichtGeprueft = "nicht_geprueft";
}

/// <summary>Ein Projekt im Register (workflow-v1 §8).</summary>
public sealed record RegisterProject(string Id, string? Repo, string? Workspace, IReadOnlyList<int> Ports);

/// <summary>Register <c>projects.yaml</c> v0 (workflow-v1 §8). Unbekannte Felder werden ignoriert.</summary>
public sealed record ProjectRegister(
    string? HaSchreibsperre,
    IReadOnlyList<string> WorkspacesReserviert,
    IReadOnlyList<int> Ports,
    IReadOnlyList<RegisterProject> Projekte)
{
    public static readonly ProjectRegister Empty = new(null, [], [], []);

    /// <summary>Unlesbar oder <c>v</c> ≠ 0 → null (Vorprüfung: <c>B_register</c> = fehler).</summary>
    public static ProjectRegister? Parse(string? yaml)
    {
        if (yaml is null)
        {
            return null;
        }

        try
        {
            YamlGuard.EnsureShallow(yaml);
            if (new DeserializerBuilder().Build().Deserialize<object?>(yaml) is not IDictionary<object, object> root
                || !YamlValue.TryGet(root, "v", out var v) || v is not "0")
            {
                return null;
            }

            var projects = new List<RegisterProject>();
            if (YamlValue.TryGet(root, "projekte", out var pr) && pr is IList<object> plist)
            {
                foreach (var item in plist.OfType<IDictionary<object, object>>())
                {
                    if (YamlValue.Str(item, "id") is { } id)
                    {
                        projects.Add(new RegisterProject(id, YamlValue.Str(item, "repo"), YamlValue.Str(item, "workspace"),
                            YamlValue.Ints(item, "ports")));
                    }
                }
            }

            var ports = new List<int>();
            if (YamlValue.TryGet(root, "ports", out var po) && po is IList<object> portList)
            {
                foreach (var item in portList.OfType<IDictionary<object, object>>())
                {
                    if (YamlValue.TryGet(item, "port", out var pv) && int.TryParse(pv as string, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                    {
                        ports.Add(n);
                    }
                }
            }

            var reserved = new List<string>();
            if (YamlValue.TryGet(root, "workspaces_reserviert", out var rs) && rs is IList<object> rlist)
            {
                reserved.AddRange(rlist.OfType<string>());
            }

            return new ProjectRegister(YamlValue.Str(root, "ha_schreibsperre") is { Length: > 0 } s && s != "null" && s != "~" ? s : null, reserved, ports, projects);
        }
        catch (Exception ex) when (ex is YamlException or InvalidCastException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>Schwellen aus <c>config/workflow.yaml</c> (workflow-v1 §9).</summary>
public sealed record WorkflowSettings(string ModelAnnahme, int MaxSessions, int EntprellungMin, int SessionTimeoutMin, int SessionMaxMin)
{
    public static readonly WorkflowSettings Default = new("opus", 2, 2, 45, 120);

    /// <summary>Fehlt die Datei (null): Standard. Ungültig: Standard, <paramref name="valid"/> = false (Log-Warnung durch den Aufrufer).</summary>
    public static WorkflowSettings Parse(string? yaml, out bool valid)
    {
        valid = true;
        if (yaml is null)
        {
            return Default;
        }

        try
        {
            YamlGuard.EnsureShallow(yaml);
            if (new DeserializerBuilder().Build().Deserialize<object?>(yaml) is not IDictionary<object, object> root
                || !YamlValue.TryGet(root, "v", out var v) || v is not "1")
            {
                throw new FormatException();
            }

            var model = YamlValue.Str(root, "model_annahme") ?? Default.ModelAnnahme;
            var max = YamlValue.Int(root, "max_sessions") ?? Default.MaxSessions;
            var entprellung = YamlValue.Int(root, "entprellung_min") ?? Default.EntprellungMin;
            var timeout = YamlValue.Int(root, "session_timeout_min") ?? Default.SessionTimeoutMin;
            var maxMin = YamlValue.Int(root, "session_max_min") ?? Default.SessionMaxMin;
            if (model is not ("opus" or "sonnet") || max is < 1 or > 3 || entprellung is < 0 or > 30 || timeout is < 10 or > 120
                || maxMin < timeout || maxMin > 240)
            {
                throw new FormatException();
            }

            return new WorkflowSettings(model, max, entprellung, timeout, maxMin);
        }
        catch (Exception ex) when (ex is YamlException or FormatException or InvalidCastException)
        {
            valid = false;
            return Default;
        }
    }
}

internal static class YamlValue
{
    public static bool TryGet(IDictionary<object, object> map, string key, out object? value)
    {
        foreach (var (k, v) in map)
        {
            if (k as string == key)
            {
                value = v;
                return true;
            }
        }

        value = null;
        return false;
    }

    public static string? Str(IDictionary<object, object> map, string key) =>
        TryGet(map, key, out var v) && v is string s ? s : null;

    public static int? Int(IDictionary<object, object> map, string key) =>
        TryGet(map, key, out var v) && v is string s && int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;

    public static IReadOnlyList<int> Ints(IDictionary<object, object> map, string key)
    {
        var result = new List<int>();
        if (TryGet(map, key, out var v) && v is IList<object> list)
        {
            foreach (var item in list)
            {
                if (item is string s && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                {
                    result.Add(n);
                }
            }
        }

        return result;
    }
}
