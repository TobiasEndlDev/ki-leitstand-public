using System.Text;

namespace HerdrBridge.Approval;

/// <summary>
/// Grobe, absichtlich misstrauische Zerlegung von Bash-/PowerShell-/cmd-Befehlen in Segmente (je ein Befehl)
/// und Wörter. Kein vollständiger Parser: Im Zweifel entstehen mehr Segmente, nie weniger.
/// Trenner außerhalb von Anführungszeichen: <c>; &amp; | ( ) { }</c>, Zeilenumbruch, Backtick.
/// Inhalte von <c>$( … )</c> (auch in doppelten Anführungszeichen) werden zusätzlich als eigene Befehle geliefert.
/// Backslashes bleiben erhalten (Windows-Pfade).
/// </summary>
public static class ShellLexer
{
    public sealed record Segment(IReadOnlyList<string> Words);

    public static IReadOnlyList<Segment> Split(string command)
    {
        var segments = new List<Segment>();
        var nested = new List<string>();
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;

        void EndWord()
        {
            if (inWord)
            {
                words.Add(word.ToString());
                word.Clear();
                inWord = false;
            }
        }

        void EndSegment()
        {
            EndWord();
            if (words.Count > 0)
            {
                segments.Add(new Segment(words.ToList()));
                words.Clear();
            }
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
                            // Backtick in doppelten Anführungszeichen: Bash-Befehlsersetzung bzw. PowerShell-Escape.
                            var close = command.IndexOf('`', j + 1);
                            if (close > j)
                            {
                                nested.Add(command[(j + 1)..close]);
                            }
                        }

                        word.Append(command[j]);
                        j++;
                    }

                    inWord = true;
                    i = j + 1;
                    continue;
                }

                case '{' when i > 0 && command[i - 1] == '@':
                {
                    // Git-Refs wie @{u}, @{upstream}: ein Wort, kein Block.
                    var end = command.IndexOf('}', i);
                    end = end < 0 ? command.Length - 1 : end;
                    word.Append(command, i, end - i + 1);
                    inWord = true;
                    i = end + 1;
                    continue;
                }

                case '$' when i + 1 < command.Length && command[i + 1] == '(':
                    EndSegment();
                    i += 2;
                    continue;

                case ';' or '&' or '|' or '(' or ')' or '{' or '}' or '\n' or '\r' or '`':
                    EndSegment();
                    i++;
                    continue;

                case '<' or '>':
                    // Umleitung: Ziel wird ein eigenes Wort (für die Secret-Prüfung), kein neues Segment.
                    EndWord();
                    i++;
                    continue;

                case ' ' or '\t':
                    EndWord();
                    i++;
                    continue;

                default:
                    word.Append(c);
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
