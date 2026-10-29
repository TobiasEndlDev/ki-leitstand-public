using System.Text;

namespace HerdrBridge.Approval;

/// <summary>
/// Grobe, absichtlich misstrauische Zerlegung von Bash-/PowerShell-/cmd-Befehlen in Segmente (je ein Befehl)
/// und Wörter. Kein vollständiger Parser: Im Zweifel entstehen mehr Segmente, nie weniger.
/// Trenner außerhalb von Anführungszeichen: <c>; &amp; | ( ) { }</c>, Zeilenumbruch.
/// Inhalte von <c>$( … )</c> und <c>` … `</c> (auch in doppelten Anführungszeichen) werden zusätzlich als eigene
/// Befehle geliefert. Backtick und Caret bleiben im Wort stehen (<see cref="Segment.RawWords"/>), damit
/// Escape-Zeichen im Befehlswort erkennbar sind. Backslashes bleiben erhalten (Windows-Pfade).
/// </summary>
public static class ShellLexer
{
    /// <param name="Words">Wörter ohne Anführungszeichen</param>
    /// <param name="RawWords">dieselben Wörter im Originaltext (mit Anführungszeichen, Backticks, Carets)</param>
    /// <param name="Redirect">das Segment enthält eine Umleitung (<c>&gt;</c> oder <c>&lt;</c>)</param>
    public sealed record Segment(IReadOnlyList<string> Words, IReadOnlyList<string> RawWords, bool Redirect);

    public static IReadOnlyList<Segment> Split(string command)
    {
        var segments = new List<Segment>();
        var nested = new List<string>();
        var words = new List<string>();
        var raws = new List<string>();
        var word = new StringBuilder();
        var raw = new StringBuilder();
        var inWord = false;
        var redirect = false;

        void EndWord()
        {
            if (inWord)
            {
                words.Add(word.ToString());
                raws.Add(raw.ToString());
                word.Clear();
                raw.Clear();
                inWord = false;
            }
        }

        void EndSegment()
        {
            EndWord();
            if (words.Count > 0)
            {
                segments.Add(new Segment(words.ToList(), raws.ToList(), redirect));
                words.Clear();
                raws.Clear();
            }

            redirect = false;
        }

        var i = 0;
        while (i < command.Length)
        {
            var c = command[i];
            switch (c)
            {
                case '\'':
                {
                    var end = command.IndexOf('\'', i + 1);
                    if (end < 0)
                    {
                        end = command.Length;
                    }

                    word.Append(command, i + 1, end - i - 1);
                    raw.Append(command, i, Math.Min(end + 1, command.Length) - i);
                    inWord = true;
                    i = end + 1;
                    continue;
                }

                case '"':
                {
                    var j = i + 1;
                    while (j < command.Length && command[j] != '"')
                    {
                        if (command[j] == '$' && j + 1 < command.Length && command[j + 1] == '(')
                        {
                            var close = FindClose(command, j + 1);
                            nested.Add(command[(j + 2)..Math.Min(close, command.Length)]);
                        }

                        if (command[j] == '`' && j + 1 < command.Length)
                        {
                            var close = command.IndexOf('`', j + 1);
                            if (close > j)
                            {
                                nested.Add(command[(j + 1)..close]);
                            }
                        }

                        word.Append(command[j]);
                        j++;
                    }

                    raw.Append(command, i, Math.Min(j + 1, command.Length) - i);
                    inWord = true;
                    i = j + 1;
                    continue;
                }

                case '`':
                {
                    // Bash: Befehlsersetzung; PowerShell: Escape. Beides bleibt im Wort sichtbar.
                    var close = command.IndexOf('`', i + 1);
                    if (close > i)
                    {
                        nested.Add(command[(i + 1)..close]);
                    }

                    raw.Append(c);
                    inWord = true;
                    i++;
                    continue;
                }

                case '^':
                    // cmd-Escape: im Wort behalten (raw), für den Klartext weglassen.
                    raw.Append(c);
                    inWord = true;
                    i++;
                    continue;

                case '{' when i > 0 && command[i - 1] == '@':
                {
                    // Git-Refs wie @{u}, @{upstream}: ein Wort, kein Block.
                    var end = command.IndexOf('}', i);
                    end = end < 0 ? command.Length - 1 : end;
                    word.Append(command, i, end - i + 1);
                    raw.Append(command, i, end - i + 1);
                    inWord = true;
                    i = end + 1;
                    continue;
                }

                case '$' when i + 1 < command.Length && command[i + 1] == '(':
                    EndSegment();
                    i += 2;
                    continue;

                case ';' or '&' or '|' or '(' or ')' or '{' or '}' or '\n' or '\r':
                    EndSegment();
                    i++;
                    continue;

                case '<' or '>':
                    // Umleitung: Ziel wird ein eigenes Wort (für die Secret-Prüfung), kein neues Segment.
                    EndWord();
                    redirect = true;
                    i++;
                    continue;

                case ' ' or '\t':
                    EndWord();
                    i++;
                    continue;

                default:
                    word.Append(c);
                    raw.Append(c);
                    inWord = true;
                    i++;
                    continue;
            }
        }

        EndSegment();
        foreach (var inner in nested)
        {
            segments.AddRange(Split(inner));
        }

        return segments;
    }

