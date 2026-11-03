using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;

namespace HerdrBridge.Rules;

/// <summary>Ein Eintrag aus <c>config\ausnahmen.yaml</c> (workflow-v1 §9a).</summary>
public sealed record DatenAusnahme(string Id, string Projekt, string Klasse, string Route, DateOnly Bis);

/// <summary>
/// Datenklassen-Ausnahmen (workflow-v1 1.2, §9a). Reine Auswertung: das Lesen der Datei (Größe, Reparse-Point) macht die Bridge.
/// <see cref="Valid"/> = false: Datei unlesbar oder ungültig, dann gibt es keine Ausnahmen und <c>C_ausnahme</c> meldet fehler.
/// </summary>
public sealed partial record AusnahmenSet(bool Valid, IReadOnlyList<DatenAusnahme> Eintraege)
{
    public const int MaxBytes = 8 * 1024;
    public const int MaxEntries = 20;

    /// <summary>Datei fehlt: keine Ausnahmen, aber kein Fehler.</summary>
    public static readonly AusnahmenSet Empty = new(true, []);

    /// <summary>Datei unlesbar, zu groß, Reparse-Point oder ungültig.</summary>
    public static readonly AusnahmenSet Invalid = new(false, []);

    private static readonly string[] Klassen = ["gelb", "rot"];
    private static readonly string[] Routen = ["cloud", "gemischt"];

    /// <summary>Muster der Ausnahme-ID (Datei und Briefing-Kopf).</summary>
    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>null = Datei fehlt. Ungültiger Inhalt → <see cref="Invalid"/>, nie eine Ausnahme.</summary>
    public static AusnahmenSet Parse(string? yaml)
    {
        if (yaml is null)
        {
            return Empty;
        }

        if (yaml.Length > MaxBytes || System.Text.Encoding.UTF8.GetByteCount(yaml) > MaxBytes)
        {
            return Invalid;
        }

        try
        {
            var parsed = YamlGuard.Run(yaml, () =>
            {
                new YamlStream().Load(new System.IO.StringReader(yaml)); // doppelte Schlüssel o. ä. werfen
                return new DeserializerBuilder().Build().Deserialize<object?>(yaml);
            });
            if (parsed is not IDictionary<object, object> root
                || !YamlValue.TryGet(root, "v", out var v) || v is not "1")
            {
                return Invalid;
            }

            var list = new List<DatenAusnahme>();
            if (YamlValue.TryGet(root, "ausnahmen", out var raw) && raw is not null)
            {
                if (raw is not IList<object> items || items.Count > MaxEntries)
                {
                    return Invalid;
                }

                foreach (var item in items)
                {
                    if (item is not IDictionary<object, object> e
                        || YamlValue.Str(e, "ausnahme") is not { } id || !IdPattern().IsMatch(id)
                        || YamlValue.Str(e, "projekt") is not { } projekt || !ProjektPattern().IsMatch(projekt)
                        || YamlValue.Str(e, "klasse") is not { } klasse || !Klassen.Contains(klasse)
                        || YamlValue.Str(e, "route") is not { } route || !Routen.Contains(route)
                        || YamlValue.Str(e, "bis") is not { } bisText
                        || !DateOnly.TryParseExact(bisText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var bis)
                        || list.Any(x => x.Id == id))
                    {
                        return Invalid;
                    }

                    list.Add(new DatenAusnahme(id, projekt, klasse, route, bis));
                }
            }

            return new AusnahmenSet(true, list);
        }
        catch (Exception ex) when (ex is YamlException or InvalidCastException or ArgumentException or InvalidOperationException)
        {
            return Invalid;
        }
    }

    /// <summary>Gültige Ausnahme für dieses Briefing? <paramref name="today"/> = heutiges Datum in UTC.</summary>
    public DatenAusnahme? Find(string id, string? projekt, string? klasse, string? route, DateOnly today) =>
        !Valid || projekt is null
            ? null
            : Eintraege.FirstOrDefault(e => e.Id == id && e.Projekt == projekt && e.Klasse == klasse && e.Route == route && e.Bis >= today);

    [GeneratedRegex(@"^A-[0-9]{1,3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,25}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProjektPattern();
}
