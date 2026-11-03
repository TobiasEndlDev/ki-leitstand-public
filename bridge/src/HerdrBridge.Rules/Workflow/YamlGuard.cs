using System;
using YamlDotNet.Core;

namespace HerdrBridge.Rules;

/// <summary>
/// Tiefenprüfung VOR jedem YamlDotNet-Aufruf auf Dateiinhalt: tief verschachteltes YAML (<c>[[[…</c>, <c>- - - …</c>, Einrückung) löst in
/// YamlDotNet einen StackOverflow aus, der nicht fangbar ist und die Bridge beendet. Linear, ohne Rekursion, bewusst grob:
/// Klammern in Zeichenketten zählen mit (nur Fehlalarm, nie ein Durchlass).
/// </summary>
public static class YamlGuard
{
    public const int MaxDepth = 64;

    /// <summary>
    /// Tiefe je Zeile = offene Flow-Klammern (<c>[</c>/<c>{</c> minus <c>]</c>/<c>}</c>) + führende <c>- </c>-Folge + Einrückung (Leerzeichen).
    /// </summary>
    public static bool IsTooDeep(string? yaml, int max = MaxDepth)
    {
        if (string.IsNullOrEmpty(yaml))
        {
            return false;
        }

        var flow = 0;
        var i = 0;
        while (i < yaml.Length)
        {
            // Zeilenanfang: Einrückung und führende "- " zählen
            var indent = 0;
            while (i < yaml.Length && yaml[i] == ' ')
            {
                indent++;
                i++;
            }

            var dashes = 0;
            while (i + 1 < yaml.Length && yaml[i] == '-' && yaml[i + 1] is ' ' or '\t')
            {
                dashes++;
                i += 2;
                while (i < yaml.Length && yaml[i] == ' ')
                {
                    i++;
                }
            }

            if (flow + dashes + indent > max)
            {
                return true;
            }

            while (i < yaml.Length && yaml[i] != '\n')
            {
                var ch = yaml[i];
                if (ch is '[' or '{')
                {
                    if (++flow + dashes + indent > max)
                    {
                        return true;
                    }
                }
                else if (ch is ']' or '}' && flow > 0)
                {
                    flow--;
                }

                i++;
            }

            i++; // '\n'
        }

        return false;
    }

    /// <summary>Wirft <see cref="YamlException"/> (von allen YAML-Aufrufern bereits behandelt), wenn zu tief.</summary>
    public static void EnsureShallow(string? yaml)
    {
        if (IsTooDeep(yaml))
        {
            throw new YamlException("YAML zu tief verschachtelt");
        }
    }
}