    /// <summary>
    /// Mehrere Befehle bzw. mehrzeilig (approval-v1 §11.2): Zeilenumbruch, <c>;</c>, <c>&amp;&amp;</c>, <c>||</c>,
    /// <c>|</c> oder <c>&amp;</c> als Trenner außerhalb von Anführungszeichen. Nicht als Trenner zählen
    /// Umleitungen (<c>2&gt;&amp;1</c>, <c>&amp;&gt;</c>) und ein führender PowerShell-Aufrufoperator <c>&amp;</c>.
    /// </summary>
    public static bool HasMultipleSegments(string command)
    {
        var text = command.Trim();
        var seenContent = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\'':
                case '"':
                {
                    var end = text.IndexOf(c, i + 1);
                    if (end < 0)
                    {
                        return true; // unvollständig → nicht eindeutig
                    }

                    if (c == '"' && text.AsSpan(i, end - i).Contains('\n'))
                    {
                        return true;
                    }

                    i = end;
                    seenContent = true;
                    continue;
                }

                case '\n' or '\r' or ';' or '|':
                    return true;

                case '&':
                    var prev = i > 0 ? text[i - 1] : ' ';
                    var next = i + 1 < text.Length ? text[i + 1] : ' ';
                    if (prev == '>' || next == '>')
                    {
                        continue; // Umleitung
                    }

                    if (!seenContent)
                    {
                        seenContent = true; // führender Aufrufoperator
                        continue;
                    }

                    return true;

                default:
                    if (!char.IsWhiteSpace(c))
                    {
                        seenContent = true;
                    }

                    continue;
            }
        }

        return false;
    }

    private static int FindClose(string s, int openIndex)
    {
        var depth = 0;
        for (var k = openIndex; k < s.Length; k++)
        {
            if (s[k] == '(')
            {
                depth++;
            }
            else if (s[k] == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return k;
                }
            }
        }

        return s.Length;
    }

    /// <summary>Befehlswort normalisiert: Kleinbuchstaben, ohne Verzeichnis, ohne .exe/.cmd/.bat/.com/.ps1.</summary>
    public static string NormalizeCommandWord(string word)
    {
        var w = word.Trim().ToLowerInvariant();
        var slash = w.LastIndexOfAny(['\\', '/']);
        if (slash >= 0)
        {
            w = w[(slash + 1)..];
        }

        foreach (var ext in new[] { ".exe", ".cmd", ".bat", ".com", ".ps1" })
        {
            if (w.EndsWith(ext, StringComparison.Ordinal))
            {
                w = w[..^ext.Length];
                break;
            }
        }

        return w;
    }
}
