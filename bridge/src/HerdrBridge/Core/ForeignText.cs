using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HerdrBridge.Core;

/// <summary>
/// Fremdtext aus Herdr (Titel, Labels): ANSI-Sequenzen und Steuerzeichen entfernen, kürzen, nie interpretieren.
/// </summary>
public static partial class ForeignText
{
    // CSI (ESC [ … Endbyte), OSC (ESC ] … BEL oder ESC \), sonstige ESC-Zweizeichenfolgen, C1-CSI (U+009B).
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)?|\x1B[P^_X][^\x1B]*(\x1B\\)?|\x1B[@-Z\\-_]|\u009B[0-?]*[ -/]*[@-~]", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiPattern();

    /// <summary>Bereinigt und kürzt auf höchstens <paramref name="maxLength"/> Zeichen. Leeres Ergebnis → null.</summary>
    public static string? Clean(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var withoutAnsi = AnsiPattern().Replace(text, string.Empty);
        var sb = new StringBuilder(withoutAnsi.Length);
        foreach (var rune in withoutAnsi.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control)
            {
                // Tab/Zeilenumbruch werden zu Leerzeichen, alles andere fällt weg.
                if (rune.Value is '\t' or '\n' or '\r')
                {
                    sb.Append(' ');
                }

                continue;
            }

            // Format-Zeichen (Bidi-Overrides, Zero-Width …) und unbelegte/private Zeichen entfernen.
            if (category is UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse
                or UnicodeCategory.Surrogate or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            sb.Append(rune.ToString());
        }

        var collapsed = CollapseSpaces(sb.ToString()).Trim();
        if (collapsed.Length == 0)
        {
            return null;
        }

        return Truncate(collapsed, maxLength);
    }

    /// <summary>Kürzt auf Textelement-Grenzen, damit kein Ersatzzeichen-Paar zerrissen wird.</summary>
    public static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var enumerator = StringInfo.GetTextElementEnumerator(text);
        var end = 0;
        while (enumerator.MoveNext())
        {
            var next = enumerator.ElementIndex + ((string)enumerator.Current).Length;
            if (next > maxLength)
            {
                break;
            }

            end = next;
        }

        return text[..end].TrimEnd();
    }

    private static string CollapseSpaces(string text)
    {
        var sb = new StringBuilder(text.Length);
        var lastSpace = false;
        foreach (var c in text)
        {
            var isSpace = c == ' ';
            if (isSpace && lastSpace)
            {
                continue;
            }

            sb.Append(c);
            lastSpace = isSpace;
        }

        return sb.ToString();
    }
}
