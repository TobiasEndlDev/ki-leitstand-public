using System.Text;

namespace HerdrBridge.Core;

/// <summary>Normalisierung eines ID-Teils nach Vertrag mqtt-v1 §5.3.</summary>
public static class IdNormalizer
{
    public const int MaxPartLength = 32;
    public const string EmptyPart = "unbenannt";

    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return EmptyPart;
        }

        // 1. Kleinbuchstaben, 2. Umlaute, 3. alles außer a-z 0-9 - → "-"
        var lower = text.ToLowerInvariant();
        var sb = new StringBuilder(lower.Length * 2);
        foreach (var c in lower)
        {
            switch (c)
            {
                case 'ä': sb.Append("ae"); break;
                case 'ö': sb.Append("oe"); break;
                case 'ü': sb.Append("ue"); break;
                case 'ß': sb.Append("ss"); break;
                case >= 'a' and <= 'z':
                case >= '0' and <= '9':
                case '-':
                    sb.Append(c);
                    break;
                default:
                    sb.Append('-');
                    break;
            }
        }

        // 4. Mehrfache "-" zusammenfassen, Rand entfernen
        var collapsed = CollapseDashes(sb.ToString()).Trim('-');

        // 5. höchstens 32 Zeichen (danach erneut Rand-"-" entfernen)
        if (collapsed.Length > MaxPartLength)
        {
            collapsed = collapsed[..MaxPartLength].TrimEnd('-');
        }

        // 6. Leerer Teil → "unbenannt"
        return collapsed.Length == 0 ? EmptyPart : collapsed;
    }

    private static string CollapseDashes(string text)
    {
        var sb = new StringBuilder(text.Length);
        var last = '\0';
        foreach (var c in text)
        {
            if (c == '-' && last == '-')
            {
                continue;
            }

            sb.Append(c);
            last = c;
        }

        return sb.ToString();
    }
}
